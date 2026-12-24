using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ChineseView.Dictionary;
using ChineseView.Language;
using ChineseView.Models;
using ChineseView.Platform;
using ChineseView.Services;
using ChineseView.Settings;
using ChineseView.Utilities;

namespace ChineseView.Presentation;

/// <summary>
/// The dictionary popup: the word, its pinyin and its meanings. Everything else
/// stays behind the "more" button, which keeps its state between lookups.
/// </summary>
public sealed class HoverPopup : Window
{
    private const string BackIcon = "\uE72B";
    private const string VolumeIcon = "\uE767";
    private const string ExamplesIcon = "\uE8BD";
    private const string SaveIcon = "\uE734";
    private const string SavedIcon = "\uE735";
    private const string MoreIcon = "\uE712";
    private const int MaximumNavigationHistory = 64;
    private const int SummaryPronunciations = 2;
    private const int SummaryDefinitions = 3;
    private const int ContextRunesPerSide = 12;
    private const double UncertainRecognition = 0.7d;

    private readonly Border _contentBorder;
    private readonly TextBlock _primaryTitle;
    private readonly TextBlock _secondaryTitle;
    private readonly StackPanel _headerActions;
    private readonly Button _backButton;
    private readonly Button _pronounceButton;
    private readonly Button _examplesButton;
    private readonly Button _saveButton;
    private readonly Button _moreButton;
    private readonly StackPanel _entriesPanel;
    private readonly ScrollViewer _entriesScroller;
    private readonly TextBlock _information;
    private readonly TextBlock _context;
    private readonly StackPanel _detailsPanel;
    private readonly DispatcherTimer _hideTimer;
    private readonly WordHighlight _highlight = new();
    private readonly List<NavigationEntry> _navigationHistory = [];
    private AppSettings _settings;
    private HoverResult? _currentResult;
    private TextBlock? _examplesHeading;
    private TextContext? _originalLookupContext;
    private TextContext? _selectionContext;
    private bool _detailsExpanded;
    private bool _examplesExpanded;
    private bool _allMeaningsVisible;
    private bool _selectionExpanded;
    private bool _otherActionsVisible;
    private bool _isAutomatic;
    private bool _keepVisibleUntilReplaced;
    private bool _isPinned;
    private PopupKeyService? _keys;
    private Brush _primaryTextBrush = Brushes.White;
    private Brush _secondaryTextBrush = Brushes.Gray;
    private Brush _definitionTextBrush = Brushes.White;
    private Brush _accentBrush = Brushes.Teal;
    private string _titleText = string.Empty;
    private FontFamily _hanziFont = new(AppSettings.DefaultHanziFont);

    public event Action<StrokeOrderRequest>? StrokeOrderRequested;
    public event Action<string>? DictionaryLookupRequested;
    public event Action<WordMatch>? ActiveWordChanged;
    public event Action<TextContext, WordMatch?>? SelectionLookupRequested;
    public event Action<ScreenPoint>? SelectImageRequested;
    public event Action? PronounceRequested;
    public Func<TextContext, IReadOnlyList<WordMatch>>? AlternativesProvider { get; set; }
    /// <summary>Finds sentences for a simplified word. The button only appears when there are some.</summary>
    public Func<string, IReadOnlyList<ExampleSentence>>? ExamplesProvider { get; set; }
    /// <summary>Adds the downloaded dictionaries to the entries of a word. Without it, they are in English.</summary>
    public Func<IReadOnlyList<DictionaryEntry>, IReadOnlyList<WordReading>>? ReadingsProvider { get; set; }
    /// <summary>Whether a word is among the saved ones. Without it, words cannot be saved.</summary>
    public Func<DictionaryEntry, bool>? IsSaved { get; set; }
    /// <summary>Saves a word, or stops saving it. Returns why it could not.</summary>
    public Func<DictionaryEntry, bool, string?>? SaveChanged { get; set; }
    /// <summary>Tells whether a Chinese voice is ready each time a word is shown.</summary>
    public Func<bool>? CanPronounce { get; set; }
    /// <summary>Whether the keys of the popup can be taken from the application in front.</summary>
    public Func<bool>? KeysAllowed { get; set; }
    public bool IsPinned => _isPinned;
    public bool IsPointerInside => IsVisible && IsCursorOverPopup();

    /// <summary>The sentence of the word that was looked up.</summary>
    public string? CurrentSentence => _currentResult?.Sentence;

    private NavigationEntry? CurrentEntry => _navigationHistory.LastOrDefault();

    public HoverPopup(AppSettings? settings = null)
    {
        _settings = (settings ?? AppSettings.CreateDefault()).NormalizedClone();
        SizeToContent = SizeToContent.Height;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        FontFamily = new FontFamily("Segoe UI");

        // The gap follows the first title, so the second one stays aligned when it wraps.
        _primaryTitle = new TextBlock
        {
            Margin = new Thickness(0, 0, 12, 0),
            TextWrapping = TextWrapping.Wrap
        };
        _secondaryTitle = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var titlePanel = new WrapPanel();
        titlePanel.Children.Add(_primaryTitle);
        titlePanel.Children.Add(_secondaryTitle);

        _backButton = FlatControls.CreateIconButton(BackIcon);
        _backButton.Click += (_, _) => GoBack();
        _pronounceButton = FlatControls.CreateIconButton(VolumeIcon);
        _pronounceButton.Click += (_, _) => PronounceRequested?.Invoke();
        _examplesButton = FlatControls.CreateIconButton(ExamplesIcon);
        _examplesButton.Click += (_, _) =>
        {
            _examplesExpanded = !_examplesExpanded;
            RenderAgain();
            if (_examplesExpanded) ScrollToExamples();
        };
        _saveButton = FlatControls.CreateIconButton(SaveIcon);
        _saveButton.Click += (_, _) => ToggleSaved();
        _moreButton = FlatControls.CreateIconButton(MoreIcon);
        _moreButton.Click += (_, _) =>
        {
            _detailsExpanded = !_detailsExpanded;
            RenderAgain();
        };
        _headerActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(8, 0, -6, 0)
        };
        _headerActions.Children.Add(_backButton);
        _headerActions.Children.Add(_pronounceButton);
        _headerActions.Children.Add(_examplesButton);
        _headerActions.Children.Add(_saveButton);
        _headerActions.Children.Add(_moreButton);
        DockPanel.SetDock(_headerActions, Dock.Right);
        var header = new DockPanel();
        header.Children.Add(_headerActions);
        header.Children.Add(titlePanel);

