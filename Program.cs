using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using ChineseView.Dictionary;
using ChineseView.Language;
using System.Windows.Threading;
using ChineseView.Models;
using ChineseView.Presentation;
using ChineseView.Services;
using ChineseView.Settings;
using ChineseView.Utilities;
using ChineseView.Platform;
using ChineseView.Vocabulary;
using Microsoft.Data.Sqlite;

namespace ChineseView;

internal static class Program
{
    private const string InstanceMutexName = @"Local\ChineseView.SingleInstance";
    private const string OpenedAgainEventName = @"Local\ChineseView.OpenedAgain";
    private static readonly TimeSpan UiAutomationTimeout =
        TimeSpan.FromMilliseconds(900);
    private static readonly TimeSpan OcrProgressDelay = TimeSpan.FromMilliseconds(400);
    private const double MinimumAutomaticConfidence = 0.6d;
    private static volatile bool _analysisInProgress;
    private static volatile bool _isShuttingDown;
    private static CancellationTokenSource? _analysisCancellation;

    [STAThread]
    private static int Main()
    {
        var settingsService = new SettingsService();
        var currentSettings = settingsService.Load();
        var settingsLoadError = settingsService.LastError;
        UiText.Use(currentSettings.Language);
        using var instanceMutex = new Mutex(
            initiallyOwned: true,
            InstanceMutexName,
            out var isFirstInstance);
        using var openedAgain = new EventWaitHandle(false, EventResetMode.AutoReset, OpenedAgainEventName, out var isAlone);
        if (!isFirstInstance)
        {
            // The one that is running says that it is there.
            if (!isAlone && openedAgain.Set()) return 0;
            MessageBox.Show(
                UiText.Get("notice.alreadyRunning"),
                AppInfo.Name,
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return 0;
        }

        var application = new Application
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown
        };
        // What is waited for before the application runs also has to come back to this thread.
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(application.Dispatcher));
        // The windows are small and rarely change. Drawing them with the graphics card
        // would take some 80 MB of its buffers all the time.
        System.Windows.Media.RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;

        var mouseService = new MouseService();
        using var extractionWorker = new TextExtractionWorker(new TextExtractionService());
        var paddleOcr = new PaddleOcrRecognitionService();
        using var ocrFallbackService = new OcrFallbackService(
            new ScreenCaptureService(),
            new WindowsOcrRecognitionService(),
            paddleOcr,
            new OcrTextContextBuilder());
        using var speechService = new SpeechService();
        var startupService = new StartupService();
        var difficultyService = WordDifficultyService.LoadFromAppDirectory();
        var strokeOrderService = StrokeOrderService.LoadFromAppDirectory();
        var exampleSentences = ExampleSentenceService.LoadFromAppDirectory();
        var wordMatcher = new WordMatcher(
            InMemoryChineseDictionary.CreateDefault(),
            difficultyService);
        SqliteChineseDictionary? sqliteDictionary = null;
        using var optionalDictionaries = new OptionalDictionaries();
        string? wordHistoryError = null;
        using var wordHistory = OpenWordHistory(ref wordHistoryError);
        var startupStatus = startupService.GetStatus();
        if (startupStatus.Success)
        {
            currentSettings.StartWithWindows = startupStatus.IsEnabled;
        }

