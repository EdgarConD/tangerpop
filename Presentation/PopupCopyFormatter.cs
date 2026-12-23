using System.Text;
using ChineseView.Dictionary;
using ChineseView.Language;
using ChineseView.Models;
using ChineseView.Settings;

namespace ChineseView.Presentation;

internal static class PopupCopyFormatter
{
    public static string Format(
        WordMatch match, IReadOnlyList<WordReading> readings, AppSettings settings, bool includeDefinitions)
    {
        var entry = match.Entry;
        var primary = settings.PrefersTraditional
            ? entry.Traditional
            : entry.Simplified;
        if (!includeDefinitions)
        {
            return primary;
        }

        var text = new StringBuilder(primary);
        if (settings.ShowsBothScripts &&
            !string.Equals(entry.Simplified, entry.Traditional, StringComparison.Ordinal))
        {
            text.Append(" · ").Append(settings.PrefersTraditional ? entry.Simplified : entry.Traditional);
        }

        foreach (var reading in readings)
        {
            if (settings.PinyinMode != PinyinDisplayMode.Hidden)
            {
                text.AppendLine().Append(settings.PinyinMode == PinyinDisplayMode.ToneNumbers
                    ? reading.Pinyin
                    : PinyinFormatter.Format(reading.Pinyin));
            }

            foreach (var definition in reading.Meanings.SelectMany(meanings => meanings.Entries)
                         .SelectMany(candidate => candidate.Definitions)
                         .Where(definition => !string.IsNullOrWhiteSpace(definition))
                         .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                text.AppendLine().Append("• ").Append(definition);
            }
        }

        return text.ToString();
    }
}
