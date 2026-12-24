using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using ChineseView.Settings;

namespace ChineseView.Presentation;

/// <summary>One of the places that the tour explains.</summary>
/// <param name="Find">Goes to the section of the place, and returns it.</param>
/// <param name="CanTry">The place answers to the cursor while it is explained.</param>
/// <param name="Reach">How far around the place the light goes.</param>
internal sealed record TourStop(string Title, string Note, Func<FrameworkElement?> Find, bool CanTry = false, double Reach = 10);

/// <summary>Darkens a window except for one place at a time, and says what it is for.</summary>
internal sealed class Tour : Canvas
{
    private const double Gap = 16;
    private readonly IReadOnlyList<TourStop> _stops;
    private readonly RectangleGeometry _all = new();
    private readonly RectangleGeometry _spot = new() { RadiusX = 14, RadiusY = 14 };
    private readonly Path _ring;
    private readonly Border _cover = new() { Background = Brushes.Transparent };
    private readonly Border _card;
    private readonly TextBlock _position;
    private readonly TextBlock _title;
    private readonly TextBlock _note;
    private readonly Button _skip;
    private readonly Button _back;
    private readonly Button _next = new() { IsDefault = true, MinWidth = 84, Padding = new Thickness(12, 5, 12, 5) };
    private FrameworkElement? _target;
    private Rect _bounds = Rect.Empty;
    private int _index;
    private bool _isMoving;

