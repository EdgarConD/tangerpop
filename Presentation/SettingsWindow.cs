using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using ChineseView.Dictionary;
using ChineseView.Models;
using ChineseView.Platform;
using ChineseView.Services;
using ChineseView.Settings;

namespace ChineseView.Presentation;

public sealed class SettingsWindow : Window
{
    private const double EditorWidth = 250;
    private static readonly string[] AccentColors =
        // As soft as the orange of the symbol, so that any of them goes with it.
        [AppSettings.DefaultAccentColor, "#F08A80", "#E3B04B", "#6DBB95", "#7DA9DB", "#B795CF"];

    private readonly SettingsService _settingsService;
    private readonly Func<string?, int, Task<SpeechResult>>? _testVoice;
    private readonly HashSet<HotKeyCommand> _unavailableShortcuts;
    private readonly Func<Shortcut, bool>? _isShortcutFree;
    private readonly List<ShortcutRow> _shortcutRows = [];
    private readonly Button _restoreShortcuts;
    private HotKeyCommand? _choosingShortcut;
    private string? _shortcutProblem;
    private HotKeyCommand? _changedShortcut;
    private readonly OptionalDictionaries? _dictionaries;
    private readonly bool _hasVoices;
    private readonly AppSettings _settings;
    private readonly HoverPopup _previewPopup;
    private readonly DispatcherTimer _previewTimer;
    private readonly SolidColorBrush _pageBrush = new();
    private readonly SolidColorBrush _textBrush = new();
    private readonly SolidColorBrush _mutedBrush = new();
    private readonly SolidColorBrush _lineBrush = new();
    private readonly SolidColorBrush _accentBrush = new();
    private readonly TextBlock _feedback;

    /// <summary>Raised after saving.</summary>
    public event Action<AppSettings>? SettingsChanged;

    /// <summary>Raised when another language was applied, because this window is written in the old one.</summary>
    public event Action? ReopenRequested;

    /// <summary>Raised to show the list of words.</summary>
    public event Action? WordsRequested;

    /// <summary>Raised after closing, to show the welcome again.</summary>
    public event Action? GuideRequested;

    /// <summary>Raised to open a page of the project in the browser.</summary>
    public event Action<string>? PageRequested;

    /// <summary>Raised while a shortcut waits for its new keys, which must not do anything else.</summary>
    public event Action<bool>? ChoosingShortcutChanged;

    /// <summary>Raised when a shortcut has new keys. They act at once, without the save button.</summary>
    public event Action<IReadOnlyDictionary<HotKeyCommand, Shortcut>>? ShortcutsChanged;

    /// <summary>Raised to show the licenses and credits.</summary>
    public event Action? NoticesRequested;

    public SettingsWindow(
        AppSettings settings,
        SettingsService settingsService,
        IReadOnlyList<string>? availableVoices = null,
        Func<string?, int, Task<SpeechResult>>? testVoice = null,
        IReadOnlyCollection<HotKeyCommand>? unavailableShortcuts = null,
        Func<Shortcut, bool>? isShortcutFree = null,
        OptionalDictionaries? dictionaries = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(settingsService);
        _settingsService = settingsService;
        _testVoice = testVoice;
        _dictionaries = dictionaries;
        _unavailableShortcuts = [.. unavailableShortcuts ?? []];
        _isShortcutFree = isShortcutFree;
        var voices = (availableVoices ?? [])
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        _hasVoices = voices.Length > 0;
        // Every control writes to this copy; it is only saved with the button.
        _settings = settings.NormalizedClone();

        Title = $"{AppInfo.Name} · {UiText.Get("common.settings")}";
        Width = 780;
        Height = Math.Min(680, Math.Max(480, SystemParameters.WorkArea.Height - 32));
        MinWidth = 700;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13.5;
        Background = _pageBrush;
        Foreground = _textBrush;

        _feedback = new TextBlock
        {
            Foreground = _mutedBrush,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };
        _previewPopup = new HoverPopup(_settings);
        _previewTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(70)
        };
        _previewTimer.Tick += (_, _) =>
        {
            _previewTimer.Stop();
            _previewPopup.ApplySettings(_settings);
        };

