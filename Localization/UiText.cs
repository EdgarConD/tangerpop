using System.Globalization;
using System.IO;
using System.Text.Json;
using ChineseView.Settings;

namespace ChineseView.Localization;

/// <summary>A language of the interface: the name of its file, the name shown to choose it and its greeting.</summary>
public sealed record UiLanguage(string Code, string Name, string Hello);

/// <summary>
/// The texts of the interface. Each language is one file in the Languages folder,
/// named after its culture, so adding a language does not need any code.
/// </summary>
public static class UiText
{
    private const string FallbackCode = "en";
    private const string NameKey = "language.name";
    private static readonly JsonSerializerOptions FileOptions = new()
    {
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip
    };
    private static readonly Dictionary<string, string> Fallback = Load(FallbackCode) ?? [];
    private static volatile Dictionary<string, string> _texts = Fallback;
    private static volatile IReadOnlyDictionary<HotKeyCommand, Shortcut> _shortcuts = Shortcut.Defaults;

    /// <summary>The language in use.</summary>
    public static string Code { get; private set; } = FallbackCode;

    private static string Folder => Path.Combine(AppContext.BaseDirectory, "Languages");

    /// <summary>The languages with a readable file, by name.</summary>
    public static IReadOnlyList<UiLanguage> FindAvailable() => FindCodes()
        .Select(code => (Code: code, Texts: Load(code)))
        .Where(language => language.Texts is not null)
        .Select(language => new UiLanguage(
            language.Code,
            language.Texts!.GetValueOrDefault(NameKey, language.Code),
            language.Texts!.GetValueOrDefault("setup.hello", "Hello")))
        .OrderBy(language => language.Name, StringComparer.CurrentCultureIgnoreCase)
        .ToArray();

    /// <summary>Changes the language. Without one, or if its file is missing, follows Windows and then English.</summary>
    /// <param name="windows">The language of Windows, unless another one is given.</param>
    public static void Use(string? code, CultureInfo? windows = null)
    {
        var available = FindCodes();
        var candidates = new List<string?> { code };
        // "es-MX" also accepts "es".
        for (var culture = windows ?? CultureInfo.CurrentUICulture; culture.Name.Length > 0; culture = culture.Parent) candidates.Add(culture.Name);
        foreach (var candidate in candidates)
        {
            var found = available.FirstOrDefault(name => string.Equals(name, candidate, StringComparison.OrdinalIgnoreCase));
            if (found is null || Load(found) is not { } texts) continue;
            (_texts, Code) = (texts, found);
            return;
        }

        (_texts, Code) = (Fallback, FallbackCode);
    }

    /// <summary>The keys that the texts mention, as in "{Analyze}".</summary>
    public static void UseShortcuts(IReadOnlyDictionary<HotKeyCommand, Shortcut> shortcuts) => _shortcuts = shortcuts;

    /// <summary>A text missing from the language appears in English.</summary>
    public static string Get(string key, params object?[] values)
    {
        if (!_texts.TryGetValue(key, out var text) && !Fallback.TryGetValue(key, out text)) return key;
        if (text.Contains('{'))
        {
            foreach (var (command, shortcut) in _shortcuts) text = text.Replace($"{{{command}}}", shortcut.ToString());
        }

        if (values.Length == 0) return text;
        try
        {
            return string.Format(CultureInfo.CurrentCulture, text, values);
        }
        catch (FormatException)
        {
            // A mistake in a translation must not stop the application.
            return text;
        }
    }

    private static string[] FindCodes()
    {
        try
        {
            return Directory.GetFiles(Folder, "*.json").Select(path => Path.GetFileNameWithoutExtension(path)).ToArray();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static Dictionary<string, string>? Load(string code)
    {
        try
        {
            // The name is in one place, so that changing it does not touch the translations.
            return JsonSerializer.Deserialize<Dictionary<string, string>>(
                File.ReadAllText(Path.Combine(Folder, code + ".json")).Replace("{app}", AppInfo.Name), FileOptions);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }
}
