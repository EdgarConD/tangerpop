using System.Runtime.InteropServices;
using ChineseView.Models;

namespace ChineseView.Services;

/// <summary>
/// Compares successive captures of one monitor in small tiles, so only the parts
/// that changed and then settled need to be read again.
/// </summary>
public sealed class ScreenChangeTracker
{
    public const int TileSize = 32;
    private const int BytesPerPixel = 4;
    // What changes again this soon after being read was not worth reading.
    private const int ShortTime = 2000;
    private const int MaximumRestlessness = 3;
    private readonly int _width;
    private readonly int _height;
    private readonly int _columns;
    private readonly int _rows;
    private readonly byte[] _previous;
    private readonly long[] _changedAt;
    private readonly bool[] _read;
    private readonly bool[] _covered;
    // How many times in a row a tile was read in vain. Once can be a page that is still
    // loading; from the second it is a blinking cursor, a clock or an animation.
    private readonly byte[] _restlessness;
    private bool _hasFrame;

    public ScreenChangeTracker(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        _width = width;
        _height = height;
        _columns = (width + TileSize - 1) / TileSize;
        _rows = (height + TileSize - 1) / TileSize;
        _previous = new byte[checked(width * height * BytesPerPixel)];
        _changedAt = new long[_columns * _rows];
        _read = new bool[_columns * _rows];
        _covered = new bool[_columns * _rows];
        _restlessness = new byte[_columns * _rows];
    }

    /// <summary>Whether the last frame has changes in parts that usually stay still.</summary>
    public bool HasNewContent { get; private set; }

    /// <summary>Compares a 32-bit frame with the previous one.</summary>
    /// <param name="covered">
    /// Areas under this application's own windows. What they hide is assumed to
    /// stay the same, and is compared again once they are gone.
    /// </param>
    /// <returns>Whether any visible tile changed.</returns>
    public bool Update(ReadOnlySpan<byte> frame, int stride, IReadOnlyList<CaptureBounds> covered, long now)
    {
        Array.Clear(_covered);
        foreach (var area in covered) ForEachTile(area, tile => _covered[tile] = true);
        var anyChange = false;
        HasNewContent = false;
        for (var row = 0; row < _rows; row++)
        {
            var top = row * TileSize;
            var bottom = Math.Min(top + TileSize, _height);
            // Most of the screen is still, so whole rows of pixels go first.
            if (_hasFrame && RowsAreEqual(frame, stride, top, bottom)) continue;
            for (var column = 0; column < _columns; column++)
            {
                var tile = row * _columns + column;
                if (_covered[tile] || !CopyTileIfChanged(frame, stride, column, top, bottom) && _hasFrame) continue;
                var stillTime = now - _changedAt[tile];
                if (stillTime >= ShortTime) _restlessness[tile] = 0;
                else if (_read[tile] && _restlessness[tile] < MaximumRestlessness) _restlessness[tile]++;
                HasNewContent |= _restlessness[tile] <= 1;
                _changedAt[tile] = now;
                _read[tile] = false;
                anyChange = true;
            }
        }

        _hasFrame = true;
        return anyChange;
    }

    /// <summary>
    /// Returns the areas that changed and have been still for <paramref name="delay"/>,
    /// and counts them as read. Tiles of a single color cannot hold text and are skipped.
    /// Those that keep changing have to be still for longer, twice as much each time.
    /// </summary>
    public IReadOnlyList<CaptureBounds> TakeSettled(long now, long delay)
    {
        var pending = new bool[_read.Length];
        for (var tile = 0; tile < _read.Length; tile++)
        {
            if (_read[tile] || _covered[tile] || now - _changedAt[tile] < delay << Math.Max(0, _restlessness[tile] - 1)) continue;
            _read[tile] = true;
            pending[tile] = !IsSingleColor(tile);
        }

        return GroupTiles(pending);
    }

    /// <summary>Whether everything under these bounds is still and was already read.</summary>
    public bool IsSettled(OcrBounds bounds) => All(bounds, tile => _read[tile]);

    public bool IsCovered(OcrBounds bounds) => !All(bounds, tile => !_covered[tile]);

    /// <summary>Remembers what is covered now, to judge a reading that ends later.</summary>
    public Func<OcrBounds, bool> CopyCovered()
    {
        var covered = (bool[])_covered.Clone();
        return bounds => !All(bounds, tile => !covered[tile]);
    }

    public void MarkUnread(CaptureBounds area) => ForEachTile(area, tile => _read[tile] = false);

