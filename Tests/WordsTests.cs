using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using ChineseView.Language;
using ChineseView.Models;
using ChineseView.Services;
using ChineseView.Vocabulary;
using Microsoft.Data.Sqlite;

/// <summary>The remembered words, their sentences and the decks for Anki.</summary>
internal static class WordsTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);

    public static void TestSentences(Action<bool, string> check)
    {
        static string? Find(string text, string word) =>
            SentenceFinder.Find(text, text.IndexOf(word, StringComparison.Ordinal), word.Length);
        const string text = "昨天很冷。“我们去图书馆学习吧！”他说。\n菜单\t设置";
        check(Find(text, "学习") == "“我们去图书馆学习吧！”", "The sentence ends after its closing quote");
        check(Find(text, "昨天") == "昨天很冷。" && Find(text, "他说") == "他说。", "The neighboring sentences are left out");
        check(Find(text, "菜单") is null && Find(text, "设置") is null, "A word alone has no sentence");
        check(Find("你好吗？！真的", "好") == "你好吗？！", "Repeated marks stay with their sentence");
        var endless = string.Concat(Enumerable.Repeat("没有标点", 200));
        check(SentenceFinder.Find(endless, 400, 1)!.Length == 2 * SentenceFinder.CharactersPerSide + 1, "Text without marks is cut");
        check(SentenceFinder.Find("abc", 3, 1) is null && SentenceFinder.Find("", 0, 0) is null, "Positions outside of the text are ignored");
        check(SentenceFinder.Join("我用Python", "Java写") == "我用Python Java写" && SentenceFinder.Join("我们", "学习") == "我们学习",
            "Only Latin words are separated when joining lines");

        // Three lines of a paragraph, a title above, another column and a menu.
        static OcrTextRegion Line(string text, float x, float y, float width, float height = 30) => new(
            text, .99f, new OcrBounds(x, y, width, height), 0,
            [new(x, y), new(x + width, y), new(x + width, y + height), new(x, y + height)]);
        var page = new OcrRecognitionResult("", [
            Line("关于学习的文章", 100, 20, 330, 48), Line("今天天气很好。我和朋友一起去", 100, 100, 420),
            Line("图书馆学习中文，晚上才回家。", 100, 145, 420), Line("明天还要去。", 100, 190, 180),
            Line("另一栏的文字也在这里显示出来", 600, 145, 420)], 1200, 400);
        string? Read(float x, float y) => new OcrTextContextBuilder().BuildHoverResult(
            page, new CaptureBounds(0, 0, 1200, 400), new ScreenPoint((int)x, (int)y))?.Sentence;
        check(Read(145, 160) == "我和朋友一起去图书馆学习中文，晚上才回家。", $"A sentence goes on from the line above (found {Read(145, 160)})");
        check(Read(325, 115) == "我和朋友一起去图书馆学习中文，晚上才回家。", "A sentence goes on in the line below");
        check(Read(115, 205) == "明天还要去。" && Read(115, 115) == "今天天气很好。", "Other sentences of the paragraph stay apart");
        check(Read(650, 160) == "另一栏的文字也在这里显示出来", "Columns are not mixed");
        check(Read(250, 40) == "关于学习的文章", "A title is not part of the paragraph");

        // Signs of a picture: side by side, with other sizes or directions.
        var signs = new OcrRecognitionResult("", [
            Line("网络中国节", 100, 100, 150), Line("中秋节快乐", 260, 90, 250, 50),
            Line("京彩中国节", 520, 100, 150) with { AngleDegrees = 12 }], 1200, 400);
        var sign = new OcrTextContextBuilder().BuildHoverResult(signs, new CaptureBounds(0, 0, 1200, 400), new ScreenPoint(380, 115))?.Sentence;
        check(sign == "中秋节快乐", $"Signs next to each other are not one sentence (found {sign})");
        var seal = new OcrRecognitionResult("", [
            Line("京彩中国节", 100, 20, 30, 140), Line("中秋的月亮为什么这么圆", 90, 190, 330),
            Line("有什么值得推荐的月饼", 90, 240, 300)], 1200, 400);
        sign = new OcrTextContextBuilder().BuildHoverResult(seal, new CaptureBounds(0, 0, 1200, 400), new ScreenPoint(115, 90))?.Sentence;
        check(sign == "京彩中国节", $"A vertical seal does not take the text below it (found {sign})");
    }

    public static void TestHistory(Action<bool, string> check) => InFolder(folder =>
    {
        var path = Path.Combine(folder, "words.sqlite3");
        using (var history = new WordHistory(path))
        {
            var changes = 0;
            history.Changed += () => changes++;
            history.Record("学习", "學習", "我学习。", Start);
            history.Record("学习", "學習", "他学习。", Start.AddSeconds(20));
            check(history.Read().Single() is { Lookups: 1, Sentence: "他学习。", IsSaved: false }, "Returning to a word at once is the same lookup");
            history.Record("学习", "學習", null, Start.AddHours(1));
            history.Record("朋友", "朋友", null, Start.AddHours(2));
            check(history.Read() is [{ Simplified: "朋友" }, { Lookups: 2, Sentence: "他学习。" }] && changes == 4,
                "The latest word goes first and the last sentence is kept");
            history.SetSaved("学习", "學習", true, null, Start.AddHours(3));
            history.Record("学习", "學習", "别的句子学习。", Start.AddDays(1));
            check(history.IsSaved("学习", "學習") && !history.IsSaved("朋友", "朋友") &&
                history.Read()[0].Sentence == "他学习。", "A saved word keeps the sentence that it was saved with");
            history.SetSaved("图书馆", "圖書館", true, "去图书馆。", Start);
            check(history.IsSaved("图书馆", "圖書館"), "A word can be saved while the history is paused");
            history.Clear();
            check(history.Read().Select(word => word.Simplified).SequenceEqual(["学习", "图书馆"]), "Deleting the history keeps the saved words");
            check(!Encoding.UTF8.GetString(ReadShared(path)).Contains("朋友"), "What was deleted is no longer in the file");
        }

        using (var history = new WordHistory(path))
        {
            check(history.Read().Count == 2, "The words are still there after closing");
            history.SetSaved("学习", "學習", false, null, Start);
            history.Remove("图书馆", "圖書館");
            check(history.Read() is [{ Simplified: "学习", IsSaved: false }], "Words can be removed one by one");
        }

        using (var history = new WordHistory(path))
        {
            check(history.CreateDeck("Viajes") == "Viajes" && history.CreateDeck("viajes") == "Viajes" && history.ReadDecks().Count == 1,
                "A deck with the same name is the same deck");
            history.CreateDeck("Casa");
            history.Record("朋友", "朋友", null, Start);
            history.SetDeck(history.Read(), "Viajes", Start);
            check(history.Read().All(word => word is { Deck: "Viajes", IsSaved: true }), "A word that is put in a deck is saved");
            check(!history.RenameDeck("Viajes", "casa") && history.Read()[0].Deck == "Viajes", "Two decks are not mixed by giving them the same name");
            check(history.RenameDeck("Viajes", "Viaje a China") && history.Read().All(word => word.Deck == "Viaje a China") &&
                history.ReadDecks().SequenceEqual(["Casa", "Viaje a China"]), "A deck can change its name");
            check(history.RenameDeck("Casa", "CASA") && history.ReadDecks()[0] == "CASA", "Also only its capitals");
            history.SetSaved("朋友", "朋友", false, null, Start);
            history.SetSaved("朋友", "朋友", true, null, Start);
            check(history.Read().All(word => word.Deck is not null), "A word that is saved again returns to its deck");
        }

        using (var history = new WordHistory(path))
        {
            history.RemoveDeck("Viaje a China");
            check(history.ReadDecks().SequenceEqual(["CASA"]) && history.Read() is { Count: 2 } words && words.All(word => word is { Deck: null, IsSaved: true }),
                "Deleting a deck keeps its words");
        }

        var old = Path.Combine(folder, "old.sqlite3");
        using (var connection = new SqliteConnection($"Data Source={old};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE Words (Simplified TEXT NOT NULL, Traditional TEXT NOT NULL, Lookups INTEGER NOT NULL, FirstSeen INTEGER NOT NULL,
                    LastSeen INTEGER NOT NULL, Sentence TEXT, SavedAt INTEGER, PRIMARY KEY (Simplified, Traditional)) WITHOUT ROWID;
                INSERT INTO Words VALUES ('学习', '學習', 3, 1, 2, '我学习。', 5);
                """;
            command.ExecuteNonQuery();
        }

        using (var history = new WordHistory(old))
        {
            check(history.Read() is [{ Simplified: "学习", Lookups: 3, IsSaved: true, Deck: null }], "The words from before the decks are still there");
            history.SetDeck(history.Read(), history.CreateDeck("Casa"), Start);
            check(history.Read()[0].Deck == "Casa", "And can be put in a deck");
        }

        File.WriteAllText(path, new string('x', 9000));
        using (var history = new WordHistory(path))
            check(history.Read().Count == 0 && Directory.GetFiles(folder, "*.damaged").Length == 1, "A damaged list is set aside, not deleted");
    });

    public static void TestAnki(Action<bool, string> check) => InFolder(folder =>
    {
        AnkiCard Card(string word, string sentence) => new($"{word}|{word}", word, "", "xué xí", "to learn\n<b> & more",
            AnkiPackage.FormatSentence(sentence, word), "HSK 1", ["ChineseView", "HSK1"], Start);
        Dictionary<string, string> Read(string package)
        {
            var collection = Path.Combine(folder, Guid.NewGuid() + ".anki2");
            using (var archive = ZipFile.OpenRead(package))
            {
                check(archive.GetEntry("media") is not null, "The package has everything that Anki expects");
                archive.GetEntry("collection.anki2")!.ExtractToFile(collection);
            }

            using var connection = new SqliteConnection($"Data Source={collection};Pooling=False");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT guid, flds || '#' || tags || '#' || notes.mod || '#' || (did IN (SELECT key FROM col, json_each(col.decks) WHERE json_extract(value, '$.name') = 'Chino::Casa'))
                FROM notes JOIN cards ON cards.nid = notes.id ORDER BY notes.id;
                """;
            using var reader = command.ExecuteReader();
            var notes = new Dictionary<string, string>();
            while (reader.Read()) notes.Add(reader.GetString(0), reader.GetString(1));
            return notes;
        }

        var first = Path.Combine(folder, "1.apkg");
        var second = Path.Combine(folder, "2.apkg");
        AnkiPackage.Write(first, "Chino::Casa", [Card("学习", "我学习 <中文>。"), Card("朋友", "朋友。")]);
        AnkiPackage.Write(second, "Chino::Casa", [Card("朋友", "朋友。")]);
        var notes = Read(first);
        check(notes.Values.First() == $"学习\u001f\u001fxué xí\u001fto learn<br>&lt;b&gt; &amp; more\u001f我<b>学习</b> &lt;中文&gt;。\u001fHSK 1# ChineseView HSK1 #{Start.ToUnixTimeSeconds()}#1",
            "A card has the word, its meaning and the sentence with the word in bold, in the chosen deck");
        check(notes.ContainsKey(Read(second).Keys.Single()) && notes.Count == 2, "A word is the same card every time that it is sent");

        // The decks of the user go inside of the chosen one.
        var decks = Path.Combine(folder, "3.apkg");
        AnkiPackage.Write(decks, "Chino", [Card("学习", "我学习。") with { Deck = "Casa" }, Card("朋友", "朋友。")]);
        check(Read(decks).Values.Select(note => note[^1]).SequenceEqual(['1', '0']), "Each word goes to its own deck");

        // A pretend Anki, with the answers of the AnkiConnect add-on.
        var requests = new List<string>();
        var answer = "true";
        var server = new Server(request =>
        {
            requests.Add(request);
            return request.Contains("deckNames") ? "{\"result\":[\"Default\",\"Chino\"],\"error\":null}" : answer;
        });
        using var connection = new AnkiConnect(server);
        check(connection.FindDecksAsync().Result!.SequenceEqual(["Chino", "Default"]), "The decks of an open Anki are listed");
        var opened = new List<string>();
        bool Open(string path)
        {
            opened.Add(path);
            return File.Exists(path);
        }

        answer = "{\"result\":true,\"error\":null}";
        check(new AnkiSender(connection, Open).SendAsync("Chino", [Card("朋友", "朋友。")]).Result == AnkiDelivery.Imported && opened.Count == 0,
            "With the add-on, the words go straight to the deck");
        using (var request = JsonDocument.Parse(requests[^1]))
        {
            var package = request.RootElement.GetProperty("params").GetProperty("path").GetString()!;
            check(request.RootElement.GetProperty("action").GetString() == "importPackage" && Path.IsPathFullyQualified(package) && !File.Exists(package),
                "The add-on receives the file, which is then deleted");
        }

        answer = "{\"result\":[7,8],\"error\":null}";
        requests.Clear();
        check(connection.TryMoveAsync("\"deck:Chino\"", "Chino::Casa").Result && requests.Count == 2 &&
            requests[1].Contains("changeDeck") && requests[1].Contains("[7,8]"), "The cards that Anki already had are moved to their deck");
        answer = "{\"result\":true,\"error\":null}";

        foreach (var (failure, name) in new[] { ("{\"result\":null,\"error\":\"valid api key must be provided\"}", "refuses"), ("hello", "is not Anki"), (null, "is closed") })
        {
            answer = failure;
            check(new AnkiSender(connection, Open).SendAsync("Chino", [Card("朋友", "朋友。")]).Result == AnkiDelivery.Opened,
                $"If the add-on {name}, Anki opens the file by itself");
            File.Delete(opened[^1]);
        }

        check(new AnkiSender(connection, _ => false).SendAsync("Chino", [Card("朋友", "朋友。")]).Result == AnkiDelivery.NotInstalled,
            "Without Anki, it says so");
    });

    internal sealed class Server(Func<string, string?> answer) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            answer(await request.Content!.ReadAsStringAsync(cancellationToken)) is { } text
                ? new HttpResponseMessage { Content = new StringContent(text) }
                : throw new HttpRequestException("closed");
    }

    private static byte[] ReadShared(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        return bytes;
    }

    internal static void InFolder(Action<string> test)
    {
        var folder = Path.Combine(Path.GetTempPath(), "ChineseView-tests-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        try { test(folder); }
        finally { Directory.Delete(folder, true); }
    }
}
