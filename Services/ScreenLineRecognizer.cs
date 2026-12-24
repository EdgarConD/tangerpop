using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using ChineseView.Models;
using ChineseView.Utilities;
using Sdcb.SimdPaddleOCR;

namespace ChineseView.Services;

/// <summary>
/// Reads screen images line by line and remembers every line by its pixels. Finding
/// lines is cheap and reading them is not, so text that only moved, as when a page
/// scrolls, is never read twice, and a small model looks for Chinese in each line first.
/// </summary>
public sealed class ScreenLineRecognizer
{
    private const int BytesPerPixel = 3;
    private const int MaximumRememberedLines = 4000;
    private const int MaximumWorkers = 2;
    private const double MaximumSlope = 0.03d;
    // After this many Chinese lines in a row, asking first costs more than it saves.
    private const int ManyChineseLines = 8;
    private static readonly PaddleOcrRunOptions RunOptions = new() { ReturnCtcAlignment = true };
    private readonly ConcurrentDictionary<LineKey, LineText> _knownLines = new();
    private int _chineseInARow;

    /// <summary>Lines that had to be read because their pixels were new.</summary>
    public int LinesRead { get; private set; }

    /// <summary>Reads packed 24-bit BGR pixels. The engine can be another one each time.</summary>
    /// <param name="quick">
    /// A small and less exact engine. The lines where it sees no Chinese are not read again.
    /// </param>
    /// <param name="pixels">It can be longer than the image.</param>
    /// <param name="focus">Where the lines are wanted first, in pixels of the image.</param>
    /// <param name="lineRead">Receives each line as soon as it is read, from several threads.</param>
    public OcrRecognitionResult Read(
        PaddleOcrAll engine, PaddleOcrAll quick, byte[] pixels, int width, int height, int stride, CancellationToken cancellation,
        OcrPoint? focus = null, Action<OcrTextRegion>? lineRead = null)
    {
        var boxes = engine.Detector.Detect(
            pixels.AsSpan(0, stride * height), width, height, stride, ImagePixelFormat.Bgr24).Boxes.ToArray();
        if (_knownLines.Count > MaximumRememberedLines) _knownLines.Clear();
        var regions = new OcrTextRegion?[boxes.Length];
        var read = 0;
        var order = Enumerable.Range(0, boxes.Length);
        if (focus is { } point) order = order.OrderBy(index => GetDistance(boxes[index], point)).ToArray();
        // Without buffers, the workers take the lines in this order.
        var lines = Partitioner.Create(order, EnumerablePartitionerOptions.NoBuffering);
        Parallel.ForEach(lines, new ParallelOptions { MaxDegreeOfParallelism = MaximumWorkers }, index =>
        {
            if (cancellation.IsCancellationRequested) return;
            var box = boxes[index];
            var area = GetArea(box, width, height);
            if (area.Width < 3 || area.Height < 3) return;
            var line = pixels.AsSpan(area.Y * stride + area.X * BytesPerPixel);
            var key = CreateKey(line, area.Width, area.Height, stride);
            if (key is null) return;
            if (!_knownLines.TryGetValue(key.Value, out var text))
            {
                text = IsHorizontal(box)
                    ? ReadHorizontal(engine, quick, line, area.Width, area.Height, stride)
                    : ReadTurned(engine, line, area.Width, area.Height, stride);
                Interlocked.Increment(ref read);
                _knownLines[key.Value] = text;
            }

            if (string.IsNullOrWhiteSpace(text.Text)) return;
            var region = new OcrTextRegion(
                text.Text,
                text.Confidence,
                new OcrBounds(area.X, area.Y, area.Width, area.Height),
                (float)(Math.Atan2(box.Y2 - box.Y1, box.X2 - box.X1) * 180d / Math.PI),
                [new(box.X1, box.Y1), new(box.X2, box.Y2), new(box.X3, box.Y3), new(box.X4, box.Y4)])
            {
                CharacterBoundaries = text.Boundaries
            };
            regions[index] = region;
            lineRead?.Invoke(region);
        });
        LinesRead += read;
        if (cancellation.IsCancellationRequested) return OcrRecognitionResult.Canceled(width, height);
        var found = regions.OfType<OcrTextRegion>().ToArray();
        return new OcrRecognitionResult(
            string.Join(Environment.NewLine, found.Select(line => line.Text)), found, width, height);
    }

    /// <summary>The first use of each part is the slowest. This one gets it over with, on an image without text.</summary>
    public static void WarmUp(PaddleOcrAll engine, PaddleOcrAll quick)
    {
        const int Width = 320, Height = 48, Stride = Width * BytesPerPixel;
        var pixels = new byte[Stride * Height];
        engine.Detector.Detect(pixels, Width, Height, Stride, ImagePixelFormat.Bgr24);
        ReadHorizontal(quick, pixels, Width, Height, Stride);
        ReadHorizontal(engine, pixels, Width, Height, Stride);
    }

