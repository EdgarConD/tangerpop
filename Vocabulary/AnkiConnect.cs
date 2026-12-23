using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace ChineseView.Vocabulary;

/// <summary>
/// Talks to Anki through its AnkiConnect add-on, if it is installed and Anki is open.
/// It only connects to this computer.
/// </summary>
public sealed class AnkiConnect(HttpMessageHandler? handler = null) : IDisposable
{
    private const string Address = "http://127.0.0.1:8765";
    private readonly HttpClient _client = new(handler ?? new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(30) };

    /// <summary>Returns nothing when Anki does not answer.</summary>
    public async Task<IReadOnlyList<string>?> FindDecksAsync()
    {
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            var decks = await InvokeAsync("deckNames", null, limit.Token);
            return decks.EnumerateArray().Select(deck => deck.GetString()!).Order(StringComparer.CurrentCulture).ToArray();
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            return null;
        }
    }

    public async Task<bool> TryImportAsync(string packagePath)
    {
        try
        {
            return (await InvokeAsync("importPackage", new { path = packagePath }, default)).ValueKind == JsonValueKind.True;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            return false;
        }
    }

    /// <summary>Moves the cards that a search finds. The deck is created if it is missing.</summary>
    public async Task<bool> TryMoveAsync(string search, string deck)
    {
        try
        {
            var cards = (await InvokeAsync("findCards", new { query = search }, default)).EnumerateArray().Select(card => card.GetInt64()).ToArray();
            if (cards.Length > 0) await InvokeAsync("changeDeck", new { cards, deck }, default);
            return true;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            return false;
        }
    }

    private async Task<JsonElement> InvokeAsync(string action, object? parameters, CancellationToken cancellation)
    {
        // Old versions of the add-on need to know the length beforehand.
        using var content = new StringContent(
            JsonSerializer.Serialize(new { action, version = 6, @params = parameters ?? new { } }),
            Encoding.UTF8, "application/json");
        using var response = await _client.PostAsync(Address, content, cancellation).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var answer = await response.Content.ReadFromJsonAsync<JsonElement>(cancellation).ConfigureAwait(false);
        return answer.GetProperty("error").ValueKind == JsonValueKind.Null
            ? answer.GetProperty("result")
            : throw new InvalidOperationException(answer.GetProperty("error").ToString());
    }

    /// <summary>Another program may be using the port, so any answer is possible.</summary>
    private static bool IsExpected(Exception exception) => exception is HttpRequestException
        or OperationCanceledException or JsonException or InvalidOperationException or KeyNotFoundException;

    public void Dispose() => _client.Dispose();
}
