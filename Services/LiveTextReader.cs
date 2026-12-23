using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Imaging;
using ChineseView.Models;
using ChineseView.Platform;

namespace ChineseView.Services;

/// <summary>The Chinese text found so far on one monitor.</summary>
public sealed record LiveText(CaptureBounds ScreenBounds, OcrRecognitionResult Recognition);

/// <summary>
/// Watches the monitor under the cursor and reads the parts that changed once they
/// have been still for a moment. Captures stay in memory and are never saved.
/// </summary>
public sealed class LiveTextReader : IDisposable
{
    private const int StillDelayMilliseconds = 400;
    // Changes that follow each other, as in a video, do not announce a reading.
    private const int CalmTime = 1000;
    // Enough to see that the text is being marked, without redrawing for each one.
    private const int FirstLines = 6;
    private const int ActiveInterval = 250;
    private const int QuietInterval = 500;
    private const int RetryInterval = 3000;

    private readonly PaddleOcrRecognitionService _engine;
    private readonly Func<bool> _canRead;
    private readonly Func<ScreenPoint> _getCursor;
    private readonly Func<ScreenPoint, bool> _isExcluded;
    private readonly Func<long> _getIdleTime;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Dictionary<CaptureBounds, LiveTextPage> _pages = [];
    private readonly Queue<(LiveTextPage Page, CaptureBounds Area)> _areas = [];
    private Task? _loop;
    private Bitmap? _frame;
    private volatile LiveText? _current;
    private bool _disposed;

    /// <param name="isExcluded">Whether the application at a point must be left alone.</param>
    /// <param name="getIdleTime">Milliseconds since the mouse or the keyboard were last used.</param>
    public LiveTextReader(
        PaddleOcrRecognitionService engine,
        Func<bool> canRead,
        Func<ScreenPoint> getCursor,
        Func<ScreenPoint, bool>? isExcluded = null,
        Func<long>? getIdleTime = null)
    {
        _engine = engine;
        _canRead = canRead;
        _getCursor = getCursor;
        _isExcluded = isExcluded ?? (static _ => false);
        _getIdleTime = getIdleTime ?? NativeMethods.GetIdleTime;
    }

    /// <summary>Raised on a background thread. Null means that nothing should be shown.</summary>
    public event Action<LiveText?>? Changed;

    public LiveText? Current => _current;

    /// <summary>How many times the OCR ran, and over how many pixels.</summary>
    public int ReadingCount { get; private set; }

    public long PixelsRead { get; private set; }

    /// <summary>How many times the screen was compared with the previous one.</summary>
    public int CaptureCount { get; private set; }

