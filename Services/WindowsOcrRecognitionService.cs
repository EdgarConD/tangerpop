using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using ChineseView.Models;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace ChineseView.Services;

/// <summary>
/// Fast, entirely local OCR backed by the language packs installed in Windows.
/// Windows exposes word rectangles rather than confidence values, so the score
/// attached to converted regions is only a neutral acceptance value.
/// </summary>
public sealed class WindowsOcrRecognitionService : IOcrRecognitionService
{
    private const float UnmeasuredConfidence = 0.80f;
    private const long FastBitmapEncodingPixelLimit = 2_000_000;
    private readonly SemaphoreSlim _runLock = new(1, 1);
    private readonly OcrEngine? _engine;
    private readonly string _languageTag;
    private bool _disposed;

    public WindowsOcrRecognitionService(string languageTag = "zh-Hans-CN")
    {
        _languageTag = languageTag;
        try
        {
            _engine = OcrEngine.TryCreateFromLanguage(
                new Windows.Globalization.Language(languageTag));
            if (_engine is null)
            {
                UnavailabilityReason =
                    UiText.Get("error.ocr.package", languageTag);
            }
        }
        catch (Exception exception)
        {
            UnavailabilityReason =
                UiText.Get("error.ocr.start", "Windows OCR", GetInnermostMessage(exception));
        }
    }

    public string EngineName => $"Windows OCR ({_languageTag})";

    public bool IsAvailable => !_disposed && _engine is not null;

    public string? UnavailabilityReason { get; }

    public async Task<OcrRecognitionResult> RecognizeAsync(
        System.Drawing.Bitmap image,
        CancellationToken cancellationToken = default,
        int? maximumDetectionSize = 960)
    {
        ArgumentNullException.ThrowIfNull(image);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_engine is null)
        {
            throw new InvalidOperationException(
                UnavailabilityReason ?? UiText.Get("error.ocr.none"));
        }

        var originalWidth = image.Width;
        var originalHeight = image.Height;
        if (cancellationToken.IsCancellationRequested)
        {
            return OcrRecognitionResult.Canceled(originalWidth, originalHeight);
        }

