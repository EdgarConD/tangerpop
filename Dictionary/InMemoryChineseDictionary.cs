using ChineseView.Language;
using ChineseView.Models;

namespace ChineseView.Dictionary;

public sealed class InMemoryChineseDictionary : IChineseDictionary
{
    private readonly Dictionary<string, IReadOnlyList<DictionaryEntry>> _entries;
    private readonly IReadOnlyList<DictionaryEntry> _allEntries;

    public InMemoryChineseDictionary(IEnumerable<DictionaryEntry> entries)
    {
        var index = new Dictionary<string, List<DictionaryEntry>>(StringComparer.Ordinal);
        var maximumWordLength = 1;

        _allEntries = entries.ToArray();

        foreach (var entry in _allEntries)
        {
            AddToIndex(index, entry.Simplified, entry);
            AddToIndex(index, entry.Traditional, entry);
            maximumWordLength = Math.Max(
                maximumWordLength,
                Math.Max(
                    entry.Simplified.EnumerateRunes().Count(),
                    entry.Traditional.EnumerateRunes().Count()));
        }

        _entries = index.ToDictionary(
            pair => pair.Key,
            pair => DictionaryEntryOrder.Sort(pair.Value),
            StringComparer.Ordinal);
        MaximumWordLength = maximumWordLength;
    }

    public int MaximumWordLength { get; }

    public IReadOnlyList<DictionaryEntry> Find(string word)
    {
        return _entries.TryGetValue(word, out var entries)
            ? entries
            : Array.Empty<DictionaryEntry>();
    }

    public IReadOnlyList<DictionaryEntry> FindByEnglishDefinition(string text)
    {
        var query = NormalizeEnglish(text);
        if (query.Length == 0)
        {
            return Array.Empty<DictionaryEntry>();
        }

        return _allEntries
            .Select(entry => new
            {
                Entry = entry,
                Score = entry.Definitions
                    .Select(definition => ScoreDefinition(definition, query))
                    .DefaultIfEmpty(int.MaxValue)
                    .Min()
            })
            .Where(candidate => candidate.Score < int.MaxValue)
            .OrderBy(candidate => candidate.Score)
            .ThenBy(candidate => candidate.Entry.Simplified.EnumerateRunes().Count())
            .Select(candidate => candidate.Entry)
            .Take(128)
            .ToArray();
    }

    public IReadOnlyList<DictionaryEntry> FindByPinyin(string letters) => _allEntries
        .Where(entry => PinyinQuery.Parse(entry.PinyinNumeric)?.Letters.StartsWith(letters, StringComparison.Ordinal) == true)
        .ToArray();

    public IReadOnlyList<DictionaryEntry> FindContaining(string characters) => _allEntries
        .Where(entry => entry.Simplified.Contains(characters, StringComparison.Ordinal) ||
                        entry.Traditional.Contains(characters, StringComparison.Ordinal))
        .ToArray();

    public static InMemoryChineseDictionary CreateDefault()
    {
        return new InMemoryChineseDictionary(
        [
            Entry("不可思议", "不可思議", "bu4 ke3 si1 yi4", "inconceivable", "unthinkable", "unimaginable"),
            Entry("不可", "不可", "bu4 ke3", "cannot", "must not"),
            Entry("开心", "開心", "kai1 xin1", "happy", "to feel happy"),
            Entry("中国", "中國", "Zhong1 guo2", "China"),
            Entry("中文", "中文", "Zhong1 wen2", "Chinese language"),
            Entry("今天", "今天", "jin1 tian1", "today"),
            Entry("觉得", "覺得", "jue2 de5", "to think", "to feel"),
            Entry("这个", "這個", "zhe4 ge5", "this", "this one"),
            Entry("地方", "地方", "di4 fang5", "place", "location"),
            Entry("学习", "學習", "xue2 xi2", "to study", "to learn"),
            Entry("你好", "你好", "ni3 hao3", "hello", "hi"),
            Entry("谢谢", "謝謝", "xie4 xie5", "thank you", "thanks"),
            Entry("热", "熱", "re4", "hot", "heat"),
            Entry("我", "我", "wo3", "I", "me"),
            Entry("很", "很", "hen3", "very", "quite"),
            Entry("天", "天", "tian1", "day", "sky"),
            Entry("是", "是", "shi4", "to be", "yes"),
            Entry("不", "不", "bu4", "not", "no"),
            Entry("人", "人", "ren2", "person", "people")
        ]);
    }

    private static DictionaryEntry Entry(
        string simplified,
        string traditional,
        string pinyin,
        params string[] definitions)
    {
        return new DictionaryEntry(simplified, traditional, pinyin, definitions);
    }

    private static void AddToIndex(
        IDictionary<string, List<DictionaryEntry>> index,
        string word,
        DictionaryEntry entry)
    {
        if (!index.TryGetValue(word, out var entries))
        {
            entries = [];
            index[word] = entries;
        }

        if (!entries.Contains(entry))
        {
            entries.Add(entry);
        }
    }

    private static int ScoreDefinition(string definition, string query)
    {
        var normalized = NormalizeEnglish(definition);
        if (normalized == query)
        {
            return 0;
        }

        if (normalized == $"to {query}")
        {
            return 1;
        }

        var index = normalized.IndexOf(query, StringComparison.Ordinal);
        while (index >= 0)
        {
            var leftBoundary = index == 0 || !char.IsLetterOrDigit(normalized[index - 1]);
            var end = index + query.Length;
            var rightBoundary = end == normalized.Length || !char.IsLetterOrDigit(normalized[end]);
            if (leftBoundary && rightBoundary)
            {
                return 2;
            }

            index = normalized.IndexOf(query, index + 1, StringComparison.Ordinal);
        }

        return int.MaxValue;
    }

    private static string NormalizeEnglish(string value)
    {
        return string.Join(
            ' ',
            value.Trim()
                .ToLowerInvariant()
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }
}
