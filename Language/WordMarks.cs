using System.Text;
using ChineseView.Settings;
using ChineseView.Utilities;
using ChineseView.Vocabulary;

namespace ChineseView.Language;

/// <summary>
/// Chooses which words of a line are marked on the screen: all the Chinese, or only what the user is learning.
/// It works with the lists of levels and frequencies, already in memory, because the lines change all the time.
/// </summary>
/// <param name="toSimplified">Changes each character for its simplified form, the one of the lists.</param>
public sealed class WordMarks(WordDifficultyService difficulties, Func<string, string>? toSimplified = null)
{
    private const int MaximumWordLength = 8;
    private const int MaximumRememberedLines = 400;
    private readonly Dictionary<string, IReadOnlyList<(int Start, int Length)>> _lines = [];
    private HashSet<string> _saved = [];
    private LiveTextMarks _marks;
    private int _level;

    public void Use(AppSettings settings, IEnumerable<SeenWord> saved)
    {
        (_marks, _level) = (settings.Marks, settings.HskLevel);
        _saved = [.. saved.Select(word => word.Simplified)];
        _lines.Clear();
    }

    public IReadOnlyList<(int Start, int Length)> Find(string line)
    {
        if (_marks == LiveTextMarks.All) return FindChinese(line);
        if (_lines.TryGetValue(line, out var known)) return known;
        if (_lines.Count >= MaximumRememberedLines) _lines.Clear();
        return _lines[line] = FindInteresting(line);
    }

    /// <summary>The stretches of Chinese characters, without punctuation or other scripts.</summary>
    public static IReadOnlyList<(int Start, int Length)> FindChinese(string line)
    {
        var found = new List<(int Start, int Length)>();
        var start = -1;
        var position = 0;
        foreach (var rune in line.EnumerateRunes())
        {
            var isHan = ChineseDetector.IsHan(rune);
            if (isHan && start < 0) start = position;
            if (!isHan && start >= 0)
            {
                found.Add((start, position - start));
                start = -1;
            }

            position += rune.Utf16SequenceLength;
        }

        if (start >= 0) found.Add((start, position - start));
        return found;
    }

    private List<(int Start, int Length)> FindInteresting(string line)
    {
        var simplified = toSimplified?.Invoke(line);
        if (simplified?.Length != line.Length) simplified = line;
        var words = new WordSegmenter(MaximumWordLength, word => difficulties.Lookup(word) is { } difficulty
            ? (true, difficulty.FrequencyRank)
            : (_saved.Contains(word), null));
        var lessons = new WordSegmenter(MaximumWordLength, word => (IsStudied(word), difficulties.Lookup(word)?.FrequencyRank));
        var found = new List<(int Start, int Length)>();
        foreach (var (start, length) in FindChinese(simplified))
        {
            var runes = simplified.Substring(start, length).EnumerateRunes().ToArray();
            var position = start;
            foreach (var (first, end) in words.Split(runes, 0, runes.Length))
            {
                foreach (var part in SplitPhrase(runes[first..end], lessons))
                {
                    if (IsInteresting(part)) found.Add((position, part.Length));
                    position += part.Length;
                }
            }
        }

        return found;
    }

    /// <summary>The list of frequencies has phrases such as 保护环境, which are studied as two words.</summary>
    private string[] SplitPhrase(Rune[] phrase, WordSegmenter lessons)
    {
        var whole = string.Concat(phrase);
        if (phrase.Length < 4 || IsStudied(whole)) return [whole];
        var parts = lessons.Split(phrase, 0, phrase.Length).Select(part => string.Concat(phrase[part.Start..part.End])).ToArray();
        return parts.All(part => part.EnumerateRunes().Count() > 1 && IsStudied(part)) ? parts : [whole];
    }

    private bool IsStudied(string word) => _saved.Contains(word) || difficulties.Lookup(word)?.HskLevel is not null;

    private bool IsInteresting(string word) =>
        _saved.Contains(word) || (_marks == LiveTextMarks.SavedOrAboveLevel && GetLevel(word) > _level);

    /// <summary>Many easy words are not in the lists of the HSK, such as 这个: they are as hard as their characters.</summary>
    private int GetLevel(string word) => difficulties.Lookup(word)?.HskLevel ??
        word.EnumerateRunes().Max(rune => difficulties.Lookup(rune.ToString())?.HskLevel ?? int.MaxValue);
}
