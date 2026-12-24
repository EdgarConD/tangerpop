using System.Text;
using System.Text.RegularExpressions;
using ChineseView.Utilities;

namespace ChineseView.Language;

public static partial class PinyinFormatter
{
    public sealed record Syllable(string Numeric, string Marked, int Tone);

    public static string Format(string numericPinyin)
    {
        if (string.IsNullOrWhiteSpace(numericPinyin))
        {
            return numericPinyin;
        }

        return NumberedSyllablePattern().Replace(
            numericPinyin,
            match => FormatSyllable(
                match.Groups[1].Value,
                match.Groups[2].Value[0] - '0'));
    }

    public static IReadOnlyList<Syllable> GetSyllables(string numericPinyin)
    {
        if (string.IsNullOrWhiteSpace(numericPinyin))
        {
            return Array.Empty<Syllable>();
        }

        return NumberedSyllablePattern()
            .Matches(numericPinyin)
            .Select(match =>
            {
                var tone = match.Groups[2].Value[0] - '0';
                return new Syllable(
                    match.Value,
                    FormatSyllable(match.Groups[1].Value, tone),
                    tone);
            })
            .ToArray();
    }

    /// <summary>
    /// The syllable of each character of a word, or nothing for a sign or a letter. It is null when they do not
    /// match, as in the few words that the dictionary spells in another way.
    /// </summary>
    public static IReadOnlyList<Syllable?>? Align(string word, string numericPinyin)
    {
        var syllables = GetSyllables(numericPinyin);
        var characters = word.EnumerateRunes().Select(ChineseDetector.IsHan).ToArray();
        if (syllables.Count == 0 || characters.Count(isHan => isHan) != syllables.Count) return null;
        var next = 0;
        return characters.Select(isHan => isHan ? syllables[next++] : null).ToArray();
    }

    private static string FormatSyllable(string rawSyllable, int tone)
    {
        var syllable = NormalizeUmlaut(rawSyllable);

        if (tone is 0 or 5)
        {
            return syllable;
        }

        var vowelIndex = FindToneVowel(syllable);

        if (vowelIndex < 0)
        {
            return syllable;
        }

        var characters = syllable.ToCharArray();
        characters[vowelIndex] = AddToneMark(characters[vowelIndex], tone);
        return new string(characters);
    }

    private static string NormalizeUmlaut(string syllable)
    {
        var normalized = new StringBuilder(syllable.Length);

        for (var index = 0; index < syllable.Length; index++)
        {
            var character = syllable[index];

            if ((character is 'u' or 'U') &&
                index + 1 < syllable.Length &&
                syllable[index + 1] == ':')
            {
                normalized.Append(character == 'U' ? 'Ü' : 'ü');
                index++;
                continue;
            }

            normalized.Append(character switch
            {
                'v' => 'ü',
                'V' => 'Ü',
                _ => character
            });
        }

        return normalized.ToString();
    }

    private static int FindToneVowel(string syllable)
    {
        var lower = syllable.ToLowerInvariant();
        var index = lower.IndexOf('a');

        if (index >= 0)
        {
            return index;
        }

        index = lower.IndexOf('e');

        if (index >= 0)
        {
            return index;
        }

        index = lower.IndexOf("ou", StringComparison.Ordinal);

        if (index >= 0)
        {
            return index;
        }

        for (index = lower.Length - 1; index >= 0; index--)
        {
            if (lower[index] is 'a' or 'e' or 'i' or 'o' or 'u' or 'ü')
            {
                return index;
            }
        }

        return -1;
    }

    private static char AddToneMark(char vowel, int tone)
    {
        var lowerVowel = char.ToLowerInvariant(vowel);
        var tones = lowerVowel switch
        {
            'a' => "aāáǎà",
            'e' => "eēéěè",
            'i' => "iīíǐì",
            'o' => "oōóǒò",
            'u' => "uūúǔù",
            'ü' => "üǖǘǚǜ",
            _ => null
        };

        if (tones is null || tone < 1 || tone > 4)
        {
            return vowel;
        }

        var marked = tones[tone];
        return char.IsUpper(vowel) ? char.ToUpperInvariant(marked) : marked;
    }

    [GeneratedRegex(@"([A-Za-zÜüVv:]+)([0-5])")]
    private static partial Regex NumberedSyllablePattern();
}
