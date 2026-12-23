using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using ChineseView.Models;
using ChineseView.Platform;

namespace ChineseView.Presentation;

/// <summary>Marks the identified word on the screen. Clicks go through to the text below.</summary>
internal sealed class WordHighlight : Window
{
    private const double PaddingPixels = 2d;
    private readonly Border _mark;

    public WordHighlight()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        IsHitTestVisible = false;
        Topmost = true;
        Width = 1;
        Height = 1;
        MinWidth = 0;
        MinHeight = 0;
        Content = _mark = new Border { CornerRadius = new CornerRadius(3) };
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            NativeMethods.SetWindowLong(
                handle,
                NativeMethods.ExtendedWindowStyleIndex,
                NativeMethods.GetWindowLong(handle, NativeMethods.ExtendedWindowStyleIndex) |
                NativeMethods.ExtendedStyleTransparent |
                NativeMethods.ExtendedStyleToolWindow |
                NativeMethods.ExtendedStyleNoActivate);
        };
    }

    public void SetAccent(Color accent)
    {
        _mark.Background = new SolidColorBrush(accent) { Opacity = 0.22 };
        _mark.BorderBrush = new SolidColorBrush(accent);
        _mark.BorderThickness = new Thickness(0, 0, 0, 2);
    }

    /// <param name="bounds">The word's box in physical screen pixels.</param>
    public void ShowAt(OcrBounds bounds)
    {
        var left = (int)Math.Floor(bounds.X - PaddingPixels);
        var top = (int)Math.Floor(bounds.Y - PaddingPixels);
        var width = (int)Math.Ceiling(bounds.Right + PaddingPixels) - left;
        var height = (int)Math.Ceiling(bounds.Bottom + PaddingPixels) - top;
        Opacity = 0;
        if (!IsVisible) Show();
        var handle = new WindowInteropHelper(this).Handle;
        // The first move can change the monitor DPI and with it the window size.
        for (var pass = 0; pass < 2; pass++)
        {
            NativeMethods.SetWindowPos(
                handle, IntPtr.Zero, left, top, width, height,
                NativeMethods.DoNotChangeZOrder | NativeMethods.DoNotActivateWindow);
        }

        Opacity = 1;
    }
}
