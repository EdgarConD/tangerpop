using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using ChineseView.Platform;
using Microsoft.Win32;

namespace ChineseView.Vocabulary;

public enum AnkiDelivery
{
    /// <summary>The add-on already put the words in the deck.</summary>
    Imported,
    /// <summary>Anki is showing its own import window.</summary>
    Opened,
    NotInstalled
}

/// <summary>Hands the words over to Anki in the simplest way that this computer allows.</summary>
public sealed class AnkiSender(AnkiConnect connection, Func<string, bool>? tryOpen = null)
{
    private readonly Func<string, bool> _tryOpen = tryOpen ?? TryOpen;

    public async Task<AnkiDelivery> SendAsync(string deck, IReadOnlyList<AnkiCard> cards)
    {
        var path = Path.Combine(AppPackage.SharedTempPath, $"{AppInfo.Name}-{Guid.NewGuid():N}.apkg");
        await Task.Run(() => AnkiPackage.Write(path, deck, cards)).ConfigureAwait(false);
        var imported = await connection.TryImportAsync(path).ConfigureAwait(false);
        // Anki reads the file later when it opens it by itself; Windows cleans this folder.
        if (!imported && _tryOpen(path)) return AnkiDelivery.Opened;
        File.Delete(path);
        if (imported) await MoveAsync(deck, cards).ConfigureAwait(false);
        return imported ? AnkiDelivery.Imported : AnkiDelivery.NotInstalled;
    }

    /// <summary>
    /// Importing leaves the cards that Anki already has where they were. Those that were given
    /// a deck here go to it, as long as they are still inside of the same parent.
    /// </summary>
    private async Task MoveAsync(string deck, IReadOnlyList<AnkiCard> cards)
    {
        foreach (var group in cards.Where(card => card.Deck is not null).GroupBy(card => card.GetDeck(deck)))
        {
            // A long search would be refused.
            foreach (var words in group.Chunk(100))
            {
                var search = string.Join(" OR ", words.Select(card =>
                    $"({Quote($"{AnkiPackage.WordField}:", card.Word)} {Quote($"{AnkiPackage.OtherScriptField}:", card.OtherScript)})"));
                await connection.TryMoveAsync(
                    $"{Quote("deck:", deck)} -{Quote("deck:", group.Key)} mid:{AnkiPackage.NoteTypeId} ({search})", group.Key).ConfigureAwait(false);
            }
        }
    }

    /// <summary>A term of the searches of Anki, with nothing that it would take as a wildcard.</summary>
    private static string Quote(string field, string value) =>
        $"\"{field}{Regex.Replace(value, "[\\\\\"*_]", "\\$0")}\"";

    private static bool TryOpen(string path)
    {
        // Without this, Windows would ask which program to use.
        using (var association = Registry.ClassesRoot.OpenSubKey(".apkg"))
        {
            if (association is null) return false;
        }

        try
        {
            using var process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            return true;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }
}
