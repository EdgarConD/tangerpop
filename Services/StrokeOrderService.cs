using System.IO;
using System.IO.Compression;
using System.Text.Json;

namespace ChineseView.Services;

public sealed record StrokePoint(double X, double Y);

public sealed record StrokeOrderData(
    string Character,
    IReadOnlyList<string> Strokes,
    IReadOnlyList<IReadOnlyList<StrokePoint>> Medians);

public sealed class StrokeOrderService
{
    private readonly string _dataPath;
    private readonly Dictionary<string, StrokeOrderData?> _cache =
        new(StringComparer.Ordinal);
    private readonly object _syncRoot = new();
    private readonly SemaphoreSlim _scanLock = new(1, 1);

    public StrokeOrderService(string dataPath)
    {
        _dataPath = Path.GetFullPath(dataPath);
    }

    public bool IsAvailable => File.Exists(_dataPath);

    public static StrokeOrderService LoadFromAppDirectory()
    {
        return new StrokeOrderService(Path.Combine(
            AppContext.BaseDirectory,
            "Data",
            "stroke_graphics.jsonl.gz"));
    }

    public async Task<StrokeOrderData?> FindAsync(
        string character,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(character);

        lock (_syncRoot)
        {
            if (_cache.TryGetValue(character, out var cached))
            {
                return cached;
            }
        }

        await _scanLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_syncRoot)
            {
                if (_cache.TryGetValue(character, out var cached))
                {
                    return cached;
                }
            }

            return await Task.Run(
                () => FindAndCache(character, cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _scanLock.Release();
        }
    }

    /// <summary>
    /// Loads several characters with one pass through the compressed dataset.
    /// Only requested characters are retained, keeping memory usage bounded by
    /// the words that the user actually opens.
    /// </summary>
    public async Task PreloadAsync(
        IEnumerable<string> characters,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(characters);
        var requested = characters
            .Where(character => !string.IsNullOrWhiteSpace(character))
            .Distinct(StringComparer.Ordinal)
            .ToHashSet(StringComparer.Ordinal);
        if (requested.Count == 0)
        {
            return;
        }

        await _scanLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_syncRoot)
            {
                requested.RemoveWhere(character => _cache.ContainsKey(character));
            }

            if (requested.Count == 0)
            {
                return;
            }

            await Task.Run(
                () => FindAndCacheMany(requested, cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _scanLock.Release();
        }
    }

    private StrokeOrderData? FindAndCache(
        string character,
        CancellationToken cancellationToken)
    {
        FindAndCacheMany(
            new HashSet<string>(StringComparer.Ordinal) { character },
            cancellationToken);

        lock (_syncRoot)
        {
            return _cache.GetValueOrDefault(character);
        }
    }

    private void FindAndCacheMany(
        HashSet<string> requested,
        CancellationToken cancellationToken)
    {
        var found = new Dictionary<string, StrokeOrderData>(StringComparer.Ordinal);
        if (File.Exists(_dataPath))
        {
            using var file = File.OpenRead(_dataPath);
            using var gzip = new GZipStream(file, CompressionMode.Decompress);
            using var reader = new StreamReader(gzip);

            while (reader.ReadLine() is { } line)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var document = JsonDocument.Parse(line);
                var root = document.RootElement;
                if (!root.TryGetProperty("character", out var characterElement))
                {
                    continue;
                }

                var character = characterElement.GetString();
                if (string.IsNullOrEmpty(character) || !requested.Contains(character))
                {
                    continue;
                }

                var strokes = root.TryGetProperty("strokes", out var strokesElement)
                    ? strokesElement
                    .EnumerateArray()
                    .Select(element => element.GetString() ?? string.Empty)
                    .Where(value => value.Length > 0)
                    .ToArray()
                    : [];
                var medians = new List<IReadOnlyList<StrokePoint>>();
                if (root.TryGetProperty("medians", out var mediansElement))
                {
                    foreach (var medianElement in mediansElement.EnumerateArray())
                    {
                        var points = medianElement.EnumerateArray()
                            .Select(point =>
                            {
                                var coordinates = point.EnumerateArray().ToArray();
                                return coordinates.Length >= 2
                                    ? new StrokePoint(
                                    coordinates[0].GetDouble(),
                                    coordinates[1].GetDouble())
                                    : null;
                            })
                            .OfType<StrokePoint>()
                            .ToArray();
                        medians.Add(points);
                    }
                }

                found[character] = new StrokeOrderData(character, strokes, medians);
                requested.Remove(character);
                if (requested.Count == 0)
                {
                    break;
                }
            }
        }

        lock (_syncRoot)
        {
            foreach (var pair in found)
            {
                _cache[pair.Key] = pair.Value;
            }

            foreach (var missing in requested)
            {
                _cache[missing] = null;
            }
        }
    }
}
