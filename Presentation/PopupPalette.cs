using System.Windows.Media;
using ChineseView.Settings;

namespace ChineseView.Presentation;

/// <summary>The colors of each theme, for every window. A new look only needs changes here.</summary>
/// <param name="Background">Of the popup and other panels.</param>
/// <param name="Page">Of the large windows.</param>
internal readonly record struct PopupPalette(
    Color Background, Color Page, Color Text, Color Definition, Color Muted, Color Line, Color Accent)
{
    /// <summary>The mark over other applications, which can be of any color.</summary>
    private static readonly Color DefaultMark = Color.FromRgb(222, 107, 42);

    public static PopupPalette For(AppTheme theme) => ContrastTheme.Current is var (page, text, link)
        ? new PopupPalette(page, page, text, text, text, text, link)
        : ForTheme(theme);

    private static PopupPalette ForTheme(AppTheme theme) => theme switch
    {
        AppTheme.Light => new PopupPalette(
            Color.FromRgb(255, 255, 255),
            Color.FromRgb(255, 243, 235),
            Color.FromRgb(59, 36, 24),
            Color.FromRgb(84, 57, 43),
            Color.FromRgb(125, 100, 87),
            Color.FromRgb(243, 217, 201),
            Color.FromRgb(177, 72, 15)),
        AppTheme.Classic => new PopupPalette(
            Color.FromRgb(255, 252, 211),
            Color.FromRgb(248, 244, 222),
            Color.FromRgb(27, 27, 24),
            Color.FromRgb(45, 43, 31),
            Color.FromRgb(96, 91, 65),
            Color.FromRgb(216, 207, 158),
            Color.FromRgb(177, 72, 15)),
        _ => new PopupPalette(
            Color.FromRgb(43, 32, 27),
            Color.FromRgb(31, 23, 19),
            Color.FromRgb(255, 242, 234),
            Color.FromRgb(238, 221, 210),
            Color.FromRgb(198, 176, 164),
            Color.FromRgb(70, 53, 44),
            Color.FromRgb(255, 184, 138))
    };

    public bool IsDark => GetLuminance(Background) < 0.5;

    /// <summary>For what went wrong. The text already says it, so a contrast theme does not need the color.</summary>
    public static Brush WarningBrush => ContrastTheme.Current is { } contrast ? new SolidColorBrush(contrast.Text) : Brushes.IndianRed;

    /// <summary>The chosen accent, dark enough to be read. The original one has a color for each theme.</summary>
    public static Color GetAccent(AppSettings settings)
    {
        var palette = For(settings.Theme);
        return ContrastTheme.IsOn || IsDefault(settings) ? palette.Accent : palette.GetReadable(Parse(settings));
    }

    public static Color GetMark(AppSettings settings) =>
        ContrastTheme.Current?.Link ?? (IsDefault(settings) ? DefaultMark : Parse(settings));

    private static bool IsDefault(AppSettings settings) =>
        string.Equals(settings.AccentColor, AppSettings.DefaultAccentColor, StringComparison.OrdinalIgnoreCase);

    private static Color Parse(AppSettings settings) => (Color)ColorConverter.ConvertFromString(settings.AccentColor)!;

    /// <summary>Darkens a color for small text until it can be read on a light background.</summary>
    public Color GetReadable(Color color)
    {
        if (ContrastTheme.IsOn) return Text;
        var background = GetLuminance(Background);
        if (background < 0.5) return color;
        while ((background + 0.05) / (GetLuminance(color) + 0.05) < 4.5)
        {
            color = Color.FromRgb((byte)(color.R * 0.94), (byte)(color.G * 0.94), (byte)(color.B * 0.94));
        }

        return color;
    }

    private static double GetLuminance(Color color) =>
        0.2126 * color.ScR + 0.7152 * color.ScG + 0.0722 * color.ScB;
}