        try
        {
            await _runLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return OcrRecognitionResult.Canceled(originalWidth, originalHeight);
        }

        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            using var scaled = ResizeForRecognition(image, maximumDetectionSize);
            var source = scaled ?? image;
            var result = await RecognizeCoreAsync(source, cancellationToken).ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested)
            {
                return OcrRecognitionResult.Canceled(originalWidth, originalHeight);
            }

            return ConvertResult(
                result,
                source.Width,
                source.Height,
                originalWidth,
                originalHeight);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return OcrRecognitionResult.Canceled(originalWidth, originalHeight);
        }
        finally
        {
            _runLock.Release();
        }
    }

    private async Task<OcrResult> RecognizeCoreAsync(
        System.Drawing.Bitmap image,
        CancellationToken cancellationToken)
    {
        byte[] encoded;
        using (var memory = new MemoryStream())
        {
            // Focused captures are short-lived and do not benefit from costly
            // PNG compression. BMP substantially reduces preprocessing latency;
            // large monitor images retain PNG to avoid a very large byte array.
            var format = (long)image.Width * image.Height <= FastBitmapEncodingPixelLimit
                ? ImageFormat.Bmp
                : ImageFormat.Png;
            image.Save(memory, format);
            encoded = memory.ToArray();
        }

        cancellationToken.ThrowIfCancellationRequested();
        using var randomAccess = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(randomAccess))
        {
            writer.WriteBytes(encoded);
            _ = await writer.StoreAsync();
            writer.DetachStream();
        }

        randomAccess.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(randomAccess);
        using var bitmap = await decoder.GetSoftwareBitmapAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Ignore);
        cancellationToken.ThrowIfCancellationRequested();
        return await _engine!.RecognizeAsync(bitmap);
    }

    private static OcrRecognitionResult ConvertResult(
        OcrResult result,
        int sourceWidth,
        int sourceHeight,
        int originalWidth,
        int originalHeight)
    {
        var scaleX = originalWidth / (double)Math.Max(1, sourceWidth);
        var scaleY = originalHeight / (double)Math.Max(1, sourceHeight);
        var angle = result.TextAngle ?? 0d;
        var regions = new List<OcrTextRegion>();
        foreach (var line in result.Lines)
        {
            foreach (var word in line.Words)
            {
                var text = word.Text?.Trim();
                var rectangle = word.BoundingRect;
                if (string.IsNullOrWhiteSpace(text) ||
                    rectangle.Width <= 0d || rectangle.Height <= 0d)
                {
                    continue;
                }

                var polygon = CreatePolygon(
                    rectangle.X,
                    rectangle.Y,
                    rectangle.Width,
                    rectangle.Height,
                    angle,
                    sourceWidth,
                    sourceHeight)
                    .Select(point => new OcrPoint(
                        (float)(point.X * scaleX),
                        (float)(point.Y * scaleY)))
                    .ToArray();
                var left = polygon.Min(point => point.X);
                var top = polygon.Min(point => point.Y);
                var right = polygon.Max(point => point.X);
                var bottom = polygon.Max(point => point.Y);
                if (right <= left || bottom <= top) continue;
                regions.Add(new OcrTextRegion(
                    text,
                    UnmeasuredConfidence,
                    new OcrBounds(left, top, right - left, bottom - top),
                    (float)angle,
                    polygon));
            }
        }

        if (regions.Count == 0)
        {
            return OcrRecognitionResult.Empty(originalWidth, originalHeight);
        }

        var textResult = string.IsNullOrWhiteSpace(result.Text)
            ? string.Join(Environment.NewLine, regions.Select(region => region.Text))
            : result.Text.Trim();
        return new OcrRecognitionResult(
            textResult,
            regions,
            originalWidth,
            originalHeight);
    }

    private static OcrPoint[] CreatePolygon(
        double x,
        double y,
        double width,
        double height,
        double angleDegrees,
        int imageWidth,
        int imageHeight)
    {
        var points = new[]
        {
            new OcrPoint((float)x, (float)y),
            new OcrPoint((float)(x + width), (float)y),
            new OcrPoint((float)(x + width), (float)(y + height)),
            new OcrPoint((float)x, (float)(y + height))
        };
        if (Math.Abs(angleDegrees) < 0.01d) return points;

        var radians = angleDegrees * Math.PI / 180d;
        var cosine = Math.Cos(radians);
        var sine = Math.Sin(radians);
        var centerX = imageWidth / 2d;
        var centerY = imageHeight / 2d;
        return points.Select(point =>
        {
            var offsetX = point.X - centerX;
            var offsetY = point.Y - centerY;
            return new OcrPoint(
                (float)(centerX + offsetX * cosine - offsetY * sine),
                (float)(centerY + offsetX * sine + offsetY * cosine));
        }).ToArray();
    }

    private static System.Drawing.Bitmap? ResizeForRecognition(
        System.Drawing.Bitmap source,
        int? requestedMaximum)
    {
        var engineMaximum = (int)Math.Min(int.MaxValue, OcrEngine.MaxImageDimension);
        var maximum = Math.Min(engineMaximum,
            requestedMaximum is > 0 ? requestedMaximum.Value : engineMaximum);
        var longest = Math.Max(source.Width, source.Height);
        if (longest <= maximum) return null;

        var scale = maximum / (double)longest;
        var width = Math.Max(1, (int)Math.Round(source.Width * scale));
        var height = Math.Max(1, (int)Math.Round(source.Height * scale));
        var result = new System.Drawing.Bitmap(width, height, PixelFormat.Format32bppArgb);
        using var graphics = System.Drawing.Graphics.FromImage(result);
        graphics.CompositingMode = CompositingMode.SourceCopy;
        graphics.CompositingQuality = CompositingQuality.HighQuality;
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        graphics.DrawImage(source, new System.Drawing.Rectangle(0, 0, width, height));
        return result;
    }

    private static string GetInnermostMessage(Exception exception)
    {
        while (exception.InnerException is not null) exception = exception.InnerException;
        return exception.Message;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (!_runLock.Wait(TimeSpan.FromSeconds(2)))
        {
            // WinRT OCR may still be finishing on a background thread. Keep the
            // semaphore alive so that operation can release it safely; process
            // shutdown will reclaim the remaining native resources.
            GC.SuppressFinalize(this);
            return;
        }

        _runLock.Release();
        _runLock.Dispose();
    }
}
