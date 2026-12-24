using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using ChineseView.Settings;

namespace ChineseView.Presentation;

public enum MainSection
{
    Home,
    Words,
    Guide,
    Settings
}

/// <summary>The window of the application, with its sections. Closing it leaves the application next to the clock.</summary>
public sealed class MainWindow : Window
{
    private readonly Func<MainSection, AppPage> _createPage;
    private readonly SolidColorBrush _pageBrush = new();
    private readonly SolidColorBrush _textBrush = new();
    private readonly SolidColorBrush _mutedBrush = new();
    private readonly SolidColorBrush _lineBrush = new();
    private readonly SolidColorBrush _accentBrush = new();
    private readonly Dictionary<MainSection, RadioButton> _tabs = [];
    private readonly Border _place = new();
    private readonly Grid _root = new();
    private readonly Button _feedback;
    private readonly Button _donate;
    private AppSettings _settings;
    private Tour? _tour;
    private MainSection _tourStart;

    /// <param name="hasWords">Without its file, there is no list of words.</param>
    public MainWindow(AppSettings settings, Func<MainSection, AppPage> createPage, bool hasWords = true)
    {
        _settings = settings;
        _createPage = createPage;
        Title = AppInfo.Name;
        var area = SystemParameters.WorkArea;
        Width = Math.Min(900, area.Width - 32);
        Height = Math.Min(680, area.Height - 32);
        MinWidth = 760;
        MinHeight = 540;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13.5;
        ApplyTheme();

        var rail = new DockPanel { Width = 108, Margin = new Thickness(0, 10, 0, 12), LastChildFill = false };
        AddTab(MainSection.Home, "\uE80F", Dock.Top);
        if (hasWords) AddTab(MainSection.Words, "\uE734", Dock.Top);
        AddTab(MainSection.Guide, "\uE897", Dock.Top);
        AddTab(MainSection.Settings, "\uE713", Dock.Bottom);
        // The last one of the bottom is the highest.
        _feedback = AddPage("\uED15", AppInfo.FeedbackAddress, _mutedBrush);
        _donate = AddPage("\uEB52", AppInfo.DonationAddress, _accentBrush);
        NameTabs();
        var railBorder = new Border { BorderBrush = _lineBrush, BorderThickness = new Thickness(0, 0, 1, 0), Child = rail };
        DockPanel.SetDock(railBorder, Dock.Left);
        _root.Children.Add(new DockPanel { Children = { railBorder, _place } });
        Content = _root;

        Activated += (_, _) => GiveKeyboard();
        // Before the page that is behind the tour.
        PreviewKeyDown += (_, eventArgs) =>
        {
            if (eventArgs.Key != Key.Escape || _tour is null) return;
            eventArgs.Handled = true;
            EndTour();
        };
        // What a page does not use, such as Esc to leave a name, closes the window.
        KeyDown += (_, eventArgs) =>
        {
            if (eventArgs.Key != Key.Escape) return;
            eventArgs.Handled = true;
            Close();
        };
        // Before it is closed: the last changes of the settings may also change this window.
        Closing += (_, _) => Page?.OnLeft();

        void AddTab(MainSection section, string icon, Dock dock)
        {
            var tab = new RadioButton
            {
                Tag = icon,
                // The theme gives it 120, more than the rail has, and puts it on the left.
                MinWidth = 0,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                GroupName = "Section",
                Foreground = _mutedBrush,
                BorderBrush = _accentBrush,
                Margin = new Thickness(8, 0, 8, 4),
                Cursor = Cursors.Hand,
                Template = TabTemplate
            };
            tab.Checked += (_, _) =>
            {
                tab.Foreground = _textBrush;
                ShowPage(section);
            };
            tab.Unchecked += (_, _) => tab.Foreground = _mutedBrush;
            // Also when its page is already open. The tour ends in that page.
            if (section == MainSection.Guide) tab.Click += (_, _) => StartTour();
            DockPanel.SetDock(tab, dock);
            rail.Children.Add(tab);
            _tabs[section] = tab;
        }

        Button AddPage(string icon, string address, Brush color)
        {
            var button = new Button
            {
                Tag = icon,
                MinWidth = 0,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Foreground = color,
                Margin = new Thickness(8, 0, 8, 4),
                Cursor = Cursors.Hand,
                Template = ActionTemplate
            };
            button.Click += (_, _) => PageRequested?.Invoke(address);
            DockPanel.SetDock(button, Dock.Bottom);
            rail.Children.Add(button);
            return button;
        }
    }

    /// <summary>Raised when the user goes to another section.</summary>
    public event Action? SectionChanged;

    /// <summary>Raised with the address of a page for the browser.</summary>
    public event Action<string>? PageRequested;

    public MainSection Section { get; private set; }

    public AppPage? Page { get; private set; }

    /// <summary>Shows the window with a section, or with the one that it already has.</summary>
    public void Open(MainSection? section = null)
    {
        if (section is not null) CloseTour();
        if (section is null && Page is null) section = MainSection.Home;
        if (section is { } chosen && _tabs.TryGetValue(chosen, out var tab)) tab.IsChecked = true;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Show();
        if (ShowActivated) Activate();
        if (IsActive) GiveKeyboard();
    }

