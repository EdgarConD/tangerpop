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
            Interval = TimeSpan.FromMilliseconds(100)
        };
        ScreenPoint? automaticPosition = null;
        SettingsWindow? settingsWindow = null;
        WordsWindow? wordsWindow = null;
        StartNotice? startNotice = null;
        SetupWindow? setupWindow = null;
        StrokeOrderWindow? strokeOrderWindow = null;
        OcrSelectionOverlay? ocrSelectionOverlay = null;
        CancellationTokenSource? trayAnalysisDelay = null;
        string? lastPronunciationText = null;
        var isPaused = false;
        var hasInteracted = false;
        LiveTextOverlay? liveTextOverlay = null;
        using var liveTextReader = new LiveTextReader(
            paddleOcr,
            () => currentSettings.EnableLiveText && !isPaused && !_isShuttingDown &&
                ocrSelectionOverlay is null && settingsWindow is null && setupWindow is null && !IsGameModeActive(),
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
            trayIcon.SetStartWithWindowsEnabled(currentSettings.StartWithWindows);
            trayIcon.SetLiveTextEnabled(currentSettings.EnableLiveText);
            trayIcon.SetPronunciationAvailable(false);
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
                trayIcon.ApplyShortcuts(shortcuts);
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

            void ShutdownApplication()
            {
                if (_isShuttingDown)
                {
                    return;
                }

                _isShuttingDown = true;
                hoverTimer.Stop();
                CancelTrayAnalysisDelay();
                _analysisCancellation?.Cancel();
                popup.HideForCapture();
                ocrSelectionOverlay?.Close();
                liveTextOverlay?.Close();
                speechService.Stop();
                settingsWindow?.Close();
                setupWindow?.Close();
                wordsWindow?.Close();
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

            popup.CanPronounce = () => speechService.IsAvailable;
            popup.PronounceRequested += () => _ = PronounceAsync(showError: false);

            popup.ActiveWordChanged += wordMatch =>
            {
                strokeOrderWindow?.Close();
                RememberWord(wordMatch);
            };

            void OpenSettings()
            {
                hoverTracker.Suppress(GetStatusPosition(mouseService), Environment.TickCount64);
                hasInteracted = true;
                CancelTrayAnalysisDelay();
                _analysisCancellation?.Cancel();
                ocrSelectionOverlay?.Close();
                popup.HideForCapture();

                if (setupWindow is not null)
                {
                    setupWindow.WindowState = WindowState.Normal;
                    setupWindow.Activate();
                    return;
                }

                if (settingsWindow is { IsVisible: true })
                {
                    if (settingsWindow.WindowState == WindowState.Minimized)
                    {
                        settingsWindow.WindowState = WindowState.Normal;
                    }

                    settingsWindow.Activate();
                    return;
                }

                var newSettingsWindow = new SettingsWindow(
                    currentSettings,
                    settingsService,
                    speechService.AvailableVoices,
                    (voiceName, rate) => speechService.SpeakAsync(
                        "你好，很高兴认识你！",
                        rate,
                        voiceName),
                    hotKeys.Unavailable,
                    hotKeys.IsFree,
                    optionalDictionaries);
                settingsWindow = newSettingsWindow;
                var openedWithWindows = currentSettings.StartWithWindows;
                newSettingsWindow.SettingsChanged += updatedSettings =>
                {
                    // These change in other places, maybe while this window was open.
                    var previous = currentSettings;
                    var updatedWithWindows = updatedSettings.StartWithWindows;
                    currentSettings = updatedSettings;
                    currentSettings.StartWithWindows = previous.StartWithWindows;
                    currentSettings.KeepHistory = previous.KeepHistory;
                    currentSettings.AnkiDeck = previous.AnkiDeck;
                    settingsService.TrySave(currentSettings, out _);
                    if (updatedWithWindows != openedWithWindows) SetStartWithWindows(updatedWithWindows);
                    openedWithWindows = updatedWithWindows;
                    // It is written in the old language and colors.
                    wordsWindow?.Close();

                    UiText.Use(currentSettings.Language);
                    trayIcon.ApplyLanguage();
                    popup.ApplySettings(currentSettings);
                    hoverTimer.IsEnabled = currentSettings.EnableHoverLookup;
                    liveTextOverlay?.ApplySettings(currentSettings);
                    trayIcon.SetLiveTextEnabled(currentSettings.EnableLiveText);
                };
                newSettingsWindow.ReopenRequested += () =>
                {
                    newSettingsWindow.Close();
                    OpenSettings();
                };
                newSettingsWindow.ShortcutsChanged += shortcuts =>
                {
                    foreach (var (command, shortcut) in shortcuts) currentSettings.SetShortcut(command, shortcut);
                    settingsService.TrySave(currentSettings, out _);
                    ApplyShortcuts();
                    popup.ApplySettings(currentSettings);
                };
                newSettingsWindow.ChoosingShortcutChanged += choosing =>
                {
                    if (choosing) hotKeys.Suspend();
                    else hotKeys.Resume();
                };
                newSettingsWindow.WordsRequested += OpenWords;
                newSettingsWindow.GuideRequested += OpenSetup;
                // Windows may have no program for Markdown files.
                newSettingsWindow.NoticesRequested += () =>
                {
                    using var process = Process.Start("notepad.exe", [AppInfo.NoticesPath]);
                };
                newSettingsWindow.PageRequested += address =>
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
                };
                newSettingsWindow.Closed += (_, _) =>
                {
                    if (ReferenceEquals(settingsWindow, newSettingsWindow))
                    {
                        settingsWindow = null;
                    }
                };
                newSettingsWindow.Show();
                newSettingsWindow.Activate();
            }

            void OpenWords()
            {
                hasInteracted = true;
                popup.HideForCapture();
                if (wordHistory is null) return;
                if (wordsWindow is not null)
                {
                    if (wordsWindow.WindowState == WindowState.Minimized) wordsWindow.WindowState = WindowState.Normal;
                    wordsWindow.Activate();
                    return;
                }

                wordsWindow = new WordsWindow(
                    wordHistory,
                    currentSettings,
                    () => settingsService.TrySave(currentSettings, out _),
                    word => new WordCard(
                        word,
                        () => ReadMeanings(word),
                        difficultyService.Lookup(word.Simplified, word.Traditional),
                        currentSettings.PrefersTraditional),
                    speechService.IsAvailable
                        ? word => _ = speechService.SpeakAsync(word, currentSettings.SpeechRate, currentSettings.SpeechVoiceName)
                        : null);
                wordsWindow.Closed += (_, _) => wordsWindow = null;
                wordsWindow.Show();
                wordsWindow.Activate();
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
                startNotice.WordsRequested += OpenWords;
                startNotice.SettingsRequested += OpenSettings;
                startNotice.Closed += (_, _) => startNotice = null;
                startNotice.Show();
            }

            void OpenSetup()
            {
                setupWindow = new SetupWindow(currentSettings, optionalDictionaries);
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
                    ShowStartNotice();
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
                trayIcon.SetPronunciationAvailable(
                    speechService.IsAvailable,
                    lastPronunciationText);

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
                CancelTrayAnalysisDelay();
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

            async Task RequestTrayAnalysisAsync(bool selectImage = false)
            {
                // Opening the tray menu moves the pointer away from the target.
                // Give the user time to return it to the word before sampling.
                CancelTrayAnalysisDelay();
                using var delay = new CancellationTokenSource();
                trayAnalysisDelay = delay;
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(2), delay.Token);
                }
                catch (OperationCanceledException) when (delay.IsCancellationRequested)
                {
                    return;
                }
                finally
                {
                    if (ReferenceEquals(trayAnalysisDelay, delay))
                    {
                        trayAnalysisDelay = null;
                    }
                }

                if (!_isShuttingDown)
                {
                    if (selectImage) await RequestImageSelectionAsync();
                    else RequestAnalysis();
                }
            }

            void CancelTrayAnalysisDelay()
            {
                var pending = trayAnalysisDelay;
                trayAnalysisDelay = null;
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
                popup.ShowResult(result, match, difficulty);
                if (match is not null) RememberWord(match);
            }

            void ShowLiveText(LiveText? text)
            {
                if (_isShuttingDown || (text is null && liveTextOverlay is null)) return;
                if (liveTextOverlay is null)
                {
                    liveTextOverlay = new LiveTextOverlay();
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
                CancelTrayAnalysisDelay();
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
                    settingsWindow is { IsVisible: true } || strokeOrderWindow is { IsVisible: true } ||
                    popup.IsPinned || popup.IsPointerInside || trayAnalysisDelay is not null ||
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
                    (processId == Environment.ProcessId && overlay is not { IsVisible: true }))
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
                CancelTrayAnalysisDelay();
                isPaused = paused;

                trayIcon.SetPaused(paused);
                if (paused)
                {
                    _analysisCancellation?.Cancel();
                    ocrSelectionOverlay?.Close();
                    popup.HideForCapture();
                    speechService.Stop();
                }

                trayIcon.ShowNotification(
                    AppInfo.Name,
                    paused ? UiText.Get("notice.paused") : UiText.Get("notice.resumed"));
            }

            void SetLiveText(bool enabled)
            {
                currentSettings.EnableLiveText = enabled;
                trayIcon.SetLiveTextEnabled(enabled);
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
                    trayIcon.SetStartWithWindowsEnabled(currentSettings.StartWithWindows);
                    trayIcon.ShowNotification(
                        AppInfo.Name,
                        startupChange.Error ?? UiText.Get("notice.startup.changeFailed"),
                        System.Windows.Forms.ToolTipIcon.Warning);
                    return;
                }

                currentSettings.StartWithWindows = enabled;
                trayIcon.SetStartWithWindowsEnabled(enabled);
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
                        OpenSettings();
                        break;
                    case HotKeyCommand.Pronounce:
                        _ = PronounceAsync(showError: true);
                        break;
                    case HotKeyCommand.SelectImage:
                        _ = RequestImageSelectionAsync();
                        break;
                    default:
                        RequestAnalysis();
                        break;
                }
            };

            trayIcon.AnalyzeRequested += () => Dispatch(
                () => _ = RequestTrayAnalysisAsync());
            trayIcon.SelectImageRequested += () => Dispatch(
                () => _ = RequestTrayAnalysisAsync(selectImage: true));
            trayIcon.WordsRequested += () => Dispatch(OpenWords);
            trayIcon.SettingsRequested += () => Dispatch(OpenSettings);
            trayIcon.PauseChanged += paused => Dispatch(() => SetPaused(paused));
            trayIcon.LiveTextChanged += enabled => Dispatch(() => SetLiveText(enabled));
            trayIcon.PronounceRequested += () => Dispatch(
                () => _ = PronounceAsync(showError: true));
            trayIcon.StartWithWindowsChanged += enabled => Dispatch(
                () => SetStartWithWindows(enabled));
            trayIcon.ExitRequested += () => Dispatch(ShutdownApplication);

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
            else
            {
                ShowStartNotice();
            }

            var openedAgainWait = ThreadPool.RegisterWaitForSingleObject(
                openedAgain, (_, _) => Dispatch(ShowStartNotice), null, Timeout.Infinite, executeOnlyOnce: false);
            application.Exit += (_, _) => openedAgainWait.Unregister(null);

            _ = InitializeDictionaryAsync(
                popup,
                mouseService,
                difficultyService,
                dictionary =>
                {
                    sqliteDictionary = dictionary;
                    wordMatcher = new WordMatcher(dictionary, difficultyService);
                },
                () => !dictionaryDatabaseExists && !hasInteracted,
                message => trayIcon.ShowNotification(
                    UiText.Get("status.dictionary.backup"),
                    message,
                    System.Windows.Forms.ToolTipIcon.Warning));

            hoverTimer.IsEnabled = currentSettings.EnableHoverLookup;
            liveTextReader.Changed += text => Dispatch(() => ShowLiveText(text));
            liveTextReader.Start();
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
            ocrSelectionOverlay?.Close();
            settingsWindow?.Close();
            setupWindow?.Close();
            wordsWindow?.Close();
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

                popup.ShowResult(result, wordMatch, difficulty);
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
