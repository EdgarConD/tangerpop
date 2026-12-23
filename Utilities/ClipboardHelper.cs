using System.Runtime.InteropServices;
using System.Windows;

namespace ChineseView.Utilities;

internal static class ClipboardHelper
{
    public static bool TrySetText(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;

        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                Clipboard.SetText(text);
                return true;
            }
            catch (Exception exception)
                when (exception is ExternalException or InvalidOperationException)
            {
                if (attempt == 2) return false;
                // Clipboard ownership commonly changes for a few milliseconds
                // when another app has just copied something.
                Thread.Sleep(18 * (attempt + 1));
            }
        }

        return false;
    }
}
