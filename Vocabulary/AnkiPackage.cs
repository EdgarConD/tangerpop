using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace ChineseView.Vocabulary;

/// <summary>A card. The identity is the same every time that the word is sent.</summary>
/// <param name="Deck">Inside of the deck where all the cards go, if it has one of its own.</param>
public sealed record AnkiCard(
    string Identity,
    string Word,
    string OtherScript,
    string Pinyin,
    string Meaning,
    string? Sentence,
    string Level,
    IReadOnlyList<string> Tags,
    DateTimeOffset Created,
    string? Deck = null)
{
    public string GetDeck(string parent) => Deck is null ? parent : $"{parent}::{Deck}";
}

/// <summary>
/// Writes a deck in the .apkg format, which Anki opens on any system. Anki finds the
/// words that it already has by their identity, so nothing is repeated.
/// </summary>
public static class AnkiPackage
{
    // These numbers identify the kind of card in every collection. Do not change them.
    public const long NoteTypeId = 1766476800000;
    private const int DefaultDeckId = 1;
    private const char FieldSeparator = '\u001f';
    public const string WordField = "Word";
    public const string OtherScriptField = "Other script";
    private static readonly string[] Fields = [WordField, OtherScriptField, "Pinyin", "Meaning", "Sentence", "Level"];

    private const string Front = """
        <div class="word">{{Word}}</div>
        {{#Sentence}}<div class="sentence">{{Sentence}}</div>{{/Sentence}}
        """;

    private const string Back = """
        {{FrontSide}}
        <hr id="answer">
        <div class="pinyin">{{Pinyin}}</div>
        <div class="meaning">{{Meaning}}</div>
        {{#Other script}}<div class="other">{{Other script}}</div>{{/Other script}}
        {{#Level}}<div class="level">{{Level}}</div>{{/Level}}
        """;

    private const string Style = """
        .card { font-family: "Segoe UI", "Helvetica Neue", sans-serif; font-size: 20px; line-height: 1.5; text-align: center; }
        .word, .sentence, .other { font-family: "Microsoft YaHei UI", "PingFang SC", "Noto Sans CJK SC", sans-serif; }
        .word { font-size: 52px; }
        .sentence { font-size: 24px; margin-top: 12px; }
        .pinyin { font-size: 24px; }
        .other { font-size: 28px; margin-top: 12px; }
        .level { font-size: 14px; margin-top: 16px; opacity: 0.6; }
        """;

    public static void Write(string path, string deck, IReadOnlyList<AnkiCard> cards)
    {
        var collection = Path.Combine(Path.GetTempPath(), $"ChineseView-{Guid.NewGuid():N}.anki2");
        try
        {
            WriteCollection(collection, deck, cards);
            using var file = File.Create(path);
            using var archive = new ZipArchive(file, ZipArchiveMode.Create);
            archive.CreateEntryFromFile(collection, "collection.anki2");
            using var media = new StreamWriter(archive.CreateEntry("media").Open());
            media.Write("{}");
        }
        finally
        {
            File.Delete(collection);
        }
    }

    /// <summary>The sentence as a field, with the word in bold.</summary>
    public static string FormatSentence(string sentence, params string[] forms)
    {
        var text = Encode(sentence);
        var word = forms.FirstOrDefault(form => form.Length > 0 && text.Contains(form, StringComparison.Ordinal));
        return word is null ? text : text.Replace(word, $"<b>{word}</b>", StringComparison.Ordinal);
    }

    private static void WriteCollection(string path, string deck, IReadOnlyList<AnkiCard> cards)
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        using var transaction = connection.BeginTransaction();
        // The tables of the format, also those that stay empty.
        Execute(connection, """
            CREATE TABLE col (id integer PRIMARY KEY, crt integer NOT NULL, mod integer NOT NULL, scm integer NOT NULL,
                ver integer NOT NULL, dty integer NOT NULL, usn integer NOT NULL, ls integer NOT NULL, conf text NOT NULL,
                models text NOT NULL, decks text NOT NULL, dconf text NOT NULL, tags text NOT NULL);
            CREATE TABLE notes (id integer PRIMARY KEY, guid text NOT NULL, mid integer NOT NULL, mod integer NOT NULL,
                usn integer NOT NULL, tags text NOT NULL, flds text NOT NULL, sfld integer NOT NULL, csum integer NOT NULL,
                flags integer NOT NULL, data text NOT NULL);
            CREATE TABLE cards (id integer PRIMARY KEY, nid integer NOT NULL, did integer NOT NULL, ord integer NOT NULL,
                mod integer NOT NULL, usn integer NOT NULL, type integer NOT NULL, queue integer NOT NULL, due integer NOT NULL,
                ivl integer NOT NULL, factor integer NOT NULL, reps integer NOT NULL, lapses integer NOT NULL,
                left integer NOT NULL, odue integer NOT NULL, odid integer NOT NULL, flags integer NOT NULL, data text NOT NULL);
            CREATE TABLE revlog (id integer PRIMARY KEY, cid integer NOT NULL, usn integer NOT NULL, ease integer NOT NULL,
                ivl integer NOT NULL, lastIvl integer NOT NULL, factor integer NOT NULL, time integer NOT NULL, type integer NOT NULL);
            CREATE TABLE graves (usn integer NOT NULL, oid integer NOT NULL, type integer NOT NULL);
            CREATE INDEX ix_notes_usn ON notes (usn);
            CREATE INDEX ix_cards_usn ON cards (usn);
            CREATE INDEX ix_revlog_usn ON revlog (usn);
            CREATE INDEX ix_cards_nid ON cards (nid);
            CREATE INDEX ix_cards_sched ON cards (did, queue, due);
            CREATE INDEX ix_revlog_cid ON revlog (cid);
            CREATE INDEX ix_notes_csum ON notes (csum);
            """);

