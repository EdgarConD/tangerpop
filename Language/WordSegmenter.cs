using System.Text;
using ChineseView.Dictionary;

namespace ChineseView.Language;

/// <summary>
/// Splits text into its most probable dictionary words (unigram Viterbi). The
/// longest match alone joins characters of different words: 上下 in 马上下来.
/// </summary>
internal sealed class WordSegmenter
{
    // Zipf's law: -ln P(word) = ln(rank) + ln(harmonic number of the list size).
    private const double FrequencyListSize = 60_000d;
    private const double UnknownCharacterCost = 25d;
    private const int MinimumContextRunes = 12;
    private static readonly double ZipfConstant = Math.Log(Math.Log(FrequencyListSize) + 0.5772d);

    private readonly IChineseDictionary _dictionary;
    private readonly WordDifficultyService? _difficultyService;

    public WordSegmenter(IChineseDictionary dictionary, WordDifficultyService? difficultyService)
    {
        _dictionary = dictionary;
        _difficultyService = difficultyService;
    }

    /// <summary>Returns the rune range of the word that contains the target rune.</summary>
    public (int Start, int End) FindWord(IReadOnlyList<Rune> runes, int target)
    {
        // Distant text does not change the split around the cursor, so long
        // contexts only pay for the nearby dictionary lookups.
        var margin = Math.Max(MinimumContextRunes, _dictionary.MaximumWordLength);
        var first = Math.Max(0, target - margin);
        var last = Math.Min(runes.Count, target + margin + 1);
        var count = last - first;
        var costs = new double[count + 1];
        var previous = new int[count + 1];
        Array.Fill(costs, double.PositiveInfinity, 1, count);

        for (var start = 0; start < count; start++)
        {
            var word = new StringBuilder();
            var maximumEnd = Math.Min(count, start + _dictionary.MaximumWordLength);
            for (var end = start + 1; end <= maximumEnd; end++)
            {
                var rune = runes[first + end - 1];
                if (end > start + 1 && Rune.IsWhiteSpace(rune)) break;
                word.Append(rune.ToString());
                var wordCost = GetCost(word.ToString(), end - start);
                if (wordCost is null) continue;
                var cost = costs[start] + wordCost.Value;
                if (cost >= costs[end]) continue;
                costs[end] = cost;
                previous[end] = start;
            }
        }

        var position = target - first;
        var wordEnd = count;
        while (previous[wordEnd] > position) wordEnd = previous[wordEnd];
        return (first + previous[wordEnd], first + wordEnd);
    }

    private double? GetCost(string word, int length)
    {
        var entries = _dictionary.Find(word);
        if (entries.Count == 0) return length == 1 ? UnknownCharacterCost : null;
        var rank = _difficultyService?.Lookup(word, entries[0].Simplified)?.FrequencyRank;
        return ZipfConstant + (rank is int value
            ? Math.Log(value)
            : Math.Log(FrequencyListSize) + 1d);
    }
}
