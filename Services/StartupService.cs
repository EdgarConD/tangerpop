using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace ChineseView.Services;

public sealed record StartupStatus(bool Success, bool IsEnabled, string? Error = null);

public sealed record StartupChangeResult(bool Success, string? Error = null);

/// <summary>
/// Lee y modifica exclusivamente la entrada de ChineseView en el inicio del
/// usuario actual. Los fallos se devuelven como resultados y no se propagan.
/// </summary>
public sealed class StartupService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "ChineseView";

    public StartupStatus GetStatus()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            var command = key?.GetValue(ValueName) as string;
            return new StartupStatus(true, !string.IsNullOrWhiteSpace(command));
        }
        catch (Exception exception)
        {
            return new StartupStatus(
                false,
                false,
                UiText.Get("error.startup.read", exception.Message));
        }
    }

    public StartupChangeResult SetEnabled(bool isEnabled)
    {
        try
        {
            if (isEnabled)
            {
                var executablePath = ResolveExecutablePath();
                if (string.IsNullOrWhiteSpace(executablePath))
                {
                    return new StartupChangeResult(
                        false,
                        UiText.Get("error.startup.path"));
                }

                using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
                if (key is null)
                {
                    return new StartupChangeResult(
                        false,
                        UiText.Get("error.startup.denied"));
                }

                key.SetValue(ValueName, QuoteExecutable(executablePath), RegistryValueKind.String);
            }
            else
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
                key?.DeleteValue(ValueName, throwOnMissingValue: false);
            }

            return new StartupChangeResult(true);
        }
        catch (Exception exception)
        {
            return new StartupChangeResult(
                false,
                UiText.Get(isEnabled ? "error.startup.enable" : "error.startup.disable", exception.Message));
        }
    }

    private static string? ResolveExecutablePath()
    {
        if (!string.IsNullOrWhiteSpace(Environment.ProcessPath))
        {
            return Path.GetFullPath(Environment.ProcessPath);
        }

        using var process = Process.GetCurrentProcess();
        var mainModulePath = process.MainModule?.FileName;
        return string.IsNullOrWhiteSpace(mainModulePath)
            ? null
            : Path.GetFullPath(mainModulePath);
    }

    private static string QuoteExecutable(string executablePath)
    {
        var unquotedPath = executablePath.Trim().Trim('"');
        return $"\"{unquotedPath}\"";
    }

}