    public Tour(IReadOnlyList<TourStop> stops, AppSettings settings)
    {
        _stops = stops;
        var palette = PopupPalette.For(settings.Theme);
        var text = new SolidColorBrush(palette.Text);
        var muted = new SolidColorBrush(palette.Muted);
        var accent = new SolidColorBrush(PopupPalette.GetAccent(settings));
        var shade = new Path
        {
            Data = new CombinedGeometry(GeometryCombineMode.Exclude, _all, _spot),
            Fill = new SolidColorBrush(Color.FromArgb(palette.IsDark ? (byte)190 : (byte)175, 20, 12, 8))
        };
        _ring = new Path { Data = _spot, Stroke = accent, StrokeThickness = 2, IsHitTestVisible = false };

        _position = CreateText(12, accent);
        _title = CreateText(17, text);
        _title.FontWeight = FontWeights.SemiBold;
        _title.Margin = new Thickness(0, 2, 0, 4);
        _note = CreateText(13.5, text);
        _skip = CreateQuietButton(UiText.Get("tour.skip"));
        _skip.Margin = new Thickness(-10, 0, 0, 0);
        _skip.Click += (_, _) => Finished?.Invoke();
        _back = CreateQuietButton(UiText.Get("popup.back"));
        _back.Margin = new Thickness(0, 0, 6, 0);
        _back.Click += (_, _) => Show(_index - 1);
        _next.SetResourceReference(StyleProperty, "AccentButtonStyle");
        _next.Click += (_, _) =>
        {
            if (_index == _stops.Count - 1) Finished?.Invoke();
            else Show(_index + 1);
        };
        var forward = new StackPanel { Orientation = Orientation.Horizontal, Children = { _back, _next } };
        DockPanel.SetDock(forward, Dock.Right);
        _card = new Border
        {
            Width = 336,
            Padding = new Thickness(20, 16, 16, 14),
            CornerRadius = new CornerRadius(14),
            Background = new SolidColorBrush(palette.Background),
            BorderBrush = new SolidColorBrush(palette.Line),
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Children =
                {
                    _position, _title, _note,
                    new DockPanel { LastChildFill = false, Margin = new Thickness(0, 16, 0, 0), Children = { forward, _skip } }
                }
            }
        };
        foreach (UIElement part in new UIElement[] { shade, _cover, _ring, _card }) Children.Add(part);
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);
        // The place moves with the size of the window, and when its page has something else to show.
        LayoutUpdated += OnLayoutUpdated;

        static TextBlock CreateText(double size, Brush brush) => new() { FontSize = size, Foreground = brush, TextWrapping = TextWrapping.Wrap };

        Button CreateQuietButton(string name)
        {
            var button = FlatControls.CreateButton(name);
            button.Padding = new Thickness(10, 5, 10, 5);
            button.Foreground = muted;
            button.Focusable = true;
            return button;
        }
    }

    /// <summary>The user reached the end, or does not want to see the rest.</summary>
    public event Action? Finished;

    public void Start()
    {
        Motion.Fade(this, 0, 1, 260);
        Show(0);
    }

    public void TakeKeyboard()
    {
        if (!IsKeyboardFocusWithin) _next.Focus();
    }

    private void Show(int index)
    {
        var isFirst = _target is null;
        _index = index;
        var stop = _stops[index];
        _isMoving = true;
        _target = stop.Find();
        _position.Text = $"{index + 1} / {_stops.Count}";
        _title.Text = stop.Title;
        _note.Text = stop.Note.Replace(" + ", "\u00A0+\u00A0");
        var isLast = index == _stops.Count - 1;
        _next.Content = UiText.Get(isLast ? "tour.done" : "tour.next");
        _skip.Visibility = isLast ? Visibility.Hidden : Visibility.Visible;
        _back.Visibility = index == 0 ? Visibility.Collapsed : Visibility.Visible;
        _cover.Visibility = stop.CanTry ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetHelpText(_next, $"{stop.Title}. {stop.Note}");
        _target?.BringIntoView();
        (Parent as UIElement)?.UpdateLayout();
        _isMoving = false;
        Place(FindBounds(), moves: !isFirst);
        Motion.Appear(_card, rise: 14, delay: isFirst ? 120 : 90);
        TakeKeyboard();
    }

    private void OnLayoutUpdated(object? sender, EventArgs eventArgs)
    {
        if (_isMoving || !IsVisible) return;
        var bounds = FindBounds();
        if (bounds != _bounds || _all.Rect.Size != RenderSize) Place(bounds, moves: false);
    }

    private Rect FindBounds()
    {
        // Without its place, such as an empty page, the text goes in the middle.
        if (_target is not { IsVisible: true } || !IsVisible || PresentationSource.FromVisual(_target) is null) return Rect.Empty;
        var bounds = _target.TransformToVisual(this).TransformBounds(new Rect(_target.RenderSize));
        bounds.Inflate(_stops[_index].Reach, _stops[_index].Reach);
        bounds.Intersect(new Rect(RenderSize));
        return bounds;
    }

    private void Place(Rect bounds, bool moves)
    {
        var previous = _bounds;
        _bounds = bounds;
        _all.Rect = new Rect(RenderSize);
        _ring.Visibility = bounds.IsEmpty ? Visibility.Collapsed : Visibility.Visible;
        _spot.BeginAnimation(RectangleGeometry.RectProperty, null);
        _spot.Rect = bounds;
        if (moves && Motion.IsOn && !previous.IsEmpty && !bounds.IsEmpty)
        {
            _spot.BeginAnimation(RectangleGeometry.RectProperty, new RectAnimation(previous, bounds, Motion.Last(380))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }, FillBehavior = FillBehavior.Stop
            });
        }

        if (!bounds.IsEmpty)
        {
            SetLeft(_cover, bounds.Left);
            SetTop(_cover, bounds.Top);
            (_cover.Width, _cover.Height) = (bounds.Width, bounds.Height);
        }

        _card.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var place = FindPlace(bounds, _card.DesiredSize);
        SetLeft(_card, place.X);
        SetTop(_card, place.Y);
    }

    /// <summary>Beside the place if there is room, then below or above it, and at last in a corner.</summary>
    private Point FindPlace(Rect bounds, Size card)
    {
        double Keep(double start, double size, double total) => Math.Clamp(start, Gap, Math.Max(Gap, total - size - Gap));
        if (bounds.IsEmpty) return new Point(Keep((ActualWidth - card.Width) / 2, card.Width, ActualWidth), Keep((ActualHeight - card.Height) / 2, card.Height, ActualHeight));
        var x = Keep(bounds.Left + (bounds.Width - card.Width) / 2, card.Width, ActualWidth);
        var y = Keep(bounds.Top + (bounds.Height - card.Height) / 2, card.Height, ActualHeight);
        if (bounds.Right + card.Width + 2 * Gap <= ActualWidth) return new Point(bounds.Right + Gap, y);
        if (bounds.Left - card.Width - 2 * Gap >= 0) return new Point(bounds.Left - Gap - card.Width, y);
        if (bounds.Bottom + card.Height + 2 * Gap <= ActualHeight) return new Point(x, bounds.Bottom + Gap);
        if (bounds.Top - card.Height - 2 * Gap >= 0) return new Point(x, bounds.Top - Gap - card.Height);
        return new Point(Keep(ActualWidth, card.Width, ActualWidth), Keep(ActualHeight, card.Height, ActualHeight));
    }
}
