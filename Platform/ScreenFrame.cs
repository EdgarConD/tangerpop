using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using ChineseView.Models;

namespace ChineseView.Platform;

/// <summary>
/// Memory for repeated captures of one monitor. Windows copies the screen straight into it,
/// which takes half as long as Graphics.CopyFromScreen.
/// </summary>
internal sealed class ScreenFrame : IDisposable
{
    private readonly IntPtr _context;
    private readonly IntPtr _section;
    private readonly IntPtr _previous;
    private bool _disposed;

    public ScreenFrame(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        var header = new NativeMethods.BitmapHeader
        {
            Size = (uint)Marshal.SizeOf<NativeMethods.BitmapHeader>(),
            Width = width,
            // Negative: the first row is the top one.
            Height = -height,
            Planes = 1,
            BitCount = 32
        };
        _context = NativeMethods.CreateCompatibleDC(IntPtr.Zero);
        if (_context == IntPtr.Zero) throw new Win32Exception();
        _section = NativeMethods.CreateDIBSection(_context, ref header, 0, out var pixels, IntPtr.Zero, 0);
        if (_section == IntPtr.Zero)
        {
            NativeMethods.DeleteDC(_context);
            throw new Win32Exception();
        }

        _previous = NativeMethods.SelectObject(_context, _section);
        Image = new Bitmap(width, height, width * 4, PixelFormat.Format32bppRgb, pixels);
    }

    /// <summary>The last capture. It shares the memory of this frame, so it lives as long as it.</summary>
    public Bitmap Image { get; }

    /// <summary>Copies an area of the screen with the size of this frame.</summary>
    public void Capture(CaptureBounds bounds)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var screen = NativeMethods.GetDC(IntPtr.Zero);
        if (screen == IntPtr.Zero) throw new Win32Exception();
        try
        {
            if (!NativeMethods.BitBlt(
                    _context, 0, 0, Image.Width, Image.Height, screen, bounds.X, bounds.Y, NativeMethods.SourceCopy))
                throw new Win32Exception();
            // Windows may still have the copy in its queue.
            NativeMethods.GdiFlush();
        }
        finally
        {
            _ = NativeMethods.ReleaseDC(IntPtr.Zero, screen);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Image.Dispose();
        NativeMethods.SelectObject(_context, _previous);
        NativeMethods.DeleteObject(_section);
        NativeMethods.DeleteDC(_context);
    }
}
