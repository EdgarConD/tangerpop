using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using ChineseView.Platform;
using ChineseView.Settings;

namespace ChineseView.Presentation;

/// <summary>Gives a window, and the standard controls inside of it, the colors of the application.</summary>
internal static class WindowTheme
{
    private const string PaintedKey = "PaintedAccents";

    public static void Apply(Window window, AppSettings settings, Brush page, Brush text)
    {
        // The Fluent theme that ships with WPF draws the standard controls.
#pragma warning disable WPF0001
        // A new window takes the theme at once only if nobody has asked for its resources yet.
        if (window.ThemeMode != ThemeMode.None)
        {
            // The brushes of the accent that an earlier call put over the ones of the theme.
            var painted = window.Resources[PaintedKey] as object[];
            foreach (var key in painted ?? []) window.Resources.Remove(key);
            window.Resources.Remove(PaintedKey);
            // WPF has another theme for the contrast themes, and looks for it when the mode changes.
            if (painted is null != ContrastTheme.IsOn) window.ThemeMode = ThemeMode.None;
        }

        window.ThemeMode = settings.Theme == AppTheme.Dark ? ThemeMode.Dark : ThemeMode.Light;
#pragma warning restore WPF0001
        // ThemeMode replaces the window background.
        window.Background = page;
        window.Foreground = text;

        // Windows may paint the title bar with its own accent.
        if (new WindowInteropHelper(window).Handle != IntPtr.Zero) PaintTitleBar(window, EventArgs.Empty);
        window.SourceInitialized -= PaintTitleBar;
        window.SourceInitialized += PaintTitleBar;

        // The theme paints checks, sliders and buttons with the accent of Windows. A contrast theme has its own colors.
        if (ContrastTheme.IsOn) return;
        var brushes = FindAccentBrushes(window.Resources, PopupPalette.GetAccent(settings)).ToArray();
        foreach (var (key, brush) in brushes) window.Resources[key] = brush;
        window.Resources[PaintedKey] = brushes.Select(found => found.Key).Distinct().ToArray();
    }

    private static void PaintTitleBar(object? sender, EventArgs eventArgs)
    {
        if (sender is Window { Background: SolidColorBrush { Color: var page }, Foreground: SolidColorBrush { Color: var text } } window)
            NativeMethods.SetTitleBarColors(new WindowInteropHelper(window).Handle, (page.R, page.G, page.B), (text.R, text.G, text.B));
    }

    /// <summary>The brushes with the accent of Windows, painted with another one.</summary>
    private static IEnumerable<(object Key, Brush Brush)> FindAccentBrushes(ResourceDictionary resources, Color accent)
    {
        Color[] system =
        [
            SystemColors.AccentColor, SystemColors.AccentColorLight1, SystemColors.AccentColorLight2, SystemColors.AccentColorLight3,
            SystemColors.AccentColorDark1, SystemColors.AccentColorDark2, SystemColors.AccentColorDark3
        ];
        bool IsAccent(Color color) => Array.Exists(system, found => (found.R, found.G, found.B) == (color.R, color.G, color.B));
        foreach (var dictionary in resources.MergedDictionaries)
        {
            foreach (var found in FindAccentBrushes(dictionary, accent)) yield return found;
            foreach (var key in dictionary.Keys)
            {
                switch (dictionary[key])
                {
                    case SolidColorBrush { Color: var color } brush when IsAccent(color):
                        yield return (key, new SolidColorBrush(Color.FromArgb((byte)(color.A * brush.Opacity), accent.R, accent.G, accent.B)));
                        break;
                    // The line below a text box that has the keyboard.
                    case GradientBrush gradient when gradient.GradientStops.Any(stop => IsAccent(stop.Color)):
                        var painted = gradient.Clone();
                        foreach (var stop in painted.GradientStops.Where(stop => IsAccent(stop.Color)))
                            stop.Color = Color.FromArgb(stop.Color.A, accent.R, accent.G, accent.B);
                        yield return (key, painted);
                        break;
                }
            }
        }
    }
}
