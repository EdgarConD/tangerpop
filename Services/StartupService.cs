using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using ChineseView.Platform;
using Microsoft.Win32;
using Windows.ApplicationModel;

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
    /// <summary>The same as in the manifest of the package, where Windows ignores the registry.</summary>
    private const string TaskId = "ChineseView";

    /// <summary>
    /// The session of the user just started, so Windows opened the application, not the user. A shortcut
    /// and the start of Windows run the same file, and in the package they cannot have different arguments.
    /// </summary>
    public static bool IsWindowsStarting()
    {
        using var current = Process.GetCurrentProcess();
        var desktops = Process.GetProcessesByName("explorer");
        try
        {
            return desktops.Where(desktop => desktop.SessionId == current.SessionId).Select(desktop => desktop.StartTime)
                .DefaultIfEmpty(DateTime.MinValue).Min() > DateTime.Now.AddMinutes(-3);
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            return false;
        }
        finally
        {
            foreach (var desktop in desktops) desktop.Dispose();
        }
    }

    public StartupStatus GetStatus()
    {
        try
        {
            if (AppPackage.FamilyName is not null)
            {
                return new StartupStatus(true, IsOn(ReadTask().State));
            }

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
            if (AppPackage.FamilyName is not null)
            {
                return SetTaskEnabled(isEnabled);
            }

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

    private static StartupChangeResult SetTaskEnabled(bool isEnabled)
    {
        var task = ReadTask();
        if (!isEnabled)
        {
            task.Disable();
            return new StartupChangeResult(true);
        }

        // Windows does not let a program turn it on again after the person turns it off in its settings.
        var state = Task.Run(async () => await task.RequestEnableAsync()).GetAwaiter().GetResult();
        return IsOn(state)
            ? new StartupChangeResult(true)
            : new StartupChangeResult(false, UiText.Get("error.startup.blocked"));
    }

    private static StartupTask ReadTask() =>
        Task.Run(async () => await StartupTask.GetAsync(TaskId)).GetAwaiter().GetResult();

    private static bool IsOn(StartupTaskState state) =>
        state is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy;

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
