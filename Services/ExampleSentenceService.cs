using System.IO;
using System.IO.Compression;

namespace ChineseView.Services;

/// <summary>A sentence from Tatoeba with its translation. Numbers and names credit its authors.</summary>
public sealed record ExampleSentence(
    string Number,
    string Text,
    string Author,
    string Language,
    string TranslationNumber,
    string Translation,
    string Translator,
    int WordStart,
    int WordLength);

/// <summary>Finds example sentences by simplified word. They load once, in the background.</summary>
public sealed class ExampleSentenceService
{
    private readonly Task<Dictionary<string, Examples>> _loading;

    public ExampleSentenceService(string dataPath) => _loading = Task.Run(() => Load(dataPath));

    /// <summary>Ends when the sentences are ready, or fails if they cannot be read.</summary>
    public Task Loaded => _loading;

    public static ExampleSentenceService LoadFromAppDirectory() => new(Path.Combine(
        AppContext.BaseDirectory, "Data", "example_sentences.tsv.gz"));

    /// <summary>
    /// Finds the sentences for a language: first those translated into it, then into English.
    /// Returns nothing while they are loading or if their file is missing.
    /// </summary>
    public IReadOnlyList<ExampleSentence> Find(string simplified, string language) =>
        _loading.IsCompletedSuccessfully && _loading.Result.TryGetValue(simplified, out var examples)
            ? (language == "es" ? examples.Spanish : examples.English).Values.ToArray()
            : [];

    private static Dictionary<string, Examples> Load(string path)
    {
        var found = new Dictionary<string, Examples>(StringComparer.Ordinal);
        using var reader = new StreamReader(new GZipStream(File.OpenRead(path), CompressionMode.Decompress));
        reader.ReadLine();
        while (reader.ReadLine() is { } line)
        {
            var fields = line.Split('\t');
            foreach (var word in fields[9].Split(','))
            {
                // The word, where it starts and its place among the examples of each language.
                var parts = word.Split(':');
                ExampleSentence Create(string language, int column) => new(
                    fields[0], fields[1], fields[2], language, fields[column], fields[column + 1], fields[column + 2],
                    int.Parse(parts[1]), parts[0].Length);
                if (!found.TryGetValue(parts[0], out var examples)) found.Add(parts[0], examples = new([], []));
                if (parts[2].Length > 0)
                    examples.Spanish.Add(int.Parse(parts[2]), fields[3].Length > 0 ? Create("es", 3) : Create("en", 6));
                if (parts[3].Length > 0) examples.English.Add(int.Parse(parts[3]), Create("en", 6));
            }
        }

        return found;
    }

    private sealed record Examples(
        SortedList<int, ExampleSentence> Spanish,
        SortedList<int, ExampleSentence> English);
}
