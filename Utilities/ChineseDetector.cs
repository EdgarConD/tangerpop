using System.Text;

namespace ChineseView.Utilities;

public static class ChineseDetector
{
    public static bool ContainsHan(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        foreach (var rune in text.EnumerateRunes())
        {
            if (IsHan(rune))
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsHan(Rune rune)
    {
        var value = rune.Value;

        return value is >= 0x3400 and <= 0x4DBF
            or >= 0x4E00 and <= 0x9FFF
            or >= 0xF900 and <= 0xFAFF
            or >= 0x20000 and <= 0x2FA1F
            or >= 0x30000 and <= 0x323AF;
    }
}
