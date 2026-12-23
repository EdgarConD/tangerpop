using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ChineseView.Settings;

namespace ChineseView.Presentation;

/// <summary>
/// Says that the application is running, next to the clock, and leaves by itself. Windows
/// may silence its own notifications, and this one has to be seen every time.
/// </summary>
public sealed class StartNotice : Window
{
    private const double Gap = 8;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(7) };

    public event Action? WordsRequested;
    public event Action? SettingsRequested;

    public StartNotice(AppSettings settings, bool isPaused = false)
    {
        var palette = PopupPalette.For(settings.Theme);
        var text = new SolidColorBrush(palette.Text);
        var muted = new SolidColorBrush(palette.Muted);
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Width = 360;
        SizeToContent = SizeToContent.Height;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13.5;
        Title = AppInfo.Name;

        var title = new TextBlock
        {
            Text = UiText.Get(isPaused ? "status.paused" : "start.title"),
            FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = text, TextWrapping = TextWrapping.Wrap
        };
        var close = FlatControls.CreateIconButton("\uE711");
        close.FontSize = 11;
        close.Foreground = muted;
        close.Margin = new Thickness(8, -4, -8, 0);
        close.VerticalAlignment = VerticalAlignment.Top;
        FlatControls.Describe(close, UiText.Get("start.close"), UiText.Get("start.close"));
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Right);
        var header = new DockPanel();
        header.Children.Add(close);
        // The same symbol as the icon by the clock, so that it can be found there.
        var symbol = AppSymbol.Create(20, settings.Theme);
        symbol.Margin = new Thickness(0, 0, 8, 0);
        DockPanel.SetDock(symbol, Dock.Left);
        header.Children.Add(symbol);
        header.Children.Add(title);
        var note = new TextBlock
        {
            // A shortcut is read better in a single line.
            Text = UiText.Get(isPaused ? "status.paused.note" : settings.EnableHoverLookup ? "start.hover" : "start.shortcut")
                .Replace(" + ", "\u00A0+\u00A0"),
            Foreground = muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0)
        };
        var actions = new WrapPanel { Margin = new Thickness(-8, 8, 0, -4) };
        foreach (var (label, action) in new (string, Action)[]
                 {
                     (UiText.Get("words.title"), () => WordsRequested?.Invoke()),
                     (UiText.Get("common.settings"), () => SettingsRequested?.Invoke())
                 })
        {
            var button = FlatControls.CreateButton(label);
            button.Foreground = new SolidColorBrush(PopupPalette.GetAccent(settings));
            button.Click += (_, _) =>
            {
                Close();
                action();
            };
            actions.Children.Add(button);
        }

        var content = new StackPanel();
        content.Children.Add(header);
        content.Children.Add(note);
        content.Children.Add(actions);
        Content = new Border
        {
            Margin = new Thickness(10),
            Padding = new Thickness(18, 14, 18, 12),
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(palette.Line),
            Background = new SolidColorBrush(palette.Background),
            Child = content,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 14, ShadowDepth = 2, Opacity = 0.3 }
        };
        AutomationProperties.SetName(this, $"{title.Text}. {note.Text}");

        _timer.Tick += (_, _) => Leave();
        MouseEnter += (_, _) => _timer.Stop();
        MouseLeave += (_, _) => _timer.Start();
        Closed += (_, _) => _timer.Stop();
        Loaded += (_, _) =>
        {
            var area = SystemParameters.WorkArea;
            Left = area.Right - ActualWidth - Gap;
            Top = area.Bottom - ActualHeight - Gap;
            _timer.Start();
            if (SystemParameters.ClientAreaAnimation)
                BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(250)));
        };
    }

    private void Leave()
    {
        _timer.Stop();
        if (!SystemParameters.ClientAreaAnimation)
        {
            Close();
            return;
        }

        var hide = new DoubleAnimation(0, TimeSpan.FromMilliseconds(250));
        hide.Completed += (_, _) =>
        {
            // The cursor arrived at the last moment.
            if (IsMouseOver) BeginAnimation(OpacityProperty, null);
            else Close();
        };
        BeginAnimation(OpacityProperty, hide);
    }
}
