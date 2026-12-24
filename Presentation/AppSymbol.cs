using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using ChineseView.Settings;

namespace ChineseView.Presentation;

/// <summary>The symbol of the application: five segments, and a cursor in the place of the sixth.</summary>
internal static class AppSymbol
{
    public static readonly string[] Segments =
    [
        "M28.60 18.69L28.60 4.71A3.2 3.2 0 0 1 32.47 1.58A26 26 0 0 1 46.28 9.55A3.2 3.2 0 0 1 45.50 14.47L33.40 21.46A3.2 3.2 0 0 1 28.60 18.69Z",
        "M35.00 24.23L47.10 17.24A3.2 3.2 0 0 1 51.75 19.03A26 26 0 0 1 51.75 34.97A3.2 3.2 0 0 1 47.10 36.76L35.00 29.77A3.2 3.2 0 0 1 35.00 24.23Z",
        "M25.40 35.31L25.40 49.29A3.2 3.2 0 0 1 21.53 52.42A26 26 0 0 1 7.72 44.45A3.2 3.2 0 0 1 8.50 39.53L20.60 32.54A3.2 3.2 0 0 1 25.40 35.31Z",
        "M19.00 29.77L6.90 36.76A3.2 3.2 0 0 1 2.25 34.97A26 26 0 0 1 2.25 19.03A3.2 3.2 0 0 1 6.90 17.24L19.00 24.23A3.2 3.2 0 0 1 19.00 29.77Z",
        "M20.60 21.46L8.50 14.47A3.2 3.2 0 0 1 7.72 9.55A26 26 0 0 1 21.53 1.58A3.2 3.2 0 0 1 25.40 4.71L25.40 18.69A3.2 3.2 0 0 1 20.60 21.46Z"
    ];

    public const string Cursor = "M30.20 36.66A2.40 2.40 0 0 1 33.80 34.58L50.12 44.00A1.46 1.46 0 0 1 49.46 46.72L45.63 46.89A0.96 0.96 0 0 0 44.84 48.33L50.25 57.70A1.92 1.92 0 0 1 49.54 60.32L44.62 63.16A1.92 1.92 0 0 1 42.00 62.46L36.59 53.09A0.96 0.96 0 0 0 34.95 53.05L32.89 56.29A1.46 1.46 0 0 1 30.20 55.50Z";

    public static FrameworkElement Create(double size, AppTheme theme)
    {
        var (segment, cursor) = GetBrushes(theme);
        // The drawing is taller than wide: this width leaves it in the middle.
        var canvas = new Canvas { Width = 54, Height = 64 };
        foreach (var shape in Segments) canvas.Children.Add(CreateShape(shape, segment));
        canvas.Children.Add(CreateShape(Cursor, cursor));
        return new Viewbox { Width = size, Height = size, Child = canvas, IsHitTestVisible = false };
    }

    public static (Brush Segment, Brush Cursor) GetBrushes(AppTheme theme) => PopupPalette.For(theme).IsDark
        ? (new SolidColorBrush(Color.FromRgb(0xFF, 0xB8, 0x8A)), new SolidColorBrush(Color.FromRgb(0xFF, 0xF2, 0xEA)))
        : (new SolidColorBrush(Color.FromRgb(0xFF, 0x9F, 0x68)), new SolidColorBrush(Color.FromRgb(0x3B, 0x24, 0x18)));

    public static Path CreateShape(string shape, Brush brush) => new() { Data = Geometry.Parse(shape), Fill = brush };
}
