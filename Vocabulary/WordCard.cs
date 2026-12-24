using System.ComponentModel;
using System.Globalization;
using System.Text;
using ChineseView.Dictionary;
using ChineseView.Language;
using ChineseView.Models;
using ChineseView.Presentation;

namespace ChineseView.Vocabulary;

/// <summary>A remembered word with what the dictionary says about it, for the list and for Anki.</summary>
public sealed class WordCard : INotifyPropertyChanged
{
    private const int MaximumPronunciations = 2;
    private const int MaximumDefinitions = 3;
    private readonly Lazy<IReadOnlyList<WordReading>> _readings;
    private readonly WordDifficulty? _difficulty;
    private bool _isSaved;

    /// <param name="readings">They are only read when the word is shown.</param>
    public WordCard(
        SeenWord seen,
        Func<IReadOnlyList<WordReading>> readings,
        WordDifficulty? difficulty,
        bool prefersTraditional)
    {
        Seen = seen;
        _readings = new Lazy<IReadOnlyList<WordReading>>(readings);
        _difficulty = difficulty;
        _isSaved = seen.IsSaved;
        (Word, OtherScript) = prefersTraditional
            ? (seen.Traditional, seen.Simplified)
            : (seen.Simplified, seen.Traditional);
        if (OtherScript == Word) OtherScript = string.Empty;
        (Before, Marked, After) = Split(seen.Sentence, seen.Simplified, seen.Traditional);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public SeenWord Seen { get; }

    public string Word { get; }

    /// <summary>The other way to write it, or nothing if it is the same.</summary>
    public string OtherScript { get; }

    /// <summary>The sentence, split around the word to mark it.</summary>
    public string Before { get; }

    public string Marked { get; }

    public string After { get; }

    public bool HasSentence => Marked.Length > 0;

    public int? HskLevel => _difficulty?.HskLevel;

    public string? HskLabel => _difficulty?.HskLabel;

    public string Pinyin => string.Join(" / ", _readings.Value
        .Take(MaximumPronunciations).Select(reading => PinyinFormatter.Format(reading.Pinyin)));

    public string Meaning => string.Join("  ·  ", GetMeanings());

    public string Level => string.Join("  ·  ", new[]
    {
        _difficulty?.HskLabel,
        _difficulty?.FrequencyBand is { } band ? HoverPopup.GetFrequencyLabel(band) : null
    }.OfType<string>());

    public string Lookups => Seen.Lookups == 1 ? UiText.Get("words.times.one") : UiText.Get("words.times.other", Seen.Lookups);

    /// <summary>Only saved words show their deck. They return to it if they are saved again.</summary>
    public string? Deck => IsSaved ? Seen.Deck : null;

    public string Dates => UiText.Get("words.dates", $"{Seen.FirstSeen.LocalDateTime:g}", $"{Seen.LastSeen.LocalDateTime:g}");

    public bool IsSaved
    {
        get => _isSaved;
        set
        {
            if (_isSaved == value) return;
            _isSaved = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSaved)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SaveLabel)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Deck)));
        }
    }

    public string SaveLabel => UiText.Get(IsSaved ? "popup.unsave" : "popup.save");

    public string MoveLabel => UiText.Get("words.deck.move");

    public string ListenLabel => UiText.Get("popup.listen");

    /// <summary>Finds Hanzi, pinyin with or without tones, and meanings.</summary>
    public bool Matches(string query) =>
        Seen.Simplified.Contains(query, StringComparison.Ordinal) ||
        Seen.Traditional.Contains(query, StringComparison.Ordinal) ||
        Simplify(Pinyin).Contains(Simplify(query), StringComparison.Ordinal) ||
        Meaning.Contains(query, StringComparison.CurrentCultureIgnoreCase);

    public AnkiCard CreateAnkiCard() => new(
        $"{Seen.Simplified}|{Seen.Traditional}",
        Word,
        OtherScript,
        Pinyin,
        string.Join('\n', GetMeanings()),
        Seen.Sentence is null ? null : AnkiPackage.FormatSentence(Seen.Sentence, Seen.Simplified, Seen.Traditional),
        Level,
        HskLevel is { } level ? [AppInfo.Name, level >= 7 ? "HSK7-9" : $"HSK{level}"] : [AppInfo.Name],
        Seen.FirstSeen,
        Deck);

    private IEnumerable<string> GetMeanings()
    {
        var readings = _readings.Value.Take(MaximumPronunciations).ToArray();
        return readings
            .Select(reading => (reading.Pinyin, Text: string.Join("; ", reading.Meanings
                .SelectMany(meanings => HoverPopup.GetDefinitions(meanings.Entries))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(MaximumDefinitions))))
            .Where(reading => reading.Text.Length > 0)
            .Select(reading => readings.Length > 1
                ? $"{PinyinFormatter.Format(reading.Pinyin)}: {reading.Text}"
                : reading.Text);
    }

    private static (string Before, string Marked, string After) Split(string? sentence, params string[] forms)
    {
        foreach (var form in forms)
        {
            var start = sentence?.IndexOf(form, StringComparison.Ordinal) ?? -1;
            if (start >= 0) return (sentence![..start], form, sentence[(start + form.Length)..]);
        }

        return (string.Empty, string.Empty, string.Empty);
    }

    private static string Simplify(string pinyin) => string.Concat(pinyin
        .Normalize(NormalizationForm.FormD)
        .Where(character => char.IsLetter(character) &&
            CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark))
        .ToLowerInvariant();
}
