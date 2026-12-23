using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ChineseView.Settings;

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        AllowTrailingCommas = true,
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly object _syncRoot = new();

    public SettingsService(string? filePath = null)
    {
        FilePath = Path.GetFullPath(filePath ?? GetDefaultFilePath());
    }

    public string FilePath { get; }

    public string? LastError { get; private set; }

    public AppSettings Load()
    {
        lock (_syncRoot)
        {
            LastError = null;

            try
            {
                if (!File.Exists(FilePath))
                {
                    return AppSettings.CreateDefault();
                }

                var json = File.ReadAllText(FilePath, Encoding.UTF8);
                var settings = JsonSerializer.Deserialize<AppSettings>(json, SerializerOptions);
                return settings?.Normalize() ?? AppSettings.CreateDefault();
            }
            catch (Exception exception) when (IsRecoverable(exception))
            {
                LastError = exception.Message;
                return AppSettings.CreateDefault();
            }
        }
    }

    public bool Save(AppSettings settings) => TrySave(settings, out _);

    public bool TrySave(AppSettings settings, out string? error)
    {
        lock (_syncRoot)
        {
            LastError = null;
            error = null;
            string? temporaryPath = null;

            try
            {
                ArgumentNullException.ThrowIfNull(settings);

                var directory = Path.GetDirectoryName(FilePath)
                    ?? throw new IOException(UiText.Get("error.settings.folder"));

                Directory.CreateDirectory(directory);

                var normalizedSettings = settings.NormalizedClone();
                var json = JsonSerializer.Serialize(normalizedSettings, SerializerOptions);
                temporaryPath = Path.Combine(
                    directory,
                    $".{Path.GetFileName(FilePath)}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp");

                WriteDurably(temporaryPath, json);

                if (File.Exists(FilePath))
                {
                    File.Replace(temporaryPath, FilePath, null, true);
                }
                else
                {
                    File.Move(temporaryPath, FilePath);
                }

                temporaryPath = null;
                return true;
            }
            catch (Exception exception) when (IsRecoverable(exception))
            {
                LastError = exception.Message;
                error = exception.Message;
                return false;
            }
            finally
            {
                if (temporaryPath is not null)
                {
                    TryDeleteTemporaryFile(temporaryPath);
                }
            }
        }
    }

    private static string GetDefaultFilePath()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "ChineseView", "settings.json");
    }

    private static void WriteDurably(string path, string contents)
    {
        using var stream = new FileStream(
            path,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            4096,
            FileOptions.WriteThrough);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false), 4096, true);

        writer.Write(contents);
        writer.Flush();
        stream.Flush(true);
    }

    private static void TryDeleteTemporaryFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // A failed cleanup must not hide the original save result.
        }
    }

    private static bool IsRecoverable(Exception exception)
    {
        return exception is IOException
            or UnauthorizedAccessException
            or JsonException
            or NotSupportedException
            or ArgumentException;
    }
}
