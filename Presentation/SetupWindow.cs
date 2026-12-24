using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using ChineseView.Dictionary;
using ChineseView.Language;
using ChineseView.Models;
using ChineseView.Settings;

namespace ChineseView.Presentation;

/// <summary>
/// The welcome: language, kind of Chinese, dictionaries and how to use the application.
/// Each choice applies at once, so it can be closed at any step.
/// </summary>
public sealed class SetupWindow : Window
{
    // The same syllable in the four tones: mother, hemp, horse and to scold.
    private const string Tones = "妈麻马骂";
    private const string TonesTraditional = "媽麻馬罵";
    private const string TonesPinyin = "ma1 ma2 ma3 ma4";

    private readonly AppSettings _settings;
    private readonly OptionalDictionaries _dictionaries;
    private readonly SolidColorBrush _pageBrush = new();
    private readonly SolidColorBrush _textBrush = new();
    private readonly SolidColorBrush _mutedBrush = new();
    private readonly SolidColorBrush _lineBrush = new();
    private readonly SolidColorBrush _accentBrush = new();
    private readonly ScrollViewer _page = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Focusable = false
    };
    private readonly Button _back;
    private readonly Button _skip;
    private readonly Button _next = new() { IsDefault = true, MinWidth = 96, Padding = new Thickness(14, 6, 14, 6) };
    private readonly TextBlock _position;
    /// <summary>The page that goes away while the next one comes.</summary>
    private readonly Border _leaving = new() { IsHitTestVisible = false };
    private readonly DispatcherTimer _greetingTimer = new() { Interval = Motion.Last(2600) };
    private readonly IReadOnlyList<UiLanguage> _languages = UiText.FindAvailable();
    private readonly Func<Task<bool>>? _findVoice;
    private readonly Action<string>? _speak;
    private readonly HashSet<string> _suggested = [];
    private readonly HashSet<DictionaryPackage> _requested = [];
    private readonly List<(TextBlock Hanzi, TextBlock Pinyin, bool Colored)> _toneSamples = [];
    private readonly Action[] _pages;
    private DictionaryPanel? _panel;
    private TrySample? _sample;
    private TextBlock? _downloads;
    private StackPanel? _missingVoice;
    private LivelySymbol? _symbol;
    private TextBlock? _greeting;
    private TextBlock? _question;
    private StackPanel? _languageRows;
    private string _hello = string.Empty;
    private int _step;
    private bool _languageChosen;
    private bool _closed;

    /// <summary>Raised after each choice. The settings given to the window already have it.</summary>
    public event Action? SettingsChanged;

    /// <summary>Raised when a download fails and this window is no longer there to say so.</summary>
    public event Action<string>? DownloadFailed;

    /// <summary>Raised with the address of a page for the browser or for Windows.</summary>
    public event Action<string>? PageRequested;

    /// <summary>The user reached the end, instead of closing the window before.</summary>
    public bool IsFinished { get; private set; }

    /// <param name="settings">They change with each choice.</param>
    /// <param name="findVoice">Tells whether there is a Chinese voice, also one that was just installed.</param>
    public SetupWindow(
        AppSettings settings, OptionalDictionaries dictionaries, Func<Task<bool>>? findVoice = null, Action<string>? speak = null)
    {
        _findVoice = findVoice;
        _speak = speak;
        _settings = settings;
        _dictionaries = dictionaries;
        _pages = [ShowLanguages, ShowScripts, ShowDictionaries, ShowGuide];
        Title = AppInfo.Name;
        Width = 600;
        Height = Math.Min(660, Math.Max(480, SystemParameters.WorkArea.Height - 32));
        ResizeMode = ResizeMode.CanMinimize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13.5;
        ApplyTheme();

        _back = CreateQuietButton();
        _back.Click += (_, _) => GoTo(_step - 1);
        _skip = CreateQuietButton();
        _skip.Click += (_, _) => GoTo(_step + 1);
        _next.SetResourceReference(StyleProperty, "AccentButtonStyle");
        _next.Click += (_, _) => Continue();
        _position = CreateText(string.Empty, 12, _mutedBrush);
        _position.VerticalAlignment = VerticalAlignment.Center;
        var forward = new StackPanel { Orientation = Orientation.Horizontal };
        forward.Children.Add(_skip);
        forward.Children.Add(_next);
        DockPanel.SetDock(forward, Dock.Right);
        DockPanel.SetDock(_back, Dock.Left);
        var footer = new DockPanel();
        footer.Children.Add(forward);
        footer.Children.Add(_back);
        footer.Children.Add(_position);
        var footerBorder = new Border
        {
            BorderBrush = _lineBrush,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(28, 12, 28, 12),
            Child = footer
        };
        DockPanel.SetDock(footerBorder, Dock.Bottom);
        var root = new DockPanel();
        root.Children.Add(footerBorder);
        root.Children.Add(new Grid { ClipToBounds = true, Children = { _leaving, _page } });
        Content = root;

        _greetingTimer.Tick += (_, _) => ShowNextGreeting();
        _dictionaries.Changed += RefreshDownloads;
        Closed += (_, _) =>
        {
            _closed = true;
            _greetingTimer.Stop();
            _dictionaries.Changed -= RefreshDownloads;
        };
        _suggested.Add(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName);
        _suggested.Add(UiText.Code);
        GoTo(0);
        Activated += async (_, _) => await RefreshVoiceAsync();
        if (!Motion.IsOn) return;
        // The first thing that is seen starts empty.
        _page.Opacity = 0;
        ContentRendered += (_, _) =>
        {
            _page.Opacity = 1;
            Arrive();
        };
    }

    private void Continue()
    {
        if (_step == 0 && _settings.Language is null)
        {
            _settings.Language = UiText.Code;
            SettingsChanged?.Invoke();
        }

        foreach (var package in _panel?.Chosen ?? []) _ = InstallAsync(package);
        if (_step < _pages.Length - 1)
        {
            GoTo(_step + 1);
            return;
        }

        IsFinished = true;
        Close();
    }

    /// <summary>A contrast theme of Windows was turned on or off.</summary>
    public void RefreshTheme()
    {
        ApplyTheme();
        GoTo(_step);
    }

    /// <summary>The sentence to try answers to the cursor, unlike the rest of the windows of the application.</summary>
    public bool IsOverSample(ScreenPoint point) => _sample?.Contains(point) == true;

    private void ApplyTheme()
    {
        var palette = PopupPalette.For(_settings.Theme);
        _pageBrush.Color = palette.Page;
        _textBrush.Color = palette.Text;
        _mutedBrush.Color = palette.Muted;
        _lineBrush.Color = palette.Line;
        _accentBrush.Color = PopupPalette.GetAccent(_settings);
        WindowTheme.Apply(this, _settings, _pageBrush, _textBrush);
    }

    private void GoTo(int step)
    {
        if (_panel is not null)
        {
            _suggested.Clear();
            _suggested.UnionWith(_panel.Chosen.Select(package => package.Code));
        }

        var forward = step.CompareTo(_step);
        _step = step;
        _panel = null;
        _sample = null;
        _downloads = null;
        _missingVoice = null;
        _symbol = null;
        _greeting = null;
        if (forward != 0) LetGo(forward);
        _greetingTimer.Stop();
        _back.Content = UiText.Get("popup.back");
        _back.Visibility = step == 0 ? Visibility.Collapsed : Visibility.Visible;
        _skip.Visibility = Visibility.Collapsed;
        _next.Content = step == _pages.Length - 1 ? UiText.Get("setup.start") : UiText.Get("setup.continue");
        _position.Text = $"{step + 1} / {_pages.Length}";
        _pages[step]();
        _page.ScrollToTop();
        if (forward != 0) Motion.Enter((UIElement)_page.Content, 72 * forward);
    }

    /// <summary>The page that was open goes to the side while the next one comes from the other.</summary>
    private void LetGo(int forward)
    {
        if (!Motion.IsOn || _page.Content is not FrameworkElement old) return;
        _page.Content = null;
        old.BeginAnimation(OpacityProperty, null);
        old.RenderTransform = Transform.Identity;
        // Where it was, if it had been scrolled.
        _leaving.Margin = new Thickness(0, -_page.VerticalOffset, 0, 0);
        _leaving.Child = old;
        Motion.Leave(_leaving, -72 * forward, () =>
        {
            if (_leaving.Child == old) _leaving.Child = null;
        });
    }

    private StackPanel CreatePage(string? title = null, string? note = null)
    {
        var page = new StackPanel { Margin = new Thickness(36, 32, 36, 24) };
        if (title is not null)
        {
            var heading = CreateText(title, 24, _textBrush);
            heading.FontWeight = FontWeights.SemiBold;
            page.Children.Add(heading);
        }

        if (note is not null)
        {
            var text = CreateText(note, 13.5, _mutedBrush);
            text.Margin = new Thickness(0, 6, 0, 0);
            page.Children.Add(text);
        }

        _page.Content = page;
        return page;
    }

    private void ShowLanguages()
    {
        const int columns = 3;
        var page = CreatePage();
        page.Margin = new Thickness(36, 56, 36, 24);
        _symbol = new LivelySymbol(132, _settings.Theme);
        page.Children.Add(_symbol);
        _hello = FindHello();
        _greeting = CreateText(_hello, 56, _textBrush);
        _greeting.FontWeight = FontWeights.Light;
        _greeting.TextAlignment = TextAlignment.Center;
        _greeting.Margin = new Thickness(0, 10, 0, 22);
        // The list below says the same to a screen reader, without changing by itself.
        AutomationProperties.SetName(_greeting, AppInfo.Name);
        page.Children.Add(_greeting);
        _question = CreateText(UiText.Get("setup.language"), 15, _mutedBrush);
        _question.TextAlignment = TextAlignment.Center;
        _question.Margin = new Thickness(0, 0, 0, 12);
        page.Children.Add(_question);
        _languageRows = new StackPanel();
        // Each row is in the middle, also the last one, which may be shorter.
        foreach (var row in _languages.Chunk(columns))
        {
            var cards = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            foreach (var language in row)
            {
                var name = CreateText(language.Name, 15, _textBrush);
                name.TextAlignment = TextAlignment.Center;
                var card = CreateCard("Language", language.Name, name, language.Code == UiText.Code);
                (card.Width, card.Height) = (154, 56);
                card.Checked += (_, _) => ChooseLanguage(language.Code, card);
                cards.Children.Add(card);
            }

            _languageRows.Children.Add(cards);
        }

        page.Children.Add(_languageRows);
        // The greeting rests once there is a choice, or when Windows avoids animations.
        if (!_languageChosen && Motion.IsOn) _greetingTimer.Start();
    }

    /// <summary>The symbol comes first, and its click brings the rest.</summary>
    private void Arrive()
    {
        if (_symbol is null || _greeting is null || _question is null || _languageRows is null) return;
        _symbol.Arrive();
        Motion.Appear(_greeting, 18, LivelySymbol.FirstClick);
        Motion.Appear(_question, 12, LivelySymbol.FirstClick + 160);
        var delay = LivelySymbol.FirstClick + 240;
        foreach (var card in _languageRows.Children.OfType<Panel>().SelectMany(row => row.Children.OfType<RadioButton>()))
            Motion.Appear(card, 18, delay += 70);
        _greetingTimer.Stop();
        if (!_languageChosen) _greetingTimer.Start();
    }

    private string FindHello() => _languages.First(language => language.Code == UiText.Code).Hello;

    private void ChooseLanguage(string code, RadioButton card)
    {
        _languageChosen = true;
        _greetingTimer.Stop();
        _settings.Language = code;
        UiText.Use(code);
        _suggested.Add(code);
        SettingsChanged?.Invoke();
        Motion.ScaleFrom(card, 0.94, 320, bounces: true);
        ShowHello(FindHello());
        if (_question is { } question) Motion.Swap(question, () => question.Text = UiText.Get("setup.language"));
        _next.Content = UiText.Get("setup.continue");
        Motion.Fade(_next, 0.3, 1);
    }

    private void ShowNextGreeting()
    {
        var greetings = _languages.Select(language => language.Hello).Append("你好").ToArray();
        ShowHello(greetings[(Array.IndexOf(greetings, _hello) + 1) % greetings.Length]);
    }

    /// <summary>The symbol clicks, and the greeting changes.</summary>
    private void ShowHello(string hello)
    {
        _hello = hello;
        _symbol?.Click();
        // The last greeting wins, also when the previous one had not arrived.
        if (_greeting is { } greeting) Motion.Swap(greeting, () => greeting.Text = _hello);
    }

    private void ShowScripts()
    {
        var page = CreatePage(UiText.Get("setup.script"), UiText.Get("setup.script.note"));
        var scripts = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(0, 24, 0, 0) };
        foreach (var (mode, sample, name, places) in new[]
                 {
                     (HanziDisplayMode.Both, "汉语", UiText.Get("settings.script.simplified"), UiText.Get("setup.script.simplified")),
                     (HanziDisplayMode.TraditionalFirst, "漢語", UiText.Get("settings.script.traditional"), UiText.Get("setup.script.traditional"))
                 })
        {
            var content = new StackPanel();
            var hanzi = CreateText(sample, 52, _textBrush);
            hanzi.FontFamily = _settings.CreateHanziFont();
            var title = CreateText(name, 15, _textBrush);
            title.Margin = new Thickness(0, 8, 0, 2);
            foreach (var text in new[] { hanzi, title, CreateText(places, 12, _mutedBrush) })
            {
                text.TextAlignment = TextAlignment.Center;
                content.Children.Add(text);
            }

            var card = CreateCard("Script", name, content, _settings.PrefersTraditional == (mode == HanziDisplayMode.TraditionalFirst));
            card.Checked += (_, _) =>
            {
                _settings.HanziDisplay = mode;
                ShowToneSamples();
                SettingsChanged?.Invoke();
            };
            scripts.Children.Add(card);
        }

        page.Children.Add(scripts);
        page.Children.Add(CreateToneChoice());
    }

    private StackPanel CreateToneChoice()
    {
        var question = CreateText(UiText.Get("setup.tones"), 17, _textBrush);
        question.FontWeight = FontWeights.SemiBold;
        question.Margin = new Thickness(0, 26, 0, 12);
        var choices = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
        _toneSamples.Clear();
        foreach (var (colored, name) in new[] { (false, UiText.Get("setup.tones.none")), (true, UiText.Get("setup.tones.color")) })
        {
            var hanzi = CreateText(string.Empty, 32, _textBrush);
            hanzi.FontFamily = _settings.CreateHanziFont();
            var pinyin = CreateText(string.Empty, 14, _accentBrush);
            pinyin.Margin = new Thickness(0, 2, 0, 0);
            var title = CreateText(name, 13.5, _textBrush);
            title.Margin = new Thickness(0, 8, 0, 0);
            var content = new StackPanel();
            foreach (var text in new[] { hanzi, pinyin, title })
            {
                text.TextAlignment = TextAlignment.Center;
                content.Children.Add(text);
            }

            _toneSamples.Add((hanzi, pinyin, colored));
            var card = CreateCard("Tones", name, content, (_settings.DifficultyColors == DifficultyColorMode.Tone) == colored);
            card.Checked += (_, _) =>
            {
                _settings.DifficultyColors = colored ? DifficultyColorMode.Tone : DifficultyColorMode.None;
                SettingsChanged?.Invoke();
            };
            choices.Children.Add(card);
        }

        ShowToneSamples();
        var panel = new StackPanel();
        panel.Children.Add(question);
        panel.Children.Add(choices);
        return panel;
    }

    /// <summary>In the script that is being learned.</summary>
    private void ShowToneSamples()
    {
        var word = _settings.PrefersTraditional ? TonesTraditional : Tones;
        var syllables = PinyinFormatter.GetSyllables(TonesPinyin);
        foreach (var (hanzi, pinyin, colored) in _toneSamples)
        {
            hanzi.Inlines.Clear();
            pinyin.Inlines.Clear();
            for (var index = 0; index < syllables.Count; index++)
            {
                var (character, syllable) = (new Run(word[index].ToString()), new Run($" {syllables[index].Marked} "));
                if (colored) character.Foreground = syllable.Foreground = ToneColorPalette.GetBrush(syllables[index].Tone, _settings.Theme);
                hanzi.Inlines.Add(character);
                pinyin.Inlines.Add(syllable);
            }
        }
    }

    private void ShowDictionaries()
    {
        var page = CreatePage(UiText.Get("setup.dictionaries"));
        _panel = new DictionaryPanel(_dictionaries, _textBrush, _mutedBrush, choosing: true)
        {
            Margin = new Thickness(0, 12, 0, 0)
        };
        _panel.Choose(_suggested);
        _panel.ChoiceChanged += RefreshDownloadButton;
        page.Children.Add(_panel);
        RefreshDownloadButton();
    }

    private void RefreshDownloadButton()
    {
        var chosen = _panel!.Chosen.Where(package => _dictionaries.GetProgress(package) is null).ToArray();
        _next.Content = chosen.Length == 0
            ? UiText.Get("setup.continue")
            : UiText.Get("setup.download", DictionaryPanel.DescribeSize(chosen.Sum(package => package.DownloadBytes)));
        _skip.Content = UiText.Get("setup.skip");
        _skip.Visibility = chosen.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowGuide()
    {
        var page = CreatePage(UiText.Get("setup.guide"));
        var shortcuts = _settings.GetShortcuts();
        foreach (var (key, text) in new[]
                 {
                     ($"{shortcuts[HotKeyCommand.Analyze]}", UiText.Get("setup.guide.lookup")),
                     ($"{shortcuts[HotKeyCommand.SelectImage]}", UiText.Get("setup.guide.image")),
                     ($"{shortcuts[HotKeyCommand.Settings]}", UiText.Get("setup.guide.tray"))
                 })
        {
            var row = new Grid { Margin = new Thickness(0, 14, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            var shortcut = CreateText(key, 13.5, _accentBrush);
            shortcut.FontWeight = FontWeights.SemiBold;
            var description = CreateText(text, 13.5, _textBrush);
            Grid.SetColumn(description, 1);
            row.Children.Add(shortcut);
            row.Children.Add(description);
            page.Children.Add(row);
        }

        _sample = new TrySample(_settings, _textBrush, _mutedBrush, _lineBrush, _accentBrush, _pageBrush) { Margin = new Thickness(0, 22, 0, 0) };
        _sample.HoverChanged += isOn =>
        {
            _settings.EnableHoverLookup = isOn;
            SettingsChanged?.Invoke();
        };
        page.Children.Add(_sample);
        page.Children.Add(CreateVoiceChoice());
        var later = CreateText(UiText.Get("setup.later"), 12, _mutedBrush);
        later.Margin = new Thickness(0, 16, 0, 0);
        page.Children.Add(later);
        _downloads = CreateText(string.Empty, 12, _mutedBrush);
        _downloads.Margin = new Thickness(0, 6, 0, 0);
        page.Children.Add(_downloads);
        RefreshDownloads();
    }

    private StackPanel CreateVoiceChoice()
    {
        var voice = FlatControls.CreateSwitch(
            UiText.Get("settings.autoPronounce"), UiText.Get("setup.guide.audio"), _settings.AutoPronounce, _textBrush, _mutedBrush, _accentBrush, _pageBrush);
        var note = CreateText(UiText.Get("settings.audio.noVoice"), 12, _mutedBrush);
        var add = new Button
        {
            Content = UiText.Get("settings.audio.addVoice"), Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 8, 0, 0)
        };
        add.Click += (_, _) => PageRequested?.Invoke(AppInfo.VoicesAddress);
        _missingVoice = new StackPanel { Visibility = Visibility.Collapsed, Children = { note, add } };
        voice.Click += async (_, _) =>
        {
            _settings.AutoPronounce = voice.IsChecked == true;
            SettingsChanged?.Invoke();
            // What it sounds like, or how to get it.
            if (await RefreshVoiceAsync() && _settings.AutoPronounce) _speak?.Invoke("你好");
        };
        _ = RefreshVoiceAsync();
        return new StackPanel { Margin = new Thickness(0, 6, 0, 0), Children = { voice, _missingVoice } };
    }

    /// <summary>The user may come back from the page of Windows that installs the voices.</summary>
    /// <returns>Whether there is a voice.</returns>
    private async Task<bool> RefreshVoiceAsync()
    {
        if (_missingVoice is not { } missing || _findVoice is null) return false;
        var isFound = await _findVoice();
        missing.Visibility = isFound || !_settings.AutoPronounce ? Visibility.Collapsed : Visibility.Visible;
        return isFound;
    }

    /// <summary>The downloads go on while the guide is read, and after closing the window.</summary>
    private void RefreshDownloads()
    {
        if (_downloads is null || _requested.Count == 0) return;
        var running = _requested.Select(_dictionaries.GetProgress).OfType<double>().ToArray();
        var failed = _requested.FirstOrDefault(package => _dictionaries.GetError(package) is not null);
        _downloads.Foreground = failed is null ? _mutedBrush : PopupPalette.WarningBrush;
        _downloads.Text = failed is not null ? $"{failed.Language}: {_dictionaries.GetError(failed)}"
            : running.Length > 0 ? UiText.Get("dictionaries.downloading", $"{running.Average():P0}")
            : UiText.Get("setup.ready");
    }

    private async Task InstallAsync(DictionaryPackage package)
    {
        if (_dictionaries.GetProgress(package) is not null) return;
        _requested.Add(package);
        await _dictionaries.InstallAsync(package);
        if (_closed && _dictionaries.GetError(package) is { } error) DownloadFailed?.Invoke($"{package.Language}: {error}");
    }

    private RadioButton CreateCard(string group, string name, FrameworkElement content, bool chosen)
    {
        var card = new RadioButton
        {
            Content = content,
            GroupName = group,
            IsChecked = chosen,
            Foreground = _textBrush,
            BorderBrush = _accentBrush,
            Padding = new Thickness(16, 12, 16, 12),
            Margin = new Thickness(5),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Cursor = System.Windows.Input.Cursors.Hand,
            Template = CardTemplate
        };
        AutomationProperties.SetName(card, name);
        return card;
    }

    private Button CreateQuietButton()
    {
        var button = FlatControls.CreateButton(string.Empty);
        button.Padding = new Thickness(12, 6, 12, 6);
        button.Margin = new Thickness(0, 0, 8, 0);
        button.Foreground = _mutedBrush;
        button.Focusable = true;
        return button;
    }

    private static TextBlock CreateText(string text, double size, Brush brush) => new()
    {
        Text = text, FontSize = size, Foreground = brush, TextWrapping = TextWrapping.Wrap
    };

    private static readonly ControlTemplate CardTemplate = (ControlTemplate)XamlReader.Parse("""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="RadioButton">
          <Grid Background="Transparent">
            <Border x:Name="Fill" CornerRadius="10" Background="{TemplateBinding Foreground}" Opacity="0.06" />
            <Border x:Name="Ring" CornerRadius="10" BorderThickness="2" Visibility="Hidden"
                    BorderBrush="{TemplateBinding BorderBrush}" />
            <ContentPresenter Margin="{TemplateBinding Padding}" VerticalAlignment="Center" />
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property="IsMouseOver" Value="True">
              <Setter TargetName="Fill" Property="Opacity" Value="0.11" />
            </Trigger>
            <Trigger Property="IsKeyboardFocused" Value="True">
              <Setter TargetName="Fill" Property="Opacity" Value="0.15" />
            </Trigger>
            <Trigger Property="IsChecked" Value="True">
              <Setter TargetName="Ring" Property="Visibility" Value="Visible" />
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """);
}
