using System.Windows.Media;

namespace ChineseView.Presentation;

internal static class ChineseFonts
{
    private const int CommonHanzi = 0x4E00;
    private const int SimplifiedHanzi = 0x6C49;
    private const int TraditionalHanzi = 0x6F22;

    /// <summary>
    /// Lists the installed fonts that can draw Chinese. It opens every font
    /// file, so call it away from the UI thread.
    /// </summary>
    public static IReadOnlyList<string> FindInstalled() => Fonts.SystemFontFamilies
        .Where(CanDrawChinese)
        .Select(family => family.Source)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .Order(StringComparer.CurrentCultureIgnoreCase)
        .ToArray();

    private static bool CanDrawChinese(FontFamily family)
    {
        try
        {
            return family.GetTypefaces().FirstOrDefault() is { } typeface &&
                typeface.TryGetGlyphTypeface(out var glyphs) &&
                glyphs.CharacterToGlyphMap.ContainsKey(CommonHanzi) &&
                (glyphs.CharacterToGlyphMap.ContainsKey(SimplifiedHanzi) ||
                 glyphs.CharacterToGlyphMap.ContainsKey(TraditionalHanzi));
        }
        catch (Exception)
        {
            // A damaged font file must not hide the rest of the list.
            return false;
        }
    }
}