    private bool RowsAreEqual(ReadOnlySpan<byte> frame, int stride, int top, int bottom)
    {
        var length = _width * BytesPerPixel;
        for (var y = top; y < bottom; y++)
        {
            if (!frame.Slice(y * stride, length).SequenceEqual(_previous.AsSpan(y * length, length))) return false;
        }

        return true;
    }

    private bool CopyTileIfChanged(ReadOnlySpan<byte> frame, int stride, int column, int top, int bottom)
    {
        var left = column * TileSize * BytesPerPixel;
        var length = Math.Min(TileSize * BytesPerPixel, _width * BytesPerPixel - left);
        var changed = false;
        for (var y = top; y < bottom; y++)
        {
            var source = frame.Slice(y * stride + left, length);
            var target = _previous.AsSpan(y * _width * BytesPerPixel + left, length);
            if (!changed && source.SequenceEqual(target)) continue;
            changed = true;
            source.CopyTo(target);
        }

        return changed;
    }

    private bool IsSingleColor(int tile)
    {
        var left = tile % _columns * TileSize;
        var top = tile / _columns * TileSize;
        var width = Math.Min(TileSize, _width - left);
        var pixels = MemoryMarshal.Cast<byte, uint>(_previous);
        var color = pixels[top * _width + left];
        for (var y = top; y < Math.Min(top + TileSize, _height); y++)
        {
            if (pixels.Slice(y * _width + left, width).ContainsAnyExcept(color)) return false;
        }

        return true;
    }

    /// <summary>Joins nearby tiles into a few rectangles.</summary>
    private IReadOnlyList<CaptureBounds> GroupTiles(bool[] pending)
    {
        const int MaximumGap = 2;
        const int MaximumGroups = 4;
        var groups = new List<CaptureBounds>();
        var queue = new Queue<int>();
        for (var start = 0; start < pending.Length; start++)
        {
            if (!pending[start]) continue;
            pending[start] = false;
            queue.Enqueue(start);
            var (minColumn, minRow, maxColumn, maxRow) = (_columns, _rows, 0, 0);
            while (queue.TryDequeue(out var tile))
            {
                var (column, row) = (tile % _columns, tile / _columns);
                (minColumn, maxColumn) = (Math.Min(minColumn, column), Math.Max(maxColumn, column));
                (minRow, maxRow) = (Math.Min(minRow, row), Math.Max(maxRow, row));
                for (var y = Math.Max(0, row - MaximumGap); y <= Math.Min(_rows - 1, row + MaximumGap); y++)
                for (var x = Math.Max(0, column - MaximumGap); x <= Math.Min(_columns - 1, column + MaximumGap); x++)
                {
                    var next = y * _columns + x;
                    if (!pending[next]) continue;
                    pending[next] = false;
                    queue.Enqueue(next);
                }
            }

            var left = minColumn * TileSize;
            var top = minRow * TileSize;
            groups.Add(new CaptureBounds(
                left,
                top,
                Math.Min((maxColumn + 1) * TileSize, _width) - left,
                Math.Min((maxRow + 1) * TileSize, _height) - top));
        }

        // One large reading costs less than many that overlap.
        return groups.Count > MaximumGroups ||
               groups.Sum(group => (long)group.Width * group.Height) > (long)_width * _height * 6 / 10
            ? [groups.Aggregate(Union)]
            : groups;
    }

    internal static CaptureBounds Union(CaptureBounds first, CaptureBounds second)
    {
        var left = Math.Min(first.X, second.X);
        var top = Math.Min(first.Y, second.Y);
        return new CaptureBounds(
            left,
            top,
            Math.Max(first.Right, second.Right) - left,
            Math.Max(first.Bottom, second.Bottom) - top);
    }

    private bool All(OcrBounds bounds, Func<int, bool> condition)
    {
        var result = true;
        var left = (int)Math.Floor(bounds.X);
        var top = (int)Math.Floor(bounds.Y);
        ForEachTile(
            new CaptureBounds(left, top, (int)Math.Ceiling(bounds.Right) - left, (int)Math.Ceiling(bounds.Bottom) - top),
            tile => result &= condition(tile));
        return result;
    }

    private void ForEachTile(CaptureBounds area, Action<int> action)
    {
        if (area.Right <= 0 || area.Bottom <= 0 || area.X >= _width || area.Y >= _height ||
            area.Width <= 0 || area.Height <= 0) return;
        for (var row = Math.Max(0, area.Y) / TileSize; row <= (Math.Min(area.Bottom, _height) - 1) / TileSize; row++)
        for (var column = Math.Max(0, area.X) / TileSize; column <= (Math.Min(area.Right, _width) - 1) / TileSize; column++)
        {
            action(row * _columns + column);
        }
    }
}
