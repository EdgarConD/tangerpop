using ChineseView.Models;

namespace ChineseView.Platform;

/// <summary>Finds what this application shows on a monitor, so it never reads itself.</summary>
internal static class OwnWindows
{
    /// <summary>Bounds relative to the monitor, without the windows that captures already leave out.</summary>
    public static IReadOnlyList<CaptureBounds> GetVisibleBounds(CaptureBounds monitor)
    {
        var result = new List<CaptureBounds>();
        NativeMethods.EnumWindows((handle, parameter) =>
        {
            _ = NativeMethods.GetWindowThreadProcessId(handle, out var processId);
            if (processId == Environment.ProcessId &&
                NativeMethods.IsWindowVisible(handle) &&
                !(NativeMethods.GetWindowDisplayAffinity(handle, out var affinity) &&
                  affinity == NativeMethods.ExcludeFromCapture) &&
                NativeMethods.GetWindowRect(handle, out var bounds))
            {
                result.Add(new CaptureBounds(
                    bounds.Left - monitor.X, bounds.Top - monitor.Y,
                    bounds.Right - bounds.Left, bounds.Bottom - bounds.Top));
            }

            return true;
        }, IntPtr.Zero);
        return result;
    }
}
