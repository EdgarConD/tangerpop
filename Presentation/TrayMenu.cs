using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using ChineseView.Platform;
using ChineseView.Settings;

namespace ChineseView.Presentation;

/// <summary>The menu of the icon next to the clock: what is used most, with the look of the rest of the application.</summary>
public sealed class TrayMenu : ContextMenu
{
    private const int WindowActivated = 0x0006;
    private readonly Brush _text;
    private readonly Brush _muted;
    private readonly Brush _accent;

    public TrayMenu(AppSettings settings, bool isPaused)
    {
        var palette = PopupPalette.For(settings.Theme);
        _text = new SolidColorBrush(palette.Text);
        _muted = new SolidColorBrush(palette.Muted);
        _accent = new SolidColorBrush(PopupPalette.GetAccent(settings));
        Background = new SolidColorBrush(palette.Background);
        BorderBrush = new SolidColorBrush(palette.Line);
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13.5;
        Placement = PlacementMode.MousePoint;
        Template = (ControlTemplate)Templates["Menu"];

        var open = Add(UiText.Get("tray.open"), AppSymbol.Create(18, settings.Theme), () => OpenRequested?.Invoke());
        open.FontWeight = FontWeights.SemiBold;
        AddLine();
        var hover = CreateSwitch(UiText.Get("settings.hover"), "\uE962", settings.EnableHoverLookup, isOn => HoverChanged?.Invoke(isOn));
        var liveText = CreateSwitch(UiText.Get("settings.liveText"), "\uE7E6", settings.EnableLiveText, isOn => LiveTextChanged?.Invoke(isOn));
        // While it is paused, the others do nothing.
        void ShowPause(bool paused) => hover.IsEnabled = liveText.IsEnabled = !paused;
        ShowPause(isPaused);
        Items.Add(CreateSwitch(UiText.Get("tray.pause"), "\uE769", isPaused, paused =>
        {
            ShowPause(paused);
            PauseChanged?.Invoke(paused);
        }));
        Items.Add(liveText);
        Items.Add(hover);
        AddLine();
        var shortcuts = settings.GetShortcuts();
        Add(UiText.Get("common.settings"), CreateIcon("\uE713"), () => SettingsRequested?.Invoke());
        Add(UiText.Get("common.exit"), CreateIcon("\uE711"), () => ExitRequested?.Invoke())
            .InputGestureText = $"{shortcuts[HotKeyCommand.Exit]}";
        Opened += (_, _) => TakeForeground();
    }

    public event Action? OpenRequested;

    public event Action<bool>? PauseChanged;

    public event Action<bool>? LiveTextChanged;

    public event Action<bool>? HoverChanged;

    public event Action? SettingsRequested;

    public event Action? ExitRequested;

    private MenuItem Add(string title, UIElement icon, Action action)
    {
        var item = Create(title, icon, "Item");
        item.Click += (_, _) => action();
        Items.Add(item);
        return item;
    }

    /// <summary>It stays open, so that the new state can be seen.</summary>
    private MenuItem CreateSwitch(string title, string icon, bool isOn, Action<bool> changed)
    {
        var item = Create(title, CreateIcon(icon), "Switch");
        item.IsCheckable = true;
        item.IsChecked = isOn;
        item.StaysOpenOnClick = true;
        item.Click += (_, _) => changed(item.IsChecked);
        item.Checked += (_, _) => Slide(-16);
        item.Unchecked += (_, _) => Slide(16);
        return item;

        void Slide(double distance)
        {
            if (item.IsVisible && Motion.FindPart<UIElement>(item, "Knob") is { } knob) Motion.SlideFrom(knob, distance);
        }
    }

    private MenuItem Create(string title, UIElement icon, string template)
    {
        var item = new MenuItem
        {
            Header = title,
            Icon = icon,
            Foreground = _text,
            BorderBrush = _accent,
            // Of what is over the accent.
            Background = Background,
            Tag = _muted,
            Cursor = Cursors.Hand,
            Template = (ControlTemplate)Templates[template]
        };
        AutomationProperties.SetName(item, title);
        return item;
    }

    private TextBlock CreateIcon(string icon) => new()
    {
        Text = icon, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 16, Foreground = _muted,
        FontWeight = FontWeights.Normal, HorizontalAlignment = HorizontalAlignment.Center
    };

    private void AddLine() => Items.Add(new Separator { Background = BorderBrush, Template = (ControlTemplate)Templates["Line"] });

