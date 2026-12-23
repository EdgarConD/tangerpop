using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace ChineseView.Dictionary;

/// <param name="SearchDefinitions">Whether its definitions can be searched, which needs more space.</param>
/// <param name="ExamplesMark">What precedes the examples inside a definition, to leave them out.</param>
public sealed record DictionarySource(
    string Name,
    string License,
    bool SearchDefinitions,
    string? ExamplesMark = null);

public static class DictionaryDatabaseInitializer
{
    private static readonly DictionarySource CcCedict = new("CC-CEDICT", "CC BY-SA 4.0", SearchDefinitions: true);
    private const string SchemaVersion = "2";

    public static DictionaryInitializationResult EnsureInitialized(
        string sourcePath,
        string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);

        if (!File.Exists(sourcePath))
        {
            throw new FileNotFoundException(
                UiText.Get("error.dictionary.missing"),
                sourcePath);
        }

        databasePath = Path.GetFullPath(databasePath);
        var databaseDirectory = Path.GetDirectoryName(databasePath)
            ?? throw new InvalidOperationException(UiText.Get("error.dictionary.invalid"));
        Directory.CreateDirectory(databaseDirectory);

        var sourceHash = ComputeSha256(sourcePath);
        var currentDatabase = TryReadCurrentDatabase(databasePath, sourceHash);

        if (currentDatabase is not null)
        {
            return currentDatabase;
        }

        var temporaryPath = Path.Combine(
            databaseDirectory,
            $"{Path.GetFileName(databasePath)}.{Guid.NewGuid():N}.tmp");

        try
        {
            var createdDatabase = BuildDatabase(sourcePath, temporaryPath, sourceHash, CcCedict);
            File.Move(temporaryPath, databasePath, overwrite: true);
            return createdDatabase with { DatabasePath = databasePath };
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    /// <summary>Creates the database of another dictionary in the CEDICT format.</summary>
    public static DictionaryInitializationResult Build(
        string sourcePath,
        string databasePath,
        DictionarySource source) =>
        BuildDatabase(sourcePath, databasePath, ComputeSha256(sourcePath), source);

    private static DictionaryInitializationResult BuildDatabase(
        string sourcePath,
        string databasePath,
        string sourceHash,
        DictionarySource source)
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = false
        }.ToString();

        using var connection = new SqliteConnection(connectionString);
        connection.Open();

        using (var pragmas = connection.CreateCommand())
        {
            pragmas.CommandText = "PRAGMA journal_mode = OFF; PRAGMA synchronous = OFF; PRAGMA temp_store = MEMORY;";
            pragmas.ExecuteNonQuery();
        }

        using var transaction = connection.BeginTransaction();

        using (var schema = connection.CreateCommand())
        {
            schema.Transaction = transaction;
            schema.CommandText = """
                CREATE TABLE DictionaryEntries (
                    Id INTEGER PRIMARY KEY,
                    Simplified TEXT NOT NULL,
                    Traditional TEXT NOT NULL,
                    PinyinNumeric TEXT NOT NULL,
                    DefinitionsJson TEXT NOT NULL
                );

                CREATE TABLE Metadata (
                    Key TEXT PRIMARY KEY,
                    Value TEXT NOT NULL
                );

                CREATE VIRTUAL TABLE DefinitionSearch USING fts5(
                    EntryId UNINDEXED,
                    Definition,
                    tokenize = 'unicode61 remove_diacritics 2'
                );
                """;
            schema.ExecuteNonQuery();
        }

        var entryCount = 0;
        var maximumWordLength = 1;

