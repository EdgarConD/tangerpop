using System.Globalization;
using System.Text;

namespace ChineseView.Utilities;

public static class TextCharacterValidator
{
    public static bool IsUsable(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) ||
            string.Equals(text.Trim(), "[OBJ]", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        foreach (var rune in text.EnumerateRunes())
        {
            return IsUsable(rune);
        }

        return false;
    }

    public static bool IsUsable(Rune rune)
    {
        // UI Automation uses U+FFFC for embedded images, videos and other
        // objects. U+FFFD represents undecodable text. Neither identifies a
        // real character under the cursor, so both must trigger OCR fallback.
        if (rune.Value is 0xFFFC or 0xFFFD || Rune.IsWhiteSpace(rune))
        {
            return false;
        }

        return Rune.GetUnicodeCategory(rune) is not (
            UnicodeCategory.Control or
            UnicodeCategory.Format or
            UnicodeCategory.Surrogate or
            UnicodeCategory.PrivateUse or
            UnicodeCategory.OtherNotAssigned);
    }
}