        var now = DateTimeOffset.UtcNow;
        var deckId = CreateDeckId(deck);
        Execute(connection, "INSERT INTO col VALUES (1, $day, $now, $now, 11, 0, 0, 0, $conf, $models, $decks, $dconf, '{}');",
            ("$day", now.ToUnixTimeSeconds()), ("$now", now.ToUnixTimeMilliseconds()),
            ("$conf", JsonSerializer.Serialize(new { nextPos = 1, curDeck = deckId, activeDecks = new[] { deckId }, sortType = "noteFld", sortBackwards = false })),
            ("$models", JsonSerializer.Serialize(new Dictionary<string, object> { [$"{NoteTypeId}"] = CreateNoteType(deckId) })),
            ("$decks", JsonSerializer.Serialize(cards.Select(card => card.GetDeck(deck)).Append(deck).Distinct()
                .Select(name => (Id: CreateDeckId(name), Name: name)).Prepend((DefaultDeckId, "Default"))
                .ToDictionary(item => $"{item.Id}", item => CreateDeck(item.Id, item.Name)))),
            ("$dconf", JsonSerializer.Serialize(new Dictionary<string, object> { ["1"] = CreateDeckOptions() })));

        var id = now.ToUnixTimeMilliseconds();
        for (var index = 0; index < cards.Count; index++)
        {
            var card = cards[index];
            string[] fields =
            [
                Encode(card.Word), Encode(card.OtherScript), Encode(card.Pinyin),
                Encode(card.Meaning).Replace("\n", "<br>"), card.Sentence ?? string.Empty, Encode(card.Level)
            ];
            var tags = string.Join(' ', card.Tags.Select(tag => tag.Replace(' ', '_')));
            // The old date leaves alone the notes that were edited in Anki.
            Execute(connection, "INSERT INTO notes VALUES ($id, $guid, $type, $mod, -1, $tags, $fields, $first, $sum, 0, '');",
                ("$id", id + index), ("$guid", CreateGuid(card.Identity)), ("$type", NoteTypeId),
                ("$mod", card.Created.ToUnixTimeSeconds()), ("$tags", tags.Length == 0 ? string.Empty : $" {tags} "),
                ("$fields", string.Join(FieldSeparator, fields)), ("$first", fields[0]), ("$sum", CreateChecksum(fields[0])));
            Execute(connection, "INSERT INTO cards VALUES ($id, $id, $deck, 0, $mod, -1, 0, 0, $due, 0, 0, 0, 0, 0, 0, 0, 0, '');",
                ("$id", id + index), ("$deck", CreateDeckId(card.GetDeck(deck))), ("$mod", card.Created.ToUnixTimeSeconds()), ("$due", index + 1));
        }

        transaction.Commit();
    }

    private static object CreateNoteType(long deckId) => new
    {
        id = NoteTypeId,
        name = AppInfo.Name,
        type = 0,
        mod = 0,
        usn = -1,
        sortf = 0,
        did = deckId,
        tmpls = new[] { new { name = "Card 1", ord = 0, qfmt = Front, afmt = Back, bqfmt = "", bafmt = "", did = (long?)null } },
        flds = Fields.Select((name, ord) => new { name, ord, sticky = false, rtl = false, font = "Arial", size = 20, media = Array.Empty<string>() }),
        css = Style,
        latexPre = "",
        latexPost = "",
        tags = Array.Empty<string>(),
        vers = Array.Empty<string>(),
        req = new object[] { new object[] { 0, "any", new[] { 0, 4 } } }
    };

    private static object CreateDeck(long id, string name) => new
    {
        id, name, mod = 0, usn = -1, desc = "", dyn = 0, conf = 1, collapsed = false, browserCollapsed = false,
        extendNew = 0, extendRev = 0, newToday = new[] { 0, 0 }, revToday = new[] { 0, 0 },
        lrnToday = new[] { 0, 0 }, timeToday = new[] { 0, 0 }
    };

    private static Dictionary<string, object> CreateDeckOptions() => new()
    {
        ["id"] = 1, ["name"] = "Default", ["mod"] = 0, ["usn"] = 0, ["maxTaken"] = 60, ["autoplay"] = true,
        ["timer"] = 0, ["replayq"] = true, ["dyn"] = false,
        ["new"] = new { delays = new[] { 1, 10 }, ints = new[] { 1, 4, 7 }, initialFactor = 2500, order = 1, perDay = 20, bury = false },
        ["rev"] = new { perDay = 200, ease4 = 1.3, fuzz = 0.05, ivlFct = 1, maxIvl = 36500, bury = false },
        ["lapse"] = new { delays = new[] { 10 }, mult = 0, minInt = 1, leechFails = 8, leechAction = 0 }
    };

    /// <summary>Only what HTML needs, so that searching for "xué" in Anki works.</summary>
    private static string Encode(string text) =>
        text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    private static string CreateGuid(string identity) =>
        Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes($"ChineseView|{identity}")), 0, 12);

    /// <summary>Anki joins decks by name; the number only has to be unique and stable.</summary>
    private static long CreateDeckId(string name) =>
        1_600_000_000_000 + BinaryPrimitives.ReadUInt32BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes(name)));

    private static long CreateChecksum(string field) =>
        BinaryPrimitives.ReadUInt32BigEndian(SHA1.HashData(Encoding.UTF8.GetBytes(field)));

    private static void Execute(SqliteConnection connection, string text, params (string Name, object Value)[] parameters)
    {
        using var command = connection.CreateCommand();
        command.CommandText = text;
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        command.ExecuteNonQuery();
    }
}
