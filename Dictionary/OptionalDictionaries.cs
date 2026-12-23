using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using ChineseView.Models;
using Microsoft.Data.Sqlite;

namespace ChineseView.Dictionary;

/// <summary>A dictionary that can be downloaded: one item of Data/dictionaries.json.</summary>
/// <param name="Sha256">Missing when the source has no address for a fixed version.</param>
/// <param name="SourceBytes">Size of the text once decompressed.</param>
/// <param name="DiskBytes">Approximate size of the database made from it.</param>
/// <param name="ExamplesMark">What precedes the examples written inside a definition. They are left out.</param>
public sealed record DictionaryPackage(
    string Code,
    string Language,
    string Name,
    string License,
    string Url,
    int Entries,
    long DownloadBytes,
    long SourceBytes,
    long DiskBytes,
    string? Sha256 = null,
    string? ExamplesMark = null,
    bool MachineTranslated = false);

/// <summary>
/// The dictionaries in other languages, each one in its own database. An installed
/// dictionary is a file in the folder; there is no other record of it.
/// Its members are used from the interface thread.
/// </summary>
public sealed class OptionalDictionaries : IDisposable
{
    private static readonly TimeSpan NetworkTimeout = TimeSpan.FromSeconds(30);
    private readonly string _folder;
    private readonly HttpClient _client;
    private readonly Dictionary<string, SqliteChineseDictionary> _open = [];
    private readonly Dictionary<string, Download> _downloads = [];
    private readonly Dictionary<string, string> _errors = [];

    /// <summary>Raised when a dictionary is installed or deleted, and while it is downloaded.</summary>
    public event Action? Changed;