        var popup = new HoverPopup(currentSettings);
        popup.AlternativesProvider = context => wordMatcher.FindAlternatives(context);
        popup.ReadingsProvider = entries =>
            optionalDictionaries.Read(entries, currentSettings.ShowEnglishToo, UiText.Code);
        popup.ExamplesProvider = word => exampleSentences.Find(word, UiText.Code);
        var hoverTracker = new HoverLookupTracker();
        var hoverTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            // It only runs while looking up without the shortcut is on.
            Interval = TimeSpan.FromMilliseconds(50)
        };
        ScreenPoint? automaticPosition = null;
        IDisposable? contrastWatch = null;
        MainWindow? mainWindow = null;
        // The reader asks from its own thread.
        var isMainWindowActive = false;
        var wordSearch = new WordSearch(InMemoryChineseDictionary.CreateDefault(), difficultyService);
        StartNotice? startNotice = null;
        SetupWindow? setupWindow = null;
        StrokeOrderWindow? strokeOrderWindow = null;
        OcrSelectionOverlay? ocrSelectionOverlay = null;
        CancellationTokenSource? imageDelay = null;
        TrayMenu? trayMenu = null;
        string? lastPronunciationText = null;
        var isPaused = false;
        // Closing the window for the first time says that the application goes on.
        var staysInBackgroundIsKnown = false;
        var hasInteracted = false;
        LiveTextOverlay? liveTextOverlay = null;
        var wordMarks = new WordMarks(difficultyService, NativeMethods.ToSimplified);
        using var liveTextReader = new LiveTextReader(
            paddleOcr,
            () => currentSettings.EnableLiveText && !isPaused && !_isShuttingDown &&
                ocrSelectionOverlay is null && !isMainWindowActive && setupWindow is null && !IsGameModeActive(),
            () => GetStatusPosition(mouseService),
            IsExcluded);
        bool IsGameModeActive() => currentSettings.GameMode && ScreenApplications.IsFullScreenActive();
        bool IsExcluded(ScreenPoint point) =>
            ScreenApplications.IsAnyAt(point, currentSettings.ExcludedApplications);
        try
        {
            var popupHandle = new WindowInteropHelper(popup).EnsureHandle();
            using var hotKeys = new GlobalHotKeyService(popupHandle);
            using var trayIcon = new TrayIconService();
            ApplyShortcuts();
            if (!string.IsNullOrWhiteSpace(settingsLoadError))
            {
                trayIcon.ShowNotification(
                    UiText.Get("notice.settingsReset"),
                    UiText.Get("notice.settingsReset.note"),
                    System.Windows.Forms.ToolTipIcon.Warning);
            }
            else if (!startupStatus.Success)
            {
                trayIcon.ShowNotification(
                    UiText.Get("notice.startup"),
                    startupStatus.Error ?? UiText.Get("notice.startup.unknown"),
                    System.Windows.Forms.ToolTipIcon.Warning);
            }

            ShowUnavailableShortcuts();

            if (wordHistoryError is not null)
            {
                trayIcon.ShowNotification(
                    AppInfo.Name,
                    UiText.Get("notice.words.failed", wordHistoryError),
                    System.Windows.Forms.ToolTipIcon.Warning);
            }

            void ApplyShortcuts()
            {
                var shortcuts = currentSettings.GetShortcuts();
                hotKeys.Apply(shortcuts);
                UiText.UseShortcuts(shortcuts);
            }

            void ShowUnavailableShortcuts()
            {
                if (hotKeys.Unavailable.Count == 0) return;
                var shortcuts = currentSettings.GetShortcuts();
                trayIcon.ShowNotification(
                    UiText.Get("notice.shortcuts"),
                    UiText.Get(
                        hotKeys.Unavailable.Contains(HotKeyCommand.Analyze) ? "notice.shortcuts.lookup" : "notice.shortcuts.other",
                        string.Join(", ", hotKeys.Unavailable.Select(command => shortcuts[command]))),
                    System.Windows.Forms.ToolTipIcon.Warning);
            }

            void Dispatch(Action action)
            {
                if (application.Dispatcher.CheckAccess())
                {
                    action();
                }
                else
                {
                    _ = application.Dispatcher.BeginInvoke(action);
                }
            }

            // When Windows ends the session, WPF closes the windows by itself.
            application.SessionEnding += (_, _) => _isShuttingDown = true;

            void ShutdownApplication()
            {
                if (_isShuttingDown)
                {
                    return;
                }

                _isShuttingDown = true;
                hoverTimer.Stop();
                CancelImageDelay();
                _analysisCancellation?.Cancel();
                popup.HideForCapture();
                ocrSelectionOverlay?.Close();
                liveTextOverlay?.Close();
                speechService.Stop();
                mainWindow?.Close();
                setupWindow?.Close();
                startNotice?.Close();
                strokeOrderWindow?.Close();
                application.Shutdown();
            }

            popup.IsVisibleChanged += (_, _) =>
            {
                if (!popup.IsVisible)
                {
                    strokeOrderWindow?.Close();
                }
            };

            popup.StrokeOrderRequested += request =>
            {
                strokeOrderWindow?.Close();
                var newWindow = new StrokeOrderWindow(
                    request.Word,
                    strokeOrderService,
                    currentSettings,
                    request.SelectedCharacterIndex)
                {
                    Owner = popup
                };
                strokeOrderWindow = newWindow;
                newWindow.MouseEnter += (_, _) => popup.SuspendAutoHide();
                newWindow.MouseLeave += (_, _) => popup.ResumeAutoHide();
                newWindow.Closed += (_, _) =>
                {
                    if (ReferenceEquals(strokeOrderWindow, newWindow))
                    {
                        strokeOrderWindow = null;
                    }
                };
                newWindow.ShowAdjacentTo(popup);
            };

            popup.DictionaryLookupRequested += text =>
            {
                var navigationMatch = wordMatcher.LookupExact(text);
                if (navigationMatch is null)
                {
                    return;
                }

                var navigationDifficulty = difficultyService.Lookup(
                    navigationMatch.Entry.Simplified,
                    navigationMatch.Entry.Traditional);
                popup.NavigateTo(navigationMatch, navigationDifficulty);
            };

            popup.SelectionLookupRequested += (selection, candidate) =>
            {
                var match = candidate ?? wordMatcher.LookupExact(selection.Character);
                if (match is not null)
                    match = match with { Start = selection.CharacterStart, Length = selection.CharacterLength };
                var difficulty = match is null ? null : difficultyService.Lookup(
                    match.Entry.Simplified, match.Entry.Traditional);
                popup.ShowSelectedResult(selection, match, difficulty);
            };
            popup.SelectImageRequested += position => _ = RequestImageSelectionAsync(position);

            if (wordHistory is not null)
            {
                popup.IsSaved = entry => TryUseHistory(
                    history => history.IsSaved(entry.Simplified, entry.Traditional), out _);
                popup.SaveChanged = (entry, saved) =>
                {
                    TryUseHistory(history =>
                    {
                        history.SetSaved(entry.Simplified, entry.Traditional, saved,
                            FindSentenceOf(entry), DateTimeOffset.Now);
                        return true;
                    }, out var error);
                    return error;
                };
            }

            // The disk may be full, or the file in use. Looking up words goes on.
            bool TryUseHistory(Func<WordHistory, bool> use, out string? error)
            {
                error = null;
                try
                {
                    return wordHistory is not null && use(wordHistory);
                }
                catch (SqliteException exception)
                {
                    error = exception.Message;
                    return false;
                }
            }

            string? FindSentenceOf(DictionaryEntry entry) => popup.CurrentSentence is { } sentence &&
                (sentence.Contains(entry.Simplified, StringComparison.Ordinal) ||
                 sentence.Contains(entry.Traditional, StringComparison.Ordinal)) ? sentence : null;

            popup.KeysAllowed = () => !ScreenApplications.IsFullScreenActive();
            popup.CanPronounce = () => speechService.IsAvailable;
            popup.PronounceRequested += () => _ = PronounceAsync(showError: false);

            popup.ActiveWordChanged += wordMatch =>
            {
                strokeOrderWindow?.Close();
                RememberWord(wordMatch);
            };

            void OpenMainWindow(MainSection? section = null)
            {
                hoverTracker.Suppress(GetStatusPosition(mouseService), Environment.TickCount64);
                hasInteracted = true;
                CancelImageDelay();
                _analysisCancellation?.Cancel();
                ocrSelectionOverlay?.Close();
                popup.HideForCapture();
                startNotice?.Close();

                if (setupWindow is not null)
                {
                    setupWindow.WindowState = WindowState.Normal;
                    setupWindow.Activate();
                    return;
                }

                if (mainWindow is null)
                {
                    mainWindow = new MainWindow(currentSettings, CreatePage, hasWords: wordHistory is not null);
                    mainWindow.Activated += (_, _) => isMainWindowActive = true;
                    mainWindow.Deactivated += (_, _) => isMainWindowActive = false;
                    mainWindow.SectionChanged += popup.HideForCapture;
                    mainWindow.PageRequested += OpenPage;
                    // Before a word that is chosen shows it again.
                    mainWindow.PreviewMouseDown += (_, _) => popup.HideForCapture();
                    mainWindow.Closed += (_, _) =>
                    {
                        mainWindow = null;
                        isMainWindowActive = false;
                        popup.HideForCapture();
                        if (staysInBackgroundIsKnown) return;
                        staysInBackgroundIsKnown = true;
                        ShowStartNotice();
                    };
                }

                mainWindow.Open(section);
            }

            AppPage CreatePage(MainSection section) => section switch
            {
                MainSection.Words => CreateWordsPage(),
                MainSection.Guide => CreateGuidePage(),
                MainSection.Settings => CreateSettingsPage(),
                _ => CreateHomePage()
            };

            SettingsPage CreateSettingsPage()
            {
                var page = new SettingsPage(
                    currentSettings,
                    settingsService,
                    speechService.AvailableVoices,
                    (voiceName, rate) => speechService.SpeakAsync(
                        "你好，很高兴认识你！",
                        rate,
                        voiceName),
                    hotKeys.Unavailable,
                    hotKeys.IsFree,
                    optionalDictionaries,
                    speechService.RefreshAsync);
                var shown = currentSettings.Clone();
                page.SettingsChanged += updatedSettings =>
                {
                    // These also change in other places, maybe while this window is open.
                    var previous = currentSettings;
                    var chosen = updatedSettings.Clone();
                    currentSettings = updatedSettings;
                    currentSettings.StartWithWindows = previous.StartWithWindows;
                    currentSettings.KeepHistory = previous.KeepHistory;
                    currentSettings.AnkiDeck = previous.AnkiDeck;
                    if (chosen.EnableLiveText == shown.EnableLiveText) currentSettings.EnableLiveText = previous.EnableLiveText;
                    if (chosen.EnableHoverLookup == shown.EnableHoverLookup) currentSettings.EnableHoverLookup = previous.EnableHoverLookup;
                    if (currentSettings.StartWithWindows != chosen.StartWithWindows || currentSettings.KeepHistory != chosen.KeepHistory ||
                        currentSettings.AnkiDeck != chosen.AnkiDeck || currentSettings.EnableLiveText != chosen.EnableLiveText ||
                        currentSettings.EnableHoverLookup != chosen.EnableHoverLookup)
                        settingsService.TrySave(currentSettings, out _);
                    if (chosen.StartWithWindows != shown.StartWithWindows) SetStartWithWindows(chosen.StartWithWindows);
                    shown = chosen;
                    UiText.Use(currentSettings.Language);
                    trayIcon.ApplyLanguage();
                    if ((previous.Language, previous.Theme, previous.AccentColor) != (chosen.Language, chosen.Theme, chosen.AccentColor))
                        mainWindow?.UseSettings(currentSettings);
                    popup.ApplySettings(currentSettings);
                    hoverTimer.IsEnabled = currentSettings.EnableHoverLookup;
                    liveTextOverlay?.ApplySettings(currentSettings);
                    RefreshMarks();
                };
                page.ShortcutsChanged += shortcuts =>
                {
                    foreach (var (command, shortcut) in shortcuts) currentSettings.SetShortcut(command, shortcut);
                    settingsService.TrySave(currentSettings, out _);
                    ApplyShortcuts();
                    popup.ApplySettings(currentSettings);
                };
                page.ChoosingShortcutChanged += choosing =>
                {
                    if (choosing) hotKeys.Suspend();
                    else hotKeys.Resume();
                };
                page.GuideRequested += () =>
                {
                    // Closing keeps the last changes, which the guide has to know.
                    staysInBackgroundIsKnown = true;
                    mainWindow?.Close();
                    OpenSetup();
                };
                // Windows may have no program for Markdown files.
                page.NoticesRequested += () =>
                {
                    using var process = Process.Start("notepad.exe", [AppInfo.NoticesPath]);
                };
                page.PageRequested += OpenPage;
                return page;
            }

            void OpenPage(string address)
            {
                try
                {
                    using var process = Process.Start(new ProcessStartInfo(address) { UseShellExecute = true });
                }
                catch (Win32Exception)
                {
                    trayIcon.ShowNotification(
                        AppInfo.Name, UiText.Get("settings.link.failed", address), System.Windows.Forms.ToolTipIcon.Warning);
                }
            }

            GuidePage CreateGuidePage()
            {
                var page = new GuidePage(currentSettings, hasWords: wordHistory is not null);
                page.HoverChanged += SetHoverLookup;
                page.WordsRequested += () => OpenMainWindow(MainSection.Words);
                page.TourRequested += () => mainWindow?.StartTour();
                return page;
            }

            // Its own windows are not looked up, except for the sentence that is there to try it.
            bool IsOverSample(ScreenPoint point) =>
                setupWindow?.IsOverSample(point) == true || (mainWindow?.Page as GuidePage)?.IsOverSample(point) == true;

            WordsPage CreateWordsPage() => new(
                wordHistory!,
                currentSettings,
                () => settingsService.TrySave(currentSettings, out _),
                CreateCard,
                speechService.IsAvailable
                    ? word => _ = speechService.SpeakAsync(word, currentSettings.SpeechRate, currentSettings.SpeechVoiceName)
                    : null,
                showSaved: ReadWords().Any(word => word.IsSaved));

            HomePage CreateHomePage()
            {
                var page = new HomePage(
                    currentSettings,
                    query => wordSearch.Find(query),
                    hit => new WordCard(
                        new SeenWord(hit.Entry.Simplified, hit.Entry.Traditional, 0, default, default, null, IsSaved: false),
                        () => optionalDictionaries.Read([hit.Entry], currentSettings.ShowEnglishToo, UiText.Code),
                        hit.Difficulty,
                        currentSettings.PrefersTraditional),
                    wordHistory is null ? null : ReadWords,
                    CreateCard,
                    isPaused);
                page.QueryChanged += popup.HideForCapture;
                page.WordChosen += ShowFoundWord;
                page.SeenWordChosen += (word, point) =>
                {
                    if (wordMatcher.LookupExact(word.Simplified) is not { } match) return;
                    var entry = match.Entries.FirstOrDefault(entry => entry.Traditional == word.Traditional) ?? match.Entry;
                    ShowFoundWord(new WordSearchHit(entry, difficultyService.Lookup(word.Simplified, word.Traditional)), point);
                };
                page.PauseChanged += paused => SetPaused(paused);
                page.HoverChanged += SetHoverLookup;
                page.LiveTextChanged += SetLiveText;
                page.ImageRequested += () =>
                {
                    // The window would cover the image.
                    mainWindow!.WindowState = WindowState.Minimized;
                    _ = RequestImageAsync();
                };
                page.WordsRequested += () => OpenMainWindow(MainSection.Words);
                return page;
            }

            WordCard CreateCard(SeenWord word) => new(
                word,
                () => ReadMeanings(word),
                difficultyService.Lookup(word.Simplified, word.Traditional),
                currentSettings.PrefersTraditional);

            IReadOnlyList<SeenWord> ReadWords()
            {
                IReadOnlyList<SeenWord> words = [];
                TryUseHistory(history => (words = history.Read()).Count > 0, out _);
                return words;
            }

            void OpenSearch()
            {
                OpenMainWindow(MainSection.Home);
                (mainWindow?.Page as HomePage)?.StartSearch();
            }

            // The same options are in the first section and in the menu next to the clock.
            void ShowState() => (mainWindow?.Page as HomePage)?.ShowState(currentSettings, isPaused);

            void ShowFoundWord(WordSearchHit hit, ScreenPoint point)
            {
                if (wordMatcher.LookupExact(hit.Entry.Simplified) is not { } match) return;
                // The reading that was found goes first.
                match = match with
                {
                    Entries = match.Entries.OrderByDescending(entry => entry.PinyinNumeric == hit.Entry.PinyinNumeric)
                        .ThenByDescending(entry => entry.Traditional == hit.Entry.Traditional).ToArray()
                };
                var word = currentSettings.PrefersTraditional ? hit.Entry.Traditional : hit.Entry.Simplified;
                popup.ShowResult(
                    new HoverResult(point, "buscador", "Búsqueda", "", word, word, true,
                        new TextContext(word, 0, word.Length), TextAcquisitionSource.UiAutomation),
                    match,
                    hit.Difficulty);
                popup.SuspendAutoHide();
                RememberWord(match);
            }

            void RefreshMarks()
            {
                var needsSaved = wordHistory is not null && currentSettings.Marks != LiveTextMarks.All;
                IReadOnlyList<SeenWord> saved = [];
                if (needsSaved) TryUseHistory(history => (saved = history.Read()).Count > 0, out _);
                wordMarks.Use(currentSettings, saved.Where(word => word.IsSaved));
                liveTextOverlay?.RefreshMarks();
            }

            IReadOnlyList<WordReading> ReadMeanings(SeenWord word)
            {
                var entries = wordMatcher.LookupExact(word.Simplified)?.Entries ?? [];
                var same = entries.Where(entry => entry.Traditional == word.Traditional).ToArray();
                return optionalDictionaries.Read(
                    same.Length > 0 ? same : entries, currentSettings.ShowEnglishToo, UiText.Code);
            }

            void ShowStartNotice()
            {
                if (_isShuttingDown || setupWindow is not null) return;
                startNotice?.Close();
                startNotice = new StartNotice(currentSettings, isPaused);
                startNotice.WordsRequested += () => OpenMainWindow(MainSection.Words);
                startNotice.SettingsRequested += () => OpenMainWindow(MainSection.Settings);
                startNotice.Closed += (_, _) => startNotice = null;
                startNotice.Show();
            }

            void OpenSetup()
            {
                var window = new SetupWindow(
                    currentSettings,
                    optionalDictionaries,
                    async () => (await speechService.RefreshAsync()).Count > 0,
                    text => _ = speechService.SpeakAsync(text, currentSettings.SpeechRate, currentSettings.SpeechVoiceName));
                setupWindow = window;
                setupWindow.PageRequested += OpenPage;
                setupWindow.SettingsChanged += () =>
                {
                    trayIcon.ApplyLanguage();
                    popup.ApplySettings(currentSettings);
                    hoverTimer.IsEnabled = currentSettings.EnableHoverLookup;
                };
                setupWindow.DownloadFailed += message =>
                {
                    if (!_isShuttingDown)
                        trayIcon.ShowNotification(AppInfo.Name, message, System.Windows.Forms.ToolTipIcon.Warning);
                };
                setupWindow.Closed += (_, _) =>
                {
                    setupWindow = null;
                    currentSettings.SetupCompleted = true;
                    settingsService.TrySave(currentSettings, out _);
                    if (_isShuttingDown) return;
                    OpenMainWindow(MainSection.Home);
                    if (window.IsFinished) mainWindow?.StartTour();
                };
                setupWindow.Show();
                setupWindow.Activate();
            }

            async Task PronounceAsync(bool showError)
            {
                if (showError)
                {
                    hasInteracted = true;
                }
                if (string.IsNullOrWhiteSpace(lastPronunciationText))
                {
                    if (showError)
                    {
                        popup.ShowStatus(
                            UiText.Get("status.pronunciation"),
                            UiText.Get("status.pronunciation.note"),
                            GetStatusPosition(mouseService));
                    }

                    return;
                }

                var speechResult = await speechService.SpeakAsync(
                    lastPronunciationText,
                    currentSettings.SpeechRate,
                    currentSettings.SpeechVoiceName);
                if (!speechResult.Success && showError && !_isShuttingDown)
                {
                    popup.ShowStatus(
                        UiText.Get("status.noVoice"),
                        UiText.Get("status.noVoice.note", speechResult.Message),
                        GetStatusPosition(mouseService));
                }
            }

            void RememberWord(WordMatch wordMatch)
            {
                lastPronunciationText = GetPronunciationText(
                    wordMatch,
                    currentSettings.PrefersTraditional);

                if (currentSettings.AutoPronounce && speechService.IsAvailable)
                {
                    _ = PronounceAsync(showError: false);
                }

                if (!currentSettings.KeepHistory) return;
                TryUseHistory(history =>
                {
                    history.Record(wordMatch.Entry.Simplified, wordMatch.Entry.Traditional,
                        FindSentenceOf(wordMatch.Entry), DateTimeOffset.Now);
                    return true;
                }, out _);
            }

            void RequestAnalysis()
            {
                hoverTracker.Suppress(GetStatusPosition(mouseService), Environment.TickCount64);
                CancelImageDelay();
                hasInteracted = true;
                if (_analysisInProgress)
                {
                    _analysisCancellation?.Cancel();
                    popup.HideForCapture();
                    return;
                }

                if (popup.IsVisible)
                {
                    popup.HideForCapture();
                    return;
                }

                if (isPaused)
                {
                    popup.ShowStatus(
                        UiText.Get("status.paused"),
                        UiText.Get("status.paused.note"),
                        GetStatusPosition(mouseService));
                    return;
                }

                if (ocrSelectionOverlay is { IsVisible: true } activeOverlay)
                {
                    ShowMapLookup(activeOverlay, GetStatusPosition(mouseService));
                    return;
                }

                _ = AnalyzePositionAsync(
                    popup,
                    mouseService,
                    extractionWorker,
                    ocrFallbackService,
                    wordMatcher,
                    difficultyService,
                    currentSettings.LexicalSelection,
                    currentSettings.EnableOcrFallback,
                    currentSettings.OcrQuality,
                    RememberWord,
                    currentSettings.EnableOcrSelectionOverlay,
                    ShowSelectionMap,
                    ReadLiveText);
            }

            async Task RequestImageAsync()
            {
                // The window needs a moment to leave the image.
                CancelImageDelay();
                using var pause = new CancellationTokenSource();
                imageDelay = pause;
                try
                {
                    await Task.Delay(500, pause.Token);
                }
                catch (OperationCanceledException) when (pause.IsCancellationRequested)
                {
                    return;
                }
                finally
                {
                    if (ReferenceEquals(imageDelay, pause)) imageDelay = null;
                }

                if (!_isShuttingDown) await RequestImageSelectionAsync();
            }

            void CancelImageDelay()
            {
                var pending = imageDelay;
                imageDelay = null;
                pending?.Cancel();
            }

            void ShowMapLookup(OcrSelectionOverlay overlay, ScreenPoint position, bool automatic = false)
            {
                if (_isShuttingDown || isPaused ||
                    !ReferenceEquals(ocrSelectionOverlay, overlay) ||
                    !overlay.ContainsTextAt(position))
                {
                    return;
                }

                var result = new OcrTextContextBuilder().BuildHoverResult(
                    overlay.Map.Recognition,
                    overlay.Map.ScreenBounds,
                    position);
                if (result is null) return;
                // The frozen capture already marks the word under the cursor.
                result = result with { CharacterBounds = null };
                var exactContext = overlay.GetTextContextAt(position);
                if (exactContext is not null)
                {
                    var exactCharacter = exactContext.Text.Substring(
                        exactContext.CharacterStart, exactContext.CharacterLength);
                    // The polygonal hit is authoritative. The older context
                    // builder uses axis-aligned envelopes, which can select a
                    // different occurrence when a line repeats a character or
                    // when two rotated OCR regions overlap.
                    if (!Equals(result.TextContext, exactContext) ||
                        !string.Equals(result.Character, exactCharacter, StringComparison.Ordinal))
                    {
                        result = result with
                        {
                            Character = exactCharacter,
                            Context = exactContext.Text,
                            TextContext = exactContext,
                            IsHanCharacter = ChineseDetector.ContainsHan(exactCharacter)
                        };
                    }
                }
                var match = wordMatcher.Match(result.TextContext, currentSettings.LexicalSelection);
                if (automatic && !IsChineseMatch(match)) return;
                var difficulty = match is null ? null : difficultyService.Lookup(
                    match.Entry.Simplified, match.Entry.Traditional);
                popup.ShowResult(result, match, difficulty, isAutomatic: automatic);
                if (match is not null) RememberWord(match);
            }

            void ShowLiveText(LiveText? text)
            {
                if (_isShuttingDown || (text is null && liveTextOverlay is null)) return;
                if (liveTextOverlay is null)
                {
                    liveTextOverlay = new LiveTextOverlay { FindMarks = wordMarks.Find };
                    liveTextOverlay.ApplySettings(currentSettings);
                    liveTextOverlay.TextSelected += ShowTextSelection;
                }

                // A newer reading may already be waiting behind this one.
                liveTextOverlay.Update(liveTextReader.Current);
            }

            void ShowTextSelection(string text, ScreenPoint point)
            {
                if (wordMatcher.LookupExact(text) is not { } match) return;
                hoverTracker.Suppress(point, Environment.TickCount64);
                popup.ShowResult(
                    new HoverResult(point, "texto en pantalla", "Selección", "", text, text, true,
                        new TextContext(text, 0, text.Length), TextAcquisitionSource.Ocr,
                        Sentence: ReadLiveText(point)?.Sentence),
                    match,
                    difficultyService.Lookup(match.Entry.Simplified, match.Entry.Traditional));
                RememberWord(match);
            }

            HoverResult? ReadLiveText(ScreenPoint position) => liveTextReader.Current is { } text
                ? new OcrTextContextBuilder().BuildHoverResult(text.Recognition, text.ScreenBounds, position)
                : null;

            bool ShowSelectionMap(OcrVisualMap map, ScreenPoint position)
            {
                if (_isShuttingDown || isPaused) return false;
                var overlay = new OcrSelectionOverlay(
                    map,
                    currentSettings,
                    context => wordMatcher.Match(context, currentSettings.LexicalSelection));
                if (!overlay.HasSelectableText)
                {
                    overlay.Close();
                    return false;
                }

                ocrSelectionOverlay?.Close();
                popup.HideForCapture();
                ocrSelectionOverlay = overlay;
                overlay.InteractionStarted += () => popup.HideForCapture();
                overlay.LookupRequested += point => ShowMapLookup(overlay, point);
                overlay.SelectionLookupRequested += (text, point) =>
                {
                    var selection = new TextContext(text, 0, text.Length);
                    var match = wordMatcher.LookupExact(text);
                    var result = new HoverResult(point, "captura fija OCR", "Selección", "",
                        text, text, ChineseDetector.ContainsHan(text), selection, TextAcquisitionSource.Ocr);
                    popup.ShowResult(result, match, match is null ? null : difficultyService.Lookup(
                        match.Entry.Simplified, match.Entry.Traditional));
                    if (match is not null) RememberWord(match);
                };
                overlay.Closed += (_, _) =>
                {
                    if (ReferenceEquals(ocrSelectionOverlay, overlay))
                    {
                        ocrSelectionOverlay = null;
                        popup.HideForCapture();
                        hoverTracker.Suppress(GetStatusPosition(mouseService), Environment.TickCount64);
                    }
                };
                overlay.ShowMap(position);
                return true;
            }

            async Task RequestImageSelectionAsync(ScreenPoint? requestedPosition = null)
            {
                hasInteracted = true;
                CancelImageDelay();
                var position = requestedPosition ?? GetStatusPosition(mouseService);
                hoverTracker.Suppress(GetStatusPosition(mouseService), Environment.TickCount64);
                if (_isShuttingDown || isPaused) return;
                if (ocrSelectionOverlay is { IsVisible: true } existing)
                {
                    popup.HideForCapture();
                    existing.Activate();
                    return;
                }
                if (_analysisInProgress)
                {
                    _analysisCancellation?.Cancel();
                    popup.HideForCapture();
                    return;
                }
                _analysisInProgress = true;
                using var cancellation = new CancellationTokenSource();
                _analysisCancellation = cancellation;
                var quality = currentSettings.OcrQuality;
                try
                {
                    popup.HideForCapture();
                    await popup.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ApplicationIdle);
                    cancellation.Token.ThrowIfCancellationRequested();
                    var map = await Task.Run(() => ocrFallbackService.CaptureSelectionMapAsync(
                        position, quality,
                        () => popup.Dispatcher.Invoke(() =>
                        {
                            if (!cancellation.IsCancellationRequested && !_isShuttingDown)
                                popup.ShowProgress(UiText.Get("status.selection.preparing"),
                                    UiText.Get("status.selection.preparing.note"), position);
                        }), cancellation.Token), cancellation.Token);
                    if (cancellation.IsCancellationRequested || _isShuttingDown) return;
                    if (map is null || !ShowSelectionMap(map, position))
                        popup.ShowStatus(UiText.Get("status.selection.empty"),
                            UiText.Get("status.selection.empty.note"), position);
                }
                catch (OperationCanceledException) { }
                catch (Exception exception)
                {
                    if (!cancellation.IsCancellationRequested && !_isShuttingDown)
                        popup.ShowStatus(UiText.Get("status.selection.failed"), GetInnermostMessage(exception), position);
                }
                finally
                {
                    _analysisInProgress = false;
                    if (ReferenceEquals(_analysisCancellation, cancellation)) _analysisCancellation = null;
                }
            }

            async Task RunAutomaticLookupAsync(ScreenPoint position)
            {
                automaticPosition = position;
                try
                {
                    await AnalyzePositionAsync(popup, mouseService, extractionWorker,
                        ocrFallbackService, wordMatcher, difficultyService,
                        currentSettings.LexicalSelection, currentSettings.EnableOcrFallback,
                        currentSettings.OcrQuality, RememberWord,
                        false, ShowSelectionMap, ReadLiveText, position, automatic: true);
                }
                finally { automaticPosition = null; }
            }

            hoverTimer.Tick += (_, _) =>
            {
                var position = GetStatusPosition(mouseService);
                var blocked = _isShuttingDown || !currentSettings.EnableHoverLookup || isPaused ||
                    strokeOrderWindow is { IsVisible: true } ||
                    popup.IsPinned || popup.IsPointerInside || imageDelay is not null ||
                    new[] { 1, 2, 4, 16, 17, 18 }.Any(key => (NativeMethods.GetAsyncKeyState(key) & 0x8000) != 0);
                if (automaticPosition is ScreenPoint active &&
                    (blocked || HoverLookupTracker.HasMoved(active, position)))
                    _analysisCancellation?.Cancel();
                if (blocked)
                {
                    hoverTracker.Suppress(position, Environment.TickCount64);
                    return;
                }
                if (_analysisInProgress) return;
                var overlay = ocrSelectionOverlay;
                var window = NativeMethods.WindowFromPoint(new NativeMethods.NativePoint(position.X, position.Y));
                NativeMethods.GetWindowThreadProcessId(window, out var processId);
                if ((overlay is { IsVisible: true } && (!overlay.CanAutoLookup || !overlay.ContainsTextAt(position))) ||
                    (processId == Environment.ProcessId && overlay is not { IsVisible: true } && !IsOverSample(position)))
                {
                    hoverTracker.Suppress(position, Environment.TickCount64);
                    return;
                }
                if (!hoverTracker.Observe(position, Environment.TickCount64, currentSettings.HoverDelayMilliseconds)) return;
                if (overlay is not { IsVisible: true } && (IsGameModeActive() || IsExcluded(position))) return;
                if (overlay is { IsVisible: true }) ShowMapLookup(overlay, position, automatic: true);
                else _ = RunAutomaticLookupAsync(position);
            };

            void SetPaused(bool paused)
            {
                hasInteracted = true;
                CancelImageDelay();
                isPaused = paused;

                trayIcon.SetPaused(paused);
                ShowState();
                if (paused)
                {
                    _analysisCancellation?.Cancel();
                    ocrSelectionOverlay?.Close();
                    popup.HideForCapture();
                    speechService.Stop();
                }
            }

            void OpenTrayMenu()
            {
                popup.HideForCapture();
                if (trayMenu is not null) trayMenu.IsOpen = false;
                // It is made each time, with the language, the colors and the state of the moment.
                trayMenu = new TrayMenu(currentSettings, isPaused);
                trayMenu.OpenRequested += () => OpenMainWindow();
                trayMenu.PauseChanged += SetPaused;
                trayMenu.LiveTextChanged += SetLiveText;
                trayMenu.HoverChanged += SetHoverLookup;
                trayMenu.SettingsRequested += () => OpenMainWindow(MainSection.Settings);
                trayMenu.ExitRequested += ShutdownApplication;
                trayMenu.IsOpen = true;
            }

            void SetLiveText(bool enabled)
            {
                currentSettings.EnableLiveText = enabled;
                SaveState();
            }

            void SetHoverLookup(bool enabled)
            {
                currentSettings.EnableHoverLookup = enabled;
                hoverTimer.IsEnabled = enabled;
                SaveState();
            }

            void SaveState()
            {
                ShowState();
                if (!settingsService.TrySave(currentSettings, out var saveError))
                {
                    trayIcon.ShowNotification(
                        AppInfo.Name,
                        UiText.Get("notice.notSaved", saveError),
                        System.Windows.Forms.ToolTipIcon.Warning);
                }
            }

            void SetStartWithWindows(bool enabled)
            {
                var startupChange = startupService.SetEnabled(enabled);
                if (!startupChange.Success)
                {
                    trayIcon.ShowNotification(
                        AppInfo.Name,
                        startupChange.Error ?? UiText.Get("notice.startup.changeFailed"),
                        System.Windows.Forms.ToolTipIcon.Warning);
                    return;
                }

                currentSettings.StartWithWindows = enabled;
                if (!settingsService.TrySave(currentSettings, out var saveError))
                {
                    trayIcon.ShowNotification(
                        AppInfo.Name,
                        UiText.Get("notice.startup.notSaved", saveError),
                        System.Windows.Forms.ToolTipIcon.Warning);
                }
            }

            hotKeys.CommandReceived += command =>
            {
                switch (command)
                {
                    case HotKeyCommand.Exit:
                        ShutdownApplication();
                        break;
                    case HotKeyCommand.Settings:
                        OpenMainWindow(MainSection.Settings);
                        break;
                    case HotKeyCommand.Pronounce:
                        _ = PronounceAsync(showError: true);
                        break;
                    case HotKeyCommand.Search:
                        OpenSearch();
                        break;
                    case HotKeyCommand.SelectImage:
                        _ = RequestImageSelectionAsync();
                        break;
                    default:
                        RequestAnalysis();
                        break;
                }
            };

            trayIcon.OpenRequested += () => Dispatch(() => OpenMainWindow());
            trayIcon.MenuRequested += () => Dispatch(OpenTrayMenu);

            var initialPosition = GetStatusPosition(mouseService);
            var dictionaryDatabaseExists = File.Exists(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ChineseView",
                "dictionary.sqlite3"));
            // Unreadable preferences are only replaced when the user saves them.
            if (!currentSettings.SetupCompleted && string.IsNullOrWhiteSpace(settingsLoadError))
            {
                hasInteracted = true;
                OpenSetup();
            }
            else if (!dictionaryDatabaseExists)
            {
                popup.ShowStatus(
                    UiText.Get("status.dictionary.preparing"),
                    UiText.Get("status.dictionary.preparing.note"),
                    initialPosition);
            }
            else if (currentSettings.StartWithWindows && StartupService.IsWindowsStarting())
            {
                // Nobody asked for the window.
                staysInBackgroundIsKnown = true;
                ShowStartNotice();
            }
            else
            {
                OpenMainWindow(MainSection.Home);
            }

            var openedAgainWait = ThreadPool.RegisterWaitForSingleObject(
                openedAgain, (_, _) => Dispatch(() => OpenMainWindow()), null, Timeout.Infinite, executeOnlyOnce: false);
            application.Exit += (_, _) => openedAgainWait.Unregister(null);

            _ = InitializeDictionaryAsync(
                popup,
                mouseService,
                difficultyService,
                dictionary =>
                {
                    sqliteDictionary = dictionary;
                    wordMatcher = new WordMatcher(dictionary, difficultyService);
                    wordSearch = new WordSearch(dictionary, difficultyService);
                },
                () => !dictionaryDatabaseExists && !hasInteracted,
                message => trayIcon.ShowNotification(
                    UiText.Get("status.dictionary.backup"),
                    message,
                    System.Windows.Forms.ToolTipIcon.Warning));

            hoverTimer.IsEnabled = currentSettings.EnableHoverLookup;
            RefreshMarks();
            if (wordHistory is not null)
            {
                wordHistory.Changed += () =>
                {
                    if (currentSettings.Marks != LiveTextMarks.All) RefreshMarks();
                    (mainWindow?.Page as HomePage)?.RefreshWords();
                };
            }

            liveTextReader.Changed += text => Dispatch(() => ShowLiveText(text));
            liveTextReader.Start();
            contrastWatch = ContrastTheme.Watch(() =>
            {
                if (_isShuttingDown) return;
                popup.HideForCapture();
                popup.ApplySettings(currentSettings);
                liveTextOverlay?.ApplySettings(currentSettings);
                mainWindow?.RefreshTheme();
                setupWindow?.RefreshTheme();
                startNotice?.Close();
            });
            return application.Run();
        }
        catch (Exception exception)
        {
            MessageBox.Show(
                $"{UiText.Get("notice.startFailed")}\n\n{exception.Message}",
                AppInfo.Name,
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return 1;
        }
        finally
        {
            hoverTimer.Stop();
            contrastWatch?.Dispose();
            ocrSelectionOverlay?.Close();
            mainWindow?.Close();
            setupWindow?.Close();
            startNotice?.Close();
            strokeOrderWindow?.Close();
            sqliteDictionary?.Dispose();
        }
    }

    /// <summary>Without its file, only the list of words is missing.</summary>
    private static WordHistory? OpenWordHistory(ref string? error)
    {
        try
        {
            return WordHistory.OpenDefault();
        }
        catch (Exception exception) when (exception is SqliteException or IOException or UnauthorizedAccessException)
        {
            error = exception.Message;
            return null;
        }
    }

    private static async Task InitializeDictionaryAsync(
        HoverPopup popup,
        MouseService mouseService,
        WordDifficultyService difficultyService,
        Action<SqliteChineseDictionary> useDictionary,
        Func<bool> canShowStartupStatus,
        Action<string> notifyDictionaryError)
    {
        SqliteChineseDictionary? unclaimedDictionary = null;
        try
        {
            var sourcePath = Path.Combine(
                AppContext.BaseDirectory,
                "Data",
                "cedict_ts.u8");
            var databasePath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ChineseView",
                "dictionary.sqlite3");

            var initialization = await Task.Run(
                () => DictionaryDatabaseInitializer.EnsureInitialized(
                    sourcePath,
                    databasePath)).ConfigureAwait(false);

            if (_isShuttingDown)
            {
                return;
            }

            var dictionary = new SqliteChineseDictionary(initialization.DatabasePath);
            unclaimedDictionary = dictionary;

            if (_isShuttingDown || popup.Dispatcher.HasShutdownStarted)
            {
                return;
            }

            // This operation begins before Application.Run starts. Its await can
            // therefore continue on a pool thread; marshal the dictionary swap
            // and all WPF/tray callbacks explicitly to the UI dispatcher.
            await popup.Dispatcher.InvokeAsync(() =>
            {
                if (_isShuttingDown)
                {
                    return;
                }

                useDictionary(dictionary);
                unclaimedDictionary = null;
                if (canShowStartupStatus())
                {
                    popup.ShowStatus(
                        UiText.Get("status.dictionary.ready"),
                        UiText.Get("status.dictionary.ready.note",
                            $"{dictionary.EntryCount:N0}",
                            $"{difficultyService.HskEntryCount:N0}",
                            $"{difficultyService.FrequencyEntryCount:N0}"),
                        GetStatusPosition(mouseService));
                }
            }, DispatcherPriority.Background);
        }
        catch (Exception exception)
        {
            if (_isShuttingDown)
            {
                return;
            }

            if (popup.Dispatcher.HasShutdownStarted)
            {
                return;
            }

            var message = UiText.Get("status.dictionary.backup.note", exception.Message);
            try
            {
                await popup.Dispatcher.InvokeAsync(() =>
                {
                    if (_isShuttingDown)
                    {
                        return;
                    }

                    if (canShowStartupStatus())
                    {
                        popup.ShowStatus(
                            UiText.Get("status.dictionary.backup"),
                            message,
                            GetStatusPosition(mouseService));
                    }
                    else
                    {
                        notifyDictionaryError(message);
                    }
                }, DispatcherPriority.Background);
            }
            catch (Exception) when (_isShuttingDown || popup.Dispatcher.HasShutdownStarted)
            {
                // The application closed while the background import reported.
            }
        }
        finally
        {
            unclaimedDictionary?.Dispose();
        }
    }

    private static ScreenPoint GetStatusPosition(MouseService mouseService)
    {
        try
        {
            return mouseService.GetCursorPosition();
        }
        catch
        {
            return new ScreenPoint(20, 20);
        }
    }

    private static string GetPronunciationText(
        WordMatch wordMatch,
        bool traditional)
    {
        return traditional
            ? wordMatch.Entry.Traditional
            : wordMatch.Entry.Simplified;
    }

    private static async Task AnalyzePositionAsync(
        HoverPopup popup,
        MouseService mouseService,
        TextExtractionWorker extractionWorker,
        OcrFallbackService ocrFallbackService,
        WordMatcher wordMatcher,
        WordDifficultyService difficultyService,
        LexicalSelectionMode selectionMode,
        bool enableOcrFallback,
        OcrQualityMode ocrQuality,
        Action<WordMatch> wordMatched,
        bool enableOcrSelectionOverlay,
        Func<OcrVisualMap, ScreenPoint, bool> showSelectionMap,
        Func<ScreenPoint, HoverResult?> readLiveText,
        ScreenPoint? requestedPosition = null,
        bool automatic = false)
    {
        if (_analysisInProgress || _isShuttingDown)
        {
            return;
        }

        _analysisInProgress = true;
        var cancellation = new CancellationTokenSource();
        _analysisCancellation = cancellation;
        ScreenPoint position;

        try
        {
            position = requestedPosition ?? mouseService.GetCursorPosition();
        }
        catch (Exception exception)
        {
            _analysisInProgress = false;
            _analysisCancellation = null;
            cancellation.Dispose();
            if (automatic) return;
            popup.ShowStatus(
                UiText.Get("status.cursor"),
                exception.Message,
                new ScreenPoint(20, 20));
            return;
        }

        popup.HideForCapture();

        try
        {
            await popup.Dispatcher.InvokeAsync(
                static () => { },
                DispatcherPriority.ApplicationIdle);
            if (cancellation.IsCancellationRequested || _isShuttingDown)
            {
                return;
            }

            HoverResult? result = null;
            Exception? extractionException = null;
            using var extractionCancellation = CancellationTokenSource.CreateLinkedTokenSource(
                cancellation.Token);
            extractionCancellation.CancelAfter(UiAutomationTimeout);
            try
            {
                result = await extractionWorker.ExtractAsync(position, extractionCancellation.Token);
            }
            catch (OperationCanceledException exception) when (!cancellation.IsCancellationRequested)
            {
                extractionException = new TimeoutException(
                    UiText.Get("error.text.timeout"),
                    exception);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception exception)
            {
                extractionException = exception;
            }

            if (cancellation.IsCancellationRequested || _isShuttingDown)
            {
                return;
            }
            var wordMatch = result is null
                ? null
                : wordMatcher.Match(result.TextContext, selectionMode);

            // Resting the cursor is not a question about English text: only the
            // shortcut looks for the Chinese translation of a word.
            if (automatic && HasPreciseTextAtCursor(result) && !result!.IsHanCharacter) return;

            if (!HasPreciseTextAtCursor(result) && enableOcrFallback &&
                readLiveText(position) is { } liveResult && HasPreciseTextAtCursor(liveResult))
            {
                result = liveResult;
                wordMatch = wordMatcher.Match(result.TextContext, selectionMode);
            }

            var ocrAttempted = false;
            var selectionMapShown = false;
            if (!HasPreciseTextAtCursor(result) && enableOcrFallback)
            {
                ocrAttempted = true;
                try
                {
                    OcrVisualMap? visualMap = null;
                    var ocrFinished = false;
                    // Most readings take a fraction of a second. Only the slow
                    // ones need a notice; otherwise it would just flicker.
                    async Task ShowSlowProgressAsync()
                    {
                        await Task.Delay(OcrProgressDelay);
                        await popup.Dispatcher.InvokeAsync(() =>
                        {
                            if (ocrFinished || _isShuttingDown || cancellation.IsCancellationRequested) return;
                            popup.ShowProgress(
                                UiText.Get("status.reading"),
                                UiText.Get("status.reading.note"),
                                position);
                        });
                    }

                    // The screen capture and its scaling run before the first
                    // await, so the whole route starts away from the UI thread.
                    var ocrResult = await Task.Run(
                        () => ocrFallbackService.TryExtractAsync(
                            position,
                            ocrQuality,
                            automatic ? null : () => _ = ShowSlowProgressAsync(),
                            cancellation.Token,
                            enableOcrSelectionOverlay ? map => visualMap = map : null),
                        cancellation.Token);
                    ocrFinished = true;
                    if (cancellation.IsCancellationRequested || _isShuttingDown)
                    {
                        return;
                    }

                    if (ocrResult is not null)
                    {
                        result = ocrResult;
                        wordMatch = wordMatcher.Match(
                            result.TextContext,
                            selectionMode);
                    }

                    if (visualMap is not null && !HasPreciseTextAtCursor(ocrResult))
                    {
                        // The callback only retains data while OCR is running.
                        // A successful cursor lookup should remain lightweight:
                        // show the frozen selection map only as recovery when the
                        // map contains text but no precise result under the cursor.
                        selectionMapShown = showSelectionMap(visualMap, position);
                        if (selectionMapShown) return;
                    }
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception exception)
                {
                    if (automatic) return;
                    if (cancellation.IsCancellationRequested || _isShuttingDown)
                    {
                        return;
                    }

                    popup.ShowStatus(
                        UiText.Get("status.ocr"),
                        UiText.Get("status.ocr.note", GetInnermostMessage(exception)),
                        position);
                    return;
                }

                if (cancellation.IsCancellationRequested || _isShuttingDown)
                {
                    return;
                }
            }

            if (result is null ||
                (ocrAttempted && !HasPreciseTextAtCursor(result)))
            {
                if (automatic) return;
                // The map can still contain useful text elsewhere. Its toolbar
                // already explains how to move and select, so do not cover it
                // with a transient "not recognized" popup.
                if (selectionMapShown) return;
                if (enableOcrFallback)
                {
                    popup.ShowStatus(
                        UiText.Get("status.unrecognized"),
                        UiText.Get("status.unrecognized.note"),
                        position);
                    return;
                }

                throw extractionException ?? new InvalidOperationException(
                    UiText.Get("error.text.none"));
            }

            if (!_isShuttingDown && !cancellation.IsCancellationRequested)
            {
                if (automatic && (!IsChineseMatch(wordMatch) || IsDoubtful(result) ||
                    HoverLookupTracker.HasMoved(position, mouseService.GetCursorPosition()))) return;
                WordDifficulty? difficulty = null;
                if (wordMatch is not null)
                {
                    difficulty = difficultyService.Lookup(
                        wordMatch.Entry.Simplified,
                        wordMatch.Entry.Traditional);
                }

                popup.ShowResult(result, wordMatch, difficulty, isAutomatic: automatic);
                if (wordMatch is not null)
                {
                    wordMatched(wordMatch);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            if (!automatic && !_isShuttingDown && !cancellation.IsCancellationRequested)
            {
                popup.ShowStatus(
                    UiText.Get("status.unavailable"),
                    exception.Message,
                    position);
            }
        }
        finally
        {
            _analysisInProgress = false;
            if (ReferenceEquals(_analysisCancellation, cancellation))
            {
                _analysisCancellation = null;
            }
            cancellation.Dispose();
        }
    }

    private static string GetInnermostMessage(Exception exception)
    {
        while (exception.InnerException is not null)
        {
            exception = exception.InnerException;
        }

        return exception.Message;
    }

    private static bool IsChineseMatch(WordMatch? match) => match is { Kind: WordMatchKind.Chinese };

    /// <summary>Icons and textures can be misread as Hanzi, usually with little confidence.</summary>
    private static bool IsDoubtful(HoverResult result) =>
        result is { Source: TextAcquisitionSource.Ocr, RecognitionConfidence: < MinimumAutomaticConfidence };

    private static bool HasPreciseTextAtCursor(HoverResult? result)
    {
        return result is { TextContext.CharacterLength: > 0 } &&
               TextCharacterValidator.IsUsable(result.Character);
    }

}
