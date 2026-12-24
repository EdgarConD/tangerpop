using System.Windows.Media;
using ChineseView.Settings;

namespace ChineseView.Presentation;

/// <summary>Colors of the tones. Each set can be read on the backgrounds of its themes.</summary>
internal static class ToneColorPalette
{
    internal static Color GetColor(int tone, AppTheme theme) => ContrastTheme.Current is { } contrast
        ? contrast.Text
        : theme == AppTheme.Dark
        ? tone switch
        {
            1 => Color.FromRgb(255, 156, 156),
            2 => Color.FromRgb(255, 203, 122),
            3 => Color.FromRgb(142, 221, 166),
            4 => Color.FromRgb(157, 194, 255),
            _ => Color.FromRgb(182, 189, 201)
        }
        : tone switch
        {
            1 => Color.FromRgb(197, 48, 60),
            2 => Color.FromRgb(148, 96, 0),
            3 => Color.FromRgb(30, 123, 72),
            4 => Color.FromRgb(44, 100, 200),
            _ => Color.FromRgb(104, 112, 131)
        };

    internal static Brush GetBrush(int tone, AppTheme theme) =>
        new SolidColorBrush(GetColor(tone, theme));
}
