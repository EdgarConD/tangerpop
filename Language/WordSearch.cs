using System.Text;
using System.Text.RegularExpressions;
using ChineseView.Dictionary;
using ChineseView.Models;
using ChineseView.Utilities;

namespace ChineseView.Language;

public enum WordSearchKind
{
    Hanzi,
    Pinyin,
    Meaning
}

/// <param name="Entry">The reading that was found. The word can have others.</param>
public sealed record WordSearchHit(DictionaryEntry Entry, WordDifficulty? Difficulty);

public sealed record WordSearchSection(WordSearchKind Kind, IReadOnlyList<WordSearchHit> Hits);

/// <summary>Finds words by their characters, by their pinyin with or without tones, and by their meaning in English.</summary>
public sealed class WordSearch(IChineseDictionary dictionary, WordDifficultyService difficulties)
{
    private const int MaximumHits = 40;
    private static readonly Regex Notes = new(@"\([^)]*\)", RegexOptions.CultureInvariant);

    /// <summary>What may be meant, the most likely first: "women" is also 我们.</summary>
    public IReadOnlyList<WordSearchSection> Find(string text)
    {
        var query = text.Trim();
        if (query.Length == 0) return [];
        if (ChineseDetector.ContainsHan(query)) return Combine(new WordSearchSection(WordSearchKind.Hanzi, FindHanzi(query)));

        var pinyin = PinyinQuery.Parse(query);
        var spelled = new WordSearchSection(WordSearchKind.Pinyin, pinyin is null ? [] : FindPinyin(pinyin));
        // Nobody writes tones nor ü in English.
        if (spelled.Hits.Count > 0 && (pinyin!.HasTones || query.Any(letter => letter > 127))) return [spelled];
        var meant = new WordSearchSection(WordSearchKind.Meaning, FindMeaning(query.ToLowerInvariant()));
        return spelled.Hits.Any(hit => PinyinQuery.Parse(hit.Entry.PinyinNumeric)?.Letters == pinyin!.Letters)
            ? Combine(spelled, meant)
            : Combine(meant, spelled);
    }

    private static WordSearchSection[] Combine(params WordSearchSection[] sections) =>
        sections.Where(section => section.Hits.Count > 0).ToArray();

    private IReadOnlyList<WordSearchHit> FindHanzi(string query)
    {
        var exact = dictionary.Find(query).Select(CreateHit);
        var longer = dictionary.FindContaining(query)
            .Where(word => word.Simplified != query && word.Traditional != query)
            .Select(CreateHit)
            .OrderBy(GetRank)
            .ThenBy(hit => hit.Entry.Simplified.Length);
        var hits = Complete(exact.Concat(longer));
        return hits.Length > 0 ? hits : FindWordsOf(query);
    }

    /// <summary>A sentence is not in the dictionary, but its words are.</summary>
    private WordSearchHit[] FindWordsOf(string sentence)
    {
        var runes = sentence.EnumerateRunes().Where(rune => !Rune.IsWhiteSpace(rune)).ToArray();
        return new WordSegmenter(dictionary, difficulties).Split(runes, 0, runes.Length)
            .Select(word => string.Concat(runes[word.Start..word.End]))
            .Distinct()
            .Where(ChineseDetector.ContainsHan)
            .Select(word => dictionary.Find(word).FirstOrDefault())
            .OfType<DictionaryEntry>()
            .Take(MaximumHits)
            .Select(CreateHit)
            .ToArray();
    }

    private IReadOnlyList<WordSearchHit> FindPinyin(PinyinQuery query) => Complete(dictionary.FindByPinyin(query.Letters)
        .Where(word => query.Matches(word.PinyinNumeric))
        .Select(CreateHit)
        .OrderByDescending(hit => PinyinQuery.Parse(hit.Entry.PinyinNumeric)?.Letters == query.Letters)
        .ThenBy(GetRank)
        .ThenBy(hit => hit.Entry.PinyinNumeric.Length));

    private WordSearchHit[] FindMeaning(string query) => dictionary.FindByEnglishDefinition(query)
        .DistinctBy(entry => (entry.Simplified, entry.Traditional))
        .Select(CreateHit)
        .OrderByDescending(hit => hit.Entry.Definitions.Any(definition => Means(definition, query)))
        .ThenBy(GetRank)
        .Take(MaximumHits)
        .ToArray();

