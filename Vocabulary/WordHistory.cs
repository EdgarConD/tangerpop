using System.IO;
using Microsoft.Data.Sqlite;

namespace ChineseView.Vocabulary;

/// <param name="Sentence">Where the word was last seen, or where it was when it was saved.</param>
/// <param name="Deck">The one that the user put it in, among those of <see cref="WordHistory.ReadDecks"/>.</param>
public sealed record SeenWord(
    string Simplified,
    string Traditional,
    int Lookups,
    DateTimeOffset FirstSeen,
    DateTimeOffset LastSeen,
    string? Sentence,
    bool IsSaved,
    string? Deck = null);

/// <summary>
/// Remembers the words that were looked up and those that were saved. Everything
/// stays in one file of this computer.
/// </summary>
public sealed class WordHistory : IDisposable
{
    /// <summary>The cursor often returns to the same word; that is not another lookup.</summary>
    private static readonly TimeSpan SameLookup = TimeSpan.FromMinutes(1);
    private readonly SqliteConnection _connection;

    public WordHistory(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        try
        {
            _connection = Open(path);
        }
        catch (SqliteException exception) when (exception.SqliteErrorCode is 11 or 26)
        {
            // Damaged. It is set aside instead of deleted: it holds the saved words.
            File.Move(path, $"{path}.{DateTime.Now:yyyyMMddHHmmss}.damaged");
            _connection = Open(path);
        }
    }

    /// <summary>Raised after any change.</summary>
    public event Action? Changed;

    public static WordHistory OpenDefault() => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ChineseView", "words.sqlite3"));

    /// <summary>Counts a lookup and keeps its sentence. A saved word keeps the one it was saved with.</summary>
    public void Record(string simplified, string traditional, string? sentence, DateTimeOffset now)
    {
        using var command = CreateCommand("""
            INSERT INTO Words (Simplified, Traditional, Lookups, FirstSeen, LastSeen, Sentence)
            VALUES ($simplified, $traditional, 1, $now, $now, $sentence)
            ON CONFLICT (Simplified, Traditional) DO UPDATE SET
                Lookups = Lookups + ($now - LastSeen >= $same),
                LastSeen = $now,
                Sentence = CASE WHEN SavedAt IS NULL OR Sentence IS NULL
                    THEN coalesce($sentence, Sentence) ELSE Sentence END;
            """, simplified, traditional);
        command.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$same", (long)SameLookup.TotalMilliseconds);
        command.Parameters.AddWithValue("$sentence", (object?)sentence ?? DBNull.Value);
        command.ExecuteNonQuery();
        Changed?.Invoke();
    }

    public bool IsSaved(string simplified, string traditional)
    {
        using var command = CreateCommand("""
            SELECT 1 FROM Words
            WHERE Simplified = $simplified AND Traditional = $traditional AND SavedAt IS NOT NULL;
            """, simplified, traditional);
        return command.ExecuteScalar() is not null;
    }

    /// <summary>Also works for a word that is not in the history, because it may be paused.</summary>
    public void SetSaved(string simplified, string traditional, bool saved, string? sentence, DateTimeOffset now)
    {
        using var command = CreateCommand(saved
            ? """
              INSERT INTO Words (Simplified, Traditional, Lookups, FirstSeen, LastSeen, Sentence, SavedAt)
              VALUES ($simplified, $traditional, 1, $now, $now, $sentence, $now)
              ON CONFLICT (Simplified, Traditional) DO UPDATE SET
                  SavedAt = $now, Sentence = coalesce($sentence, Sentence);
              """
            : "UPDATE Words SET SavedAt = NULL WHERE Simplified = $simplified AND Traditional = $traditional;",
            simplified, traditional);
        if (saved)
        {
            command.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$sentence", (object?)sentence ?? DBNull.Value);
        }

        command.ExecuteNonQuery();
        Changed?.Invoke();
    }

    public void Remove(string simplified, string traditional)
    {
        using var command = CreateCommand(
            "DELETE FROM Words WHERE Simplified = $simplified AND Traditional = $traditional;", simplified, traditional);
        command.ExecuteNonQuery();
        Changed?.Invoke();
    }

    /// <summary>Deletes the history from the file too. The saved words stay.</summary>
    public void Clear()
    {
        using (var command = CreateCommand("DELETE FROM Words WHERE SavedAt IS NULL;")) command.ExecuteNonQuery();
        using (var command = CreateCommand("VACUUM;")) command.ExecuteNonQuery();
        Changed?.Invoke();
    }

