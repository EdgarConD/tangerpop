using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using ChineseView.Dictionary;
using ChineseView.Localization;
using ChineseView.Models;

/// <summary>The downloaded dictionaries, with a false server except in <see cref="TestSources"/>.</summary>
internal static class DictionaryTests
{
    private const string German = """
        # Lizenz: CC BY-SA
        朋友 朋友 [peng2 you5] /Freund (S); Bsp.: 男朋友 男朋友 -- Freund/
        學生 学生 [xue2 sheng1] /Schüler (S)/
        行 行 [hang2] /Reihe (S)/
        """;

    private static readonly DictionaryPackage Package = new(
        "de", "Deutsch", "Test", "CC BY-SA", "https://example.test/de.u8", 3, 200, Encoding.UTF8.GetByteCount(German), 20000,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(German))), "Bsp.:");

    public static void TestReadings(Action<bool, string> check)
    {
        static DictionaryEntry Entry(string pinyin, string meaning) => new("行", "行", pinyin, [meaning]);
        DictionaryEntry[] english = [Entry("xing2", "to walk"), Entry("hang2", "row"), Entry("Xing2", "surname")];
        WordMeanings[] german = [new("Deutsch", [Entry("hang2", "Reihe"), Entry("heng2", "Übung")])];
        static string Describe(IEnumerable<WordReading> readings) => string.Join(" | ", readings.Select(reading =>
            $"{reading.Pinyin}: {string.Join(", ", reading.Meanings.Select(meanings => $"{meanings.Language} {meanings.Entries.Count}"))}"));
        var merged = Describe(WordReadings.Merge(english, german, showEnglish: false));
        check(merged == "xing2: English 2 | hang2: Deutsch 1 | heng2: Deutsch 1", $"English fills in the readings without translation ({merged})");
        merged = Describe(WordReadings.Merge(english, german, showEnglish: true));
        check(merged == "xing2: English 2 | hang2: Deutsch 1, English 1 | heng2: Deutsch 1", $"English can stay next to the translation ({merged})");
        merged = Describe(WordReadings.Merge([Entry("nu:3 er5", "daughter")], [new("Deutsch", [Entry("nü3 er2", "Tochter")])], false));
        check(merged == "nu:3 er5: Deutsch 1", $"A different tone is still the same word ({merged})");
        check(WordReadings.Merge(english, [], false).Count == 2, "Without translations the English entries stay as they were");
    }

    public static void TestInstallation(Action<bool, string> check) => InFolder(folder =>
    {
        var server = new Server();
        using var dictionaries = new OptionalDictionaries(folder, [Package], server);
        bool Install() => Task.Run(() => dictionaries.InstallAsync(Package)).GetAwaiter().GetResult();
        string[] Files() => Directory.Exists(folder) ? Directory.GetFiles(folder) : [];
        DictionaryEntry[] friend = [new("朋友", "朋友", "peng2 you5", ["friend"])];

        check(!dictionaries.IsInstalled(Package) && dictionaries.Read(friend, false, "de")[0].Meanings[0].Language == "English",
            "Without downloads the definitions are in English");
        server.Answer = () => throw new HttpRequestException("offline");
        check(!Install() && dictionaries.GetError(Package) == UiText.Get("error.download.network") && Files().Length == 0,
            "Without connection nothing is installed");
        server.Answer = () => new HttpResponseMessage(HttpStatusCode.NotFound);
        check(!Install() && dictionaries.GetError(Package) == UiText.Get("error.download.network"), "A missing file is an error");
        server.Answer = () => Text(German.Replace("Reihe", "Xeihe"));
        check(!Install() && dictionaries.GetError(Package) == UiText.Get("error.download.content") && Files().Length == 0,
            "A changed file is discarded");
        server.Answer = () => Text(German + new string(' ', 5000));
        check(!Install() && dictionaries.GetError(Package) == UiText.Get("error.download.content") && Files().Length == 0,
            "A file much larger than expected is discarded");

        server.Answer = () => Text(German);
        check(Install() && dictionaries.IsInstalled(Package) && dictionaries.GetError(Package) is null &&
            dictionaries.GetProgress(Package) is null, "A correct file is installed");
        check(Files().Length == 1 && dictionaries.GetDiskBytes(Package) == new FileInfo(Files()[0]).Length, "Only the database stays on the disk");
        var meanings = dictionaries.Read(friend, false, "de").Single().Meanings.Single();
        check(meanings.Language == "Deutsch" && meanings.Entries[0].Definitions.SequenceEqual(["Freund (S)"]), "The definition is in German, without examples");
        check(dictionaries.Read([new("学生", "學生", "xue2 sheng5", ["student"])], false, "de").Single().Meanings.Single().Language == "Deutsch",
            "The neutral tone does not hide the translation");

        using (var restarted = new OptionalDictionaries(folder, [Package], server))
            check(restarted.IsInstalled(Package), "It is still installed the next time");
        dictionaries.Delete(Package);
        check(!dictionaries.IsInstalled(Package) && Files().Length == 0, "Deleting frees the space");

        File.WriteAllText(Path.Combine(folder, "de.sqlite3"), "broken");
        File.WriteAllText(Path.Combine(folder, "de.1.tmp"), "half");
        using var damaged = new OptionalDictionaries(folder, [Package], server);
        check(!damaged.IsInstalled(Package) && Files().Length == 1, "A damaged database does not stop the application");
        check(Task.Run(() => damaged.InstallAsync(Package)).GetAwaiter().GetResult() && damaged.IsInstalled(Package), "It can be downloaded again");
        damaged.Delete(Package);

        var unversioned = Package with { Sha256 = null, SourceBytes = 1000 };
        using var open = new OptionalDictionaries(folder, [unversioned], server);
        server.Answer = () => Text("<html>Not a dictionary</html>");
        check(!Task.Run(() => open.InstallAsync(unversioned)).GetAwaiter().GetResult() && Files().Length == 0,
            "Without a fixed version, a page that is not a dictionary is discarded");

        server.Body = () => new Stalled();
        var pending = Task.Run(() => open.InstallAsync(unversioned));
        SpinWait.SpinUntil(() => open.GetProgress(unversioned) is not null, 5000);
        open.Cancel(unversioned);
        check(pending.Wait(5000) && !pending.Result && open.GetError(unversioned) is null && Files().Length == 0, "A download can be canceled");
    });

    /// <summary>Downloads the real dictionaries, to know whether their sources still work.</summary>
    public static void TestSources(Action<bool, string> check) => InFolder(folder =>
    {
        using var dictionaries = new OptionalDictionaries(folder);
        check(dictionaries.Catalog.Count > 0, "The list of dictionaries is readable");
        foreach (var package in dictionaries.Catalog)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var ready = Task.Run(() => dictionaries.InstallAsync(package)).GetAwaiter().GetResult();
            check(ready, $"{package.Name} is downloaded in {clock.Elapsed.TotalSeconds:0.0} s: " +
                $"{dictionaries.GetDiskBytes(package):N0} bytes on disk {dictionaries.GetError(package)}");
        }

        foreach (var package in dictionaries.Catalog)
        {
            var bytes = dictionaries.GetDiskBytes(package);
            check(Math.Abs(bytes - package.DiskBytes) < package.DiskBytes * 0.15, $"{package.Name} takes up the announced space");
        }

        foreach (var (word, traditional, pinyin) in new[]
                 {
                     ("学习", "學習", "xue2 xi2"), ("朋友", "朋友", "peng2 you5"), ("个", "個", "ge4"), ("学生", "學生", "xue2 sheng5")
                 })
        {
            var reading = dictionaries.Read([new(word, traditional, pinyin, ["(English)"])], false, "vi")[0];
            Console.WriteLine($"  {word}: " + string.Join(" · ", reading.Meanings.Select(meanings =>
                $"{meanings.Language}: {string.Join("; ", meanings.Entries.SelectMany(entry => entry.Definitions).Take(2))}")));
            check(reading.Meanings.Count == dictionaries.Catalog.Count && reading.Meanings[0].Language == "Tiếng Việt",
                $"{word} is in every dictionary, with the preferred one first");
        }
    });

    /// <summary>Installs the test dictionary for the tests of the windows.</summary>
    public static void WithServer(Action<OptionalDictionaries, DictionaryPackage> test) => InFolder(folder =>
    {
        using var dictionaries = new OptionalDictionaries(folder, [Package, Package with
        {
            Code = "vi", Language = "Tiếng Việt", MachineTranslated = true, Url = "https://example.test/vi.u8"
        }], new Server { Answer = () => Text(German) });
        test(dictionaries, Package);
    });

    private static void InFolder(Action<string> test)
    {
        var folder = Path.Combine(Path.GetTempPath(), "ChineseView-tests-" + Guid.NewGuid());
        try { test(folder); }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    private static HttpResponseMessage Text(string text) => new() { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(text)) };

    private sealed class Server : HttpMessageHandler
    {
        public Func<HttpResponseMessage> Answer { get; set; } = () => new HttpResponseMessage();
        public Func<Stream>? Body { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(Body is null ? Answer() : new HttpResponseMessage { Content = new StreamContent(Body()) });
    }

    /// <summary>A connection that stays open and never sends anything.</summary>
    private sealed class Stalled : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
    }
}