        _restoreShortcuts = CreateQuietButton(UiText.Get("settings.shortcuts.restore"));
        ApplyTheme();
        Content = BuildLayout(voices);
        PreviewKeyDown += (_, eventArgs) =>
        {
            if (_choosingShortcut is { } command)
            {
                eventArgs.Handled = true;
                ReadShortcut(command, eventArgs);
                return;
            }

            if (eventArgs.Key != Key.Escape) return;
            eventArgs.Handled = true;
            Close();
        };
        Closed += (_, _) =>
        {
            ChooseShortcut(null);
            _previewTimer.Stop();
            _previewPopup.Close();
        };
    }

    private Grid BuildLayout(IReadOnlyList<string> voices)
    {
        var navigation = new StackPanel { Width = 168, Margin = new Thickness(14, 18, 10, 18) };
        var pages = new Grid();
        void AddPage(string title, Action<Panel> fill, FrameworkElement? top = null)
        {
            var sections = new StackPanel { Margin = new Thickness(28, 18, 28, 20) };
            var heading = CreateHeading(title);
            heading.FontSize = 20;
            heading.Margin = new Thickness(0, 0, 0, 8);
            sections.Children.Add(heading);
            fill(sections);
            var page = new DockPanel { Visibility = Visibility.Collapsed };
            if (top is not null)
            {
                DockPanel.SetDock(top, Dock.Top);
                page.Children.Add(top);
            }

            page.Children.Add(new ScrollViewer
            {
                Content = sections,
                Focusable = false,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            });
            pages.Children.Add(page);
            var tab = new RadioButton
            {
                Content = title,
                GroupName = "Page",
                Foreground = _textBrush,
                BorderBrush = _accentBrush,
                Padding = new Thickness(14, 8, 10, 8),
                Margin = new Thickness(0, 0, 0, 2),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Cursor = Cursors.Hand,
                Template = PageTemplate
            };
            tab.Checked += (_, _) =>
            {
                foreach (UIElement other in pages.Children) other.Visibility = Visibility.Collapsed;
                page.Visibility = Visibility.Visible;
            };
            navigation.Children.Add(tab);
        }

        AddPage(UiText.Get("settings.general"), AddGeneral);
        AddPage(UiText.Get("settings.lookup"), sections =>
        {
            AddLookupSection(sections);
            AddAdvancedSection(sections);
        });
        AddPage(UiText.Get("settings.appearance"), sections =>
        {
            AddWordSection(sections);
            AddWindowSection(sections);
        }, CreatePreview());
        if (_dictionaries is not null) AddPage(UiText.Get("dictionaries.title"), AddDictionaries);
        AddPage(UiText.Get("settings.audio"), sections => AddAudioSection(sections, voices));
        AddPage(UiText.Get("settings.shortcuts"), AddShortcuts);
        ((RadioButton)navigation.Children[0]).IsChecked = true;

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        root.ColumnDefinitions.Add(new ColumnDefinition());
        root.Children.Add(navigation);
        var frame = new Border { BorderBrush = _lineBrush, BorderThickness = new Thickness(1, 0, 0, 0), Child = pages };
        Grid.SetColumn(frame, 1);
        root.Children.Add(frame);
        var footer = BuildFooter();
        Grid.SetRow(footer, 1);
        Grid.SetColumnSpan(footer, 2);
        root.Children.Add(footer);
        return root;
    }

    /// <summary>The real popup. It stays in sight while its options are changed.</summary>
    private Border CreatePreview() => new()
    {
        BorderBrush = _lineBrush,
        BorderThickness = new Thickness(0, 0, 0, 1),
        Padding = new Thickness(0, 12, 0, 12),
        Child = new Viewbox
        {
            MaxHeight = 210,
            StretchDirection = StretchDirection.DownOnly,
            Child = _previewPopup.DetachPreview(CreateSample(), new WordDifficulty(1, 700))
        }
    };

    private static WordMatch CreateSample() => new("学习", 0, 2,
    [
        new DictionaryEntry("学习", "學習", "xue2 xi2", ["to learn", "to study"])
    ]);

    private void AddGeneral(Panel sections)
    {
        sections.Children.Add(CreateRow(
            UiText.Get("settings.language"),
            CreateCombo<string>(
                _settings.Language ?? string.Empty,
                value => _settings.Language = value.Length == 0 ? null : value,
                null,
                [(string.Empty, UiText.Get("settings.language.automatic")),
                    .. UiText.FindAvailable().Select(language => (language.Code, language.Name))])));
        sections.Children.Add(CreateToggle(
            UiText.Get("tray.startWithWindows"), null, _settings.StartWithWindows, value => _settings.StartWithWindows = value));
        AddLink(sections, UiText.Get("words.title"), UiText.Get("settings.words.note"), () => WordsRequested?.Invoke());
        if (_dictionaries is not null)
        {
            AddLink(sections, UiText.Get("settings.guide"), null, () =>
            {
                // The guide changes some of these settings, so both cannot be open.
                if (!Save()) return;
                Close();
                GuideRequested?.Invoke();
            });
        }

        sections.Children.Add(CreateSupport());
        AddLink(sections, UiText.Get("settings.about", AppInfo.Name),
            UiText.Get("settings.about.note", AppInfo.Version, AppInfo.Copyright), () => NoticesRequested?.Invoke());
    }

    /// <summary>The only part of the settings with a background, so that it is not one more option.</summary>
    private Grid CreateSupport()
    {
        Button CreatePageButton(string icon, string text, string address)
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(new TextBlock
            {
                Text = icon, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center
            });
            content.Children.Add(new TextBlock { Text = text });
            var button = new Button { Content = content, Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(0, 12, 10, 0), Cursor = Cursors.Hand };
            AutomationProperties.SetName(button, text);
            button.Click += (_, _) => PageRequested?.Invoke(address);
            return button;
        }

        var donate = CreatePageButton("\uEB52", UiText.Get("settings.donate"), AppInfo.DonationAddress);
        donate.SetResourceReference(StyleProperty, "AccentButtonStyle");
        var buttons = new WrapPanel();
        buttons.Children.Add(donate);
        buttons.Children.Add(CreatePageButton("\uED15", UiText.Get("settings.feedback"), AppInfo.FeedbackAddress));
        var content = new StackPanel { Margin = new Thickness(18, 14, 18, 16) };
        content.Children.Add(new TextBlock
        {
            Text = UiText.Get("settings.support"), Foreground = _textBrush, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap
        });
        content.Children.Add(buttons);
        var note = CreateNote(UiText.Get("settings.support.note"));
        note.Margin = new Thickness(0, 10, 0, 0);
        content.Children.Add(note);
        var support = new Grid { Margin = new Thickness(0, 22, 0, 6) };
        support.Children.Add(new Border { Background = _accentBrush, Opacity = 0.12, CornerRadius = new CornerRadius(10) });
        support.Children.Add(content);
        return support;
    }

    private void AddLink(Panel sections, string title, string? note, Action open)
    {
        var button = CreateQuietButton(UiText.Get("settings.guide.open"));
        button.HorizontalAlignment = HorizontalAlignment.Right;
        button.Click += (_, _) => open();
        var row = CreateRow(title, button);
        row.Margin = new Thickness(0, 14, 0, 0);
        sections.Children.Add(row);
        if (note is null) return;
        var text = CreateNote(note);
        text.Margin = new Thickness(0, 0, 90, 0);
        sections.Children.Add(text);
    }

    /// <summary>Downloading and deleting act at once, without the save button.</summary>
    private void AddDictionaries(Panel sections)
    {
        if (_dictionaries is null) return;
        sections.Children.Add(new DictionaryPanel(_dictionaries, _textBrush, _mutedBrush, choosing: false));
        sections.Children.Add(CreateToggle(
            UiText.Get("dictionaries.english"),
            UiText.Get("dictionaries.english.note"),
            _settings.ShowEnglishToo,
            value => _settings.ShowEnglishToo = value));
    }

    private void AddLookupSection(Panel sections)
    {
        static string DescribeDelay(int milliseconds) =>
            UiText.Get("settings.delay.seconds", $"{milliseconds / 1000d:0.##}");
        var delay = CreateCombo(
            _settings.HoverDelayMilliseconds,
            value => _settings.HoverDelayMilliseconds = value,
            DescribeDelay,
            (350, UiText.Get("settings.delay.short")), (650, UiText.Get("settings.delay.normal")),
            (1000, UiText.Get("settings.delay.oneSecond")), (1500, DescribeDelay(1500)), (2000, DescribeDelay(2000)));
        delay.IsEnabled = _settings.EnableHoverLookup;
        sections.Children.Add(CreateToggle(
            UiText.Get("settings.hover"),
            UiText.Get("settings.hover.note"),
            _settings.EnableHoverLookup,
            value =>
            {
                _settings.EnableHoverLookup = value;
                delay.IsEnabled = value;
            }));
        sections.Children.Add(CreateRow(UiText.Get("settings.delay"), delay));
        sections.Children.Add(CreateRow(UiText.Get("settings.hide"), CreateCombo(
            _settings.AutoHideSeconds,
            value => _settings.AutoHideSeconds = value,
            DescribeHiding,
            (3, DescribeHiding(3)), (5, DescribeHiding(5)), (10, DescribeHiding(10)),
            (30, DescribeHiding(30)), (0, UiText.Get("settings.hide.never")))));
        sections.Children.Add(CreateToggle(
            UiText.Get("settings.liveText"),
            UiText.Get("settings.liveText.note"),
            _settings.EnableLiveText,
            value => _settings.EnableLiveText = value));
        sections.Children.Add(CreateHeading(UiText.Get("settings.quiet")));
        sections.Children.Add(CreateToggle(
            UiText.Get("settings.gameMode"),
            UiText.Get("settings.gameMode.note"),
            _settings.GameMode,
            value => _settings.GameMode = value));
        AddExcludedApplications(sections);
        static string DescribeHiding(int seconds) => UiText.Get("settings.hide.after", seconds);
    }

    /// <summary>Applications where only the shortcuts work. They are chosen among the open ones.</summary>
    private void AddExcludedApplications(Panel sections)
    {
        var excluded = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var prompt = new Choice<string?>(null, UiText.Get("settings.excluded.add"));
        var open = new ComboBox { ItemsSource = new[] { prompt }, SelectedItem = prompt };
        void ShowExcluded()
        {
            excluded.Children.Clear();
            foreach (var name in _settings.ExcludedApplications)
            {
                var remove = CreateQuietButton($"{name}  ✕");
                AutomationProperties.SetName(remove, UiText.Get("settings.excluded.remove", name));
                remove.ToolTip = UiText.Get("settings.excluded.remove.tip", name);
                remove.Click += (_, _) =>
                {
                    _settings.ExcludedApplications.Remove(name);
                    ShowExcluded();
                };
                excluded.Children.Add(remove);
            }
        }

        open.DropDownOpened += (_, _) =>
        {
            open.ItemsSource = ScreenApplications.FindOpen()
                .Where(application => !_settings.ExcludedApplications
                    .Contains(application.Name, StringComparer.OrdinalIgnoreCase))
                .Select(application => new Choice<string?>(application.Name, $"{application.Name}  ·  {Shorten(application.Title)}"))
                .Prepend(prompt)
                .ToArray();
            open.SelectedItem = prompt;
        };
        open.DropDownClosed += (_, _) =>
        {
            if (open.SelectedItem is Choice<string?> { Value: { } name }) _settings.ExcludedApplications.Add(name);
            open.ItemsSource = new[] { prompt };
            open.SelectedItem = prompt;
            ShowExcluded();
        };
        static string Shorten(string title) => title.Length > 40 ? $"{title[..40]}…" : title;
        ShowExcluded();
        sections.Children.Add(CreateRow(UiText.Get("settings.excluded"), open));
        sections.Children.Add(excluded);
    }

    private void AddWordSection(Panel sections)
    {
        sections.Children.Add(CreateHeading(UiText.Get("settings.word")));
        sections.Children.Add(CreateRow(UiText.Get("settings.font"), CreateFontCombo()));
        sections.Children.Add(CreateRow(UiText.Get("settings.size"), CreateSlider(
            UiText.Get("settings.size.name"), 20, 72, 2, _settings.HanziFontSize,
            value => _settings.HanziFontSize = value, value => $"{value:0}")));
        sections.Children.Add(CreateRow(UiText.Get("settings.script"), CreateCombo(
            _settings.HanziDisplay,
            value => _settings.HanziDisplay = value,
            null,
            (HanziDisplayMode.Simplified, UiText.Get("settings.script.simplified")),
            (HanziDisplayMode.Traditional, UiText.Get("settings.script.traditional")),
            (HanziDisplayMode.Both, UiText.Get("settings.script.simplifiedFirst")),
            (HanziDisplayMode.TraditionalFirst, UiText.Get("settings.script.traditionalFirst")))));
        sections.Children.Add(CreateRow(UiText.Get("settings.pinyin"), CreateCombo(
            _settings.PinyinMode,
            value => _settings.PinyinMode = value,
            null,
            (PinyinDisplayMode.ToneMarks, "nǐ hǎo"),
            (PinyinDisplayMode.ToneNumbers, "ni3 hao3"),
            (PinyinDisplayMode.Hidden, UiText.Get("settings.pinyin.hidden")))));
        sections.Children.Add(CreateRow(UiText.Get("settings.color"), CreateCombo(
            _settings.DifficultyColors,
            value => _settings.DifficultyColors = value,
            null,
            (DifficultyColorMode.None, UiText.Get("settings.color.none")),
            (DifficultyColorMode.Tone, UiText.Get("settings.color.tone")),
            (DifficultyColorMode.HskLevel, UiText.Get("settings.color.hsk")),
            (DifficultyColorMode.Frequency, UiText.Get("settings.color.frequency")))));
        sections.Children.Add(CreateToggle(
            UiText.Get("settings.showHsk"), null, _settings.ShowHskLevel, value => _settings.ShowHskLevel = value));
        sections.Children.Add(CreateToggle(
            UiText.Get("settings.showFrequency"), null, _settings.ShowFrequency, value => _settings.ShowFrequency = value));
    }

    private void AddWindowSection(Panel sections)
    {
        sections.Children.Add(CreateHeading(UiText.Get("settings.window")));
        sections.Children.Add(CreateRow(UiText.Get("settings.theme"), CreateCombo(
            _settings.Theme,
            value =>
            {
                _settings.Theme = value;
                ApplyTheme();
            },
            null,
            (AppTheme.Dark, UiText.Get("settings.theme.dark")), (AppTheme.Light, UiText.Get("settings.theme.light")), (AppTheme.Classic, UiText.Get("settings.theme.classic")))));
        sections.Children.Add(CreateRow(UiText.Get("settings.accent"), CreateAccentPicker()));
        sections.Children.Add(CreateRow(UiText.Get("settings.width"), CreateCombo(
            _settings.PopupWidth,
            value => _settings.PopupWidth = value,
            null,
            (PopupWidthMode.Compact, UiText.Get("settings.width.compact")), (PopupWidthMode.Normal, UiText.Get("settings.width.normal")),
            (PopupWidthMode.Wide, UiText.Get("settings.width.wide")))));
        sections.Children.Add(CreateRow(UiText.Get("settings.textSize"), CreateSlider(
            UiText.Get("settings.textSize"), 0.75, 1.75, 0.05, _settings.FontScale,
            value => _settings.FontScale = value, value => $"{value:P0}")));
        sections.Children.Add(CreateRow(UiText.Get("settings.opacity"), CreateSlider(
            UiText.Get("settings.opacity"), AppSettings.MinimumPopupOpacity, 1, 0.01, _settings.PopupOpacity,
            value => _settings.PopupOpacity = value, value => $"{value:P0}")));
    }

    private void AddAudioSection(Panel sections, IReadOnlyList<string> voices)
    {
        if (!_hasVoices)
        {
            sections.Children.Add(CreateNote(
                UiText.Get("settings.audio.noVoice")));
            return;
        }

        sections.Children.Add(CreateToggle(
            UiText.Get("settings.autoPronounce"), null, _settings.AutoPronounce, value => _settings.AutoPronounce = value));
        sections.Children.Add(CreateRow(UiText.Get("settings.voice"), CreateCombo<string>(
            _settings.SpeechVoiceName ?? string.Empty,
            value => _settings.SpeechVoiceName = value.Length == 0 ? null : value,
            name => name,
            [(string.Empty, UiText.Get("settings.voice.automatic")), .. voices.Select(name => (name, name))])));
        sections.Children.Add(CreateRow(UiText.Get("settings.speed"), CreateSlider(
            UiText.Get("settings.speed.name"), -5, 5, 1, _settings.SpeechRate,
            value => _settings.SpeechRate = (int)Math.Round(value), value => $"{value:+0;-0;0}")));
        if (_testVoice is null) return;
        var test = CreateQuietButton(UiText.Get("settings.voice.test"));
        test.HorizontalAlignment = HorizontalAlignment.Right;
        test.Click += async (_, _) =>
        {
            test.IsEnabled = false;
            try
            {
                var result = await _testVoice(_settings.SpeechVoiceName, _settings.SpeechRate);
                _feedback.Text = result.Success ? string.Empty : result.Message;
            }
            catch (Exception exception)
            {
                _feedback.Text = UiText.Get("settings.voice.testFailed", exception.Message);
            }
            finally
            {
                test.IsEnabled = true;
            }
        };
        sections.Children.Add(test);
    }

    private void AddAdvancedSection(Panel sections)
    {
        var quality = CreateCombo(
            _settings.OcrQuality,
            value => _settings.OcrQuality = value,
            null,
            (OcrQualityMode.Fast, UiText.Get("settings.quality.fast")),
            (OcrQualityMode.Balanced, UiText.Get("settings.quality.balanced")),
            (OcrQualityMode.Accurate, UiText.Get("settings.quality.accurate")));
        var overlay = CreateToggle(
            UiText.Get("settings.pickText"),
            UiText.Get("settings.pickText.note"),
            _settings.EnableOcrSelectionOverlay,
            value => _settings.EnableOcrSelectionOverlay = value);
        quality.IsEnabled = overlay.IsEnabled = _settings.EnableOcrFallback;

        var content = new StackPanel();
        content.Children.Add(CreateToggle(
            UiText.Get("settings.readImages"),
            UiText.Get("settings.readImages.note"),
            _settings.EnableOcrFallback,
            value =>
            {
                _settings.EnableOcrFallback = value;
                quality.IsEnabled = overlay.IsEnabled = value;
            }));
        content.Children.Add(CreateRow(UiText.Get("settings.quality"), quality));
        content.Children.Add(overlay);
        content.Children.Add(CreateRow(UiText.Get("settings.chosenWord"), CreateCombo(
            _settings.LexicalSelection,
            value => _settings.LexicalSelection = value,
            null,
            (LexicalSelectionMode.ContainingCharacter, UiText.Get("settings.chosenWord.containing")),
            (LexicalSelectionMode.StartingAtCharacter, UiText.Get("settings.chosenWord.starting")),
            (LexicalSelectionMode.CharacterOnly, UiText.Get("settings.chosenWord.character")))));
        sections.Children.Add(new Expander
        {
            Header = UiText.Get("settings.advanced"),
            Content = content,
            Margin = new Thickness(0, 24, 0, 0)
        });
    }

    /// <summary>Each one is a button that waits for the new keys.</summary>
    private void AddShortcuts(Panel sections)
    {
        var help = CreateNote(UiText.Get("settings.shortcuts.note"));
        help.Margin = new Thickness(0, 0, 0, 10);
        sections.Children.Add(help);
        foreach (var (command, action) in new[]
        {
            (HotKeyCommand.Analyze, UiText.Get("settings.shortcuts.lookup")),
            (HotKeyCommand.SelectImage, UiText.Get("settings.shortcuts.image")),
            (HotKeyCommand.Pronounce, UiText.Get("popup.listen")),
            (HotKeyCommand.Settings, UiText.Get("common.settings")),
            (HotKeyCommand.Exit, UiText.Get("common.exit"))
        })
        {
            var button = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(12, 7, 12, 7),
                Cursor = Cursors.Hand
            };
            button.Click += (_, _) => ChooseShortcut(command);
            button.LostKeyboardFocus += (_, _) =>
            {
                if (_choosingShortcut == command) ChooseShortcut(null);
            };
            var note = CreateNote(string.Empty);
            note.Margin = new Thickness(0, 0, 0, 6);
            sections.Children.Add(CreateRow(action, button));
            sections.Children.Add(note);
            _shortcutRows.Add(new ShortcutRow(command, action, button, note));
        }

        _restoreShortcuts.Click += (_, _) => RestoreShortcuts();
        _restoreShortcuts.HorizontalAlignment = HorizontalAlignment.Right;
        _restoreShortcuts.Margin = new Thickness(0, 10, 0, 0);
        sections.Children.Add(_restoreShortcuts);
        ShowShortcuts();
    }

    private void ShowShortcuts()
    {
        var shortcuts = _settings.GetShortcuts();
        foreach (var (command, action, button, note) in _shortcutRows)
        {
            var isChoosing = _choosingShortcut == command;
            var shortcut = shortcuts[command];
            button.Content = isChoosing ? UiText.Get("settings.shortcuts.press") : $"{shortcut}";
            AutomationProperties.SetName(button, $"{action}: {button.Content}");
            var problem = isChoosing
                ? _shortcutProblem
                : _unavailableShortcuts.Contains(command) ? UiText.Get("settings.shortcuts.taken", shortcut) : null;
            note.Text = problem ?? UiText.Get("settings.shortcuts.saved");
            note.Foreground = problem is null ? _accentBrush : Brushes.IndianRed;
            note.Visibility = problem is not null || _changedShortcut == command ? Visibility.Visible : Visibility.Collapsed;
        }

        _restoreShortcuts.Visibility = _settings.Shortcuts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ChooseShortcut(HotKeyCommand? command)
    {
        if (_choosingShortcut == command) return;
        var wasChoosing = _choosingShortcut is not null;
        _choosingShortcut = command;
        _shortcutProblem = null;
        _changedShortcut = null;
        ShowShortcuts();
        if (wasChoosing != command is not null) ChoosingShortcutChanged?.Invoke(command is not null);
    }

    private void ReadShortcut(HotKeyCommand command, KeyEventArgs eventArgs)
    {
        // Alt and the Chinese keyboards hide the key.
        var key = eventArgs.Key switch
        {
            Key.System => eventArgs.SystemKey,
            Key.ImeProcessed => eventArgs.ImeProcessedKey,
            Key.DeadCharProcessed => eventArgs.DeadCharProcessedKey,
            _ => eventArgs.Key
        };
        if (key == Key.Escape)
        {
            ChooseShortcut(null);
            return;
        }

        // The rest of the keys are still to come.
        if (eventArgs.IsRepeat || key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or
            Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
        var shortcut = new Shortcut(eventArgs.KeyboardDevice.Modifiers, key);
        _shortcutProblem = FindProblem(command, shortcut);
        if (_shortcutProblem is not null)
        {
            ShowShortcuts();
            return;
        }

        _settings.SetShortcut(command, shortcut);
        _unavailableShortcuts.Remove(command);
        ChooseShortcut(null);
        ShortcutsChanged?.Invoke(_settings.GetShortcuts());
        _changedShortcut = command;
        ShowShortcuts();
    }

    private string? FindProblem(HotKeyCommand command, Shortcut shortcut)
    {
        if (!shortcut.IsAllowed) return UiText.Get("settings.shortcuts.invalid");
        var shortcuts = _settings.GetShortcuts();
        if (_shortcutRows.Find(row => row.Command != command && shortcuts[row.Command] == shortcut) is { } other)
            return UiText.Get("settings.shortcuts.repeated", other.Action, shortcut);
        if (shortcut.Modifiers.HasFlag(ModifierKeys.Control | ModifierKeys.Alt) && NativeMethods.WritesWithControlAlt(
                (uint)KeyInterop.VirtualKeyFromKey(shortcut.Key), shortcut.Modifiers.HasFlag(ModifierKeys.Shift)))
            return UiText.Get("settings.shortcuts.types", shortcut);
        return _isShortcutFree?.Invoke(shortcut) == false ? UiText.Get("settings.shortcuts.taken", shortcut) : null;
    }

    private void RestoreShortcuts()
    {
        ChooseShortcut(null);
        // While the current ones work, the original ones that did not change would look taken.
        ChoosingShortcutChanged?.Invoke(true);
        _unavailableShortcuts.Clear();
        foreach (var (command, shortcut) in Shortcut.Defaults)
        {
            _settings.SetShortcut(command, shortcut);
            if (_isShortcutFree?.Invoke(shortcut) == false) _unavailableShortcuts.Add(command);
        }

        ChoosingShortcutChanged?.Invoke(false);
        ShortcutsChanged?.Invoke(_settings.GetShortcuts());
        ShowShortcuts();
    }

    private Border BuildFooter()
    {
        var save = new Button { Content = UiText.Get("settings.save"), IsDefault = true, MinWidth = 96, Padding = new Thickness(14, 6, 14, 6) };
        save.SetResourceReference(StyleProperty, "AccentButtonStyle");
        save.Click += (_, _) =>
        {
            if (Save()) Close();
        };
        var apply = new Button { Content = UiText.Get("settings.apply"), MinWidth = 96, Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 0) };
        apply.Click += (_, _) =>
        {
            var language = UiText.Code;
            if (!Save()) return;
            _feedback.Text = UiText.Get("settings.applied");
            if (UiText.Code != language) ReopenRequested?.Invoke();
        };
        PreviewMouseDown += (_, _) => _feedback.Text = string.Empty;
        var cancel = CreateQuietButton(UiText.Get("settings.cancel"));
        cancel.Margin = new Thickness(0, 0, 8, 0);
        cancel.Click += (_, _) => Close();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(cancel);
        buttons.Children.Add(apply);
        buttons.Children.Add(save);
        DockPanel.SetDock(buttons, Dock.Right);
        var content = new DockPanel();
        content.Children.Add(buttons);
        content.Children.Add(_feedback);
        return new Border
        {
            BorderBrush = _lineBrush,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(28, 12, 28, 12),
            Child = content
        };
    }

    private bool Save()
    {
        if (!_settingsService.TrySave(_settings, out var error))
        {
            _feedback.Text = UiText.Get("settings.saveFailed", error);
            return false;
        }

        SettingsChanged?.Invoke(_settings.NormalizedClone());
        return true;
    }

    private void SchedulePreview()
    {
        _previewTimer.Stop();
        _previewTimer.Start();
    }

    private TextBlock CreateHeading(string text) => new()
    {
        Text = text,
        Margin = new Thickness(0, 24, 0, 8),
        FontSize = 15,
        FontWeight = FontWeights.SemiBold,
        Foreground = _textBrush
    };

    private TextBlock CreateNote(string text) => new()
    {
        Text = text,
        FontSize = 12,
        Foreground = _mutedBrush,
        TextWrapping = TextWrapping.Wrap
    };

    private Button CreateQuietButton(string text)
    {
        var button = FlatControls.CreateButton(text);
        button.Padding = new Thickness(12, 6, 12, 6);
        button.Foreground = _mutedBrush;
        button.Focusable = true;
        return button;
    }

    private Grid CreateRow(string title, FrameworkElement editor)
    {
        var row = new Grid { Margin = new Thickness(0, 5, 0, 5) };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(EditorWidth) });
        row.Children.Add(new TextBlock
        {
            Text = title,
            Foreground = _textBrush,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        });
        editor.VerticalAlignment = VerticalAlignment.Center;
        if (string.IsNullOrEmpty(AutomationProperties.GetName(editor)))
            AutomationProperties.SetName(editor, title);
        Grid.SetColumn(editor, 1);
        row.Children.Add(editor);
        return row;
    }

    private CheckBox CreateToggle(string title, string? note, bool value, Action<bool> changed)
    {
        var text = new StackPanel();
        text.Children.Add(new TextBlock
        {
            Text = title, Foreground = _textBrush, TextWrapping = TextWrapping.Wrap
        });
        if (note is not null) text.Children.Add(CreateNote(note));
        var checkBox = new CheckBox
        {
            Content = text,
            IsChecked = value,
            Margin = new Thickness(0, 5, 0, 5)
        };
        AutomationProperties.SetName(checkBox, title);
        checkBox.Click += (_, _) =>
        {
            changed(checkBox.IsChecked == true);
            SchedulePreview();
        };
        return checkBox;
    }

    /// <param name="describe">Names a saved value that is not one of the choices.</param>
    private ComboBox CreateCombo<T>(
        T value,
        Action<T> changed,
        Func<T, string>? describe,
        params (T Value, string Label)[] choices)
    {
        var items = choices.Select(choice => new Choice<T>(choice.Value, choice.Label)).ToList();
        var selected = items.FirstOrDefault(item => EqualityComparer<T>.Default.Equals(item.Value, value));
        if (selected is null)
        {
            selected = new Choice<T>(value, describe?.Invoke(value) ?? $"{value}");
            items.Add(selected);
        }

        var combo = new ComboBox { ItemsSource = items, SelectedItem = selected };
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is not Choice<T> choice) return;
            changed(choice.Value);
            SchedulePreview();
        };
        return combo;
    }

    private ComboBox CreateFontCombo()
    {
        var combo = new ComboBox
        {
            MaxDropDownHeight = 360,
            ItemTemplate = (DataTemplate)XamlReader.Parse("""
                <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
                  <StackPanel Orientation="Horizontal">
                    <TextBlock Text="汉字" FontFamily="{Binding Family}" FontSize="17"
                               Width="46" VerticalAlignment="Center" />
                    <TextBlock Text="{Binding Name}" VerticalAlignment="Center" />
                  </StackPanel>
                </DataTemplate>
                """)
        };
        TextSearch.SetTextPath(combo, nameof(FontChoice.Name));
        void Fill(IEnumerable<string> names)
        {
            var items = names
                .Append(_settings.HanziFont)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.CurrentCultureIgnoreCase)
                .Select(name => new FontChoice(name))
                .ToArray();
            combo.ItemsSource = items;
            combo.SelectedItem = items.First(item =>
                string.Equals(item.Name, _settings.HanziFont, StringComparison.OrdinalIgnoreCase));
        }

        Fill([]);
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is not FontChoice choice) return;
            _settings.HanziFont = choice.Name;
            SchedulePreview();
        };
        Loaded += async (_, _) => Fill(await Task.Run(ChineseFonts.FindInstalled));
        return combo;
    }

    private DockPanel CreateSlider(
        string name,
        double minimum,
        double maximum,
        double step,
        double value,
        Action<double> changed,
        Func<double, string> format)
    {
        var label = new TextBlock
        {
            Text = format(value),
            Width = 48,
            TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = _mutedBrush
        };
        var slider = new Slider
        {
            Minimum = minimum,
            Maximum = maximum,
            TickFrequency = step,
            SmallChange = step,
            LargeChange = step * 2,
            IsSnapToTickEnabled = true,
            Value = value,
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(slider, name);
        slider.ValueChanged += (_, _) =>
        {
            label.Text = format(slider.Value);
            changed(slider.Value);
            SchedulePreview();
        };
        DockPanel.SetDock(label, Dock.Right);
        var editor = new DockPanel();
        editor.Children.Add(label);
        editor.Children.Add(slider);
        return editor;
    }

    private WrapPanel CreateAccentPicker()
    {
        var picker = new WrapPanel();
        var colors = AccentColors
            .Append(_settings.AccentColor)
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var color in colors)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)!);
            var swatch = new RadioButton
            {
                Width = 30,
                Height = 30,
                MinWidth = 0,
                GroupName = "Accent",
                Cursor = Cursors.Hand,
                IsChecked = string.Equals(color, _settings.AccentColor, StringComparison.OrdinalIgnoreCase),
                Foreground = brush,
                Template = SwatchTemplate
            };
            AutomationProperties.SetName(swatch, UiText.Get("settings.accent.color", color));
            swatch.Checked += (_, _) =>
            {
                _settings.AccentColor = color;
                ApplyTheme();
                SchedulePreview();
            };
            picker.Children.Add(swatch);
        }

        return picker;
    }

    private static readonly ControlTemplate SwatchTemplate = (ControlTemplate)XamlReader.Parse("""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="RadioButton">
          <Grid Background="Transparent">
            <Ellipse x:Name="Ring" Width="26" Height="26" StrokeThickness="2"
                     Stroke="{TemplateBinding Foreground}" Visibility="Hidden" />
            <Ellipse Width="16" Height="16" Fill="{TemplateBinding Foreground}" />
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property="IsChecked" Value="True">
              <Setter TargetName="Ring" Property="Visibility" Value="Visible" />
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """);

    private void ApplyTheme()
    {
        var palette = PopupPalette.For(_settings.Theme);
        _pageBrush.Color = palette.Page;
        _textBrush.Color = palette.Text;
        _mutedBrush.Color = palette.Muted;
        _lineBrush.Color = palette.Line;
        _accentBrush.Color = PopupPalette.GetAccent(_settings);
        ApplyTheme(this, _settings, _pageBrush, _textBrush);
    }

    internal static void ApplyTheme(Window window, AppSettings settings, Brush page, Brush text)
    {
        // The Fluent theme that ships with WPF draws the standard controls.
#pragma warning disable WPF0001
        window.ThemeMode = settings.Theme == AppTheme.Dark ? ThemeMode.Dark : ThemeMode.Light;
#pragma warning restore WPF0001
        // ThemeMode replaces the window background.
        window.Background = page;
        window.Foreground = text;

        // Windows may paint the title bar with its own accent.
        if (new WindowInteropHelper(window).Handle != IntPtr.Zero) PaintTitleBar(window, EventArgs.Empty);
        window.SourceInitialized -= PaintTitleBar;
        window.SourceInitialized += PaintTitleBar;

        // The theme paints checks, sliders and buttons with the accent of Windows.
        var accent = PopupPalette.GetAccent(settings);
        foreach (var (key, brush) in FindAccentBrushes(window.Resources, accent).ToArray()) window.Resources[key] = brush;
    }

    private static void PaintTitleBar(object? sender, EventArgs eventArgs)
    {
        if (sender is Window { Background: SolidColorBrush { Color: var page }, Foreground: SolidColorBrush { Color: var text } } window)
            NativeMethods.SetTitleBarColors(new WindowInteropHelper(window).Handle, (page.R, page.G, page.B), (text.R, text.G, text.B));
    }

    /// <summary>The brushes with the accent of Windows, painted with another one.</summary>
    private static IEnumerable<(object Key, Brush Brush)> FindAccentBrushes(ResourceDictionary resources, Color accent)
    {
        Color[] system =
        [
            SystemColors.AccentColor, SystemColors.AccentColorLight1, SystemColors.AccentColorLight2, SystemColors.AccentColorLight3,
            SystemColors.AccentColorDark1, SystemColors.AccentColorDark2, SystemColors.AccentColorDark3
        ];
        bool IsAccent(Color color) => Array.Exists(system, found => (found.R, found.G, found.B) == (color.R, color.G, color.B));
        foreach (var dictionary in resources.MergedDictionaries)
        {
            foreach (var found in FindAccentBrushes(dictionary, accent)) yield return found;
            foreach (var key in dictionary.Keys)
            {
                switch (dictionary[key])
                {
                    case SolidColorBrush { Color: var color } brush when IsAccent(color):
                        yield return (key, new SolidColorBrush(Color.FromArgb((byte)(color.A * brush.Opacity), accent.R, accent.G, accent.B)));
                        break;
                    // The line below a text box that has the keyboard.
                    case GradientBrush gradient when gradient.GradientStops.Any(stop => IsAccent(stop.Color)):
                        var painted = gradient.Clone();
                        foreach (var stop in painted.GradientStops.Where(stop => IsAccent(stop.Color)))
                            stop.Color = Color.FromArgb(stop.Color.A, accent.R, accent.G, accent.B);
                        yield return (key, painted);
                        break;
                }
            }
        }
    }

    private static readonly ControlTemplate PageTemplate = (ControlTemplate)XamlReader.Parse("""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="RadioButton">
          <Grid Background="Transparent">
            <Border x:Name="Fill" CornerRadius="6" Background="{TemplateBinding Foreground}" Opacity="0" />
            <Border x:Name="Mark" Width="3" Height="16" CornerRadius="1.5" HorizontalAlignment="Left"
                    Background="{TemplateBinding BorderBrush}" Visibility="Hidden" />
            <ContentPresenter Margin="{TemplateBinding Padding}" />
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Fill" Property="Opacity" Value="0.05" /></Trigger>
            <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Fill" Property="Opacity" Value="0.12" /></Trigger>
            <Trigger Property="IsChecked" Value="True">
              <Setter TargetName="Fill" Property="Opacity" Value="0.08" />
              <Setter TargetName="Mark" Property="Visibility" Value="Visible" />
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """);

    private sealed record Choice<T>(T Value, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed record ShortcutRow(HotKeyCommand Command, string Action, Button Button, TextBlock Note);

    private sealed record FontChoice(string Name)
    {
        public FontFamily Family { get; } = new(Name);
    }
}
