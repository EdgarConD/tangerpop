using System.Text;
using ChineseView.Models;

namespace ChineseView.Language;

/// <summary>Adjusts selection edges without splitting a Unicode character.</summary>
public static class TextSelection
{
    public static TextContext? Adjust(TextContext selection, bool leftEdge, bool expand)
    {
        var boundaries = new List<int> { 0 };
        foreach (var rune in selection.Text.EnumerateRunes())
            boundaries.Add(boundaries[^1] + rune.Utf16SequenceLength);
        var first = boundaries.IndexOf(selection.CharacterStart);
        var last = boundaries.IndexOf(selection.CharacterStart + selection.CharacterLength);
        if (first < 0 || last <= first) return null;
        if (leftEdge) first += expand ? -1 : 1;
        else last += expand ? 1 : -1;
        if (first < 0 || last >= boundaries.Count || first >= last) return null;
        // A dictionary correction stays on the current line.
        var text = selection.Text[boundaries[first]..boundaries[last]];
        if (text.Contains('\r') || text.Contains('\n')) return null;
        return new TextContext(selection.Text, boundaries[first], boundaries[last] - boundaries[first]);
    }
}
