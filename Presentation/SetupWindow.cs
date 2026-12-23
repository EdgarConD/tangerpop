using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ChineseView.Dictionary;
using ChineseView.Settings;

namespace ChineseView.Presentation;

/// <summary>
/// The welcome: language, kind of Chinese, dictionaries and how to use the application.
/// Each choice applies at once, so it can be closed at any step.
/// </summary>
public sealed class SetupWindow : Window
{
    private const string TrySentence = "我和朋友在图书馆学习。";
    private const string TrySentenceTraditional = "我和朋友在圖書館學習。";

    private readonly AppSettings _settings;
    private readonly OptionalDictionaries _dictionaries;
    private readonly Brush _textBrush;
    private readonly Brush _mutedBrush;
    private readonly Brush _lineBrush;
    private readonly Brush _accentBrush;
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
    private readonly DispatcherTimer _greetingTimer = new() { Interval = TimeSpan.FromSeconds(2.2) };
    private readonly HashSet<string> _suggested = [];
    private readonly HashSet<DictionaryPackage> _requested = [];
    private readonly Action[] _pages;
    private DictionaryPanel? _panel;
    private TextBlock? _downloads;
    private TextBlock? _greeting;
    private int _step;
    private bool _languageChosen;
    private bool _closed;

    /// <summary>Raised after each choice. The settings given to the window already have it.</summary>
    public event Action? SettingsChanged;

    /// <summary>Raised when a download fails and this window is no longer there to say so.</summary>
    public event Action<string>? DownloadFailed;

    /// <param name="settings">They change with each choice.</param>
    public SetupWindow(AppSettings settings, OptionalDictionaries dictionaries)
    {
        _settings = settings;
        _dictionaries = dictionaries;
        _pages = [ShowLanguages, ShowScripts, ShowDictionaries, ShowGuide];
        var palette = PopupPalette.For(settings.Theme);
        _textBrush = new SolidColorBrush(palette.Text);
        _mutedBrush = new SolidColorBrush(palette.Muted);
        _lineBrush = new SolidColorBrush(palette.Line);
        _accentBrush = new SolidColorBrush(PopupPalette.GetAccent(settings));
        Title = AppInfo.Name;
        Width = 600;
        Height = Math.Min(660, Math.Max(480, SystemParameters.WorkArea.Height - 32));
        ResizeMode = ResizeMode.CanMinimize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13.5;
        SettingsWindow.ApplyTheme(this, settings, new SolidColorBrush(palette.Page), _textBrush);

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
        root.Children.Add(_page);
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
    }

    private void Continue()
    {
        if (_step == 0 && _settings.Language is null)
        {
            _settings.Language = UiText.Code;
            SettingsChanged?.Invoke();
        }

        foreach (var package in _panel?.Chosen ?? []) _ = InstallAsync(package);
        if (_step == _pages.Length - 1) Close();
        else GoTo(_step + 1);
    }

    private void GoTo(int step)
    {
        if (_panel is not null)
        {
            _suggested.Clear();
            _suggested.UnionWith(_panel.Chosen.Select(package => package.Code));
        }

        _step = step;
        _panel = null;
        _downloads = null;
        _greetingTimer.Stop();
        _back.Content = UiText.Get("popup.back");
        _back.Visibility = step == 0 ? Visibility.Collapsed : Visibility.Visible;
        _skip.Visibility = Visibility.Collapsed;
        _next.Content = step == _pages.Length - 1 ? UiText.Get("setup.start") : UiText.Get("setup.continue");
        _position.Text = $"{step + 1} / {_pages.Length}";
        _pages[step]();
        _page.ScrollToTop();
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
        var page = CreatePage();
        page.Children.Add(AppSymbol.Create(64, _settings.Theme));
        var available = UiText.FindAvailable();
        _greeting = CreateText(available.First(language => language.Code == UiText.Code).Hello, 56, _textBrush);
        _greeting.FontWeight = FontWeights.Light;
        _greeting.TextAlignment = TextAlignment.Center;
        _greeting.Margin = new Thickness(0, 8, 0, 20);
        // The list below says the same to a screen reader, without changing by itself.
        AutomationProperties.SetName(_greeting, AppInfo.Name);
        page.Children.Add(_greeting);
        var question = CreateText(UiText.Get("setup.language"), 15, _mutedBrush);
        question.TextAlignment = TextAlignment.Center;
        question.Margin = new Thickness(0, 0, 0, 12);
        page.Children.Add(question);
        var languages = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
        foreach (var language in available)
        {
            var card = CreateCard("Language", language.Name, CreateText(language.Name, 15, _textBrush), language.Code == UiText.Code);
            card.Checked += (_, _) => ChooseLanguage(language.Code);
            languages.Children.Add(card);
        }

        page.Children.Add(languages);
        // The greeting rests once there is a choice, or when Windows avoids animations.
        if (!_languageChosen && SystemParameters.ClientAreaAnimation) _greetingTimer.Start();
    }

