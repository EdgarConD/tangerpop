using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using ChineseView.Models;
using Sdcb.SimdPaddleOCR;
using Sdcb.SimdPaddleOCR.Models.ChineseV6Small;
using Sdcb.SimdPaddleOCR.Models.ChineseV6Tiny;

namespace ChineseView.Services;

/// <summary>
/// Local PP-OCRv6 small implementation in managed code. The model is loaded to read
/// and released soon after: it takes some 300 MB, and loading it again only a few
/// hundredths of a second. Readings are serialized.
/// </summary>
public sealed class PaddleOcrRecognitionService : IOcrRecognitionService
{
    // Larger images are reduced to this size and smaller ones stay as they are, so one
    // engine is enough for all. Each engine has work buffers of some 200 MB.
    private const int DetectionSize = 2560;
    // The lines are read by two workers.
    private const int MaximumSessions = 2;
    // More threads find the lines a little sooner, but use the processor more for the same work.
    private static readonly int DetectionThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 6);
    private static readonly PaddleOcrRunOptions RunOptions = new() { ReturnCtcAlignment = true };
    private readonly SemaphoreSlim _runLock = new(1, 1);
    private readonly object _stateLock = new();
    private readonly ScreenLineRecognizer _screenRecognizer = new();
    private readonly TimeSpan _loadedTime;
    private readonly Timer _releaseTimer;

    private PaddleOcrModelSet? _models;
    private PaddleOcrAll? _engine;
    // The tiny model only tells which lines of the screen may be in Chinese.
    private PaddleOcrModelSet? _quickModels;
    private PaddleOcrAll? _quickEngine;
    // Kept between readings, because each capture of a monitor takes several megabytes.
    private byte[] _pixels = [];
    private string? _unavailabilityReason;
    private bool _isWarm;
    private bool _willRelease;
    private bool _disposed;

    /// <param name="loadedTime">
    /// How long the model stays in memory. It counts from the first reading, not from the last:
    /// small readings that never end would keep the buffers of a large one.
    /// </param>
    public PaddleOcrRecognitionService(TimeSpan? loadedTime = null)
    {
        _loadedTime = loadedTime ?? TimeSpan.FromSeconds(3);
        _releaseTimer = new Timer(_ => ReleaseModel());
    }

    public bool IsLoaded
    {
        get
        {
            lock (_stateLock)
            {
                return _models is not null;
            }
        }
    }

    public string EngineName => "PP-OCRv6 small (local)";

    public bool IsAvailable
    {
        get
        {
            lock (_stateLock)
            {
                return !_disposed && _unavailabilityReason is null;
            }
        }
    }

    public string? UnavailabilityReason
    {
        get
        {
            lock (_stateLock)
            {
                return _unavailabilityReason;
            }
        }
    }

    public Task<OcrRecognitionResult> RecognizeAsync(
        System.Drawing.Bitmap image,
        CancellationToken cancellationToken = default,
        int? maximumDetectionSize = 960) => RunAsync(
        image,
        () => RecognizeCore(image, image.Width, image.Height, cancellationToken),
        cancellationToken);

    /// <summary>Reads part of the screen, without reading again the lines it already knows.</summary>
    public Task<OcrRecognitionResult> RecognizeScreenAsync(
        System.Drawing.Bitmap image,
        CancellationToken cancellationToken,
        OcrPoint? focus = null,
        Action<OcrTextRegion>? lineRead = null) => RunAsync(
        image,
        () => RecognizeScreenCore(image, focus, lineRead, cancellationToken),
        cancellationToken);

    /// <summary>Loads the model for a reading that will probably come, so that it does not have to wait.</summary>
    public async Task PrepareAsync(CancellationToken cancellationToken)
    {
        if (!IsAvailable || (_isWarm && IsLoaded)) return;
        await _runLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await Task.Run(() =>
            {
                var engine = EnsureEngine();
                if (!_isWarm) ScreenLineRecognizer.WarmUp(engine, _quickEngine!);
                _isWarm = true;
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            FinishRun();
        }
    }

    private async Task<OcrRecognitionResult> RunAsync(
        System.Drawing.Bitmap image,
        Func<OcrRecognitionResult> recognize,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(image);
        ThrowIfDisposed();

        var imageWidth = image.Width;
        var imageHeight = image.Height;
        if (cancellationToken.IsCancellationRequested)
        {
            return OcrRecognitionResult.Canceled(imageWidth, imageHeight);
        }

        try
        {
            await _runLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return OcrRecognitionResult.Canceled(imageWidth, imageHeight);
        }

        try
        {
            ThrowIfDisposed();
            if (cancellationToken.IsCancellationRequested)
            {
                return OcrRecognitionResult.Canceled(imageWidth, imageHeight);
            }

            // Keep image alive until this awaited worker completes. Copy pixels
            // only after acquiring the engine, so canceled requests waiting in
            // the queue do not retain an unused full-monitor copy.
            // The library cannot interrupt engine.Run. Once scheduled, let the worker
            // finish and report cancellation as data rather than throwing from
            // the worker thread (which interrupts Visual Studio debugging).
            return await Task.Run(recognize).ConfigureAwait(false);
        }
        finally
        {
            FinishRun();
        }
    }

    private void FinishRun()
    {
        ScheduleRelease();
        _runLock.Release();
    }

    private void ScheduleRelease()
    {
        lock (_stateLock)
        {
            if (_disposed || _willRelease) return;
            _willRelease = true;
            _releaseTimer.Change(_loadedTime, Timeout.InfiniteTimeSpan);
        }
    }

    private void ReleaseModel()
    {
        lock (_stateLock)
        {
            _willRelease = false;
        }

        try
        {
            if (!_runLock.Wait(0))
            {
                // It is reading now.
                ScheduleRelease();
                return;
            }
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        try
        {
            DisposeEngine();
        }
        finally
        {
            _runLock.Release();
        }

        // Nothing else asks for this much memory, so it would not be returned for long.
        // Part of the model is only free after its finalizers, which the first pass finds.
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }

    private void DisposeEngine()
    {
        lock (_stateLock)
        {
            _engine?.Dispose();
            _engine = null;
            _models?.Dispose();
            _models = null;
            _quickEngine?.Dispose();
            _quickEngine = null;
            _quickModels?.Dispose();
            _quickModels = null;
            _pixels = [];
        }
    }

    private OcrRecognitionResult RecognizeScreenCore(
        System.Drawing.Bitmap image,
        OcrPoint? focus,
        Action<OcrTextRegion>? lineRead,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested) return OcrRecognitionResult.Canceled(image.Width, image.Height);
        var engine = EnsureEngine();
        var pixels = CopyBgrPixels(image, out var stride);
        return _screenRecognizer.Read(
            engine, _quickEngine!, pixels, image.Width, image.Height, stride, cancellationToken, focus, lineRead);
    }

    private OcrRecognitionResult RecognizeCore(
        System.Drawing.Bitmap image,
        int imageWidth,
        int imageHeight,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return OcrRecognitionResult.Canceled(imageWidth, imageHeight);
        }

        var engine = EnsureEngine();
        if (cancellationToken.IsCancellationRequested)
        {
            return OcrRecognitionResult.Canceled(imageWidth, imageHeight);
        }

        var pixels = CopyBgrPixels(image, out var stride);
        var result = engine.Run(pixels.AsSpan(0, stride * imageHeight), imageWidth, imageHeight, stride, ImagePixelFormat.Bgr24, RunOptions);
        if (cancellationToken.IsCancellationRequested)
        {
            return OcrRecognitionResult.Canceled(imageWidth, imageHeight);
        }

        var regions = result.Lines
            .Where(line => !string.IsNullOrWhiteSpace(line.Text))
            .Select(line => ConvertLine(line, imageWidth, imageHeight))
            .ToArray();
        return regions.Length == 0
            ? OcrRecognitionResult.Empty(imageWidth, imageHeight)
            : new OcrRecognitionResult(
                string.Join(Environment.NewLine, regions.Select(region => region.Text)),
                regions,
                imageWidth,
                imageHeight);
    }

    /// <summary>The result is valid until the next reading.</summary>
    private byte[] CopyBgrPixels(System.Drawing.Bitmap image, out int stride)
    {
        var data = image.LockBits(
            new System.Drawing.Rectangle(0, 0, image.Width, image.Height),
            ImageLockMode.ReadOnly,
            PixelFormat.Format24bppRgb);
        try
        {
            stride = Math.Abs(data.Stride);
            if (_pixels.Length < stride * image.Height) _pixels = new byte[stride * image.Height];
            for (var row = 0; row < image.Height; row++)
            {
                Marshal.Copy(data.Scan0 + row * data.Stride, _pixels, row * stride, stride);
            }

            return _pixels;
        }
        finally
        {
            image.UnlockBits(data);
        }
    }

    private PaddleOcrAll EnsureEngine()
    {
        lock (_stateLock)
        {
            if (_engine is not null) return _engine;

            if (_unavailabilityReason is not null)
            {
                throw new InvalidOperationException(_unavailabilityReason);
            }

            try
            {
                _models ??= PaddleOcrModelSet.Load(ChineseV6SmallModels.Default);
                _quickModels ??= PaddleOcrModelSet.Load(ChineseV6TinyModels.Default);
                _quickEngine ??= new PaddleOcrAll(_quickModels, new PaddleOcrOptions
                {
                    // Without these, it would load Vulkan and the graphics driver, some 60 MB that stay.
                    UseDirectionClassification = false,
                    DetIntraOpThreads = 1,
                    Detector = new() { MaxPooledSessions = 1, Backend = OcrBackend.Cpu },
                    Classifier = new() { MaxPooledSessions = 1, Backend = OcrBackend.Cpu },
                    Recognizer = new() { MaxPooledSessions = MaximumSessions, Backend = OcrBackend.Cpu }
                });
                _engine = new PaddleOcrAll(_models, new PaddleOcrOptions
                {
                    DetIntraOpThreads = DetectionThreads,
                    // Needed for vertical text: columns are turned sideways to be
                    // read, and this step puts the upside-down ones right.
                    UseDirectionClassification = true,
                    Detector = new() { LimitSideLength = DetectionSize, MaxPooledSessions = 1, Backend = OcrBackend.Cpu },
                    Classifier = new() { MaxPooledSessions = MaximumSessions, Backend = OcrBackend.Cpu },
                    Recognizer = new() { MaxPooledSessions = MaximumSessions, Backend = OcrBackend.Cpu }
                });
                return _engine;
            }
            catch (Exception exception)
            {
                _unavailabilityReason =
                    UiText.Get("error.ocr.start", EngineName, GetInnermostMessage(exception));
                throw new InvalidOperationException(_unavailabilityReason, exception);
            }
        }
    }

    private static OcrTextRegion ConvertLine(
        PaddleOcrLine line,
        int imageWidth,
        int imageHeight)
    {
        var box = line.Box;
        OcrPoint[] polygon =
        [
            new(box.X1, box.Y1),
            new(box.X2, box.Y2),
            new(box.X3, box.Y3),
            new(box.X4, box.Y4)
        ];
        var minX = Math.Clamp(polygon.Min(point => point.X), 0f, imageWidth);
        var minY = Math.Clamp(polygon.Min(point => point.Y), 0f, imageHeight);
        var maxX = Math.Clamp(polygon.Max(point => point.X), 0f, imageWidth);
        var maxY = Math.Clamp(polygon.Max(point => point.Y), 0f, imageHeight);
        var angle = Math.Atan2(box.Y2 - box.Y1, box.X2 - box.X1) * 180d / Math.PI;

        return new OcrTextRegion(
            line.Text.Trim(),
            Math.Clamp(line.RecognitionScore, 0f, 1f),
            new OcrBounds(minX, minY, Math.Max(0f, maxX - minX), Math.Max(0f, maxY - minY)),
            (float)angle,
            polygon)
        {
            CharacterBoundaries = line.AppliedRotationDegrees == 0 && maxX - minX > maxY - minY
                ? OcrCharacterLayout.GetBoundaries(
                    line.Text, line.CtcSpans, line.RecognitionTimeSteps,
                    line.RecognitionContentWidth, line.RecognitionTensorWidth)
                : null
        };
    }

    private static string GetInnermostMessage(Exception exception)
    {
        while (exception.InnerException is not null)
        {
            exception = exception.InnerException;
        }

        return exception.Message;
    }

    private void ThrowIfDisposed()
    {
        lock (_stateLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
        }
    }

    public void Dispose()
    {
        lock (_stateLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _releaseTimer.Dispose();
        }

        if (!_runLock.Wait(TimeSpan.FromSeconds(2)))
        {
            // Inference is synchronous once started. Avoid blocking the
            // application exit and leave the lock alive for the finishing call.
            GC.SuppressFinalize(this);
            return;
        }

        try
        {
            DisposeEngine();
        }
        finally
        {
            _runLock.Release();
            _runLock.Dispose();
        }
    }
}