        _entriesPanel = new StackPanel();
        _entriesScroller = new ScrollViewer
        {
            Content = _entriesPanel,
            Margin = new Thickness(0, 4, 0, 0),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        _entriesScroller.Resources.Add(
            typeof(System.Windows.Controls.Primitives.ScrollBar), FlatControls.ScrollBarStyle);
        _information = new TextBlock
        {
            Margin = new Thickness(0, 10, 0, 0),
            TextWrapping = TextWrapping.Wrap
        };
        _context = new TextBlock
        {
            Margin = new Thickness(0, 8, 0, 0),
            TextWrapping = TextWrapping.Wrap
        };
        _detailsPanel = new StackPanel { Margin = new Thickness(-8, 8, -8, -4) };

        var content = new StackPanel();
        content.Children.Add(header);
        content.Children.Add(_entriesScroller);
        content.Children.Add(_information);
        content.Children.Add(_context);
        content.Children.Add(_detailsPanel);
        _contentBorder = new Border
        {
            // The margin leaves room for the shadow inside the transparent window.
            Margin = new Thickness(10),
            Padding = new Thickness(18, 14, 18, 14),
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Child = content,
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 14,
                ShadowDepth = 2,
                Opacity = 0.3
            }
        };
        Content = _contentBorder;

        _hideTimer = new DispatcherTimer();
        _hideTimer.Tick += (_, _) =>
        {
            if (_keepVisibleUntilReplaced || _isPinned || IsCursorOverPopup())
            {
                _hideTimer.Stop();
                return;
            }

            HideForCapture();
        };

