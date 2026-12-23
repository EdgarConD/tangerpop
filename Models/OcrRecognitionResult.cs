namespace ChineseView.Models;

/// <summary>A point in image-pixel coordinates.</summary>
public sealed record OcrPoint(float X, float Y);

/// <summary>An axis-aligned rectangle in image-pixel coordinates.</summary>
public sealed record OcrBounds(float X, float Y, float Width, float Height)
{
    public float Right => X + Width;
    public float Bottom => Y + Height;

    public bool Contains(float x, float y) =>
        x >= X && x <= Right && y >= Y && y <= Bottom;
}

/// <summary>A text region recognized in the source image.</summary>
public sealed record OcrTextRegion(
    string Text,
    float Confidence,
    OcrBounds Bounds,
    float AngleDegrees,
    IReadOnlyList<OcrPoint> Polygon)
{
    /// <summary>
    /// Where each character starts along the line, from 0 to 1, and where the last one
    /// ends. Null when the engine does not say it.
    /// </summary>
    public IReadOnlyList<double>? CharacterBoundaries { get; init; }
}

/// <summary>The complete OCR response. All geometry is relative to the input bitmap.</summary>
public sealed record OcrRecognitionResult(
    string Text,
    IReadOnlyList<OcrTextRegion> Regions,
    int ImageWidth,
    int ImageHeight)
{
    /// <summary>The caller canceled this recognition; no text should be used or cached.</summary>
    public bool IsCanceled { get; init; }

    public bool HasText => !IsCanceled && Regions.Count > 0 && !string.IsNullOrWhiteSpace(Text);

    public static OcrRecognitionResult Empty(int imageWidth, int imageHeight) =>
        new(string.Empty, Array.Empty<OcrTextRegion>(), imageWidth, imageHeight);

    public static OcrRecognitionResult Canceled(int imageWidth, int imageHeight) =>
        Empty(imageWidth, imageHeight) with { IsCanceled = true };
}
