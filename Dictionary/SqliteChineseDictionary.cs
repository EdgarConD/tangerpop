using System.Globalization;
using System.IO;
using System.Text.Json;
using ChineseView.Models;
using ChineseView.Utilities;
using Microsoft.Data.Sqlite;

namespace ChineseView.Dictionary;

public sealed class SqliteChineseDictionary : IChineseDictionary, IDisposable
{
    private const int MaximumCachedWords = 4096;
    private const int MaximumCachedEnglishQueries = 512;
    private readonly SqliteConnection _connection;
    private readonly BoundedLruCache<string, IReadOnlyList<DictionaryEntry>> _cache =
        new(MaximumCachedWords, StringComparer.Ordinal);
    private readonly BoundedLruCache<string, IReadOnlyList<DictionaryEntry>> _englishCache =
        new(MaximumCachedEnglishQueries, StringComparer.Ordinal);
    private readonly object _syncRoot = new();
    private bool _disposed;

    public SqliteChineseDictionary(string databasePath)
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.GetFullPath(databasePath),
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Private,
            Pooling = false
        }.ToString();

        _connection = new SqliteConnection(connectionString);
        try
        {
            _connection.Open();
            EntryCount = ReadIntegerMetadata("EntryCount");
            MaximumWordLength = ReadIntegerMetadata("MaximumWordLength");
        }
        catch
        {
            // Otherwise a damaged file stays locked and cannot be replaced.
            _connection.Dispose();
            throw;
        }
    }

    public int EntryCount { get; }

    public int MaximumWordLength { get; }

    public IReadOnlyList<DictionaryEntry> Find(string word)
    {
        if (string.IsNullOrEmpty(word))
        {
            return Array.Empty<DictionaryEntry>();
        }

        lock (_syncRoot)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_cache.TryGetValue(word, out var cachedEntries))
            {
                return cachedEntries;
            }

            var result = ReadEntriesByWord(word);
            _cache.Set(word, result);
            return result;
        }
    }

    public IReadOnlyList<DictionaryEntry> FindByEnglishDefinition(string text)
    {
        var query = NormalizeEnglish(text);
        if (query.Length == 0)
        {
            return Array.Empty<DictionaryEntry>();
        }

        lock (_syncRoot)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_englishCache.TryGetValue(query, out var cachedEntries))
            {
                return cachedEntries;
            }

            using var command = _connection.CreateCommand();
            command.CommandText = """
                SELECT
                    entries.Simplified,
                    entries.Traditional,
                    entries.PinyinNumeric,
                    entries.DefinitionsJson
                FROM DefinitionSearch
                JOIN DictionaryEntries AS entries
                    ON entries.Id = DefinitionSearch.EntryId
                WHERE DefinitionSearch MATCH $match
                ORDER BY
                    CASE
                        WHEN lower(trim(DefinitionSearch.Definition)) = $query THEN 0
                        WHEN lower(trim(DefinitionSearch.Definition)) = 'to ' || $query THEN 1
                        ELSE 2
                    END,
                    CASE length(entries.Simplified)
                        WHEN 2 THEN 0
                        WHEN 1 THEN 1
                        ELSE 2
                    END,
                    bm25(DefinitionSearch),
                    entries.Id
                LIMIT 128;
                """;
            command.Parameters.AddWithValue("$match", $"\"{query.Replace("\"", "\"\"")}\"");
            command.Parameters.AddWithValue("$query", query);
            var entries = new List<DictionaryEntry>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var definitions = JsonSerializer.Deserialize<string[]>(reader.GetString(3))
                    ?? [];
                entries.Add(new DictionaryEntry(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    definitions));
            }

            var result = (IReadOnlyList<DictionaryEntry>)entries;
            _englishCache.Set(query, result);
            return result;
        }
    }

    // A look at the whole table takes about a tenth of a second, so it needs no index of its own.
    public IReadOnlyList<DictionaryEntry> FindByPinyin(string letters) => FindWords("""
        replace(replace(replace(replace(replace(replace(replace(replace(replace(
            lower(PinyinNumeric), ' ', ''), '1', ''), '2', ''), '3', ''), '4', ''), '5', ''), ',', ''), '·', ''), 'u:', 'v')
            LIKE $text || '%'
        """, letters);

    public IReadOnlyList<DictionaryEntry> FindContaining(string characters) =>
        FindWords("instr(Simplified, $text) > 0 OR instr(Traditional, $text) > 0", characters);

    private List<DictionaryEntry> FindWords(string condition, string text)
    {
        lock (_syncRoot)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            using var command = _connection.CreateCommand();
            command.CommandText = $"SELECT Simplified, Traditional, PinyinNumeric FROM DictionaryEntries WHERE {condition};";
            command.Parameters.AddWithValue("$text", text);
            var entries = new List<DictionaryEntry>();
            using var reader = command.ExecuteReader();
            while (reader.Read()) entries.Add(new DictionaryEntry(reader.GetString(0), reader.GetString(1), reader.GetString(2), []));
            return entries;
        }
    }

    public void Dispose()
    {
        lock (_syncRoot)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _cache.Clear();
            _englishCache.Clear();
            _connection.Dispose();
        }
    }

    private IReadOnlyList<DictionaryEntry> ReadEntriesByWord(string word)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = """
            SELECT Simplified, Traditional, PinyinNumeric, DefinitionsJson
            FROM DictionaryEntries
            WHERE Simplified = $word OR Traditional = $word
            ORDER BY Id;
            """;
        command.Parameters.AddWithValue("$word", word);

        var entries = new List<DictionaryEntry>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var definitions = JsonSerializer.Deserialize<string[]>(reader.GetString(3))
                ?? [];
            entries.Add(new DictionaryEntry(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                definitions));
        }

        return DictionaryEntryOrder.Sort(entries);
    }

    private static string NormalizeEnglish(string value)
    {
        return string.Join(
            ' ',
            value.Trim()
                .ToLower(CultureInfo.InvariantCulture)
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private int ReadIntegerMetadata(string key)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "SELECT Value FROM Metadata WHERE Key = $key;";
        command.Parameters.AddWithValue("$key", key);
        var value = command.ExecuteScalar() as string;

        if (!int.TryParse(value, CultureInfo.InvariantCulture, out var result))
        {
            throw new InvalidDataException(UiText.Get("error.dictionary.invalid"));
        }

        return result;
    }
}