    private LineText ReadHorizontal(
        PaddleOcrAll engine, PaddleOcrAll quick, ReadOnlySpan<byte> pixels, int width, int height, int stride)
    {
        if (Volatile.Read(ref _chineseInARow) < ManyChineseLines)
        {
            var guess = ReadHorizontal(quick, pixels, width, height, stride);
            if (!HasChinese(guess))
            {
                Volatile.Write(ref _chineseInARow, 0);
                return guess;
            }
        }

        var text = ReadHorizontal(engine, pixels, width, height, stride);
        if (HasChinese(text)) Interlocked.Increment(ref _chineseInARow);
        else Volatile.Write(ref _chineseInARow, 0);
        return text;
    }

    private static bool HasChinese(LineText line) => line.Text.EnumerateRunes().Any(ChineseDetector.IsHan);

    private static double GetDistance(PaddleOcrDetectionBox box, OcrPoint point)
    {
        var x = Math.Max(0, Math.Max(Math.Min(box.X1, box.X4) - point.X, point.X - Math.Max(box.X2, box.X3)));
        var y = Math.Max(0, Math.Max(Math.Min(box.Y1, box.Y2) - point.Y, point.Y - Math.Max(box.Y3, box.Y4)));
        return x * x + y * y;
    }

    private static LineText ReadHorizontal(PaddleOcrAll engine, ReadOnlySpan<byte> pixels, int width, int height, int stride)
    {
        var result = engine.Recognizer.Recognize(pixels, width, height, stride, ImagePixelFormat.Bgr24, RunOptions);
        return new LineText(result.Text.Trim(), Math.Clamp(result.Score, 0f, 1f), OcrCharacterLayout.GetBoundaries(
            result.Text, result.CtcSpans, result.TimeSteps, result.ResizedWidth, result.TensorWidth));
    }

    /// <summary>Vertical and slanted lines need the complete engine, which straightens them.</summary>
    private static LineText ReadTurned(PaddleOcrAll engine, ReadOnlySpan<byte> pixels, int width, int height, int stride)
    {
        var lines = engine.Run(pixels, width, height, stride, ImagePixelFormat.Bgr24).Lines.ToArray();
        return lines.Length == 0
            ? new LineText(string.Empty, 0f, null)
            : lines.Select(line => new LineText(line.Text.Trim(), Math.Clamp(line.RecognitionScore, 0f, 1f), null))
                .MaxBy(line => line.Text.Length)!;
    }

    private static bool IsHorizontal(PaddleOcrDetectionBox box) =>
        box.X2 - box.X1 >= (box.Y4 - box.Y1) * 0.7f &&
        Math.Abs(box.Y2 - box.Y1) <= Math.Abs(box.X2 - box.X1) * MaximumSlope;

    private static CaptureBounds GetArea(PaddleOcrDetectionBox box, int width, int height)
    {
        var left = Math.Clamp((int)Math.Floor(Min(box.X1, box.X2, box.X3, box.X4)), 0, width);
        var top = Math.Clamp((int)Math.Floor(Min(box.Y1, box.Y2, box.Y3, box.Y4)), 0, height);
        var right = Math.Clamp((int)Math.Ceiling(-Min(-box.X1, -box.X2, -box.X3, -box.X4)), left, width);
        var bottom = Math.Clamp((int)Math.Ceiling(-Min(-box.Y1, -box.Y2, -box.Y3, -box.Y4)), top, height);
        return new CaptureBounds(left, top, right - left, bottom - top);
    }

    private static float Min(float first, float second, float third, float fourth) =>
        Math.Min(Math.Min(first, second), Math.Min(third, fourth));

    /// <summary>Identifies the ink of a line, without the empty border that varies between detections.</summary>
    private static LineKey? CreateKey(ReadOnlySpan<byte> pixels, int width, int height, int stride)
    {
        var background = pixels[..BytesPerPixel];
        var (left, top, right, bottom) = (width, -1, -1, -1);
        for (var y = 0; y < height; y++)
        {
            var row = pixels.Slice(y * stride, width * BytesPerPixel);
            var first = 0;
            while (first < width && row.Slice(first * BytesPerPixel, BytesPerPixel).SequenceEqual(background)) first++;
            if (first == width) continue;
            var last = width - 1;
            while (row.Slice(last * BytesPerPixel, BytesPerPixel).SequenceEqual(background)) last--;
            left = Math.Min(left, first);
            right = Math.Max(right, last);
            if (top < 0) top = y;
            bottom = y;
        }

        if (top < 0) return null;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(background);
        for (var y = top; y <= bottom; y++)
        {
            hash.AppendData(pixels.Slice(y * stride + left * BytesPerPixel, (right - left + 1) * BytesPerPixel));
        }

        Span<byte> value = stackalloc byte[32];
        hash.GetHashAndReset(value);
        return new LineKey(right - left, bottom - top, BitConverter.ToUInt64(value), BitConverter.ToUInt64(value[8..]));
    }

    private readonly record struct LineKey(int Width, int Height, ulong First, ulong Second);

    private sealed record LineText(string Text, float Confidence, IReadOnlyList<double>? Boundaries);
}
