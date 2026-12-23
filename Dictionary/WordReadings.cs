using ChineseView.Models;

namespace ChineseView.Dictionary;

/// <summary>What one dictionary says about a pronunciation. The language is named in itself.</summary>
public sealed record WordMeanings(string Language, IReadOnlyList<DictionaryEntry> Entries);

/// <param name="Sources">The entries of every dictionary, also of those that are not shown.</param>
public sealed record WordReading(
    string Pinyin,
    IReadOnlyList<WordMeanings> Meanings,
    IReadOnlyList<DictionaryEntry> Sources);

public static class WordReadings
{
    private const string English = "English";

    /// <summary>
    /// Groups the entries of a word by pronunciation. CC-CEDICT decides the order, and
    /// its English definitions fill in for the pronunciations that nobody translated.
    /// </summary>
    public static IReadOnlyList<WordReading> Merge(
        IReadOnlyList<DictionaryEntry> english,
        IEnumerable<WordMeanings> translations,
        bool showEnglish)
    {
        var readings = english
            .GroupBy(entry => entry.PinyinNumeric, StringComparer.OrdinalIgnoreCase)
            .Select(group => new Reading(group.Key, group.ToArray(), []))
            .ToList();
        foreach (var translation in translations)
        {
            bool IsFree(Reading reading) =>
                reading.Translations.All(other => other.Language != translation.Language);
            var pending = new List<IGrouping<string, DictionaryEntry>>();
            foreach (var group in translation.Entries.GroupBy(entry => Normalize(entry.PinyinNumeric)))
            {
                if (readings.Find(reading => Normalize(reading.Pinyin) == group.Key) is { } same)
                    same.Translations.Add(new WordMeanings(translation.Language, group.ToArray()));
                else
                    pending.Add(group);
            }

            // Dictionaries often disagree only in a tone, such as the neutral one.
            foreach (var group in pending)
            {
                var similar = readings.Find(reading => IsFree(reading) &&
                    RemoveTones(Normalize(reading.Pinyin)) == RemoveTones(group.Key));
                if (similar is null) readings.Add(similar = new Reading(group.First().PinyinNumeric, [], []));
                similar.Translations.Add(new WordMeanings(translation.Language, group.ToArray()));
            }
        }

        return readings.Select(reading =>
        {
            var meanings = reading.Translations.ToList();
            if (reading.English.Length > 0 && (showEnglish || meanings.Count == 0))
                meanings.Add(new WordMeanings(English, reading.English));
            return new WordReading(reading.Pinyin, meanings,
                [.. reading.English, .. reading.Translations.SelectMany(translation => translation.Entries)]);
        }).ToArray();
    }

    private static string Normalize(string pinyin) => pinyin
        .Replace(" ", string.Empty)
        .ToLowerInvariant()
        .Replace("u:", "v")
        .Replace('ü', 'v');

    private static string RemoveTones(string pinyin) =>
        string.Concat(pinyin.Where(character => !char.IsAsciiDigit(character)));

    private sealed record Reading(string Pinyin, DictionaryEntry[] English, List<WordMeanings> Translations);
}
