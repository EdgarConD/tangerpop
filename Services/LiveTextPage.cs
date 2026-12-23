using ChineseView.Models;
using ChineseView.Utilities;

namespace ChineseView.Services;

/// <summary>The lines known on one monitor. Coordinates are pixels of that monitor.</summary>
public sealed class LiveTextPage(int width, int height)
{
    private const int Margin = 16;
    private const float MinimumConfidence = 0.7f;
    // Icons are often read as one simple character, such as 口 or 三.
    private const float MinimumSingleCharacterConfidence = 0.95f;
    private const float MaximumSingleCharacterAngle = 1.5f;
    private readonly List<OcrTextRegion> _lines = [];

    public ScreenChangeTracker Changes { get; } = new(width, height);

    /// <summary>Forgets the lines on top of something that changed.</summary>
    public bool DropChangedLines() =>
        _lines.RemoveAll(line => !Changes.IsCovered(line.Bounds) && !Changes.IsSettled(line.Bounds)) > 0;

    /// <summary>
    /// Widens an area with a margin and with every known line it touches, so no line
    /// is read in halves.
    /// </summary>
    public CaptureBounds IncludeWholeLines(CaptureBounds area)
    {
        var current = Clip(new CaptureBounds(
            area.X - Margin, area.Y - Margin, area.Width + 2 * Margin, area.Height + 2 * Margin));
        while (true)
        {
            var next = _lines
                .Where(line => Intersects(line.Bounds, current))
                .Aggregate(current, (result, line) => Clip(ScreenChangeTracker.Union(result, ToPixels(line.Bounds))));
            if (next == current) return current;
            current = next;
        }
    }

    /// <summary>Replaces the lines of an area with what was just read there.</summary>
    /// <param name="covered">Whether something of ours hid a line when the area was captured.</param>
    public void Replace(CaptureBounds area, OcrRecognitionResult reading, Func<OcrBounds, bool> covered)
    {
        _lines.RemoveAll(line => Intersects(line.Bounds, area) && !covered(line.Bounds));
        foreach (var region in reading.Regions)
        {
            var line = Move(region, area.X, area.Y);
            if (Changes.IsSettled(line.Bounds) && !covered(line.Bounds)) _lines.Add(line);
        }
    }

    /// <summary>Adds a line of a reading that has not finished.</summary>
    public void Add(CaptureBounds area, OcrTextRegion region, Func<OcrBounds, bool> covered)
    {
        var line = Move(region, area.X, area.Y);
        if (!Changes.IsSettled(line.Bounds) || covered(line.Bounds)) return;
        // The boxes of two lines can touch, but only the same line has its center inside.
        _lines.RemoveAll(known => Contains(line.Bounds, known.Bounds));
        _lines.Add(line);
    }

    /// <summary>The Chinese lines that are safe to show.</summary>
    /// <param name="hidden">Whether a line belongs to an application that is left alone.</param>
    public OcrRecognitionResult GetChineseText(Func<OcrBounds, bool>? hidden = null)
    {
        var lines = _lines
            .Where(line => IsReliableChinese(line) && hidden?.Invoke(line.Bounds) != true)
            .ToArray();
        return new OcrRecognitionResult(
            string.Join(Environment.NewLine, lines.Select(line => line.Text)), lines, width, height);
    }

    private static bool IsReliableChinese(OcrTextRegion line)
    {
        var characters = line.Text.EnumerateRunes().Count(ChineseDetector.IsHan);
        return characters == 1
            ? line.Confidence >= MinimumSingleCharacterConfidence &&
              Math.Abs(line.AngleDegrees) <= MaximumSingleCharacterAngle
            : characters > 1 && line.Confidence >= MinimumConfidence;
    }

    private static OcrTextRegion Move(OcrTextRegion region, int x, int y) => region with
    {
        Bounds = region.Bounds with { X = region.Bounds.X + x, Y = region.Bounds.Y + y },
        Polygon = region.Polygon.Select(point => new OcrPoint(point.X + x, point.Y + y)).ToArray()
    };

    private CaptureBounds Clip(CaptureBounds area)
    {
        var left = Math.Max(0, area.X);
        var top = Math.Max(0, area.Y);
        return new CaptureBounds(left, top, Math.Min(width, area.Right) - left, Math.Min(height, area.Bottom) - top);
    }

    private static CaptureBounds ToPixels(OcrBounds bounds)
    {
        var left = (int)Math.Floor(bounds.X);
        var top = (int)Math.Floor(bounds.Y);
        return new CaptureBounds(
            left, top, (int)Math.Ceiling(bounds.Right) - left, (int)Math.Ceiling(bounds.Bottom) - top);
    }

    private static bool Contains(OcrBounds line, OcrBounds other)
    {
        var (x, y) = (other.X + other.Width / 2, other.Y + other.Height / 2);
        return x >= line.X && x < line.Right && y >= line.Y && y < line.Bottom;
    }

    private static bool Intersects(OcrBounds line, CaptureBounds area) =>
        line.X < area.Right && line.Right > area.X && line.Y < area.Bottom && line.Bottom > area.Y;
}