    /// <summary>Whether it is one of the meanings, and not only a part: "to eat; to consume (literary)" means "eat".</summary>
    private static bool Means(string definition, string query) => Notes.Replace(definition, string.Empty)
        .Split(';', StringSplitOptions.TrimEntries)
        .Any(meaning => meaning.Equals(query, StringComparison.OrdinalIgnoreCase) || meaning.Equals($"to {query}", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The searches over the whole dictionary do not read the definitions. An old variant of a word looks
    /// the same as the word in the simplified script, and says nothing new.
    /// </summary>
    private WordSearchHit[] Complete(IEnumerable<WordSearchHit> hits) => hits
        .Take(MaximumHits * 2)
        .Select(hit => hit.Entry.Definitions.Count > 0 ? hit : hit with
        {
            Entry = dictionary.Find(hit.Entry.Simplified).FirstOrDefault(entry =>
                entry.PinyinNumeric == hit.Entry.PinyinNumeric && entry.Traditional == hit.Entry.Traditional) ?? hit.Entry
        })
        .GroupBy(hit => (hit.Entry.Simplified, hit.Entry.PinyinNumeric))
        .Select(same => same.FirstOrDefault(hit => !hit.Entry.Definitions.All(IsVariant)) ?? same.First())
        .Take(MaximumHits)
        .ToArray();

    private static bool IsVariant(string definition) => definition.Contains("variant of ", StringComparison.Ordinal);

    private WordSearchHit CreateHit(DictionaryEntry entry) => new(entry, difficulties.Lookup(entry.Simplified, entry.Traditional));

    /// <summary>A name is as frequent as the common word with the same characters, and comes after it. Surnames, much later.</summary>
    private static int GetRank(WordSearchHit hit)
    {
        var rank = hit.Difficulty?.FrequencyRank ?? 1_000_000;
        return hit.Entry.PinyinNumeric is not [>= 'A' and <= 'Z', ..] ? rank : rank + (hit.Entry.Simplified.Length == 1 ? 20_000 : 1);
    }
}

/// <summary>Pinyin as people write it: pengyou, peng2 you3, péngyou, nü, nv, lu:4 or xi'an.</summary>
/// <param name="Letters">Without spaces nor tones, and with v for ü.</param>
/// <param name="Breaks">How many letters go before each end of a syllable: xi'an is not xian.</param>
internal sealed record PinyinQuery(string Letters, IReadOnlyList<(int Letter, int Tone)> Tones, IReadOnlySet<int> Breaks)
{
    private const string ToneMarks = "\u0304\u0301\u030C\u0300";

    public bool HasTones => Tones.Count > 0;

    public static PinyinQuery? Parse(string text)
    {
        var letters = new StringBuilder();
        var tones = new List<(int Letter, int Tone)>();
        var breaks = new HashSet<int>();
        foreach (var character in text.Normalize(NormalizationForm.FormD).ToLowerInvariant())
        {
            var tone = ToneMarks.IndexOf(character);
            if (character is >= 'a' and <= 'z') letters.Append(character);
            else if (character is '\u0308' or ':' && letters is [.., 'u']) letters[^1] = 'v';
            else if (tone >= 0 && letters.Length > 0) tones.Add((letters.Length - 1, tone + 1));
            else if (character is >= '1' and <= '5' && letters.Length > 0)
            {
                tones.Add((letters.Length - 1, character - '0'));
                breaks.Add(letters.Length);
            }
            else if (character is ' ' or '\'' or '’' or ',' or '·' or '-') breaks.Add(letters.Length);
            else return null;
        }

        breaks.Remove(0);
        return letters.Length == 0 ? null : new PinyinQuery(letters.ToString(), tones, breaks);
    }

    /// <summary>Whether a word begins like this, with the tones that were written.</summary>
    public bool Matches(string numericPinyin)
    {
        if (Parse(numericPinyin) is not { } word || !word.Letters.StartsWith(Letters, StringComparison.Ordinal)) return false;
        // The tone of the dictionary goes at the end of each syllable.
        return Breaks.All(word.Breaks.Contains) &&
            Tones.All(wanted => word.Tones.FirstOrDefault(tone => tone.Letter >= wanted.Letter).Tone == wanted.Tone);
    }
}