    /// <summary>All the words, the most recent first.</summary>
    public IReadOnlyList<SeenWord> Read()
    {
        using var command = CreateCommand("""
            SELECT Simplified, Traditional, Lookups, FirstSeen, LastSeen, Sentence, SavedAt IS NOT NULL, Deck
            FROM Words ORDER BY LastSeen DESC, Simplified;
            """);
        using var reader = command.ExecuteReader();
        var words = new List<SeenWord>();
        while (reader.Read())
        {
            words.Add(new SeenWord(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetInt32(2),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(3)),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(4)),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.GetBoolean(6),
                reader.IsDBNull(7) ? null : reader.GetString(7)));
        }

        return words;
    }

    /// <summary>The decks of the user, also the empty ones.</summary>
    public IReadOnlyList<string> ReadDecks()
    {
        using var command = CreateCommand("SELECT Name FROM Decks;");
        using var reader = command.ExecuteReader();
        var decks = new List<string>();
        while (reader.Read()) decks.Add(reader.GetString(0));
        return decks.Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    /// <summary>Returns the name of the deck, which may have existed with other capitals.</summary>
    public string CreateDeck(string name)
    {
        using var command = CreateCommand("INSERT OR IGNORE INTO Decks (Name) VALUES ($deck); SELECT Name FROM Decks WHERE Name = $deck;");
        command.Parameters.AddWithValue("$deck", name);
        var created = (string)command.ExecuteScalar()!;
        Changed?.Invoke();
        return created;
    }

    /// <summary>Returns false, and changes nothing, if another deck has that name.</summary>
    public bool RenameDeck(string name, string newName)
    {
        using var transaction = _connection.BeginTransaction();
        using var command = CreateCommand("SELECT count(*) FROM Decks WHERE Name = $new AND Name <> $deck;");
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$deck", name);
        command.Parameters.AddWithValue("$new", newName);
        if ((long)command.ExecuteScalar()! > 0) return false;
        command.CommandText = "UPDATE Decks SET Name = $new WHERE Name = $deck; UPDATE Words SET Deck = $new WHERE Deck = $deck;";
        command.ExecuteNonQuery();
        transaction.Commit();
        Changed?.Invoke();
        return true;
    }

    /// <summary>Its words stay saved, without a deck.</summary>
    public void RemoveDeck(string name)
    {
        using var transaction = _connection.BeginTransaction();
        using var command = CreateCommand("UPDATE Words SET Deck = NULL WHERE Deck = $deck; DELETE FROM Decks WHERE Name = $deck;");
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$deck", name);
        command.ExecuteNonQuery();
        transaction.Commit();
        Changed?.Invoke();
    }

    /// <summary>Puts words of the history in a deck, or takes them out of it. A word in a deck is a saved word.</summary>
    public void SetDeck(IEnumerable<SeenWord> words, string? deck, DateTimeOffset now)
    {
        using var transaction = _connection.BeginTransaction();
        foreach (var word in words)
        {
            using var command = CreateCommand("""
                UPDATE Words SET Deck = $deck, SavedAt = CASE WHEN $deck IS NULL THEN SavedAt ELSE coalesce(SavedAt, $now) END
                WHERE Simplified = $simplified AND Traditional = $traditional;
                """, word.Simplified, word.Traditional);
            command.Transaction = transaction;
            command.Parameters.AddWithValue("$deck", (object?)deck ?? DBNull.Value);
            command.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
            command.ExecuteNonQuery();
        }

        transaction.Commit();
        Changed?.Invoke();
    }

    public void Dispose() => _connection.Dispose();

    private static SqliteConnection Open(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Pooling = false
        }.ToString());
        try
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                PRAGMA secure_delete = ON;
                CREATE TABLE IF NOT EXISTS Words (
                    Simplified TEXT NOT NULL,
                    Traditional TEXT NOT NULL,
                    Lookups INTEGER NOT NULL,
                    FirstSeen INTEGER NOT NULL,
                    LastSeen INTEGER NOT NULL,
                    Sentence TEXT,
                    SavedAt INTEGER,
                    Deck TEXT,
                    PRIMARY KEY (Simplified, Traditional)
                ) WITHOUT ROWID;
                CREATE TABLE IF NOT EXISTS Decks (Name TEXT NOT NULL PRIMARY KEY COLLATE NOCASE) WITHOUT ROWID;
                """;
            command.ExecuteNonQuery();
            command.CommandText = "SELECT count(*) FROM pragma_table_info('Words') WHERE name = 'Deck';";
            if ((long)command.ExecuteScalar()! == 0)
            {
                // A list from before the decks.
                command.CommandText = "ALTER TABLE Words ADD COLUMN Deck TEXT;";
                command.ExecuteNonQuery();
            }

            // A damaged file may only show it when it is read.
            command.CommandText = "SELECT count(*) FROM Words;";
            command.ExecuteScalar();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private SqliteCommand CreateCommand(string text, string? simplified = null, string? traditional = null)
    {
        var command = _connection.CreateCommand();
        command.CommandText = text;
        if (simplified is not null) command.Parameters.AddWithValue("$simplified", simplified);
        if (traditional is not null) command.Parameters.AddWithValue("$traditional", traditional);
        return command;
    }
}
