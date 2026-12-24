using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ChineseView.Models;
using ChineseView.Settings;

namespace ChineseView.Presentation;

/// <summary>What the application does and how, with a sentence to try it.</summary>
public sealed class GuidePage : AppPage
{
    private readonly TrySample _sample;

    public GuidePage(AppSettings settings, bool hasWords = true)
    {
        var palette = PopupPalette.For(settings.Theme);
        var text = new SolidColorBrush(palette.Text);
        var muted = new SolidColorBrush(palette.Muted);
        var accent = new SolidColorBrush(PopupPalette.GetAccent(settings));
        Foreground = text;
        _sample = new TrySample(settings, text, muted, new SolidColorBrush(palette.Line), accent, new SolidColorBrush(palette.Page))
        {
            Margin = new Thickness(0, 20, 0, 0)
        };
        _sample.HoverChanged += isOn => HoverChanged?.Invoke(isOn);
        var shortcuts = settings.GetShortcuts();
        var steps = new StackPanel { MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(40, 26, 40, 28) };
        var tour = CreateLink(UiText.Get("tour.start"), () => TourRequested?.Invoke());
        tour.Margin = new Thickness(0, 0, -8, 0);
        DockPanel.SetDock(tour, Dock.Right);
        steps.Children.Add(new DockPanel
        {
            Children = { tour, new TextBlock { Text = UiText.Get("setup.guide"), FontSize = 24, FontWeight = FontWeights.SemiBold } }
        });
        Add("\uE721", UiText.Get("guide.lookup"), UiText.Get("setup.guide.lookup"), HotKeyCommand.Analyze, _sample);
        Add("\uE7E6", UiText.Get("guide.marks"), UiText.Get("guide.marks.note"));
        Add("\uE8B9", UiText.Get("guide.image"), UiText.Get("setup.guide.image"), HotKeyCommand.SelectImage);
        if (hasWords)
        {
            Add("\uE734", UiText.Get("guide.save"), UiText.Get("guide.save.note"),
                extra: CreateLink(UiText.Get("guide.save.open"), () => WordsRequested?.Invoke()));
            Add("\uE7BE", UiText.Get("guide.anki"), UiText.Get("guide.anki.note"));
        }

        Add("\uE769", UiText.Get("guide.pause"), UiText.Get("guide.pause.note"), HotKeyCommand.Exit);
        Content = new ScrollViewer
        {
            Focusable = false,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = steps
        };

        void Add(string icon, string title, string note, HotKeyCommand? command = null, FrameworkElement? extra = null)
        {
            var step = new Grid { Margin = new Thickness(0, 24, 0, 0) };
            step.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
            step.ColumnDefinitions.Add(new ColumnDefinition());
            step.Children.Add(new TextBlock
            {
                Text = icon, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 19, Foreground = accent,
                Margin = new Thickness(0, 1, 0, 0)
            });
            var heading = new DockPanel();
            if (command is { } used)
            {
                var keys = new TextBlock { Text = $"{shortcuts[used]}", Foreground = accent, FontWeight = FontWeights.SemiBold, Margin = new Thickness(16, 0, 0, 0) };
                DockPanel.SetDock(keys, Dock.Right);
                heading.Children.Add(keys);
            }

            heading.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            var content = new StackPanel
            {
                Children = { heading, new TextBlock { Text = note, Foreground = muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) } }
            };
            if (extra is not null) content.Children.Add(extra);
            Grid.SetColumn(content, 1);
            step.Children.Add(content);
            steps.Children.Add(step);
            Motion.Appear(step, delay: 40 * steps.Children.Count);
        }

        Button CreateLink(string title, Action action)
        {
            var link = FlatControls.CreateButton(title);
            link.Foreground = accent;
            link.Focusable = true;
            link.HorizontalAlignment = HorizontalAlignment.Left;
            link.Margin = new Thickness(-8, 2, 0, 0);
            link.Click += (_, _) => action();
            return link;
        }
    }

    public event Action<bool>? HoverChanged;

    public event Action? WordsRequested;

    /// <summary>Raised to see the same on the window itself.</summary>
    public event Action? TourRequested;

    public override FrameworkElement? FindSpot(TourSpot spot) => spot == TourSpot.Sample ? _sample : null;

    /// <summary>The sentence to try answers to the cursor, unlike the rest of the windows of the application.</summary>
    public bool IsOverSample(ScreenPoint point) => _sample.Contains(point);
}
