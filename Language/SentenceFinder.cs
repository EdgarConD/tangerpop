using System.Text;
using ChineseView.Utilities;

namespace ChineseView.Language;

/// <summary>Finds the sentence around a word, to remember it in its context.</summary>
public static class SentenceFinder
{
    public const int CharactersPerSide = 120;
    private const string Terminators = "。！？!?；";
    private const string Closers = "”’」』）)】》\"'";
    // Embedded objects, tabs and line breaks separate texts that are not one sentence.
    private const string Breaks = "\r\n\v\f\t\uFFFC\u2028\u2029";

    /// <summary>Returns nothing when there is no more text than the word itself.</summary>
    public static string? Find(string text, int start, int length)
    {
        if (start < 0 || length <= 0 || start + length > text.Length) return null;
        var first = start;
        while (first > 0 && !IsBreak(text[first - 1]) && !EndsSentence(text, first) &&
               start - first < CharactersPerSide) first--;
        var last = start + length;
        while (last < text.Length && !IsBreak(text[last]) && !EndsSentence(text, last) &&
               last - start - length < CharactersPerSide) last++;
        if (first > 0 && char.IsLowSurrogate(text[first])) first++;
        if (last < text.Length && char.IsLowSurrogate(text[last])) last--;
        var sentence = text[first..last].Trim();
        return sentence.Length > length ? sentence : null;
    }

    /// <summary>Joins two lines of a paragraph. Chinese does not separate words with spaces.</summary>
    public static string Join(string first, string second) =>
        first.Length > 0 && second.Length > 0 && IsLatin(first[^1]) && IsLatin(second[0])
            ? $"{first} {second}"
            : first + second;

    public static bool EndsSentence(string text) => text.Length > 0 && EndsSentence(text, text.Length);

    /// <summary>Whether a sentence ends just before a position, counting the closing quotes.</summary>
    private static bool EndsSentence(string text, int position)
    {
        if (position < text.Length && (Terminators.Contains(text[position]) || Closers.Contains(text[position])))
            return false;
        var index = position - 1;
        while (index >= 0 && Closers.Contains(text[index])) index--;
        return index >= 0 && Terminators.Contains(text[index]);
    }

    private static bool IsBreak(char character) => Breaks.Contains(character);

    private static bool IsLatin(char character) =>
        char.IsLetterOrDigit(character) && !char.IsSurrogate(character) && !ChineseDetector.IsHan(new Rune(character));
}
