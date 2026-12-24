using System.Windows.Input;

namespace ChineseView.Settings;

/// <summary>What the global shortcuts do. The names are written in the preferences and in the texts.</summary>
public enum HotKeyCommand
{
    Analyze,
    SelectImage,
    Search,
    Pronounce,
    Settings,
    Exit
}

/// <summary>Keys that work in any application.</summary>
public sealed record Shortcut(ModifierKeys Modifiers, Key Key)
{
    private const string Separator = " + ";
    private const ModifierKeys Accepted = ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift;

    public static IReadOnlyDictionary<HotKeyCommand, Shortcut> Defaults { get; } = new Dictionary<HotKeyCommand, Shortcut>
    {
        [HotKeyCommand.Analyze] = CreateDefault(Key.D),
        [HotKeyCommand.SelectImage] = CreateDefault(Key.O),
        [HotKeyCommand.Search] = CreateDefault(Key.E),
        [HotKeyCommand.Pronounce] = CreateDefault(Key.A),
        [HotKeyCommand.Settings] = CreateDefault(Key.S),
        [HotKeyCommand.Exit] = CreateDefault(Key.Q)
    };

    /// <summary>For the search, when the user already gave its keys to something else before it existed.</summary>
    public static IEnumerable<Shortcut> SearchAlternatives =>
        new[] { Key.F, Key.Y, Key.U, Key.H, Key.J, Key.K }.Select(CreateDefault);

    /// <summary>
    /// Whether other applications can spare it. With a single modifier, a letter would take away the copy or the
    /// save of all of them, so only the function keys accept it.
    /// </summary>
    public bool IsAllowed
    {
        get
        {
            if ((Modifiers & ~Accepted) != 0) return false;
            var modifiers = new[] { ModifierKeys.Control, ModifierKeys.Alt, ModifierKeys.Shift }.Count(key => Modifiers.HasFlag(key));
            return Key switch
            {
                Key.F4 when Modifiers == ModifierKeys.Alt => false,
                >= Key.F1 and <= Key.F12 => modifiers >= 1,
                >= Key.A and <= Key.Z or >= Key.D0 and <= Key.D9 => modifiers >= 2,
                _ => false
            };
        }
    }

    public static Shortcut? Parse(string? text)
    {
        var modifiers = ModifierKeys.None;
        Key? key = null;
        foreach (var part in (text ?? string.Empty).Split('+', StringSplitOptions.TrimEntries))
        {
            switch (part.ToUpperInvariant())
            {
                case "CTRL": modifiers |= ModifierKeys.Control; break;
                case "ALT": modifiers |= ModifierKeys.Alt; break;
                case "SHIFT": modifiers |= ModifierKeys.Shift; break;
                case [>= '0' and <= '9'] when key is null: key = Key.D0 + (part[0] - '0'); break;
                case [>= 'A' and <= 'Z'] or ['F', ..] when key is null && Enum.TryParse<Key>(part, ignoreCase: true, out var found): key = found; break;
                default: return null;
            }
        }

        return key is null || new Shortcut(modifiers, key.Value) is not { IsAllowed: true } shortcut ? null : shortcut;
    }

    public override string ToString()
    {
        var parts = new List<string>();
        if (Modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        parts.Add(Key is >= Key.D0 and <= Key.D9 ? $"{Key - Key.D0}" : $"{Key}");
        return string.Join(Separator, parts);
    }

    private static Shortcut CreateDefault(Key key) => new(ModifierKeys.Control | ModifierKeys.Shift, key);
}