    /// <summary>Explains the window on itself, one place at a time. Leaving it early keeps the section where it started.</summary>
    public void StartTour()
    {
        CloseTour();
        _tourStart = Section;
        var stops = new List<TourStop>
        {
            new(UiText.Get("tour.power"), UiText.Get("tour.power.note"), () => Find(MainSection.Home, TourSpot.Power)),
            new(UiText.Get("tour.ways"), UiText.Get("tour.ways.note"), () => Find(MainSection.Home, TourSpot.Ways)),
            new(UiText.Get("search.title"), UiText.Get("search.start"), () => Find(MainSection.Home, TourSpot.Search))
        };
        if (_tabs.TryGetValue(MainSection.Words, out var words))
        {
            stops.Add(new(UiText.Get("guide.save"), UiText.Get("guide.save.note"), () => Find(MainSection.Home, TourSpot.Saved)));
            stops.Add(new(UiText.Get("guide.anki"), UiText.Get("guide.anki.note"), () =>
            {
                Go(MainSection.Words);
                return words;
            }, Reach: 3));
        }

        stops.Add(new(UiText.Get("tour.settings"), UiText.Get("tour.settings.note"), () => _tabs[MainSection.Settings], Reach: 3));
        stops.Add(new(UiText.Get("tour.try"), UiText.Get("tour.try.note"), () => Find(MainSection.Guide, TourSpot.Sample), CanTry: true));
        _tour = new Tour(stops, _settings);
        _tour.Finished += EndTour;
        _root.Children.Add(_tour);
        _root.UpdateLayout();
        _tour.Start();

        FrameworkElement? Find(MainSection section, TourSpot spot)
        {
            Go(section);
            return Page?.FindSpot(spot);
        }
    }

    private void Go(MainSection section)
    {
        // The tour needs everything in its place.
        if (Section != section) Motion.Hold(() => _tabs[section].IsChecked = true);
    }

    private void EndTour()
    {
        CloseTour();
        // The last place is in the guide, which stays open.
        if (Section != MainSection.Guide) Go(_tourStart);
    }

    private void CloseTour()
    {
        if (_tour is not { } tour) return;
        _tour = null;
        _root.Children.Remove(tour);
        if (IsActive) GiveKeyboard();
    }

    private void GiveKeyboard()
    {
        if (_tour is not null) _tour.TakeKeyboard();
        else Page?.OnWindowActivated();
    }

    /// <summary>The language or the colors changed. The page that changes them already knows.</summary>
    public void UseSettings(AppSettings settings)
    {
        _settings = settings;
        ApplyTheme();
        NameTabs();
    }

    /// <summary>A contrast theme of Windows was turned on or off.</summary>
    public void RefreshTheme()
    {
        ApplyTheme();
        CloseTour();
        if (Page?.RefreshTheme() == false) ShowPage(Section);
    }

    private void ShowPage(MainSection section)
    {
        Page?.OnLeft();
        Section = section;
        _place.Child = Page = _createPage(section);
        Motion.Appear(Page);
        if (IsActive && _tour is null) Page.OnWindowActivated();
        SectionChanged?.Invoke();
    }

    private void NameTabs()
    {
        foreach (var (section, tab) in _tabs)
        {
            tab.Content = UiText.Get(section switch
            {
                MainSection.Home => "main.home",
                MainSection.Words => "main.words",
                MainSection.Guide => "main.guide",
                _ => "common.settings"
            });
            AutomationProperties.SetName(tab, (string)tab.Content);
        }

        foreach (var (button, name, note) in new[]
                 {
                     (_feedback, UiText.Get("main.feedback"), UiText.Get("settings.feedback")),
                     (_donate, UiText.Get("main.donate"), UiText.Get("settings.donate"))
                 })
        {
            button.Content = name;
            FlatControls.Describe(button, name, note);
        }
    }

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

    private static readonly ControlTemplate TabTemplate = CreateTemplate("RadioButton", """
            <Trigger Property="IsChecked" Value="True">
              <Setter TargetName="Fill" Property="Opacity" Value="0.08" />
              <Setter TargetName="Mark" Property="Visibility" Value="Visible" />
            </Trigger>
        """);

    private static readonly ControlTemplate ActionTemplate = CreateTemplate("Button", """
            <Trigger Property="IsPressed" Value="True"><Setter TargetName="Fill" Property="Opacity" Value="0.16" /></Trigger>
        """);

    /// <summary>An icon over its name.</summary>
    private static ControlTemplate CreateTemplate(string control, string trigger) => (ControlTemplate)XamlReader.Parse($$"""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="{{control}}">
          <Grid Background="Transparent">
            <Border x:Name="Fill" CornerRadius="7" Background="{TemplateBinding Foreground}" Opacity="0" />
            <Border x:Name="Mark" Width="3" Height="18" CornerRadius="1.5" HorizontalAlignment="Left"
                    Background="{TemplateBinding BorderBrush}" Visibility="Hidden" />
            <StackPanel Margin="2,9,2,8">
              <TextBlock Text="{TemplateBinding Tag}" FontFamily="Segoe Fluent Icons, Segoe MDL2 Assets" FontSize="19"
                         HorizontalAlignment="Center" Margin="0,0,0,5" />
              <TextBlock Text="{TemplateBinding Content}" FontSize="11.5" TextAlignment="Center" TextTrimming="CharacterEllipsis" />
            </StackPanel>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Fill" Property="Opacity" Value="0.05" /></Trigger>
            <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Fill" Property="Opacity" Value="0.12" /></Trigger>
            {{trigger}}
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """);
}
