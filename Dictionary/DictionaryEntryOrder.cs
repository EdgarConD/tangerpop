using System.Text.RegularExpressions;
using ChineseView.Models;

namespace ChineseView.Dictionary;

/// <summary>
/// CC-CEDICT is sorted alphabetically, so surnames, proper names and cross
/// references often precede the everyday meaning of the same word. This puts
/// the everyday entries first and otherwise keeps the source order.
/// </summary>
public static partial class DictionaryEntryOrder
{
    // Characters whose everyday reading is not the first one alphabetically.
    private static readonly Dictionary<string, string> PreferredReadings =
        new(StringComparer.Ordinal)
        {
            ["行"] = "xing2",
            ["强"] = "qiang2",
            ["汤"] = "tang1",
            ["佛"] = "fo2"
        };

    public static IReadOnlyList<DictionaryEntry> Sort(IEnumerable<DictionaryEntry> entries) =>
        entries.OrderBy(GetRank).ToArray();

    private static int GetRank(DictionaryEntry entry)
    {
        if (entry.Definitions.All(definition =>
                definition.StartsWith("surname ", StringComparison.Ordinal)))
        {
            return 4;
        }

        if (entry.Definitions.Count > 0 && SecondaryDefinition().IsMatch(entry.Definitions[0]))
        {
            return 3;
        }

        if (PreferredReadings.TryGetValue(entry.Simplified, out var reading) &&
            string.Equals(entry.PinyinNumeric, reading, StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        // CC-CEDICT capitalizes the pinyin of proper names.
        return entry.PinyinNumeric.Length > 0 && char.IsUpper(entry.PinyinNumeric[0]) ? 2 : 1;
    }

    [GeneratedRegex(
        @"^((old|archaic|euphemistic|ancient|erroneous|Japanese|popular|nonstandard) )*(variant of|used in|see) |^\((dialect|archaic)\)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SecondaryDefinition();
}