    private void ChooseLanguage(string code)
    {
        _languageChosen = true;
        _settings.Language = code;
        UiText.Use(code);
        _suggested.Add(code);
        SettingsChanged?.Invoke();
        GoTo(0);
        // The arrow keys go on from the chosen language.
        ((StackPanel)_page.Content).Children.OfType<Panel>().Last().Children.OfType<RadioButton>()
            .First(card => card.IsChecked == true).Focus();
    }

    private void ShowNextGreeting()
    {
        if (_greeting is not { } greeting) return;
        var greetings = UiText.FindAvailable().Select(language => language.Hello).Append("你好").ToArray();
        var next = greetings[(Array.IndexOf(greetings, greeting.Text) + 1) % greetings.Length];
        var hide = new DoubleAnimation(0, TimeSpan.FromMilliseconds(300));
        hide.Completed += (_, _) =>
        {
            greeting.Text = next;
            greeting.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(400)));
        };
        greeting.BeginAnimation(OpacityProperty, hide);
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
                SettingsChanged?.Invoke();
            };
            scripts.Children.Add(card);
        }

        page.Children.Add(scripts);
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

        var sample = new StackPanel();
        sample.Children.Add(CreateText(UiText.Get("setup.guide.try"), 12, _mutedBrush));
        // A text box tells Windows where each character is; a label does not.
        var sentence = new TextBox
        {
            Text = _settings.PrefersTraditional ? TrySentenceTraditional : TrySentence,
            FontFamily = _settings.CreateHanziFont(),
            FontSize = 26,
            Foreground = _textBrush,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Margin = new Thickness(0, 6, 0, 0),
            IsReadOnly = true,
            IsTabStop = false,
            Style = null
        };
        AutomationProperties.SetName(sentence, UiText.Get("setup.guide.try"));
        sample.Children.Add(sentence);
        page.Children.Add(new Border
        {
            Child = sample,
            BorderBrush = _lineBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(16, 12, 16, 14),
            Margin = new Thickness(0, 22, 0, 16)
        });

        var hover = new StackPanel();
        hover.Children.Add(CreateText(UiText.Get("settings.hover"), 13.5, _textBrush));
        hover.Children.Add(CreateText(UiText.Get("settings.hover.note"), 12, _mutedBrush));
        var toggle = new CheckBox { Content = hover, IsChecked = _settings.EnableHoverLookup };
        AutomationProperties.SetName(toggle, UiText.Get("settings.hover"));
        toggle.Click += (_, _) =>
        {
            _settings.EnableHoverLookup = toggle.IsChecked == true;
            SettingsChanged?.Invoke();
        };
        page.Children.Add(toggle);
        var later = CreateText(UiText.Get("setup.later"), 12, _mutedBrush);
        later.Margin = new Thickness(0, 16, 0, 0);
        page.Children.Add(later);
        _downloads = CreateText(string.Empty, 12, _mutedBrush);
        _downloads.Margin = new Thickness(0, 6, 0, 0);
        page.Children.Add(_downloads);
        RefreshDownloads();
    }

    /// <summary>The downloads go on while the guide is read, and after closing the window.</summary>
    private void RefreshDownloads()
    {
        if (_downloads is null || _requested.Count == 0) return;
        var running = _requested.Select(_dictionaries.GetProgress).OfType<double>().ToArray();
        var failed = _requested.FirstOrDefault(package => _dictionaries.GetError(package) is not null);
        _downloads.Foreground = failed is null ? _mutedBrush : Brushes.IndianRed;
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