        using (var insert = connection.CreateCommand())
        using (var definitionInsert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO DictionaryEntries (
                    Id,
                    Simplified,
                    Traditional,
                    PinyinNumeric,
                    DefinitionsJson)
                VALUES ($id, $simplified, $traditional, $pinyin, $definitions);
                """;

            var idParameter = insert.Parameters.Add("$id", SqliteType.Integer);
            var simplifiedParameter = insert.Parameters.Add("$simplified", SqliteType.Text);
            var traditionalParameter = insert.Parameters.Add("$traditional", SqliteType.Text);
            var pinyinParameter = insert.Parameters.Add("$pinyin", SqliteType.Text);
            var definitionsParameter = insert.Parameters.Add("$definitions", SqliteType.Text);
            insert.Prepare();

            definitionInsert.Transaction = transaction;
            definitionInsert.CommandText = """
                INSERT INTO DefinitionSearch (EntryId, Definition)
                VALUES ($entryId, $definition);
                """;
            var entryIdParameter = definitionInsert.Parameters.Add("$entryId", SqliteType.Integer);
            var definitionParameter = definitionInsert.Parameters.Add("$definition", SqliteType.Text);
            definitionInsert.Prepare();

            foreach (var entry in CedictParser.ParseFile(sourcePath))
            {
                var entryId = entryCount + 1;
                idParameter.Value = entryId;
                simplifiedParameter.Value = entry.Simplified;
                traditionalParameter.Value = entry.Traditional;
                pinyinParameter.Value = entry.PinyinNumeric;
                var definitions = RemoveExamples(entry.Definitions, source.ExamplesMark);
                definitionsParameter.Value = JsonSerializer.Serialize(definitions);
                insert.ExecuteNonQuery();

                entryIdParameter.Value = entryId;
                foreach (var definition in source.SearchDefinitions ? definitions : [])
                {
                    definitionParameter.Value = definition;
                    definitionInsert.ExecuteNonQuery();
                }

                entryCount++;
                maximumWordLength = Math.Max(
                    maximumWordLength,
                    Math.Max(
                        entry.Simplified.EnumerateRunes().Count(),
                        entry.Traditional.EnumerateRunes().Count()));
            }
        }

        if (entryCount == 0)
        {
            throw new InvalidDataException(UiText.Get("error.dictionary.empty"));
        }

        using (var indexes = connection.CreateCommand())
        {
            indexes.Transaction = transaction;
            indexes.CommandText = """
                CREATE INDEX IX_DictionaryEntries_Simplified
                    ON DictionaryEntries (Simplified);
                CREATE INDEX IX_DictionaryEntries_Traditional
                    ON DictionaryEntries (Traditional);
                """;
            indexes.ExecuteNonQuery();
        }

        using (var metadata = connection.CreateCommand())
        {
            metadata.Transaction = transaction;
            metadata.CommandText = "INSERT INTO Metadata (Key, Value) VALUES ($key, $value);";
            var keyParameter = metadata.Parameters.Add("$key", SqliteType.Text);
            var valueParameter = metadata.Parameters.Add("$value", SqliteType.Text);
            metadata.Prepare();

            AddMetadata("SchemaVersion", SchemaVersion);
            AddMetadata("SourceSha256", sourceHash);
            AddMetadata("EntryCount", entryCount.ToString(CultureInfo.InvariantCulture));
            AddMetadata("MaximumWordLength", maximumWordLength.ToString(CultureInfo.InvariantCulture));
            AddMetadata("ImportedAtUtc", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            AddMetadata("Source", source.Name);
            AddMetadata("License", source.License);

            void AddMetadata(string key, string value)
            {
                keyParameter.Value = key;
                valueParameter.Value = value;
                metadata.ExecuteNonQuery();
            }
        }

        transaction.Commit();

        return new DictionaryInitializationResult(
            databasePath,
            entryCount,
            maximumWordLength,
            WasCreated: true);
    }

    private static IReadOnlyList<string> RemoveExamples(IReadOnlyList<string> definitions, string? mark)
    {
        if (mark is null) return definitions;
        return definitions.Select(definition =>
        {
            var start = definition.IndexOf(mark, StringComparison.Ordinal);
            return start > 0 ? definition[..start].TrimEnd(' ', ';') : definition;
        }).ToArray();
    }

    private static DictionaryInitializationResult? TryReadCurrentDatabase(
        string databasePath,
        string expectedSourceHash)
    {
        if (!File.Exists(databasePath))
        {
            return null;
        }

        try
        {
            var connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadOnly,
                Cache = SqliteCacheMode.Private,
                Pooling = false
            }.ToString();

            using var connection = new SqliteConnection(connectionString);
            connection.Open();

            var metadata = new Dictionary<string, string>(StringComparer.Ordinal);

            using var command = connection.CreateCommand();
            command.CommandText = "SELECT Key, Value FROM Metadata;";

            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                metadata[reader.GetString(0)] = reader.GetString(1);
            }

            if (!metadata.TryGetValue("SchemaVersion", out var schemaVersion) ||
                schemaVersion != SchemaVersion ||
                !metadata.TryGetValue("SourceSha256", out var sourceHash) ||
                !string.Equals(sourceHash, expectedSourceHash, StringComparison.OrdinalIgnoreCase) ||
                !metadata.TryGetValue("EntryCount", out var entryCountText) ||
                !int.TryParse(entryCountText, CultureInfo.InvariantCulture, out var entryCount) ||
                !metadata.TryGetValue("MaximumWordLength", out var maximumLengthText) ||
                !int.TryParse(maximumLengthText, CultureInfo.InvariantCulture, out var maximumWordLength))
            {
                return null;
            }

            return new DictionaryInitializationResult(
                databasePath,
                entryCount,
                maximumWordLength,
                WasCreated: false);
        }
        catch (SqliteException)
        {
            return null;
        }
    }

    private static string ComputeSha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
