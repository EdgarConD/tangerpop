using System.Globalization;
using System.IO;
using ChineseView.Models;

namespace ChineseView.Language;

public sealed class WordDifficultyService
{
    private readonly IReadOnlyDictionary<string, int> _hskLevels;
    private readonly IReadOnlyDictionary<string, int> _frequencyRanks;

    private WordDifficultyService(
        IReadOnlyDictionary<string, int> hskLevels,
        IReadOnlyDictionary<string, int> frequencyRanks,
        string? loadWarning)
    {
        _hskLevels = hskLevels;
        _frequencyRanks = frequencyRanks;
        LoadWarning = loadWarning;
    }

    public int HskEntryCount => _hskLevels.Count;

    public int FrequencyEntryCount => _frequencyRanks.Count;

    public string? LoadWarning { get; }

    public static WordDifficultyService LoadFromAppDirectory()
    {
        var dataDirectory = Path.Combine(AppContext.BaseDirectory, "Data");
        return Load(
            Path.Combine(dataDirectory, "hsk_levels.tsv"),
            Path.Combine(dataDirectory, "word_frequency.tsv"));
    }

    public static WordDifficultyService Load(string hskPath, string frequencyPath)
    {
        var warnings = new List<string>();
        var hskLevels = LoadIntegerMap(hskPath, "level", warnings);
        var frequencyRanks = LoadIntegerMap(frequencyPath, "rank", warnings);

        return new WordDifficultyService(
            hskLevels,
            frequencyRanks,
            warnings.Count == 0 ? null : string.Join(" ", warnings));
    }

    public WordDifficulty? Lookup(string? simplified, string? traditional = null)
    {
        var hskLevel = FindBestValue(_hskLevels, simplified, traditional);
        var frequencyRank = FindBestValue(_frequencyRanks, simplified, traditional);
        var result = new WordDifficulty(hskLevel, frequencyRank);
        return result.HasData ? result : null;
    }

    private static Dictionary<string, int> LoadIntegerMap(
        string path,
        string valueColumn,
        ICollection<string> warnings)
    {
        var values = new Dictionary<string, int>(StringComparer.Ordinal);

        try
        {
            if (!File.Exists(path))
            {
                warnings.Add($"No se encontró {Path.GetFileName(path)}.");
                return values;
            }

            using var reader = new StreamReader(path);
            var header = reader.ReadLine()?.Split('\t');
            if (header is null)
            {
                warnings.Add($"{Path.GetFileName(path)} está vacío.");
                return values;
            }

            var wordIndex = Array.FindIndex(
                header,
                value => value.Equals("word", StringComparison.OrdinalIgnoreCase));
            var valueIndex = Array.FindIndex(
                header,
                value => value.Equals(valueColumn, StringComparison.OrdinalIgnoreCase));

            if (wordIndex < 0 || valueIndex < 0)
            {
                warnings.Add($"{Path.GetFileName(path)} no tiene el formato esperado.");
                return values;
            }

            while (reader.ReadLine() is { } line)
            {
                var columns = line.Split('\t');
                if (wordIndex >= columns.Length || valueIndex >= columns.Length)
                {
                    continue;
                }

                // The HSK lists number the words that they teach in several levels: 会1, 会2.
                var word = columns[wordIndex].Trim();
                if (word.Length > 1 && !char.IsAscii(word[0])) word = word.TrimEnd('1', '2', '3');
                if (word.Length == 0 ||
                    !int.TryParse(
                        columns[valueIndex],
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out var value))
                {
                    continue;
                }

                if (!values.TryGetValue(word, out var existing) || value < existing)
                {
                    values[word] = value;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            warnings.Add($"No se pudo leer {Path.GetFileName(path)}: {exception.Message}");
        }

        return values;
    }

    private static int? FindBestValue(
        IReadOnlyDictionary<string, int> values,
        string? first,
        string? second)
    {
        int? result = null;

        foreach (var candidate in new[] { first, second })
        {
            if (!string.IsNullOrWhiteSpace(candidate) &&
                values.TryGetValue(candidate, out var value))
            {
                result = result is null ? value : Math.Min(result.Value, value);
            }
        }

        return result;
    }
}
