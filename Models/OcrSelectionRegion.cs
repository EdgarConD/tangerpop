namespace ChineseView.Models;

/// <summary>A selectable OCR region. Geometry uses physical screen pixels, not WPF DIPs.</summary>
public sealed record OcrSelectionRegion(
    int RegionIndex,
    string Text,
    OcrBounds ScreenBounds,
    bool IsVertical)
{
    /// <summary>
    /// The OCR quadrilateral in reading order around its perimeter. Unlike
    /// <see cref="ScreenBounds"/>, this remains aligned with rotated text.
    /// </summary>
    public IReadOnlyList<OcrPoint> ScreenPolygon { get; init; } = Array.Empty<OcrPoint>();

    /// <inheritdoc cref="OcrTextRegion.CharacterBoundaries"/>
    public IReadOnlyList<double>? CharacterBoundaries { get; init; }
}

/// <summary>A softly painted word/token within one OCR region.</summary>
public sealed record OcrSelectionHighlight(
    int RegionIndex,
    string Text,
    int TextStart,
    int TextLength,
    OcrBounds ScreenBounds)
{
    public IReadOnlyList<OcrPoint> ScreenPolygon { get; init; } = Array.Empty<OcrPoint>();
}

/// <summary>An inclusive endpoint. Offsets are UTF-16 offsets in the region's Text.</summary>
public sealed record OcrSelectionHit(
    int RegionIndex,
    int CharacterStart,
    int CharacterLength,
    OcrBounds CharacterBounds)
{
    /// <summary>The character cell interpolated inside its OCR quadrilateral.</summary>
    public IReadOnlyList<OcrPoint> CharacterPolygon { get; init; } = Array.Empty<OcrPoint>();
}
