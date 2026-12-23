using System.Collections.Concurrent;
using System.Diagnostics;
using ChineseView.Models;

namespace ChineseView.Platform;

/// <summary>An application with an open window. Its process name identifies it.</summary>
public sealed record OpenApplication(string Name, string Title);

/// <summary>Tells which application is where on the screen, so some of them can be left alone.</summary>
public static class ScreenApplications
{
    private const long NameLifetimeMilliseconds = 10_000;
    // Store applications live inside a window of this process.
    private const string StoreApplicationHost = "ApplicationFrameHost";
    private static readonly ConcurrentDictionary<uint, (string Name, long ReadAt)> Names = new();

    /// <summary>Whether the window at a point belongs to one of these applications. Our own windows never do.</summary>
    public static bool IsAnyAt(ScreenPoint point, IReadOnlyCollection<string> names)
    {
        if (names.Count == 0) return false;
        var window = NativeMethods.WindowFromPoint(new NativeMethods.NativePoint(point.X, point.Y));
        if (window == IntPtr.Zero) return false;
        // The content of a window can belong to another process, as in web views.
        var root = NativeMethods.GetAncestor(window, NativeMethods.RootWindow);
        return new[] { window, root }
            .Select(GetProcessId)
            .Distinct()
            .Where(process => process != Environment.ProcessId)
            .Any(process => names.Contains(GetName(process), StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Whether the user is in a game, a video or anything else that fills a monitor.</summary>
    public static bool IsFullScreenActive()
    {
        var window = NativeMethods.GetForegroundWindow();
        return window != IntPtr.Zero && GetProcessId(window) != Environment.ProcessId && IsFullScreen(window);
    }

    public static bool IsFullScreen(IntPtr window)
    {
        if (!NativeMethods.IsWindowVisible(window) || IsDesktop(window) ||
            !NativeMethods.GetWindowRect(window, out var bounds)) return false;
        // With a taskbar that hides itself, a maximized window also covers the monitor.
        const int maximizedWithTitle = NativeMethods.StyleMaximized | NativeMethods.StyleCaption;
        if ((NativeMethods.GetWindowLong(window, NativeMethods.WindowStyleIndex) & maximizedWithTitle) ==
            maximizedWithTitle) return false;
        var monitor = Services.ScreenCaptureService.GetMonitorBounds(new ScreenPoint(
            bounds.Left + (bounds.Right - bounds.Left) / 2, bounds.Top + (bounds.Bottom - bounds.Top) / 2));
        return bounds.Left <= monitor.X && bounds.Top <= monitor.Y &&
               bounds.Right >= monitor.Right && bounds.Bottom >= monitor.Bottom;
    }

    /// <summary>
    /// The taskbars that can be seen on a monitor, relative to it. Their clock changes every
    /// minute, or every second, and nobody reads Chinese there.
    /// </summary>
    public static IReadOnlyList<CaptureBounds> FindTaskbars(CaptureBounds monitor)
    {
        var result = new List<CaptureBounds>();
        foreach (var name in new[] { "Shell_TrayWnd", "Shell_SecondaryTrayWnd" })
        {
            var taskbar = IntPtr.Zero;
            while ((taskbar = NativeMethods.FindWindowEx(IntPtr.Zero, taskbar, name, null)) != IntPtr.Zero)
            {
                if (!NativeMethods.IsWindowVisible(taskbar) || !NativeMethods.GetWindowRect(taskbar, out var bounds)) continue;
                var center = new NativeMethods.NativePoint(
                    bounds.Left + (bounds.Right - bounds.Left) / 2, bounds.Top + (bounds.Bottom - bounds.Top) / 2);
                if (center.X < monitor.X || center.X >= monitor.Right || center.Y < monitor.Y || center.Y >= monitor.Bottom) continue;
                // A game or a video in full screen covers it, and has to be read there too.
                var visible = NativeMethods.GetAncestor(NativeMethods.WindowFromPoint(center), NativeMethods.RootWindow);
                if (visible != taskbar && GetProcessId(visible) != Environment.ProcessId) continue;
                result.Add(new CaptureBounds(
                    bounds.Left - monitor.X, bounds.Top - monitor.Y, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top));
            }
        }

        return result;
    }

    /// <summary>The applications that the user can see in the taskbar.</summary>
    public static IReadOnlyList<OpenApplication> FindOpen()
    {
        var result = new List<OpenApplication>();
        NativeMethods.EnumWindows((window, parameter) =>
        {
            if (!NativeMethods.IsWindowVisible(window) || IsDesktop(window) || IsCloaked(window) ||
                NativeMethods.GetWindow(window, NativeMethods.OwnerWindow) != IntPtr.Zero ||
                (NativeMethods.GetWindowLong(window, NativeMethods.ExtendedWindowStyleIndex) &
                 NativeMethods.ExtendedStyleToolWindow) != 0) return true;
            var title = GetText(window, NativeMethods.GetWindowText);
            var process = GetProcessId(window);
            if (title.Length == 0 || process == Environment.ProcessId) return true;
            var name = GetName(process);
            if (name == StoreApplicationHost) name = GetHostedName(window, process);
            if (name.Length > 0) result.Add(new OpenApplication(name, title));
            return true;
        }, IntPtr.Zero);
        return result
            .DistinctBy(application => application.Name, StringComparer.OrdinalIgnoreCase)
            .OrderBy(application => application.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    private static string GetHostedName(IntPtr window, uint host)
    {
        var name = string.Empty;
        NativeMethods.EnumChildWindows(window, (child, parameter) =>
        {
            var process = GetProcessId(child);
            if (process == host) return true;
            name = GetName(process);
            return false;
        }, IntPtr.Zero);
        return name;
    }

    private static uint GetProcessId(IntPtr window)
    {
        _ = NativeMethods.GetWindowThreadProcessId(window, out var process);
        return process;
    }

    private static string GetName(uint process)
    {
        var now = Environment.TickCount64;
        // Windows reuses the numbers of finished processes.
        if (Names.TryGetValue(process, out var known) && now - known.ReadAt < NameLifetimeMilliseconds) return known.Name;
        var name = string.Empty;
        try
        {
            using var running = Process.GetProcessById((int)process);
            name = running.ProcessName;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or
            System.ComponentModel.Win32Exception)
        {
            // It has just closed, or Windows does not let us see it.
        }

        Names[process] = (name, now);
        return name;
    }

    private static bool IsDesktop(IntPtr window) => GetText(window, NativeMethods.GetClassName) is "Progman" or "WorkerW";

    private static bool IsCloaked(IntPtr window) =>
        NativeMethods.DwmGetWindowAttribute(window, NativeMethods.WindowIsCloaked, out var cloaked, sizeof(int)) == 0 &&
        cloaked != 0;

    private static string GetText(IntPtr window, Func<IntPtr, char[], int, int> read)
    {
        var buffer = new char[256];
        return new string(buffer, 0, Math.Max(0, read(window, buffer, buffer.Length)));
    }
}
