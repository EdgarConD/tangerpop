namespace ChineseView.Models;

/// <summary>Where part of a <see cref="TextContext"/> is on the screen, in physical pixels.</summary>
public sealed record CharacterBounds(int Start, int Length, OcrBounds Bounds)
{
    /// <summary>Returns the box around a span, or null when any part of it is unknown.</summary>
    public static OcrBounds? GetSpan(IReadOnlyList<CharacterBounds>? characters, int start, int length)
    {
        var parts = (characters ?? [])
            .Where(part => part.Start < start + length && part.Start + part.Length > start)
            .ToArray();
        if (length <= 0 || parts.Length == 0 ||
            parts.Min(part => part.Start) > start ||
            parts.Max(part => part.Start + part.Length) < start + length)
        {
            return null;
        }

        var left = parts.Min(part => part.Bounds.X);
        var top = parts.Min(part => part.Bounds.Y);
        return new OcrBounds(
            left,
            top,
            parts.Max(part => part.Bounds.Right) - left,
            parts.Max(part => part.Bounds.Bottom) - top);
    }
}
