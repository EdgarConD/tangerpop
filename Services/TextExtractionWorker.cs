using ChineseView.Models;

namespace ChineseView.Services;

public sealed class TextExtractionWorker : IDisposable
{
    private readonly object _gate = new();
    private readonly Func<ScreenPoint, HoverResult> _extract;
    private readonly Thread _thread;
    private ExtractionRequest? _pending;
    private ExtractionRequest? _active;
    private bool _disposed;

    public TextExtractionWorker(TextExtractionService service)
        : this((service ?? throw new ArgumentNullException(nameof(service))).ExtractAt)
    {
    }

    internal TextExtractionWorker(Func<ScreenPoint, HoverResult> extract)
    {
        _extract = extract ?? throw new ArgumentNullException(nameof(extract));
        _thread = new Thread(ProcessRequests)
        {
            IsBackground = true,
            Name = "ChineseView UI Automation"
        };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    /// <summary>
    /// Queues the latest cursor position. Cancellation abandons its result; an
    /// already-running UI Automation call must finish on the worker thread.
    /// Only one pending request is retained, so a stalled provider cannot build
    /// up a backlog of obsolete positions.
    /// </summary>
    public Task<HoverResult> ExtractAsync(
        ScreenPoint position,
        CancellationToken cancellationToken = default)
    {
        ExtractionRequest request;
        ExtractionRequest? superseded;

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (cancellationToken.IsCancellationRequested)
            {
                return Task.FromCanceled<HoverResult>(cancellationToken);
            }

            request = new ExtractionRequest(position, cancellationToken);
            superseded = _pending;
            _pending = request;
            Monitor.Pulse(_gate);
        }

        superseded?.Cancel();
        superseded?.Dispose();
        return request.Completion.Task;
    }

    public void Dispose()
    {
        ExtractionRequest? pending;
        ExtractionRequest? active;

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            pending = _pending;
            _pending = null;
            active = _active;
            Monitor.PulseAll(_gate);
        }

        pending?.Cancel();
        pending?.Dispose();
        active?.Cancel();
        active?.Dispose();

        if (Thread.CurrentThread != _thread)
        {
            _thread.Join(TimeSpan.FromSeconds(2));
        }

        // The gate has no native resources to dispose. If COM is still blocked,
        // the background thread exits safely as soon as that call returns.
        GC.SuppressFinalize(this);
    }

    private void ProcessRequests()
    {
        while (true)
        {
            ExtractionRequest request;

            lock (_gate)
            {
                while (_pending is null && !_disposed)
                {
                    Monitor.Wait(_gate);
                }

                if (_disposed)
                {
                    return;
                }

                request = _pending!;
                _pending = null;
                _active = request;
            }

            try
            {
                if (!request.Completion.Task.IsCompleted)
                {
                    var result = _extract(request.Position);
                    request.Completion.TrySetResult(result);
                }
            }
            catch (Exception exception)
            {
                request.Completion.TrySetException(exception);
            }
            finally
            {
                request.Dispose();

                lock (_gate)
                {
                    _active = null;
                }
            }
        }
    }

    private sealed class ExtractionRequest : IDisposable
    {
        private readonly CancellationToken _cancellationToken;
        private readonly CancellationTokenRegistration _registration;
        private int _registrationDisposed;

        public ExtractionRequest(ScreenPoint position, CancellationToken cancellationToken)
        {
            Position = position;
            _cancellationToken = cancellationToken;
            Completion = new TaskCompletionSource<HoverResult>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            _registration = cancellationToken.UnsafeRegister(
                static state => ((ExtractionRequest)state!).Cancel(), this);
        }

        public ScreenPoint Position { get; }
        public TaskCompletionSource<HoverResult> Completion { get; }

        public void Cancel() => Completion.TrySetCanceled(_cancellationToken);

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _registrationDisposed, 1) == 0)
            {
                // Do not wait for a racing cancellation callback during shutdown.
                _registration.Unregister();
            }
        }
    }
}
