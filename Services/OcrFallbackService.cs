using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using ChineseView.Models;
using ChineseView.Settings;

namespace ChineseView.Services;

/// <summary>Reads the text around the cursor, or a whole monitor, from a screen capture.</summary>
public sealed class OcrFallbackService(
    ScreenCaptureService captureService,
    IOcrRecognitionService fastRecognitionService,
    IOcrRecognitionService precisionRecognitionService,
    OcrTextContextBuilder contextBuilder) : IDisposable
{
    private bool _disposed;

    /// <param name="visualMapReady">
    /// Receives the capture when it has text but none under the cursor, so the
    /// caller can offer visual selection. Successful lookups never copy it.
    /// </param>
    public async Task<HoverResult?> TryExtractAsync(
        ScreenPoint position,
        OcrQualityMode quality,
        Action? captureCompleted = null,
        CancellationToken cancellationToken = default,
        Action<OcrVisualMap>? visualMapReady = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (cancellationToken.IsCancellationRequested) return null;

        var profile = GetProfile(quality);
        using var capture = captureService.CaptureAround(position, profile.Width, profile.Height);
        captureCompleted?.Invoke();
        using var scaled = profile.Scale > 1d ? ScaleBitmap(capture.Bitmap, profile.Scale) : null;
        var image = scaled ?? capture.Bitmap;
        var recognition = await RecognizeAsync(
            image, Math.Max(image.Width, image.Height), quality, cancellationToken).ConfigureAwait(false);
        if (recognition.IsCanceled || cancellationToken.IsCancellationRequested) return null;

        var result = contextBuilder.BuildHoverResult(recognition, capture);
        if (result is null && visualMapReady is not null && recognition.HasText)
        {
            visualMapReady(OcrVisualMap.Create(capture.Bitmap, capture.ScreenBounds, recognition));
        }

        return result;
    }

    public async Task<OcrVisualMap?> CaptureSelectionMapAsync(
        ScreenPoint position,
        OcrQualityMode quality,
        Action? captureCompleted = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var capture = captureService.CaptureMonitor(position);
        captureCompleted?.Invoke();
        var recognition = await RecognizeAsync(
            capture.Bitmap, GetProfile(quality).MonitorDetectionSize, quality, cancellationToken)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return recognition.HasText
            ? OcrVisualMap.Create(capture.Bitmap, capture.ScreenBounds, recognition)
            : null;
    }

    private async Task<OcrRecognitionResult> RecognizeAsync(
        System.Drawing.Bitmap image,
        int maximumDetectionSize,
        OcrQualityMode quality,
        CancellationToken cancellationToken)
    {
        IOcrRecognitionService[] order = quality == OcrQualityMode.Fast
            ? [fastRecognitionService, precisionRecognitionService]
            : [precisionRecognitionService, fastRecognitionService];
        var engines = order.Where(engine => engine.IsAvailable).ToArray();
        // Fast runs a single engine: Windows, or PP-OCR when Windows lacks Chinese.
        if (quality == OcrQualityMode.Fast) engines = engines.Take(1).ToArray();
        if (engines.Length == 0)
        {
            throw new InvalidOperationException(string.Join(" ", order
                .Select(engine => engine.UnavailabilityReason)
                .Where(reason => !string.IsNullOrWhiteSpace(reason))
                .DefaultIfEmpty(UiText.Get("error.ocr.none"))));
        }

        for (var index = 0; ; index++)
        {
            var isLast = index == engines.Length - 1;
            try
            {
                var result = await engines[index]
                    .RecognizeAsync(image, cancellationToken, maximumDetectionSize)
                    .ConfigureAwait(false);
                if (isLast || result.HasText || result.IsCanceled) return result;
            }
            catch (Exception) when (!isLast && !cancellationToken.IsCancellationRequested)
            {
                // The next engine gets its chance; the last one reports its error.
            }
        }
    }

    private static RecognitionProfile GetProfile(OcrQualityMode quality) => quality switch
    {
        OcrQualityMode.Fast => new RecognitionProfile(720, 300, 1d, 1280),
        OcrQualityMode.Accurate => new RecognitionProfile(960, 420, 2d, 2560),
        _ => new RecognitionProfile(960, 420, 1.25d, 1920)
    };

    private static System.Drawing.Bitmap ScaleBitmap(System.Drawing.Bitmap source, double scale)
    {
        var width = Math.Max(1, (int)Math.Round(source.Width * scale));
        var height = Math.Max(1, (int)Math.Round(source.Height * scale));
        var result = new System.Drawing.Bitmap(width, height, PixelFormat.Format32bppArgb);
        using var graphics = System.Drawing.Graphics.FromImage(result);
        graphics.CompositingMode = CompositingMode.SourceCopy;
        graphics.CompositingQuality = CompositingQuality.HighQuality;
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        graphics.DrawImage(
            source,
            new System.Drawing.Rectangle(0, 0, width, height),
            new System.Drawing.Rectangle(0, 0, source.Width, source.Height),
            System.Drawing.GraphicsUnit.Pixel);
        return result;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        fastRecognitionService.Dispose();
        precisionRecognitionService.Dispose();
    }

    private readonly record struct RecognitionProfile(
        int Width,
        int Height,
        double Scale,
        int MonitorDetectionSize);
}
