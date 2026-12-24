using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using ChineseView.Localization;

/// <summary>Checks every file of the Languages folder, so a new language is covered without more code.</summary>
internal static class LanguageTests
{
    public static void TestFiles(Action<bool, string> check)
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "Languages");
        var languages = Directory.GetFiles(folder, "*.json").ToDictionary(
            path => Path.GetFileNameWithoutExtension(path),
            path => JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path))!);
        var english = languages["en"];
        check(languages.ContainsKey("es") && UiText.FindAvailable().Count == languages.Count, "Every language file can be chosen");
        foreach (var (code, texts) in languages)
        {
            var different = english.Keys.Except(texts.Keys).Concat(texts.Keys.Except(english.Keys)).ToArray();
            check(different.Length == 0, $"{code} has the same texts as English (different: {string.Join(", ", different)})");
            var wrong = english.Keys.Where(key => string.IsNullOrWhiteSpace(texts[key]) ||
                !FindPlaces(texts[key]).SetEquals(FindPlaces(english[key]))).ToArray();
            check(wrong.Length == 0, $"{code} keeps the values of each text (wrong: {string.Join(", ", wrong)})");
        }

        var used = FindSourceFiles().SelectMany(path => Regex.Matches(File.ReadAllText(path), "\"([a-z][A-Za-z]*(\\.[A-Za-z]+)+)\""))
            .Select(match => match.Groups[1].Value).ToHashSet();
        var unused = english.Keys.Where(key => !used.Contains(key)).ToArray();
        check(unused.Length == 0, $"Every text is used (unused: {string.Join(", ", unused)})");
        var missing = FindSourceFiles()
            .SelectMany(path => Regex.Matches(File.ReadAllText(path), "UiText\\.Get\\(\\s*\"([^\"]+)\""))
            .Select(match => match.Groups[1].Value).Where(key => !english.ContainsKey(key)).ToArray();
        check(missing.Length == 0, $"Every text exists (missing: {string.Join(", ", missing)})");
    }

    public static void TestChoice(Action<bool, string> check)
    {
        string Choose(string? code, string windows)
        {
            UiText.Use(code, CultureInfo.GetCultureInfo(windows));
            return UiText.Code;
        }

        check(Choose(null, "es-MX") == "es", "Spanish of any country uses the Spanish file");
        check(Choose(null, "en-GB") == "en", "English Windows uses English");
        check(Choose(null, "fi-FI") == "en", "A Windows language without a file uses English");
        check(Choose("en", "es-ES") == "en" && UiText.Get("common.settings") == "Settings", "The chosen language wins over Windows");
        check(Choose("xx", "es-ES") == "es", "A chosen language whose file is gone follows Windows");
        check(Choose("..\\es", "en-US") == "en", "Only the files of the folder can be chosen");
        check(UiText.Get("no.existe") == "no.existe", "An unknown text does not stop the application");
    }

    private static HashSet<string> FindPlaces(string text) =>
        Regex.Matches(text, "\\{\\w+\\}").Select(match => match.Value).ToHashSet();

    private static IEnumerable<string> FindSourceFiles([CallerFilePath] string thisFile = "")
    {
        var root = Path.GetDirectoryName(Path.GetDirectoryName(thisFile))!;
        string[] skipped = ["bin", "obj", "Tests"];
        return Directory.GetDirectories(root).Where(folder => !skipped.Contains(Path.GetFileName(folder)))
            .SelectMany(folder => Directory.GetFiles(folder, "*.cs", SearchOption.AllDirectories))
            .Concat(Directory.GetFiles(root, "*.cs"));
    }
}