    /// <summary>Windows only tells a menu that the user clicked somewhere else if its window is the active one.</summary>
    private void TakeForeground()
    {
        if (PresentationSource.FromVisual(this) is not HwndSource source) return;
        source.AddHook((IntPtr _, int message, IntPtr parameter, IntPtr _, ref bool _) =>
        {
            if (message == WindowActivated && ((long)parameter & 0xFFFF) == 0) IsOpen = false;
            return IntPtr.Zero;
        });
        _ = NativeMethods.SetForegroundWindow(source.Handle);
    }

    private static readonly ResourceDictionary Templates = (ResourceDictionary)XamlReader.Parse("""
        <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <ControlTemplate x:Key="Menu" TargetType="ContextMenu">
            <Grid Margin="12" MinWidth="296">
              <Border CornerRadius="12" Background="{TemplateBinding Background}">
                <Border.Effect><DropShadowEffect BlurRadius="14" ShadowDepth="2" Opacity="0.3" /></Border.Effect>
              </Border>
              <Border CornerRadius="12" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}"
                      BorderThickness="1" Padding="6">
                <ItemsPresenter KeyboardNavigation.DirectionalNavigation="Cycle" />
              </Border>
            </Grid>
          </ControlTemplate>
          <ControlTemplate x:Key="Line" TargetType="Separator">
            <Border Height="1" Margin="10,5,10,5" Background="{TemplateBinding Background}" />
          </ControlTemplate>
          <ControlTemplate x:Key="Item" TargetType="MenuItem">
            <Grid x:Name="Row" Background="Transparent" MinHeight="38">
              <Grid.ColumnDefinitions>
                <ColumnDefinition Width="42" /><ColumnDefinition /><ColumnDefinition Width="Auto" />
              </Grid.ColumnDefinitions>
              <Border x:Name="Fill" Grid.ColumnSpan="3" CornerRadius="7" Background="{TemplateBinding Foreground}" Opacity="0" />
              <ContentPresenter ContentSource="Icon" HorizontalAlignment="Center" VerticalAlignment="Center" />
              <ContentPresenter Grid.Column="1" ContentSource="Header" VerticalAlignment="Center" />
              <TextBlock Grid.Column="2" Text="{TemplateBinding InputGestureText}" Foreground="{TemplateBinding Tag}" FontSize="12"
                         Margin="24,0,12,0" VerticalAlignment="Center" />
            </Grid>
            <ControlTemplate.Triggers>
              <Trigger Property="IsHighlighted" Value="True"><Setter TargetName="Fill" Property="Opacity" Value="0.08" /></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
          <ControlTemplate x:Key="Switch" TargetType="MenuItem">
            <Grid x:Name="Row" Background="Transparent" MinHeight="38">
              <Grid.ColumnDefinitions>
                <ColumnDefinition Width="42" /><ColumnDefinition /><ColumnDefinition Width="Auto" />
              </Grid.ColumnDefinitions>
              <Border x:Name="Fill" Grid.ColumnSpan="3" CornerRadius="7" Background="{TemplateBinding Foreground}" Opacity="0" />
              <ContentPresenter ContentSource="Icon" HorizontalAlignment="Center" VerticalAlignment="Center" />
              <ContentPresenter Grid.Column="1" ContentSource="Header" VerticalAlignment="Center" />
              <Grid Grid.Column="2" Width="36" Height="18" Margin="24,0,12,0" VerticalAlignment="Center">
                <Border x:Name="Track" CornerRadius="9" BorderThickness="1" BorderBrush="{TemplateBinding Tag}" Background="Transparent" />
                <Ellipse x:Name="Knob" Width="10" Height="10" Margin="4,0,4,0" HorizontalAlignment="Left" Fill="{TemplateBinding Tag}" />
              </Grid>
            </Grid>
            <ControlTemplate.Triggers>
              <Trigger Property="IsChecked" Value="True">
                <Setter TargetName="Track" Property="Background" Value="{Binding BorderBrush, RelativeSource={RelativeSource TemplatedParent}}" />
                <Setter TargetName="Track" Property="BorderBrush" Value="{Binding BorderBrush, RelativeSource={RelativeSource TemplatedParent}}" />
                <Setter TargetName="Knob" Property="HorizontalAlignment" Value="Right" />
                <Setter TargetName="Knob" Property="Fill" Value="{Binding Background, RelativeSource={RelativeSource TemplatedParent}}" />
              </Trigger>
              <Trigger Property="IsHighlighted" Value="True"><Setter TargetName="Fill" Property="Opacity" Value="0.08" /></Trigger>
              <Trigger Property="IsEnabled" Value="False"><Setter TargetName="Row" Property="Opacity" Value="0.4" /></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </ResourceDictionary>
        """);
}
