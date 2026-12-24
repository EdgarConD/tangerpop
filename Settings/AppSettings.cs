using System.Text.Json.Serialization;

namespace ChineseView.Settings;

public enum AppTheme
{
    Dark,
    Light,
    Classic
}

public enum PopupWidthMode
{
    Compact,
    Normal,
    Wide
}

public enum PinyinDisplayMode
{
    ToneMarks,
    ToneNumbers,
    Hidden
}

public enum HanziDisplayMode
{
    Simplified,
    Traditional,
    /// <summary>Both, with the simplified form first.</summary>
    Both,
    TraditionalFirst
}

public enum DifficultyColorMode
{
    None,
    HskLevel,
    Frequency,
    Tone
}

/// <summary>Which Chinese words of the screen are marked.</summary>
public enum LiveTextMarks
{
    All,
    Saved,
    SavedOrAboveLevel
}

public enum LexicalSelectionMode
{
    ContainingCharacter,
    StartingAtCharacter,
    CharacterOnly
}

public enum OcrQualityMode
{
    Fast,
    Balanced,
    Accurate
}

public sealed class AppSettings
{
    private HanziDisplayMode _hanziDisplay = HanziDisplayMode.Both;
    private bool _hanziDisplayWasSet;

    public const string DefaultAccentColor = "#FF9F68";
    private const string FormerAccentColor = "#37C4B5";
    public const string DefaultHanziFont = "Microsoft YaHei UI";

    /// <summary>Culture name of the interface language, or null to follow Windows.</summary>
    public string? Language { get; set; }

    /// <summary>Whether the first run already offered the languages and dictionaries.</summary>
    public bool SetupCompleted { get; set; }

    /// <summary>Shows the English definitions next to those of the downloaded dictionaries.</summary>
    public bool ShowEnglishToo { get; set; }

    public AppTheme Theme { get; set; } = AppTheme.Dark;

    public string AccentColor { get; set; } = DefaultAccentColor;

    public PopupWidthMode PopupWidth { get; set; } = PopupWidthMode.Normal;

    public double FontScale { get; set; } = 1.0;

    /// <summary>Font of the Chinese words in the popup.</summary>
    public string HanziFont { get; set; } = DefaultHanziFont;

    public double HanziFontSize { get; set; } = 36;

    /// <summary>Below this, the text behind the popup competes with its own text.</summary>
    public const double MinimumPopupOpacity = 0.94;

    public double PopupOpacity { get; set; } = 0.96;

    public int AutoHideSeconds { get; set; } = 3;

    public PinyinDisplayMode PinyinMode { get; set; } = PinyinDisplayMode.ToneMarks;

    /// <summary>Puts each syllable over its character, instead of below the word.</summary>
    public bool PinyinAboveHanzi { get; set; } = true;

    public HanziDisplayMode HanziDisplay
    {
        get => _hanziDisplay;
        set
        {
            _hanziDisplay = value;
            _hanziDisplayWasSet = true;
        }
    }