        MouseEnter += (_, _) =>
        {
            _hideTimer.Stop();
            TakeKeys(isPointerInside: true);
        };
        MouseLeave += (_, _) =>
        {
            RestartHideTimer();
            // They would not be there without the pointer.
            if (_isPinned || _isAutomatic) _keys?.Release();
        };
        PreviewMouseWheel += (_, eventArgs) =>
        {
            if (_entriesScroller.ScrollableHeight <= 0) return;
            _entriesScroller.ScrollToVerticalOffset(
                _entriesScroller.VerticalOffset - Math.Sign(eventArgs.Delta) * 52);
            eventArgs.Handled = true;
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) return;
            _highlight.Hide();
            _keys?.Release();
        };
        Closed += (_, _) =>
        {
            _highlight.Close();
            _keys?.Dispose();
        };
        SourceInitialized += (_, _) => ConfigureAsNonInteractiveWindow();
        ApplySettings(_settings);
    }

    /// <summary>
    /// Renders a sample word without opening the window and hands over its
    /// content, so that the settings show exactly what the popup looks like.
    /// </summary>
    internal FrameworkElement DetachPreview(WordMatch sample, WordDifficulty? difficulty)
    {
        _currentResult = new HoverResult(
            default, string.Empty, string.Empty, string.Empty, null, sample.Text, true, null);
        _navigationHistory.Add(new NavigationEntry(sample, difficulty));
        CanPronounce = static () => true;
        Render();
        Content = null;
        _contentBorder.IsHitTestVisible = false;
        return _contentBorder;
    }

    public void ShowResult(
        HoverResult result,
        WordMatch? wordMatch,
        WordDifficulty? difficulty = null,
        bool preserveSelection = false,
        bool isAutomatic = false)
    {
        if (!preserveSelection)
        {
            _otherActionsVisible = false;
            _isAutomatic = isAutomatic;
            _originalLookupContext = result.IsHanCharacter ? result.TextContext : null;
            _selectionExpanded = false;
            _isPinned = false;
        }

        _selectionContext = result.TextContext;
        if (wordMatch is { Kind: WordMatchKind.Chinese } && result.TextContext is not null)
        {
            _selectionContext = new TextContext(result.TextContext.Text, wordMatch.Start, wordMatch.Length);
        }

        _keepVisibleUntilReplaced = false;
        _allMeaningsVisible = false;
        _currentResult = result;
        _navigationHistory.Clear();
        if (wordMatch is not null) _navigationHistory.Add(new NavigationEntry(wordMatch, difficulty));
        Render();
        _entriesScroller.ScrollToTop();
        ShowNear(result.Position);
        UpdateHighlight();
        TakeKeys(IsCursorOverPopup());
    }

    /// <summary>
    /// Who asked for the word is looking at it. When it appears by itself, or stays while something else is done,
    /// the numbers only belong to the popup with the pointer inside.
    /// </summary>
    private void TakeKeys(bool isPointerInside)
    {
        if (!IsVisible || _currentResult is null || !_settings.PopupKeys || KeysAllowed?.Invoke() == false ||
            (_isPinned && !isPointerInside)) _keys?.Release();
        else _keys?.Take(all: isPointerInside || !_isAutomatic);
    }

    private void UseKey(PopupKey key)
    {
        if (key == PopupKey.Close)
        {
            HideForCapture();
            return;
        }

        var button = key switch
        {
            PopupKey.Listen => _pronounceButton,
            PopupKey.Save => _saveButton,
            _ => _examplesButton
        };
        if (button.IsVisible) button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        RestartHideTimer();
    }

    public void ShowSelectedResult(TextContext selection, WordMatch? match, WordDifficulty? difficulty)
    {
        if (_currentResult is null) return;
        ShowResult(_currentResult with
        {
            TextContext = selection,
            Character = selection.Character,
            IsHanCharacter = ChineseDetector.ContainsHan(selection.Character)
        }, match, difficulty, preserveSelection: true);
        if (match is not null) ActiveWordChanged?.Invoke(match);
    }

    public void NavigateTo(WordMatch wordMatch, WordDifficulty? difficulty = null)
    {
        ArgumentNullException.ThrowIfNull(wordMatch);
        if (_currentResult is null ||
            (CurrentEntry is { } current && IsSameEntry(current.Match, wordMatch)))
        {
            return;
        }

        if (_navigationHistory.Count >= MaximumNavigationHistory) _navigationHistory.RemoveAt(0);
        _navigationHistory.Add(new NavigationEntry(wordMatch, difficulty));
        ShowCurrentEntry();
    }

    private void GoBack()
    {
        if (_navigationHistory.Count < 2) return;
        _navigationHistory.RemoveAt(_navigationHistory.Count - 1);
        ShowCurrentEntry();
    }

    private void ShowCurrentEntry()
    {
        _allMeaningsVisible = false;
        RenderAgain();
        _entriesScroller.ScrollToTop();
        ActiveWordChanged?.Invoke(CurrentEntry!.Match);
        RestartHideTimer();
    }

    private void RenderAgain()
    {
        if (_currentResult is null) return;
        Render();
        RefreshPopupLayout();
    }

    private void Render()
    {
        var result = _currentResult!;
        var match = CurrentEntry?.Match;
        ClearContent();
        _headerActions.Visibility = Visibility.Visible;
        _backButton.Visibility = ToVisibility(_navigationHistory.Count > 1);
        _pronounceButton.Visibility = ToVisibility(match is not null && CanPronounce?.Invoke() == true);
        var examples = match is null ? [] : ExamplesProvider?.Invoke(match.Entry.Simplified) ?? [];
        _examplesButton.Visibility = ToVisibility(examples.Count > 0);
        _examplesButton.Foreground = _examplesExpanded ? _accentBrush : _secondaryTextBrush;
        _moreButton.Foreground = _detailsExpanded ? _accentBrush : _secondaryTextBrush;
        _saveButton.Visibility = ToVisibility(match is not null && IsSaved is not null);
        if (match is not null && IsSaved is not null)
        {
            var saved = IsSaved(match.Entry);
            _saveButton.Content = saved ? SavedIcon : SaveIcon;
            _saveButton.Foreground = saved ? _accentBrush : _secondaryTextBrush;
            FlatControls.Describe(_saveButton,
                UiText.Get(saved ? "popup.unsave" : "popup.save"),
                WithKey(UiText.Get(saved ? "popup.unsave.tip" : "popup.save.tip"), 2));
        }

        if (match is null)
        {
            SetTitle(result.Character ?? UiText.Get("popup.noText"), null, result.Character is null ? 20d : null);
            SetOptionalText(_information, result.IsHanCharacter
                ? UiText.Get("popup.notInDictionary")
                : result.Character is null ? UiText.Get("popup.noText.note") : null);
        }
        else
        {
            RenderWord(match, CurrentEntry!.Difficulty);
        }

        RenderContext(result);
        if (_examplesExpanded && examples.Count > 0) RenderExamples(examples);
        if (_detailsExpanded) RenderDetails(match);
        _entriesScroller.Visibility = ToVisibility(_entriesPanel.Children.Count > 0);
    }

    private void RenderWord(WordMatch match, WordDifficulty? difficulty)
    {
        var entry = match.Entry;
        var showOther = _settings.ShowsBothScripts &&
            !string.Equals(entry.Simplified, entry.Traditional, StringComparison.Ordinal);
        SetTitle(
            _settings.PrefersTraditional ? entry.Traditional : entry.Simplified,
            !showOther ? null : _settings.PrefersTraditional ? entry.Simplified : entry.Traditional);
        ColorTitle(entry, difficulty);
        if (AlignAbove(entry.PinyinNumeric) is { } syllables) PutPinyinAbove(syllables);
        AddMeanings(match.Entries);
        AddReverseLookupSections(match);

        var information = new List<string>();
        if (match.Kind == WordMatchKind.EnglishDefinition) information.Add(UiText.Get("popup.inChinese", match.Text));
        if (_settings.ShowHskLevel && difficulty?.HskLabel is { } level) information.Add(level);
        if (_settings.ShowFrequency && difficulty?.FrequencyBand is { } band)
            information.Add(GetFrequencyLabel(band));
        if (_currentResult is { Source: TextAcquisitionSource.Ocr, RecognitionConfidence: < UncertainRecognition })
            information.Add(UiText.Get("popup.doubtful"));
        SetOptionalText(_information, string.Join("  ·  ", information));
    }

    private void AddMeanings(IReadOnlyList<DictionaryEntry> entries)
    {
        var readings = GetReadings(entries);
        // The language only needs a name when there is more than one.
        var hasLabels = readings.SelectMany(reading => reading.Meanings)
            .Select(meanings => meanings.Language).Distinct().Count() > 1;
        var hidden = 0;
        for (var index = 0; index < readings.Count; index++)
        {
            var reading = readings[index];
            if (!_allMeaningsVisible && index >= SummaryPronunciations)
            {
                hidden += reading.Meanings.Sum(meanings => GetDefinitions(meanings.Entries).Length);
                continue;
            }

            var panel = new StackPanel { Margin = new Thickness(0, index == 0 ? 0 : 10, 0, 0) };
            // With several readings, each one needs its own to be told apart.
            var isAbove = readings.Count == 1 && AlignAbove(reading.Pinyin) is not null;
            if (_settings.PinyinMode != PinyinDisplayMode.Hidden && !isAbove) panel.Children.Add(CreatePinyinBlock(reading.Pinyin));
            foreach (var meanings in reading.Meanings)
            {
                var definitions = GetDefinitions(meanings.Entries);
                if (definitions.Length == 0) continue;
                var visible = _allMeaningsVisible ? definitions : definitions.Take(SummaryDefinitions).ToArray();
                hidden += definitions.Length - visible.Length;
                if (hasLabels)
                {
                    panel.Children.Add(new TextBlock
                    {
                        Text = meanings.Language,
                        Margin = new Thickness(0, 6, 0, -2),
                        FontSize = 11.5 * _settings.FontScale,
                        Foreground = _secondaryTextBrush
                    });
                }

                foreach (var definition in visible)
                {
                    panel.Children.Add(new TextBlock
                    {
                        Text = definition,
                        Margin = new Thickness(0, 4, 0, 0),
                        FontSize = 14.5 * _settings.FontScale,
                        Foreground = _definitionTextBrush,
                        TextWrapping = TextWrapping.Wrap
                    });
                }
            }

            var classifiers = GetClassifiers(reading.Sources);
            if (classifiers.Length > 0)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = UiText.Get("popup.classifiers", classifiers),
                    Margin = new Thickness(0, 4, 0, 0),
                    FontSize = 12.5 * _settings.FontScale,
                    Foreground = _secondaryTextBrush,
                    TextWrapping = TextWrapping.Wrap
                });
            }

            _entriesPanel.Children.Add(panel);
        }

        if (hidden == 0) return;
        var more = CreateAction(hidden == 1
            ? UiText.Get("popup.meanings.one")
            : UiText.Get("popup.meanings.other", hidden));
        more.Margin = new Thickness(-8, 4, 0, 0);
        more.HorizontalAlignment = HorizontalAlignment.Left;
        more.Click += (_, _) =>
        {
            _allMeaningsVisible = true;
            RenderAgain();
        };
        _entriesPanel.Children.Add(more);
    }

    private IReadOnlyList<WordReading> GetReadings(IReadOnlyList<DictionaryEntry> entries) =>
        ReadingsProvider?.Invoke(entries) ?? WordReadings.Merge(entries, [], showEnglish: true);

    /// <summary>A couple of meanings in the first language, for the places with a single line.</summary>
    private string GetShortMeaning(IReadOnlyList<DictionaryEntry> entries) => string.Join("; ", GetReadings(entries)
        .SelectMany(reading => GetDefinitions(reading.Meanings[0].Entries))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .Take(2));

    internal static string[] GetDefinitions(IEnumerable<DictionaryEntry> entries) => entries
        .SelectMany(entry => entry.Definitions)
        .Where(definition => !string.IsNullOrWhiteSpace(definition) && !IsClassifierList(definition))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    /// <summary>The mark is "CL:" in English, "LT:" in Vietnamese and "KP:" in Indonesian.</summary>
    private static bool IsClassifierList(string definition) =>
        definition.Length > 3 && definition[..3] is "CL:" or "LT:" or "KP:";

    /// <summary>Turns the CC-CEDICT notation "CL:個|个[ge4],位[wei4]" into "个 gè, 位 wèi".</summary>
    private string GetClassifiers(IEnumerable<DictionaryEntry> entries) => string.Join(", ", entries
        .SelectMany(entry => entry.Definitions)
        .Where(IsClassifierList)
        .SelectMany(definition => definition[3..].Split(',', StringSplitOptions.TrimEntries))
        .Select(classifier =>
        {
            var parts = classifier.TrimEnd(']').Split('[');
            var forms = parts[0].Split('|');
            var hanzi = _settings.PrefersTraditional ? forms[0] : forms[^1];
            return parts.Length > 1 ? $"{hanzi} {FormatPinyin(parts[1])}".TrimEnd() : hanzi;
        })
        .Distinct(StringComparer.Ordinal));

    private string? FormatPinyin(string numericPinyin)
    {
        return _settings.PinyinMode switch
        {
            PinyinDisplayMode.Hidden => null,
            PinyinDisplayMode.ToneNumbers => numericPinyin,
            _ => PinyinFormatter.Format(numericPinyin)
        };
    }

    private void AddReverseLookupSections(WordMatch match)
    {
        var sections = match.ReverseLookupSections ?? [];
        for (var index = 0; index < sections.Count; index++)
        {
            var candidates = sections[index].Candidates
                .Where(candidate => index > 0 ||
                    !string.Equals(candidate.Simplified, match.Entry.Simplified, StringComparison.Ordinal))
                .ToArray();
            if (candidates.Length == 0) continue;
            _entriesPanel.Children.Add(CreateHeading(index == 0
                ? UiText.Get("popup.alsoSaid")
                : sections[index].SourceText));
            foreach (var candidate in candidates)
            {
                _entriesPanel.Children.Add(CreateWordRow(
                    candidate.Simplified, candidate.Traditional, candidate.Entries));
            }
        }
    }

    private void RenderExamples(IReadOnlyList<ExampleSentence> examples)
    {
        _entriesPanel.Children.Add(_examplesHeading = CreateHeading(UiText.Get("popup.examples")));
        foreach (var example in examples)
        {
            var sentence = new TextBlock
            {
                Margin = new Thickness(0, 4, 0, 0),
                FontFamily = _hanziFont,
                FontSize = 17 * _settings.FontScale,
                Foreground = _primaryTextBrush,
                TextWrapping = TextWrapping.Wrap,
                ToolTip = UiText.Get("popup.examples.credit",
                    example.Number, example.Author, example.TranslationNumber, example.Translator)
            };
            var end = example.WordStart + example.WordLength;
            sentence.Inlines.Add(new Run(example.Text[..example.WordStart]));
            sentence.Inlines.Add(new Run(example.Text[example.WordStart..end]) { Foreground = _accentBrush });
            sentence.Inlines.Add(new Run(example.Text[end..]));
            _entriesPanel.Children.Add(sentence);
            _entriesPanel.Children.Add(new TextBlock
            {
                Text = example.Translation,
                Margin = new Thickness(0, 1, 0, 6),
                FontSize = 13 * _settings.FontScale,
                Foreground = _definitionTextBrush,
                TextWrapping = TextWrapping.Wrap
            });
        }

        // The license of the sentences asks for the names of their authors.
        var authors = examples.SelectMany(example => new[] { example.Author, example.Translator }).Distinct();
        _entriesPanel.Children.Add(new TextBlock
        {
            Text = $"Tatoeba, CC BY 2.0 FR · {string.Join(", ", authors)}",
            Margin = new Thickness(0, 2, 0, 0),
            FontSize = 10.5 * _settings.FontScale,
            Foreground = _secondaryTextBrush,
            TextWrapping = TextWrapping.Wrap
        });
    }

    /// <summary>Long entries would leave the sentences out of sight.</summary>
    private void ScrollToExamples()
    {
        if (_examplesHeading is null || !_entriesPanel.IsAncestorOf(_examplesHeading)) return;
        _entriesScroller.ScrollToVerticalOffset(
            _examplesHeading.TranslatePoint(new Point(), _entriesPanel).Y - _examplesHeading.Margin.Top);
    }

    private void RenderDetails(WordMatch? match)
    {
        if (match?.Components is { Count: > 1 } components)
        {
            _entriesPanel.Children.Add(CreateHeading(UiText.Get("popup.characters")));
            foreach (var component in components)
            {
                _entriesPanel.Children.Add(CreateWordRow(
                    component.Simplified, component.Traditional, component.Entries));
            }
        }

        var canAdjust = _originalLookupContext is not null && _navigationHistory.Count < 2 &&
            _selectionContext is { CharacterLength: > 0 };
        if (canAdjust && _selectionExpanded) AddSelectionEditor(_originalLookupContext!, _selectionContext!);

        var actions = new WrapPanel();
        var others = new WrapPanel();
        static void AddTo(Panel panel, Button button, Action action)
        {
            button.Click += (_, _) => action();
            panel.Children.Add(button);
        }

        void Add(string text, string toolTip, Action action) => AddTo(actions, CreateAction(text, toolTip), action);
        void AddOther(string text, string toolTip, Action action) => AddTo(others, CreateAction(text, toolTip), action);

        Add(UiText.Get("popup.copy"), UiText.Get("popup.copy.tip"), () => Copy(includeDefinitions: false));
        if (match is not null)
        {
            AddOther(UiText.Get("popup.copyEntry"), UiText.Get("popup.copyEntry.tip"),
                () => Copy(includeDefinitions: true));
            var word = _settings.PrefersTraditional
                ? match.Entry.Traditional
                : match.Entry.Simplified;
            if (ChineseDetector.ContainsHan(word))
                Add(UiText.Get("popup.strokes"), UiText.Get("popup.strokes.tip"),
                    () => StrokeOrderRequested?.Invoke(new StrokeOrderRequest(word, 0)));
        }

        Add(_isPinned ? UiText.Get("popup.unpin") : UiText.Get("popup.pin"), UiText.Get("popup.pin.tip"), () =>
        {
            _isPinned = !_isPinned;
            // The text can scroll away while the popup stays, leaving the mark behind.
            if (_isPinned) _highlight.Hide();
            RenderAgain();
            RestartHideTimer();
        });

        if (canAdjust)
        {
            // It is the way to find a word that is not in the dictionary.
            AddTo(match is null ? actions : others, CreateAction(UiText.Get("popup.adjust"), UiText.Get("popup.adjust.tip")), () =>
            {
                _selectionExpanded = !_selectionExpanded;
                RenderAgain();
            });
        }

        AddOther(UiText.Get("popup.readImage"), $"{UiText.Get("popup.readImage.tip")} · {_settings.GetShortcuts()[HotKeyCommand.SelectImage]}",
            () => SelectImageRequested?.Invoke(_currentResult!.Position));
        _detailsPanel.Children.Add(actions);
        if (_otherActionsVisible)
        {
            _detailsPanel.Children.Add(others);
            return;
        }

        AddTo(actions, CreateAction($"{UiText.Get("popup.other")}…"), () =>
        {
            _otherActionsVisible = true;
            RenderAgain();
        });
    }

    private void AddSelectionEditor(TextContext original, TextContext selection)
    {
        var choices = new WrapPanel();
        foreach (var candidate in AlternativesProvider?.Invoke(original) ?? [])
        {
            var button = CreateAction(candidate.Text, GetShortMeaning(candidate.Entries));
            button.FontFamily = _hanziFont;
            button.FontSize = 16 * _settings.FontScale;
            if (candidate.Start == selection.CharacterStart && candidate.Length == selection.CharacterLength)
                button.Foreground = _accentBrush;
            button.Click += (_, _) => SelectionLookupRequested?.Invoke(
                new TextContext(selection.Text, candidate.Start, candidate.Length), candidate);
            choices.Children.Add(button);
        }

        var edges = new WrapPanel();
        foreach (var (label, left, expand, description) in new[]
        {
            (UiText.Get("popup.adjust.addLeft"), true, true, UiText.Get("popup.adjust.addLeft.tip")),
            (UiText.Get("popup.adjust.removeLeft"), true, false, UiText.Get("popup.adjust.removeLeft.tip")),
            (UiText.Get("popup.adjust.removeRight"), false, false, UiText.Get("popup.adjust.removeRight.tip")),
            (UiText.Get("popup.adjust.addRight"), false, true, UiText.Get("popup.adjust.addRight.tip"))
        })
        {
            if (ChineseView.Language.TextSelection.Adjust(selection, left, expand) is not { } next) continue;
            var button = CreateAction(label, description);
            button.Click += (_, _) => SelectionLookupRequested?.Invoke(next, null);
            edges.Children.Add(button);
        }

        _detailsPanel.Children.Add(choices);
        _detailsPanel.Children.Add(edges);
    }

    /// <summary>
    /// The mark on the screen already shows the word in its sentence. Its text is
    /// only repeated here when the application did not say where the word is.
    /// </summary>
    private void RenderContext(HoverResult result)
    {
        if (_navigationHistory.Count > 1 || GetHighlightBounds() is not null ||
            _selectionContext is not { CharacterLength: > 0 } selection ||
            selection.CharacterLength == selection.Text.Length ||
            result.TextContext is null)
        {
            return;
        }

        var before = selection.Text[..selection.CharacterStart].EnumerateRunes().ToArray();
        var after = selection.Text[(selection.CharacterStart + selection.CharacterLength)..]
            .EnumerateRunes().ToArray();
        _context.Inlines.Add(new Run(
            (before.Length > ContextRunesPerSide ? "…" : string.Empty) +
            string.Concat(before.TakeLast(ContextRunesPerSide))));
        _context.Inlines.Add(new Run(selection.Character) { Foreground = _accentBrush });
        _context.Inlines.Add(new Run(
            string.Concat(after.Take(ContextRunesPerSide)) +
            (after.Length > ContextRunesPerSide ? "…" : string.Empty)));
        _context.Visibility = Visibility.Visible;
    }

    private OcrBounds? GetHighlightBounds() => _selectionContext is { } selection
        ? CharacterBounds.GetSpan(
            _currentResult?.CharacterBounds, selection.CharacterStart, selection.CharacterLength)
        : null;

    private void UpdateHighlight()
    {
        if (!_isPinned && GetHighlightBounds() is { } bounds) _highlight.ShowAt(bounds);
        else _highlight.Hide();
    }

    public void ShowStatus(string title, string message, ScreenPoint position) =>
        ShowStatusCore(title, message, position, keepVisible: false);

    public void ShowProgress(string title, string message, ScreenPoint position) =>
        ShowStatusCore(title, message, position, keepVisible: true);

    private void ShowStatusCore(string title, string message, ScreenPoint position, bool keepVisible)
    {
        _keepVisibleUntilReplaced = keepVisible;
        _isPinned = false;
        _currentResult = null;
        _selectionContext = null;
        _navigationHistory.Clear();
        ClearContent();
        _headerActions.Visibility = Visibility.Collapsed;
        _keys?.Release();
        SetTitle(title, null, 17d);
        SetOptionalText(_information, message);
        ShowNear(position);
        _highlight.Hide();
    }

    private void ClearContent()
    {
        _entriesPanel.Children.Clear();
        _detailsPanel.Children.Clear();
        _entriesScroller.Visibility = Visibility.Collapsed;
        _context.Inlines.Clear();
        _context.Visibility = Visibility.Collapsed;
        SetOptionalText(_information, null);
    }

    /// <summary>A clickable line for a related word: Hanzi, pinyin and a short meaning.</summary>
    private TextBlock CreateWordRow(
        string simplified,
        string traditional,
        IReadOnlyList<DictionaryEntry> entries)
    {
        var row = new TextBlock
        {
            Margin = new Thickness(0, 3, 0, 3),
            FontSize = 13 * _settings.FontScale,
            Foreground = _secondaryTextBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Background = Brushes.Transparent
        };
        var primary = _settings.PrefersTraditional ? traditional : simplified;
        var entry = entries.FirstOrDefault();
        var hanziSize = 19 * _settings.FontScale;
        if (_settings.DifficultyColors == DifficultyColorMode.Tone && entry is not null)
        {
            AddToneHanziInlineRuns(row, primary, entry.PinyinNumeric, hanziSize);
        }
        else
        {
            row.Inlines.Add(new Run(primary)
            {
                FontFamily = _hanziFont, FontSize = hanziSize, Foreground = _primaryTextBrush
            });
        }

        if (entry is null) return row;
        if (_settings.PinyinMode != PinyinDisplayMode.Hidden)
        {
            if (_settings.DifficultyColors == DifficultyColorMode.Tone)
            {
                AddTonePinyinRuns(row, entry.PinyinNumeric, row.FontSize, leadingSpace: true);
            }
            else
            {
                row.Inlines.Add(new Run($"  {FormatPinyin(entry.PinyinNumeric)}") { Foreground = _accentBrush });
            }
        }

        row.Inlines.Add(new Run($"  {GetShortMeaning(entries)}"));
        row.Cursor = System.Windows.Input.Cursors.Hand;
        row.ToolTip = UiText.Get("popup.open", primary);
        row.MouseLeftButtonUp += (_, eventArgs) =>
        {
            eventArgs.Handled = true;
            DictionaryLookupRequested?.Invoke(simplified);
        };
        return row;
    }

    private TextBlock CreateHeading(string text) => new()
    {
        Text = text,
        Margin = new Thickness(0, 14, 0, 3),
        FontSize = 12 * _settings.FontScale,
        Foreground = _secondaryTextBrush
    };

    private Button CreateAction(string text, string? toolTip = null)
    {
        var button = FlatControls.CreateButton(text, toolTip);
        button.FontSize = 12.5 * _settings.FontScale;
        button.Foreground = _secondaryTextBrush;
        return button;
    }

    private void AddToneHanziInlineRuns(
        TextBlock block,
        string text,
        string numericPinyin,
        double fontSize)
    {
        var syllables = PinyinFormatter.Align(text, numericPinyin) ?? PinyinFormatter.GetSyllables(numericPinyin);
        var index = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            var brush = ToneColorPalette.GetBrush(
                index < syllables.Count && syllables[index] is { } syllable ? syllable.Tone : 5, _settings.Theme);
            block.Inlines.Add(new Run(rune.ToString())
            {
                FontFamily = _hanziFont,
                FontSize = fontSize,
                Foreground = brush
            });
            index++;
        }
    }

    private TextBlock CreatePinyinBlock(string numericPinyin)
    {
        var block = new TextBlock
        {
            FontSize = 16 * _settings.FontScale,
            Foreground = _accentBrush,
            TextWrapping = TextWrapping.Wrap
        };

        if (_settings.DifficultyColors == DifficultyColorMode.Tone)
        {
            AddTonePinyinRuns(
                block,
                numericPinyin,
                16 * _settings.FontScale,
                leadingSpace: false);
        }
        else
        {
            block.Text = FormatPinyin(numericPinyin) ?? string.Empty;
        }

        return block;
    }

    private void AddTonePinyinRuns(
        TextBlock block,
        string numericPinyin,
        double fontSize,
        bool leadingSpace)
    {
        var syllables = PinyinFormatter.GetSyllables(numericPinyin);
        for (var index = 0; index < syllables.Count; index++)
        {
            var syllable = syllables[index];
            var displayed = _settings.PinyinMode == PinyinDisplayMode.ToneNumbers
                ? syllable.Numeric
                : syllable.Marked;
            var prefix = index == 0
                ? leadingSpace ? "  " : string.Empty
                : " ";
            block.Inlines.Add(new Run(prefix + displayed)
            {
                FontSize = fontSize,
                Foreground = ToneColorPalette.GetBrush(syllable.Tone, _settings.Theme)
            });
        }
    }

    /// <summary>The syllable of each character of the title, when they go over them.</summary>
    private IReadOnlyList<PinyinFormatter.Syllable?>? AlignAbove(string numericPinyin) =>
        _settings.PinyinAboveHanzi && _settings.PinyinMode != PinyinDisplayMode.Hidden
            ? PinyinFormatter.Align(_titleText, numericPinyin)
            : null;

    /// <summary>Each character with its syllable is one piece, so that a long word can continue below.</summary>
    private void PutPinyinAbove(IReadOnlyList<PinyinFormatter.Syllable?> syllables)
    {
        var colored = _settings.DifficultyColors == DifficultyColorMode.Tone;
        var pinyinSize = Math.Max(12d * _settings.FontScale, _primaryTitle.FontSize * 0.36);
        _primaryTitle.Inlines.Clear();
        var index = 0;
        foreach (var rune in _titleText.EnumerateRunes())
        {
            var syllable = syllables[index++];
            var brush = syllable is null ? null : ToneColorPalette.GetBrush(syllable.Tone, _settings.Theme);
            var hanzi = new TextBlock { Text = rune.ToString(), HorizontalAlignment = HorizontalAlignment.Center };
            // Without a color for each tone, it has the one of the title.
            if (colored && brush is not null) hanzi.Foreground = brush;
            var piece = new StackPanel { Margin = new Thickness(0, 0, 3, 0) };
            piece.Children.Add(new TextBlock
            {
                Text = syllable is null ? string.Empty
                    : _settings.PinyinMode == PinyinDisplayMode.ToneNumbers ? syllable.Numeric : syllable.Marked,
                FontFamily = FontFamily,
                FontSize = pinyinSize,
                Foreground = colored && brush is not null ? brush : _accentBrush,
                HorizontalAlignment = HorizontalAlignment.Center
            });
            piece.Children.Add(hanzi);
            _primaryTitle.Inlines.Add(new InlineUIContainer(piece));
        }

        // The other form of the word has nothing over it.
        _secondaryTitle.VerticalAlignment = VerticalAlignment.Bottom;
    }

    private void ApplyToneHanziRuns(
        TextBlock block,
        string text,
        IReadOnlyList<PinyinFormatter.Syllable?> syllables)
    {
        block.Inlines.Clear();
        var index = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            var brush = index < syllables.Count && syllables[index] is { } syllable
                ? ToneColorPalette.GetBrush(syllable.Tone, _settings.Theme)
                : _primaryTextBrush;
            block.Inlines.Add(new Run(rune.ToString()) { Foreground = brush });
            index++;
        }
    }

    private static bool IsSameEntry(WordMatch left, WordMatch right)
    {
        return string.Equals(
                   left.Entry.Simplified,
                   right.Entry.Simplified,
                   StringComparison.Ordinal) &&
               string.Equals(
                   left.Entry.Traditional,
                   right.Entry.Traditional,
                   StringComparison.Ordinal);
    }

    private void ToggleSaved()
    {
        if (CurrentEntry is not { } entry || IsSaved is null) return;
        var error = SaveChanged?.Invoke(entry.Match.Entry, !IsSaved(entry.Match.Entry));
        RenderAgain();
        if (error is null) return;
        SetOptionalText(_information, UiText.Get("notice.words.failed", error));
        RefreshPopupLayout();
    }

    private void Copy(bool includeDefinitions)
    {
        var text = CurrentEntry is { } entry
            ? PopupCopyFormatter.Format(entry.Match, GetReadings(entry.Match.Entries), _settings, includeDefinitions)
            : _currentResult?.Character;
        if (string.IsNullOrWhiteSpace(text)) return;
        SetOptionalText(_information, ClipboardHelper.TrySetText(text)
            ? UiText.Get("popup.copied")
            : UiText.Get("common.clipboard.busy"));
        RefreshPopupLayout();
    }

    private void RefreshPopupLayout()
    {
        if (!IsVisible || _currentResult is null) return;
        UpdateLayout();
        PositionNear(_currentResult.Position);
    }

    public void ApplySettings(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings.NormalizedClone();

        var palette = PopupPalette.For(_settings.Theme);
        var background = palette.Background;
        background.A = ContrastTheme.IsOn ? byte.MaxValue : (byte)Math.Round(_settings.PopupOpacity * byte.MaxValue);
        _primaryTextBrush = new SolidColorBrush(palette.Text);
        _secondaryTextBrush = new SolidColorBrush(palette.Muted);
        _definitionTextBrush = new SolidColorBrush(palette.Definition);
        _accentBrush = new SolidColorBrush(PopupPalette.GetAccent(_settings));
        _hanziFont = _settings.CreateHanziFont();
        _highlight.SetAccent(PopupPalette.GetMark(_settings));

        Width = _settings.PopupWidthPixels + _contentBorder.Margin.Left + _contentBorder.Margin.Right;
        _contentBorder.Width = _settings.PopupWidthPixels;
        _contentBorder.Background = new SolidColorBrush(background);
        _contentBorder.BorderBrush = new SolidColorBrush(palette.Line);
        _entriesScroller.Resources[FlatControls.ScrollThumbKey] = FlatControls.CreateScrollThumbBrush(palette.Text);
        _primaryTitle.FontFamily = _hanziFont;
        _secondaryTitle.FontFamily = _hanziFont;
        _secondaryTitle.Foreground = _secondaryTextBrush;
        _information.FontSize = 12 * _settings.FontScale;
        _information.Foreground = _secondaryTextBrush;
        _context.FontSize = 13 * _settings.FontScale;
        _context.Foreground = _secondaryTextBrush;
        foreach (var button in new[] { _backButton, _pronounceButton, _examplesButton, _saveButton, _moreButton })
        {
            button.Foreground = _secondaryTextBrush;
            button.FontSize = 15 * _settings.FontScale;
        }

        // The language may have changed too.
        FlatControls.Describe(_backButton, UiText.Get("popup.back"), UiText.Get("popup.back.tip"));
        FlatControls.Describe(_pronounceButton, UiText.Get("popup.listen"), WithKey($"{UiText.Get("popup.listen")} · {_settings.GetShortcuts()[HotKeyCommand.Pronounce]}", 1));
        FlatControls.Describe(_examplesButton, UiText.Get("popup.examples"), WithKey(UiText.Get("popup.examples.tip"), 3));
        FlatControls.Describe(_moreButton, UiText.Get("popup.more"), UiText.Get("popup.more.tip"));

        if (_settings.AutoHideSeconds > 0)
            _hideTimer.Interval = TimeSpan.FromSeconds(_settings.AutoHideSeconds);
        if (_currentResult is not null) RenderAgain();
    }

    private string WithKey(string toolTip, int key) => _settings.PopupKeys ? $"{toolTip} · {key}" : toolTip;

    private void SetTitle(string title, string? secondary, double? size = null)
    {
        var length = title.EnumerateRunes().Count();
        // Long idioms shrink so that they still fit in one or two lines.
        var fontSize = (size ?? _settings.HanziFontSize * length switch
        {
            <= 4 => 1d,
            <= 7 => 0.8d,
            _ => 0.62d
        }) * (size is null ? 1d : _settings.FontScale);
        _primaryTitle.FontFamily = size is null ? _hanziFont : FontFamily;
        _primaryTitle.Text = _titleText = title;
        AutomationProperties.SetName(_primaryTitle, title);
        _secondaryTitle.VerticalAlignment = VerticalAlignment.Stretch;
        _primaryTitle.FontSize = fontSize;
        _primaryTitle.Foreground = _primaryTextBrush;
        _secondaryTitle.FontSize = fontSize;
        SetOptionalText(_secondaryTitle, secondary);
        // Leave room for the buttons beside the title.
        _primaryTitle.MaxWidth = _secondaryTitle.MaxWidth = Math.Max(
            120d, _settings.PopupWidthPixels - 44d - (size is null ? 130d * _settings.FontScale : 0d));
    }

    private void ColorTitle(DictionaryEntry entry, WordDifficulty? difficulty)
    {
        switch (_settings.DifficultyColors)
        {
            case DifficultyColorMode.Tone:
                ApplyToneHanziRuns(_primaryTitle, _titleText,
                    PinyinFormatter.Align(_titleText, entry.PinyinNumeric) ?? PinyinFormatter.GetSyllables(entry.PinyinNumeric));
                break;
            case DifficultyColorMode.HskLevel when difficulty?.HskLevel is int level:
                _primaryTitle.Foreground = CreateReadableBrush(GetHskColor(level));
                break;
            case DifficultyColorMode.Frequency when difficulty?.FrequencyBand is { } band:
                _primaryTitle.Foreground = CreateReadableBrush(GetFrequencyColor(band));
                break;
        }
    }

    private SolidColorBrush CreateReadableBrush(Color color) =>
        new(PopupPalette.For(_settings.Theme).GetReadable(color));

    private static Visibility ToVisibility(bool visible) =>
        visible ? Visibility.Visible : Visibility.Collapsed;

    private static void SetOptionalText(TextBlock textBlock, string? text)
    {
        textBlock.Text = text ?? string.Empty;
        textBlock.Visibility = ToVisibility(!string.IsNullOrWhiteSpace(text));
    }

    private static Color GetHskColor(int level) => level switch
    {
        <= 1 => Color.FromRgb(34, 197, 94),
        2 => Color.FromRgb(59, 130, 246),
        3 => Color.FromRgb(139, 92, 246),
        4 => Color.FromRgb(245, 158, 11),
        5 => Color.FromRgb(249, 115, 22),
        6 => Color.FromRgb(239, 68, 68),
        _ => Color.FromRgb(236, 72, 153)
    };

    private static Color GetFrequencyColor(WordFrequencyBand band) => band switch
    {
        WordFrequencyBand.VeryCommon => Color.FromRgb(34, 197, 94),
        WordFrequencyBand.Common => Color.FromRgb(59, 130, 246),
        WordFrequencyBand.LessCommon => Color.FromRgb(245, 158, 11),
        _ => Color.FromRgb(239, 68, 68)
    };

    internal static string GetFrequencyLabel(WordFrequencyBand band) => band switch
    {
        WordFrequencyBand.VeryCommon => UiText.Get("frequency.veryCommon"),
        WordFrequencyBand.Common => UiText.Get("frequency.common"),
        WordFrequencyBand.LessCommon => UiText.Get("frequency.lessCommon"),
        _ => UiText.Get("frequency.rare")
    };

    public void HideForCapture()
    {
        _hideTimer.Stop();
        _keepVisibleUntilReplaced = false;
        _isPinned = false;
        if (IsVisible) Hide();
    }

    public void SuspendAutoHide() => _hideTimer.Stop();

    public void ResumeAutoHide() => RestartHideTimer();

    private void RestartHideTimer()
    {
        _hideTimer.Stop();
        if (IsVisible && !_keepVisibleUntilReplaced && !_isPinned && _settings.AutoHideSeconds > 0)
        {
            _hideTimer.Start();
        }
    }

    private bool IsCursorOverPopup()
    {
        if (!IsVisible)
        {
            return false;
        }

        var relativePosition = System.Windows.Input.Mouse.GetPosition(this);
        if (relativePosition.X >= 0 &&
            relativePosition.X < ActualWidth &&
            relativePosition.Y >= 0 &&
            relativePosition.Y < ActualHeight)
        {
            return true;
        }

        if (!NativeMethods.GetPhysicalCursorPos(out var cursor) ||
            !NativeMethods.GetWindowRect(
                new WindowInteropHelper(this).Handle,
                out var rectangle))
        {
            return IsMouseOver;
        }

        return cursor.X >= rectangle.Left &&
               cursor.X < rectangle.Right &&
               cursor.Y >= rectangle.Top &&
               cursor.Y < rectangle.Bottom;
    }

    private void ShowNear(ScreenPoint position)
    {
        _hideTimer.Stop();
        Opacity = 0;
        if (!IsVisible) Show();
        UpdateLayout();
        PositionNear(position);
        Opacity = 1;
        RestartHideTimer();
    }

    /// <summary>Places the popup under the identified word, or by the cursor when its box is unknown.</summary>
    private void PositionNear(ScreenPoint position)
    {
        var handle = new WindowInteropHelper(this).Handle;
        void MoveTo(double left, double top) => NativeMethods.SetWindowPos(
            handle,
            IntPtr.Zero,
            (int)Math.Round(left),
            (int)Math.Round(top),
            0,
            0,
            NativeMethods.DoNotResizeWindow |
            NativeMethods.DoNotChangeZOrder |
            NativeMethods.DoNotActivateWindow);

        // Moving first makes Windows apply the DPI of the target monitor.
        MoveTo(position.X, position.Y);
        UpdateLayout();
        var dpi = NativeMethods.GetDpiForWindow(handle);
        var scale = dpi == 0 ? 1d : dpi / 96d;
        var workArea = GetMonitorWorkArea(position, scale);
        ApplyHeightConstraints((workArea.Bottom - workArea.Top) / scale);
        UpdateLayout();

        var width = ActualWidth * scale;
        var height = ActualHeight * scale;
        // The transparent margin around the content is part of the window.
        var margin = _contentBorder.Margin.Left * scale;
        var gap = 6d * scale;
        var anchor = GetHighlightBounds() ?? new OcrBounds(position.X, position.Y - 10, 18, 30);
        var left = Math.Min(anchor.X - margin, workArea.Right - width);
        var top = anchor.Bottom + gap - margin;
        if (top + height > workArea.Bottom)
        {
            var above = anchor.Y - gap - height + margin;
            // With no room on either side, sit beside the word instead of over it.
            if (above >= workArea.Top)
            {
                top = above;
            }
            else
            {
                top = workArea.Bottom - height;
                left = anchor.Right + gap - margin + width <= workArea.Right
                    ? anchor.Right + gap - margin
                    : anchor.X - gap - width + margin;
            }
        }

        MoveTo(Math.Max(workArea.Left, left), Math.Max(workArea.Top, top));
    }

    /// <summary>
    /// Only for a popup that is already shown. Measuring its parts earlier leaves the header with
    /// the height of an empty title, and the first word appears cut.
    /// </summary>
    private void ApplyHeightConstraints(double workAreaHeight)
    {
        if (!double.IsFinite(workAreaHeight) || workAreaHeight <= 0)
            workAreaHeight = Math.Max(240d, SystemParameters.WorkArea.Height);
        MaxHeight = Math.Clamp(workAreaHeight - 20d, 180d, 720d);

        // Reserve the real height of everything around the scrolling definitions.
        var padding = _contentBorder.Padding;
        var fixedHeight = _contentBorder.Margin.Top + _contentBorder.Margin.Bottom + padding.Top + padding.Bottom + 6d;
        var contentWidth = _contentBorder.Width - padding.Left - padding.Right - 2d;
        foreach (UIElement child in ((StackPanel)_contentBorder.Child).Children)
        {
            if (ReferenceEquals(child, _entriesScroller) || child.Visibility == Visibility.Collapsed) continue;
            child.Measure(new Size(contentWidth, double.PositiveInfinity));
            fixedHeight += child.DesiredSize.Height;
        }

        _entriesScroller.MaxHeight = Math.Clamp(MaxHeight - fixedHeight, 40d, 420d * _settings.FontScale);
    }

    private static NativeMethods.NativeRectangle GetMonitorWorkArea(
        ScreenPoint position,
        double scale)
    {
        var nativePoint = new NativeMethods.NativePoint(position.X, position.Y);
        var monitor = NativeMethods.MonitorFromPoint(
            nativePoint,
            NativeMethods.DefaultToNearestMonitor);
        var information = new NativeMethods.MonitorInformation
        {
            Size = (uint)Marshal.SizeOf<NativeMethods.MonitorInformation>()
        };

        if (monitor != IntPtr.Zero && NativeMethods.GetMonitorInfo(monitor, ref information))
        {
            return information.WorkArea;
        }

        var fallback = SystemParameters.WorkArea;
        return new NativeMethods.NativeRectangle
        {
            Left = (int)Math.Round(fallback.Left * scale),
            Top = (int)Math.Round(fallback.Top * scale),
            Right = (int)Math.Round(fallback.Right * scale),
            Bottom = (int)Math.Round(fallback.Bottom * scale)
        };
    }

    private void ConfigureAsNonInteractiveWindow()
    {
        var handle = new WindowInteropHelper(this).Handle;
        var style = NativeMethods.GetWindowLong(
            handle,
            NativeMethods.ExtendedWindowStyleIndex);

        NativeMethods.SetWindowLong(
            handle,
            NativeMethods.ExtendedWindowStyleIndex,
            style |
            NativeMethods.ExtendedStyleToolWindow |
            NativeMethods.ExtendedStyleNoActivate);
        _keys = new PopupKeyService(handle);
        _keys.Pressed += UseKey;
    }

    private sealed record NavigationEntry(WordMatch Match, WordDifficulty? Difficulty);
}
