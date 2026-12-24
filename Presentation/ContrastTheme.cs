using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace ChineseView.Presentation;

/// <param name="Link">The color of what can be chosen. Windows makes sure that it can be read over the page.</param>
public readonly record struct ContrastColors(Color Page, Color Text, Color Link);

/// <summary>The contrast theme of Windows. While there is one, its colors take the place of the ones of the application.</summary>
public static class ContrastTheme
{
    /// <summary>For the tests, which cannot change the theme of whoever uses the computer.</summary>
    public static ContrastColors? Simulated { get; set; }

    public static ContrastColors? Current => Simulated ?? (SystemParameters.HighContrast
        ? new ContrastColors(SystemColors.WindowColor, SystemColors.WindowTextColor, SystemColors.HotTrackColor)
        : null);

    public static bool IsOn => Current is not null;

    /// <summary>Calls the action when the user turns a contrast theme on or off, or chooses another one.</summary>
    /// <returns>Dispose it to stop.</returns>
    public static IDisposable Watch(Action changed)
    {
        var last = Current;
        // Windows announces several changes, and WPF may hear of them later than this class.
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (Current == last) return;
            last = Current;
            changed();
        };
        UserPreferenceChangedEventHandler listen = (_, _) => timer.Dispatcher.InvokeAsync(() =>
        {
            timer.Stop();
            timer.Start();
        });
        SystemEvents.UserPreferenceChanged += listen;
        return new Subscription(() =>
        {
            SystemEvents.UserPreferenceChanged -= listen;
            timer.Stop();
        });
    }

    private sealed class Subscription(Action stop) : IDisposable
    {
        public void Dispose() => stop();
    }
}