    [JsonPropertyName("showTraditional")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? LegacyShowTraditional { get; set; }

    public bool ShowHskLevel { get; set; } = true;

    public bool ShowFrequency { get; set; } = true;

    public DifficultyColorMode DifficultyColors { get; set; } = DifficultyColorMode.None;

    public bool AutoPronounce { get; set; }

    public bool EnableHoverLookup { get; set; }

    /// <summary>Below this, a cursor that only slows down would look up words.</summary>
    public const int MinimumHoverDelay = 200;

    public int HoverDelayMilliseconds { get; set; } = MinimumHoverDelay;

    public int SpeechRate { get; set; }

    public bool StartWithWindows { get; set; }

    public LexicalSelectionMode LexicalSelection { get; set; } =
        LexicalSelectionMode.ContainingCharacter;

    public bool EnableOcrFallback { get; set; } = true;

    /// <summary>Reads the screen while it is still and marks the Chinese text.</summary>
    public bool EnableLiveText { get; set; } = true;

    public LiveTextMarks Marks { get; set; }

    /// <summary>The highest HSK level that the user knows. Only the marks use it.</summary>
    public int HskLevel { get; set; } = 1;

    /// <summary>Nothing appears by itself while an application fills the screen.</summary>
    public bool GameMode { get; set; }

    /// <summary>Process names of the applications where nothing appears by itself.</summary>
    public List<string> ExcludedApplications { get; set; } = [];

    /// <summary>Remembers the words that are looked up, only on this computer.</summary>
    public bool KeepHistory { get; set; } = true;

    /// <summary>The last deck that words were sent to, or null for the suggested one.</summary>
    public string? AnkiDeck { get; set; }

    public bool EnableOcrSelectionOverlay { get; set; } = true;

    public OcrQualityMode OcrQuality { get; set; } = OcrQualityMode.Balanced;

    public string? SpeechVoiceName { get; set; }

    /// <summary>The shortcuts that are not the original ones, by the name of what they do.</summary>
    public Dictionary<string, string> Shortcuts { get; set; } = [];

    /// <summary>Esc and some numbers act on the popup while it is open.</summary>
    public bool PopupKeys { get; set; } = true;

    /// <summary>Whether the main form of a word is the traditional one.</summary>
    [JsonIgnore]
    public bool PrefersTraditional => HanziDisplay is HanziDisplayMode.Traditional or HanziDisplayMode.TraditionalFirst;

    [JsonIgnore]
    public bool ShowsBothScripts => HanziDisplay is HanziDisplayMode.Both or HanziDisplayMode.TraditionalFirst;

    [JsonIgnore]
    public double PopupWidthPixels => PopupWidth switch
    {
        PopupWidthMode.Compact => 340,
        PopupWidthMode.Wide => 540,
        _ => 420
    };

    /// <summary>The chosen font, with the default one for characters that it lacks.</summary>
    public System.Windows.Media.FontFamily CreateHanziFont() => new($"{HanziFont}, {DefaultHanziFont}");

    public static AppSettings CreateDefault() => new();

    public AppSettings Clone()
    {
        return new AppSettings
        {
            Language = Language,
            SetupCompleted = SetupCompleted,
            ShowEnglishToo = ShowEnglishToo,
            Theme = Theme,
            AccentColor = AccentColor,
            PopupWidth = PopupWidth,
            FontScale = FontScale,
            HanziFont = HanziFont,
            HanziFontSize = HanziFontSize,
            PopupOpacity = PopupOpacity,
            AutoHideSeconds = AutoHideSeconds,
            PinyinMode = PinyinMode,
            PinyinAboveHanzi = PinyinAboveHanzi,
            HanziDisplay = HanziDisplay,
            ShowHskLevel = ShowHskLevel,
            ShowFrequency = ShowFrequency,
            DifficultyColors = DifficultyColors,
            AutoPronounce = AutoPronounce,
            EnableHoverLookup = EnableHoverLookup,
            HoverDelayMilliseconds = HoverDelayMilliseconds,
            SpeechRate = SpeechRate,
            StartWithWindows = StartWithWindows,
            LexicalSelection = LexicalSelection,
            EnableOcrFallback = EnableOcrFallback,
            EnableLiveText = EnableLiveText,
            Marks = Marks,
            HskLevel = HskLevel,
            GameMode = GameMode,
            ExcludedApplications = [.. ExcludedApplications ?? []],
            KeepHistory = KeepHistory,
            AnkiDeck = AnkiDeck,
            EnableOcrSelectionOverlay = EnableOcrSelectionOverlay,
            OcrQuality = OcrQuality,
            SpeechVoiceName = SpeechVoiceName,
            PopupKeys = PopupKeys,
            Shortcuts = new Dictionary<string, string>(Shortcuts ?? [])
        };
    }

    /// <summary>The keys of everything that has a shortcut.</summary>
    public IReadOnlyDictionary<HotKeyCommand, Shortcut> GetShortcuts()
    {
        var shortcuts = Shortcut.Defaults.ToDictionary(
            original => original.Key,
            original => Shortcut.Parse(Shortcuts?.GetValueOrDefault(original.Key.ToString())) ?? original.Value);
        bool IsUsed(Shortcut shortcut) => shortcuts.Any(other => other.Key != HotKeyCommand.Search && other.Value == shortcut);
        if (IsUsed(shortcuts[HotKeyCommand.Search]))
            shortcuts[HotKeyCommand.Search] = Shortcut.SearchAlternatives.First(shortcut => !IsUsed(shortcut));
        return shortcuts;
    }

    public void SetShortcut(HotKeyCommand command, Shortcut shortcut)
    {
        if (shortcut == Shortcut.Defaults[command]) Shortcuts.Remove(command.ToString());
        else Shortcuts[command.ToString()] = shortcut.ToString();
    }

    public AppSettings NormalizedClone() => Clone().Normalize();

    public AppSettings Normalize()
    {
        if (!_hanziDisplayWasSet && LegacyShowTraditional is bool showTraditional)
        {
            _hanziDisplay = showTraditional
                ? HanziDisplayMode.Both
                : HanziDisplayMode.Simplified;
        }

        LegacyShowTraditional = null;
        _hanziDisplayWasSet = true;

        if (!Enum.IsDefined(Theme))
        {
            Theme = AppTheme.Dark;
        }

        if (!Enum.IsDefined(PopupWidth))
        {
            PopupWidth = PopupWidthMode.Normal;
        }

        if (!Enum.IsDefined(PinyinMode))
        {
            PinyinMode = PinyinDisplayMode.ToneMarks;
        }

        if (!Enum.IsDefined(HanziDisplay))
        {
            HanziDisplay = HanziDisplayMode.Both;
        }

        if (!Enum.IsDefined(DifficultyColors))
        {
            DifficultyColors = DifficultyColorMode.None;
        }

        if (!Enum.IsDefined(LexicalSelection))
        {
            LexicalSelection = LexicalSelectionMode.ContainingCharacter;
        }

        if (!Enum.IsDefined(Marks))
        {
            Marks = LiveTextMarks.All;
        }

        if (!Enum.IsDefined(OcrQuality))
        {
            OcrQuality = OcrQualityMode.Balanced;
        }

        AccentColor = TryNormalizeAccentColor(AccentColor, out var normalizedAccent)
            ? normalizedAccent
            : DefaultAccentColor;

        // Preferences always keep a color, also when nobody chose it.
        if (AccentColor == FormerAccentColor) AccentColor = DefaultAccentColor;

        FontScale = NormalizeFinite(FontScale, 1.0, 0.75, 1.75);
        HanziFont = string.IsNullOrWhiteSpace(HanziFont) ? DefaultHanziFont : HanziFont.Trim();
        HanziFontSize = NormalizeFinite(HanziFontSize, 36, 20, 72);
        PopupOpacity = NormalizeFinite(PopupOpacity, 0.96, MinimumPopupOpacity, 1.0);
        AutoHideSeconds = Math.Clamp(AutoHideSeconds, 0, 60);
        SpeechRate = Math.Clamp(SpeechRate, -5, 5);
        HskLevel = Math.Clamp(HskLevel, 1, 6);
        HoverDelayMilliseconds = Math.Clamp(HoverDelayMilliseconds, MinimumHoverDelay, 2000);
        ExcludedApplications = (ExcludedApplications ?? [])
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        Language = string.IsNullOrWhiteSpace(Language) ? null : Language.Trim();
        AnkiDeck = string.IsNullOrWhiteSpace(AnkiDeck) ? null : AnkiDeck.Trim();
        SpeechVoiceName = string.IsNullOrWhiteSpace(SpeechVoiceName)
            ? null
            : SpeechVoiceName.Trim();

        // The file can be edited by hand. Two actions with the same keys would leave one without them.
        var shortcuts = GetShortcuts();
        Shortcuts = [];
        if (shortcuts.Values.Distinct().Count() == shortcuts.Count)
        {
            foreach (var (command, shortcut) in shortcuts) SetShortcut(command, shortcut);
        }

        return this;
    }

    public static bool TryNormalizeAccentColor(string? value, out string normalized)
    {
        normalized = DefaultAccentColor;

        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var candidate = value.Trim();
        if (candidate.StartsWith('#'))
        {
            candidate = candidate[1..];
        }

        if (candidate.Length == 3 && candidate.All(Uri.IsHexDigit))
        {
            candidate = string.Concat(candidate.Select(character => new string(character, 2)));
        }

        if (candidate.Length != 6 || !candidate.All(Uri.IsHexDigit))
        {
            return false;
        }

        normalized = $"#{candidate.ToUpperInvariant()}";
        return true;
    }

    private static double NormalizeFinite(double value, double fallback, double minimum, double maximum)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            return fallback;
        }

        return Math.Clamp(value, minimum, maximum);
    }
}
