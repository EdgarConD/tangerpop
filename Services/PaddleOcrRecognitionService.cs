using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using ChineseView.Models;
using Sdcb.SimdPaddleOCR;
using Sdcb.SimdPaddleOCR.Models.ChineseV6Small;

namespace ChineseView.Services;

/// <summary>
/// Local PP-OCRv6 small implementation in managed code. The model is loaded to read
/// and released after a while without reading: it takes some 250 MB, and loading it
/// again only a few hundredths of a second. Readings are serialized.
/// </summary>
public sealed class PaddleOcrRecognitionService : IOcrRecognitionService
{
    // Larger images are reduced to the detector size and smaller ones stay as they
    // are, so two sizes are enough. Each one has its own work buffers.
    private static readonly int[] DetectionSizes = [1920, 2560];
    private static readonly PaddleOcrRunOptions RunOptions = new() { ReturnCtcAlignment = true };
    private readonly SemaphoreSlim _runLock = new(1, 1);
    private readonly object _stateLock = new();
    private readonly Dictionary<int, PaddleOcrAll> _engines = [];
    private readonly ScreenLineRecognizer _screenRecognizer = new();
    private readonly TimeSpan _idleTime;
    private readonly Timer _idleTimer;

    private PaddleOcrModelSet? _models;
    private string? _unavailabilityReason;
    private bool _isWarm;
    private bool _disposed;

    /// <param name="idleTime">How long the model stays in memory after a reading.</param>
    public PaddleOcrRecognitionService(TimeSpan? idleTime = null)
    {
        _idleTime = idleTime ?? TimeSpan.FromSeconds(30);
        _idleTimer = new Timer(_ => ReleaseModel());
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
        () => RecognizeCore(image, image.Width, image.Height, maximumDetectionSize, cancellationToken),
        cancellationToken);

    /// <summary>Reads part of the screen, without reading again the lines it already knows.</summary>
    public Task<OcrRecognitionResult> RecognizeScreenAsync(
        System.Drawing.Bitmap image,
        int screenSize,
        CancellationToken cancellationToken,
        OcrPoint? focus = null,
        Action<OcrTextRegion>? lineRead = null) => RunAsync(
        image,
        () => RecognizeScreenCore(image, screenSize, focus, lineRead, cancellationToken),
        cancellationToken);

    /// <summary>Loads the model for a reading that will probably come, so that it does not have to wait.</summary>
    public async Task PrepareAsync(int screenSize, CancellationToken cancellationToken)
    {
        if (!IsAvailable || (_isWarm && IsLoaded)) return;
        await _runLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await Task.Run(() =>
            {
                var engine = EnsureEngine(screenSize);
                if (!_isWarm) ScreenLineRecognizer.WarmUp(engine);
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
        lock (_stateLock)
        {
            if (!_disposed) _idleTimer.Change(_idleTime, Timeout.InfiniteTimeSpan);
        }

        _runLock.Release();
    }

    private void ReleaseModel()
    {
        // A reading that is running, or about to, starts the wait again when it ends.
        try
        {
            if (!_runLock.Wait(0)) return;
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        try
        {
            DisposeEngines();
        }
        finally
        {
            _runLock.Release();
        }

        // Nothing else asks for this much memory, so it would not be returned for long.
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }

    private void DisposeEngines()
    {
        lock (_stateLock)
        {
            foreach (var engine in _engines.Values) engine.Dispose();
            _engines.Clear();
            _models?.Dispose();
            _models = null;
        }
    }

    private OcrRecognitionResult RecognizeScreenCore(
        System.Drawing.Bitmap image,
        int screenSize,
        OcrPoint? focus,
        Action<OcrTextRegion>? lineRead,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested) return OcrRecognitionResult.Canceled(image.Width, image.Height);
        // One engine for the whole monitor, whatever the size of the part that changed.
        var engine = EnsureEngine(screenSize);
        var pixels = CopyBgrPixels(image, out var stride);
        return _screenRecognizer.Read(
            engine, pixels, image.Width, image.Height, stride, cancellationToken, focus, lineRead);
    }

    private OcrRecognitionResult RecognizeCore(
        System.Drawing.Bitmap image,
        int imageWidth,
        int imageHeight,
        int? maximumDetectionSize,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return OcrRecognitionResult.Canceled(imageWidth, imageHeight);
        }

        var engine = EnsureEngine(maximumDetectionSize);
        if (cancellationToken.IsCancellationRequested)
        {
            return OcrRecognitionResult.Canceled(imageWidth, imageHeight);
        }

        var pixels = CopyBgrPixels(image, out var stride);
        var result = engine.Run(pixels, imageWidth, imageHeight, stride, ImagePixelFormat.Bgr24, RunOptions);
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

    private static byte[] CopyBgrPixels(System.Drawing.Bitmap image, out int stride)
    {
        var data = image.LockBits(
            new System.Drawing.Rectangle(0, 0, image.Width, image.Height),
            ImageLockMode.ReadOnly,
            PixelFormat.Format24bppRgb);
        try
        {
            stride = Math.Abs(data.Stride);
            var pixels = new byte[stride * image.Height];
            for (var row = 0; row < image.Height; row++)
            {
                Marshal.Copy(data.Scan0 + row * data.Stride, pixels, row * stride, stride);
            }

            return pixels;
        }
        finally
        {
            image.UnlockBits(data);
        }
    }

    private PaddleOcrAll EnsureEngine(int? maximumDetectionSize)
    {
        var requested = maximumDetectionSize ?? DetectionSizes[^1];
        var size = DetectionSizes.FirstOrDefault(candidate => candidate >= requested, DetectionSizes[^1]);

        lock (_stateLock)
        {
            if (_engines.TryGetValue(size, out var existing))
            {
                return existing;
            }

            if (_unavailabilityReason is not null)
            {
                throw new InvalidOperationException(_unavailabilityReason);
            }

            try
            {
                _models ??= PaddleOcrModelSet.Load(ChineseV6SmallModels.Default);
                var engine = new PaddleOcrAll(_models, new PaddleOcrOptions
                {
                    // Needed for vertical text: columns are turned sideways to be
                    // read, and this step puts the upside-down ones right.
                    UseDirectionClassification = true,
                    Detector = new() { LimitSideLength = size, Backend = OcrBackend.Cpu },
                    Classifier = new() { Backend = OcrBackend.Cpu },
                    Recognizer = new() { Backend = OcrBackend.Cpu }
                });
                _engines.Add(size, engine);
                return engine;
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
            _idleTimer.Dispose();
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
            DisposeEngines();
        }
        finally
        {
            _runLock.Release();
            _runLock.Dispose();
        }
    }
}
