using System.Drawing;

namespace ChineseView.Models;

public readonly record struct CaptureBounds(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;

    public int Bottom => Y + Height;

    public bool Contains(ScreenPoint point)
    {
        return point.X >= X && point.X < Right &&
               point.Y >= Y && point.Y < Bottom;
    }
}

public sealed class CaptureRegion : IDisposable
{
    private bool _disposed;

    public CaptureRegion(
        Bitmap bitmap,
        CaptureBounds screenBounds,
        ScreenPoint cursorPosition)
    {
        ArgumentNullException.ThrowIfNull(bitmap);

        if (bitmap.Width != screenBounds.Width ||
            bitmap.Height != screenBounds.Height)
        {
            throw new ArgumentException(
                "The bitmap must have the size of the captured region.",
                nameof(bitmap));
        }

        if (!screenBounds.Contains(cursorPosition))
        {
            throw new ArgumentOutOfRangeException(
                nameof(cursorPosition),
                "The cursor must be inside the captured region.");
        }

        Bitmap = bitmap;
        ScreenBounds = screenBounds;
        CursorPosition = cursorPosition;
        CursorInImage = new ScreenPoint(
            cursorPosition.X - screenBounds.X,
            cursorPosition.Y - screenBounds.Y);
    }

    public Bitmap Bitmap { get; }

    public CaptureBounds ScreenBounds { get; }

    public ScreenPoint CursorPosition { get; }

    public ScreenPoint CursorInImage { get; }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Bitmap.Dispose();
        GC.SuppressFinalize(this);
    }
}
