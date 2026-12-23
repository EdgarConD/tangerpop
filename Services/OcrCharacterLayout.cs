using System.Text;
using Sdcb.SimdPaddleOCR;

namespace ChineseView.Services;

/// <summary>
/// Finds where each character of a recognized line sits. PP-OCR tells roughly when it
/// saw each one; without that, Latin letters are taken as half as wide as a Hanzi.
/// </summary>
internal static class OcrCharacterLayout
{
    /// <summary>Returns one boundary more than elements, growing from 0 to 1.</summary>
    public static double[] GetBoundaries(
        IEnumerable<Rune> elements, bool vertical, IReadOnlyList<double>? known = null)
    {
        var boundaries = new List<double> { 0d };
        foreach (var element in elements)
        {
            boundaries.Add(boundaries[^1] + (vertical ? 1d : GetAdvance(element)));
        }

        if (known?.Count == boundaries.Count) return known.ToArray();
        var total = boundaries[^1];
        return boundaries.Select(boundary => total > 0d ? boundary / total : 0d).ToArray();
    }

    /// <summary>Turns the moments at which the engine saw each character into boundaries between them.</summary>
    public static IReadOnlyList<double>? GetBoundaries(
        string text, IReadOnlyList<PaddleOcrCtcSpan>? spans, int timeSteps, int contentWidth, int tensorWidth)
    {
        if (spans is null || timeSteps <= 0 || contentWidth <= 0 || tensorWidth <= 0 ||
            string.Concat(spans.Select(span => span.Text)) != text) return null;
        var first = 0;
        var last = spans.Count - 1;
        while (first <= last && string.IsNullOrWhiteSpace(spans[first].Text)) first++;
        while (last >= first && string.IsNullOrWhiteSpace(spans[last].Text)) last--;
        // A single character fills its box, and joined ones have no moment of their own.
        if (last <= first) return null;
        var centers = new List<double>();
        for (var index = first; index <= last; index++)
        {
            if (spans[index].Text.EnumerateRunes().Count() != 1) return null;
            centers.Add((spans[index].StartColumn + spans[index].EndColumn) / 2d / timeSteps * tensorWidth / contentWidth);
        }

        var boundaries = new List<double> { Math.Clamp(centers[0] - (centers[1] - centers[0]) / 2, 0d, 1d) };
        for (var index = 1; index < centers.Count; index++) boundaries.Add(Math.Clamp((centers[index - 1] + centers[index]) / 2, 0d, 1d));
        boundaries.Add(Math.Clamp(centers[^1] + (centers[^1] - centers[^2]) / 2, 0d, 1d));
        return boundaries;
    }

    public static int FindIndex(double[] boundaries, double ratio)
    {
        var index = Array.FindLastIndex(boundaries, boundary => boundary <= ratio);
        return Math.Clamp(index, 0, Math.Max(0, boundaries.Length - 2));
    }

    private static double GetAdvance(Rune element) => element.Value switch
    {
        ' ' or 'i' or 'j' or 'l' or 'I' or '.' or ',' or ':' or ';' or '\'' or '!' or '|' => 0.3d,
        'm' or 'w' or 'M' or 'W' => 0.85d,
        >= 'A' and <= 'Z' => 0.65d,
        < 0x2E80 => 0.55d,
        _ => 1d
    };
}
