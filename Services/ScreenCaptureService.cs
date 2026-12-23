using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using ChineseView.Models;
using ChineseView.Platform;

namespace ChineseView.Services;

public sealed class ScreenCaptureService
{
    public const int DefaultCaptureWidth = 960;
    public const int DefaultCaptureHeight = 420;

    public CaptureRegion CaptureAround(
        ScreenPoint cursorPosition,
        int width = DefaultCaptureWidth,
        int height = DefaultCaptureHeight)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);

        var monitorBounds = GetMonitorBounds(cursorPosition);
        var captureWidth = Math.Min(width, monitorBounds.Width);
        var captureHeight = Math.Min(height, monitorBounds.Height);
        var left = Math.Clamp(
            cursorPosition.X - captureWidth / 2,
            monitorBounds.X,
            monitorBounds.Right - captureWidth);
        var top = Math.Clamp(
            cursorPosition.Y - captureHeight / 2,
            monitorBounds.Y,
            monitorBounds.Bottom - captureHeight);
        var captureBounds = new CaptureBounds(
            left,
            top,
            captureWidth,
            captureHeight);
        var bitmap = new Bitmap(
            captureWidth,
            captureHeight,
            PixelFormat.Format32bppArgb);

        try
        {
            using var graphics = Graphics.FromImage(bitmap);
            graphics.CopyFromScreen(
                left,
                top,
                0,
                0,
                new Size(captureWidth, captureHeight),
                // Graphics.CopyFromScreen validates this enum as a single
                // raster operation and rejects SourceCopy | CaptureBlt.
                CopyPixelOperation.SourceCopy);
            return new CaptureRegion(bitmap, captureBounds, cursorPosition);
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    public CaptureRegion CaptureMonitor(ScreenPoint cursorPosition)
    {
        var monitorBounds = GetMonitorBounds(cursorPosition);
        return CaptureRegionFromBounds(monitorBounds, cursorPosition);
    }

    private static CaptureRegion CaptureRegionFromBounds(
        CaptureBounds captureBounds,
        ScreenPoint cursorPosition)
    {
        var bitmap = new Bitmap(
            captureBounds.Width,
            captureBounds.Height,
            PixelFormat.Format32bppArgb);

        try
        {
            using var graphics = Graphics.FromImage(bitmap);
            graphics.CopyFromScreen(
                captureBounds.X,
                captureBounds.Y,
                0,
                0,
                new Size(captureBounds.Width, captureBounds.Height),
                CopyPixelOperation.SourceCopy);
            return new CaptureRegion(bitmap, captureBounds, cursorPosition);
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    public static CaptureBounds GetMonitorBounds(ScreenPoint cursorPosition)
    {
        var point = new NativeMethods.NativePoint(
            cursorPosition.X,
            cursorPosition.Y);
        var monitor = NativeMethods.MonitorFromPoint(
            point,
            NativeMethods.DefaultToNearestMonitor);

        if (monitor == IntPtr.Zero)
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                UiText.Get("error.monitor"));
        }

        var information = new NativeMethods.MonitorInformation
        {
            Size = (uint)Marshal.SizeOf<NativeMethods.MonitorInformation>()
        };

        if (!NativeMethods.GetMonitorInfo(monitor, ref information))
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                UiText.Get("error.monitor"));
        }

        var area = information.MonitorArea;
        var width = area.Right - area.Left;
        var height = area.Bottom - area.Top;
        if (width <= 0 || height <= 0)
        {
            throw new InvalidOperationException(
                UiText.Get("error.monitor"));
        }

        return new CaptureBounds(area.Left, area.Top, width, height);
    }
}
