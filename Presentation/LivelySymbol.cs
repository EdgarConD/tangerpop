using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using ChineseView.Settings;

namespace ChineseView.Presentation;

/// <summary>The symbol of the application for the welcome: its segments arrive one by one, and its cursor clicks on them.</summary>
internal sealed class LivelySymbol : Viewbox
{
    // Where each segment points to, in the order of the symbol. The cursor has the place at 60 degrees.
    private static readonly int[] Angles = [-60, 0, 120, 180, 240];
    private const double Middle = 27;
    private const int Turn = 70;
    private readonly List<(ScaleTransform Size, TranslateTransform Place, Path Shape, int Angle)> _segments = [];
    private readonly TranslateTransform _cursorPlace = new();
    // Around its tip, which is what touches the segments.
    private readonly ScaleTransform _cursorSize = new(1, 1, 31, 35);
    private readonly Path _cursor;
    private readonly ScaleTransform _waveSize = new(1, 1, Middle, Middle);
    private readonly Ellipse _wave;

    public LivelySymbol(double size, AppTheme theme)
    {
        var (color, cursorColor) = AppSymbol.GetBrushes(theme);
        Width = Height = size;
        IsHitTestVisible = false;
        _wave = new Ellipse
        {
            Width = Middle * 2, Height = Middle * 2, Stroke = color, StrokeThickness = 1.4, Opacity = 0, RenderTransform = _waveSize
        };
        var canvas = new Canvas { Width = 54, Height = 64, Children = { _wave } };
        foreach (var (shape, angle) in AppSymbol.Segments.Zip(Angles))
        {
            var (scale, place) = (new ScaleTransform(1, 1, Middle, Middle), new TranslateTransform());
            var segment = AppSymbol.CreateShape(shape, color);
            segment.RenderTransform = new TransformGroup { Children = { scale, place } };
            canvas.Children.Add(segment);
            _segments.Add((scale, place, segment, angle));
        }

        _cursor = AppSymbol.CreateShape(AppSymbol.Cursor, cursorColor);
        _cursor.RenderTransform = new TransformGroup { Children = { _cursorSize, _cursorPlace } };
        canvas.Children.Add(_cursor);
        Child = canvas;
    }

    /// <summary>When the first click of <see cref="Arrive"/> touches the symbol, in milliseconds.</summary>
    public const int FirstClick = 1000;

    public void Arrive()
    {
        // Clockwise, from the place of the cursor.
        foreach (var (scale, _, shape, angle) in _segments)
        {
            var delay = (angle + 360 - 60) % 360 / 60 * Turn;
            foreach (var property in new[] { ScaleTransform.ScaleXProperty, ScaleTransform.ScaleYProperty })
                Motion.Play(scale, property, Motion.Bounce, (0, 0), (delay, 0), (delay + 420, 1));
            Motion.Play(shape, OpacityProperty, null, (0, 0), (delay, 0), (delay + 160, 1));
        }

        Motion.Play(_cursorPlace, TranslateTransform.XProperty, null, (0, 30), (460, 30), (FirstClick - 60, 0));
        Motion.Play(_cursorPlace, TranslateTransform.YProperty, null, (0, 26), (460, 26), (FirstClick - 60, 0));
        Motion.Play(_cursor, OpacityProperty, null, (0, 0), (460, 0), (640, 1));
        Click(FirstClick - 90);
    }

    /// <summary>The cursor presses, the segments open for a moment and a wave leaves them.</summary>
    public void Click(int delay = 0)
    {
        var pressed = delay + 90;
        foreach (var property in new[] { ScaleTransform.ScaleXProperty, ScaleTransform.ScaleYProperty })
        {
            Motion.Play(_cursorSize, property, null, (0, 1), (delay, 1), (pressed, 0.78), (pressed + 220, 1));
            Motion.Play(_waveSize, property, null, (0, 0.95), (pressed, 0.95), (pressed + 620, 1.5));
        }

        Motion.Play(_wave, OpacityProperty, null, (0, 0), (pressed, 0), (pressed + 40, 0.7), (pressed + 620, 0));
        foreach (var (_, place, _, angle) in _segments)
        {
            var (sine, cosine) = Math.SinCos(angle * Math.PI / 180);
            Motion.Play(place, TranslateTransform.XProperty, null, (0, 0), (pressed, 0), (pressed + 110, 3.4 * cosine), (pressed + 420, 0));
            Motion.Play(place, TranslateTransform.YProperty, null, (0, 0), (pressed, 0), (pressed + 110, 3.4 * sine), (pressed + 420, 0));
        }
    }
}
