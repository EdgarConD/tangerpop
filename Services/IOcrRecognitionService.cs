using ChineseView.Models;

namespace ChineseView.Services;

/// <summary>Recognizes text locally from an in-memory image.</summary>
public interface IOcrRecognitionService : IDisposable
{
    string EngineName { get; }
    bool IsAvailable { get; }
    string? UnavailabilityReason { get; }

    /// <summary>
    /// Cancellation is reported by IsCanceled instead of throwing from a native
    /// inference worker. A running native inference finishes before returning.
    /// </summary>
    Task<OcrRecognitionResult> RecognizeAsync(
        System.Drawing.Bitmap image,
        CancellationToken cancellationToken = default,
        int? maximumDetectionSize = 960);
}