    /// <summary>The longer the screen has been still, the less often it is looked at.</summary>
    /// <param name="stillTime">Milliseconds since the last change.</param>
    public static int GetInterval(long stillTime) => stillTime switch
    {
        <= 10_000 => ActiveInterval,
        <= 60_000 => QuietInterval,
        <= 300_000 => 1000,
        _ => 3000
    };

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _loop ??= Task.Run(() => RunAsync(_lifetime.Token));
    }

    private async Task RunAsync(CancellationToken cancellation)
    {
        Reading? reading = null;
        var lastChange = Environment.TickCount64 - CalmTime;
        while (!cancellation.IsCancellationRequested)
        {
            var interval = ActiveInterval;
            try
            {
                if (_canRead())
                {
                    var bounds = ScreenCaptureService.GetMonitorBounds(_getCursor());
                    var page = GetPage(bounds);
                    var now = Environment.TickCount64;
                    var previousChange = lastChange;
                    if (reading is { Task.IsCompleted: true })
                    {
                        var finished = reading;
                        reading = null;
                        var result = await finished.Task.ConfigureAwait(false);
                        // Look again first: the screen may have moved on meanwhile.
                        if (Capture(bounds, page, now)) lastChange = now;
                        if (!result.IsCanceled)
                        {
                            finished.Page.Replace(finished.Area, result, finished.IsCovered);
                        }
                    }
                    else if (Capture(bounds, page, now))
                    {
                        lastChange = now;
                    }

                    if (lastChange - previousChange >= CalmTime) Prepare(bounds.Width, cancellation);
                    page.DropChangedLines();
                    reading?.AddLines();
                    reading ??= StartReading(page, bounds, now, cancellation);
                    Publish(new LiveText(bounds, page.GetChineseText(line => IsExcluded(line, bounds))));
                    interval = GetInterval(now - lastChange);
                }
                else if (_pages.Count > 0)
                {
                    _pages.Clear();
                    _areas.Clear();
                    _frame?.Dispose();
                    _frame = null;
                    Publish(null);
                }
            }
            catch (Exception) when (!cancellation.IsCancellationRequested)
            {
                // The screen cannot be captured while it is locked or while Windows
                // asks for permission, and the monitor may have just been unplugged.
                reading = null;
                Publish(null);
                interval = RetryInterval;
            }

            await WaitAsync(interval, reading?.WaitForNewsAsync(), cancellation).ConfigureAwait(false);
        }

        // The bitmap being read must outlive the engine's work on it.
        if (reading is not null) await Task.WhenAny(reading.Task).ConfigureAwait(false);
        _frame?.Dispose();
        _frame = null;
    }

    /// <summary>The screen has to be still before reading it, and the model can be loaded meanwhile.</summary>
    private void Prepare(int screenSize, CancellationToken cancellation) =>
        // If it fails, so will the reading, which knows what to do.
        _ = _engine.PrepareAsync(screenSize, cancellation).ContinueWith(
            task => _ = task.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);

    /// <summary>Waits for the next look, unless a reading has something new or someone uses the computer before.</summary>
    private async Task WaitAsync(int interval, Task? reading, CancellationToken cancellation)
    {
        var start = Environment.TickCount64;
        for (var waited = 0L; waited < interval && !cancellation.IsCancellationRequested; waited = Environment.TickCount64 - start)
        {
            // Almost everything that changes the screen follows a click, a key or the wheel.
            if (waited >= QuietInterval && _getIdleTime() < waited) return;
            var delay = Task.Delay((int)Math.Min(ActiveInterval, interval - waited), CancellationToken.None);
            if (reading is null || reading.IsCompleted) await delay.ConfigureAwait(false);
            else if (await Task.WhenAny(delay, reading).ConfigureAwait(false) == reading) return;
        }
    }

    private LiveTextPage GetPage(CaptureBounds bounds)
    {
        if (_pages.TryGetValue(bounds, out var page)) return page;
        page = new LiveTextPage(bounds.Width, bounds.Height);
        _pages.Add(bounds, page);
        return page;
    }

    private bool Capture(CaptureBounds bounds, LiveTextPage page, long now)
    {
        if (_frame is null || _frame.Width != bounds.Width || _frame.Height != bounds.Height)
        {
            _frame?.Dispose();
            _frame = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppRgb);
        }

        CaptureCount++;
        var covered = OwnWindows.GetVisibleBounds(bounds);
        using (var graphics = Graphics.FromImage(_frame))
        {
            graphics.CopyFromScreen(bounds.X, bounds.Y, 0, 0, _frame.Size, CopyPixelOperation.SourceCopy);
            foreach (var taskbar in ScreenApplications.FindTaskbars(bounds))
                graphics.FillRectangle(Brushes.Black, taskbar.X, taskbar.Y, taskbar.Width, taskbar.Height);
        }

        // One of our windows may have opened or closed during the capture.
        covered = [.. covered, .. OwnWindows.GetVisibleBounds(bounds)];
        var data = _frame.LockBits(
            new Rectangle(Point.Empty, _frame.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            unsafe
            {
                return page.Changes.Update(
                    new ReadOnlySpan<byte>((void*)data.Scan0, data.Stride * data.Height), data.Stride, covered, now);
            }
        }
        finally
        {
            _frame.UnlockBits(data);
        }
    }

    private Reading? StartReading(LiveTextPage page, CaptureBounds screen, long now, CancellationToken cancellation)
    {
        // The frame belongs to the monitor under the cursor. Areas left on another
        // one are looked at again when the cursor returns.
        foreach (var settled in page.Changes.TakeSettled(now, StillDelayMilliseconds)) _areas.Enqueue((page, settled));
        while (_areas.TryDequeue(out var next))
        {
            if (!ReferenceEquals(next.Page, page))
            {
                next.Page.Changes.MarkUnread(next.Area);
                continue;
            }

            if (IsExcluded(next.Area, screen)) continue;
            var area = page.IncludeWholeLines(next.Area);
            var image = _frame!.Clone(
                new Rectangle(area.X, area.Y, area.Width, area.Height), PixelFormat.Format24bppRgb);
            ReadingCount++;
            PixelsRead += (long)area.Width * area.Height;
            var cursor = _getCursor();
            return new Reading(page, area, page.Changes.CopyCovered(), lineRead => ReadAsync(
                image, _frame.Width, new OcrPoint(cursor.X - screen.X - area.X, cursor.Y - screen.Y - area.Y), lineRead, cancellation));
        }

        return null;
    }

    /// <summary>Whether excluded applications fill an area, so reading it would be useless.</summary>
    private bool IsExcluded(CaptureBounds area, CaptureBounds screen)
    {
        const int Step = 2 * ScreenChangeTracker.TileSize;
        for (var y = area.Y + Step / 4; y < area.Bottom; y += Step)
        for (var x = area.X + Step / 4; x < area.Right; x += Step)
        {
            if (!_isExcluded(new ScreenPoint(screen.X + x, screen.Y + y))) return false;
        }

        return true;
    }

    /// <summary>Whether any part of a line is over an excluded application.</summary>
    private bool IsExcluded(OcrBounds line, CaptureBounds screen)
    {
        var y = screen.Y + (int)(line.Y + line.Height / 2);
        return new[] { line.X + 1, line.X + line.Width / 2, line.Right - 1 }
            .Any(x => _isExcluded(new ScreenPoint(screen.X + (int)x, y)));
    }

    private async Task<OcrRecognitionResult> ReadAsync(
        Bitmap image, int screenSize, OcrPoint focus, Action<OcrTextRegion> lineRead, CancellationToken cancellation)
    {
        using (image)
        {
            return await _engine
                .RecognizeScreenAsync(image, screenSize, cancellation, focus, lineRead)
                .ConfigureAwait(false);
        }
    }

    private void Publish(LiveText? text)
    {
        var previous = _current;
        if (text is { Recognition.HasText: false }) text = null;
        if (text is null && previous is null ||
            text is not null && previous is not null && text.ScreenBounds == previous.ScreenBounds &&
            text.Recognition.Regions.SequenceEqual(previous.Recognition.Regions, ReferenceEqualityComparer.Instance)) return;
        _current = text;
        Changed?.Invoke(text);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _lifetime.Cancel();
        if (_loop?.Wait(TimeSpan.FromSeconds(2)) != false) _lifetime.Dispose();
    }

    /// <summary>A reading in progress. Its first lines are shown before the last ones are read.</summary>
    private sealed class Reading
    {
        private readonly ConcurrentQueue<OcrTextRegion> _lines = [];
        private readonly TaskCompletionSource _firstLines = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _count;

        public Reading(
            LiveTextPage page, CaptureBounds area, Func<OcrBounds, bool> isCovered,
            Func<Action<OcrTextRegion>, Task<OcrRecognitionResult>> read)
        {
            (Page, Area, IsCovered) = (page, area, isCovered);
            Task = read(line =>
            {
                _lines.Enqueue(line);
                if (Interlocked.Increment(ref _count) == FirstLines) _firstLines.TrySetResult();
            });
        }

        public LiveTextPage Page { get; }

        public CaptureBounds Area { get; }

        public Func<OcrBounds, bool> IsCovered { get; }

        public Task<OcrRecognitionResult> Task { get; }

        public Task WaitForNewsAsync() => _firstLines.Task.IsCompleted ? Task : System.Threading.Tasks.Task.WhenAny(Task, _firstLines.Task);

        public void AddLines()
        {
            while (_lines.TryDequeue(out var line)) Page.Add(Area, line, IsCovered);
        }
    }
}