    public OptionalDictionaries(
        string? folder = null,
        IReadOnlyList<DictionaryPackage>? catalog = null,
        HttpMessageHandler? handler = null)
    {
        _folder = folder ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ChineseView", "dictionaries");
        _client = new HttpClient(handler ?? new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All })
        {
            Timeout = NetworkTimeout
        };
        Catalog = catalog ?? LoadCatalog();
        DeleteLeftovers();
        foreach (var package in Catalog) TryOpen(package);
    }

    public IReadOnlyList<DictionaryPackage> Catalog { get; }

    public bool IsInstalled(DictionaryPackage package) => _open.ContainsKey(package.Code);

    /// <summary>From 0 to 1, or null when it is not being downloaded.</summary>
    public double? GetProgress(DictionaryPackage package) =>
        _downloads.TryGetValue(package.Code, out var download) ? download.Progress : null;

    /// <summary>Why the last download or deletion failed.</summary>
    public string? GetError(DictionaryPackage package) => _errors.GetValueOrDefault(package.Code);

    public long GetDiskBytes(DictionaryPackage package)
    {
        var file = new FileInfo(GetPath(package));
        return file.Exists ? file.Length : 0;
    }

    /// <summary>Adds the meanings of the installed dictionaries to the entries of a word in CC-CEDICT.</summary>
    /// <param name="preferredCode">The language to show first.</param>
    public IReadOnlyList<WordReading> Read(
        IReadOnlyList<DictionaryEntry> english,
        bool showEnglish,
        string preferredCode)
    {
        if (_open.Count == 0 || english.Count == 0) return WordReadings.Merge(english, [], showEnglish);
        var traditional = english.Select(entry => entry.Traditional).ToHashSet(StringComparer.Ordinal);
        var translations = Catalog
            .Where(IsInstalled)
            .OrderBy(package => package.Code == preferredCode ? 0 : 1)
            .Select(package =>
            {
                var found = _open[package.Code].Find(english[0].Simplified);
                // One simplified word can stand for several traditional ones.
                var same = found.Where(entry => traditional.Contains(entry.Traditional)).ToArray();
                return new WordMeanings(package.Language, same.Length > 0 ? same : found);
            });
        return WordReadings.Merge(english, translations, showEnglish);
    }

    /// <summary>Downloads, checks and imports a dictionary. Tells whether it is ready.</summary>
    public async Task<bool> InstallAsync(DictionaryPackage package)
    {
        if (IsInstalled(package)) return true;
        if (_downloads.ContainsKey(package.Code)) return false;
        using var cancellation = new CancellationTokenSource();
        var download = _downloads[package.Code] = new Download(cancellation);
        _errors.Remove(package.Code);
        Changed?.Invoke();
        var progress = new Progress<double>(value =>
        {
            download.Progress = value;
            if (_downloads.ContainsKey(package.Code)) Changed?.Invoke();
        });
        var temporary = Path.Combine(_folder, $"{package.Code}.{Guid.NewGuid():N}.tmp");
        try
        {
            await Task.Run(async () =>
            {
                Directory.CreateDirectory(_folder);
                var source = temporary + ".txt.tmp";
                try
                {
                    await DownloadAsync(package, source, progress, cancellation.Token);
                    Import(package, source, temporary);
                }
                finally { File.Delete(source); }
            });
            cancellation.Token.ThrowIfCancellationRequested();
            File.Move(temporary, GetPath(package), overwrite: true);
            if (!TryOpen(package)) throw new InvalidDataException();
            return true;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception exception)
        {
            _errors[package.Code] = exception switch
            {
                HttpRequestException or HttpIOException or OperationCanceledException =>
                    UiText.Get("error.download.network"),
                InvalidDataException => UiText.Get("error.download.content"),
                _ => UiText.Get("error.download.save", exception.Message)
            };
            return false;
        }
        finally
        {
            TryDelete(temporary);
            _downloads.Remove(package.Code);
            Changed?.Invoke();
        }
    }

    public void Cancel(DictionaryPackage package)
    {
        if (_downloads.TryGetValue(package.Code, out var download)) download.Cancellation.Cancel();
    }

    public void Delete(DictionaryPackage package)
    {
        if (_open.Remove(package.Code, out var dictionary)) dictionary.Dispose();
        _errors.Remove(package.Code);
        try
        {
            File.Delete(GetPath(package));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _errors[package.Code] = UiText.Get("error.download.save", exception.Message);
            TryOpen(package);
        }

        Changed?.Invoke();
    }

    public void Dispose()
    {
        foreach (var download in _downloads.Values) download.Cancellation.Cancel();
        foreach (var dictionary in _open.Values) dictionary.Dispose();
        _open.Clear();
        _client.Dispose();
    }

    private async Task DownloadAsync(
        DictionaryPackage package,
        string path,
        IProgress<double> progress,
        CancellationToken cancellationToken)
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var response = await _client.GetAsync(
            package.Url, HttpCompletionOption.ResponseHeadersRead, idle.Token);
        response.EnsureSuccessStatusCode();
        await using var input = await response.Content.ReadAsStreamAsync(idle.Token);
        await using var output = File.Create(path);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        var total = 0L;
        var reported = 0;
        while (true)
        {
            idle.CancelAfter(NetworkTimeout);
            var count = await input.ReadAsync(buffer, idle.Token);
            if (count == 0) break;
            total += count;
            // A newer version can grow, but not without limit.
            if (total > package.SourceBytes * 2) throw new InvalidDataException();
            hash.AppendData(buffer, 0, count);
            await output.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
            var percentage = (int)Math.Min(100, total * 100 / package.SourceBytes);
            if (percentage <= reported) continue;
            progress.Report((reported = percentage) / 100d);
        }

        if (package.Sha256 is not null &&
            !string.Equals(Convert.ToHexString(hash.GetHashAndReset()), package.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException();
        }

        progress.Report(1);
    }

    private static void Import(DictionaryPackage package, string source, string databasePath)
    {
        var imported = DictionaryDatabaseInitializer.Build(source, databasePath, new DictionarySource(
            package.Name, package.License, SearchDefinitions: false, package.ExamplesMark));
        // Without a fixed version, this tells a dictionary from an error page or half a file.
        if (imported.EntryCount < package.Entries * 0.9) throw new InvalidDataException();
    }

    private bool TryOpen(DictionaryPackage package)
    {
        try
        {
            if (!File.Exists(GetPath(package))) return false;
            _open[package.Code] = new SqliteChineseDictionary(GetPath(package));
            return true;
        }
        catch (Exception exception) when (exception is SqliteException or IOException or InvalidDataException)
        {
            // It can be downloaded again over the damaged file.
            return false;
        }
    }

    private string GetPath(DictionaryPackage package) => Path.Combine(_folder, package.Code + ".sqlite3");

    /// <summary>Removes what a download left when the application was closed.</summary>
    private void DeleteLeftovers()
    {
        if (!Directory.Exists(_folder)) return;
        foreach (var path in Directory.GetFiles(_folder, "*.tmp")) TryDelete(path);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // It is tried again the next time the application starts.
        }
    }

    private static IReadOnlyList<DictionaryPackage> LoadCatalog()
    {
        try
        {
            return JsonSerializer.Deserialize<DictionaryPackage[]>(
                File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Data", "dictionaries.json")),
                JsonSerializerOptions.Web) ?? [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            // The application works with CC-CEDICT alone.
            return [];
        }
    }

    private sealed class Download(CancellationTokenSource cancellation)
    {
        public CancellationTokenSource Cancellation { get; } = cancellation;
        public double Progress { get; set; }
    }
}
