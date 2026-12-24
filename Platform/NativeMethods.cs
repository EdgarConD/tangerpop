using System.Runtime.InteropServices;

namespace ChineseView.Platform;

internal static class NativeMethods
{
    internal const uint WmHotKey = 0x0312;

    internal const uint ModAlt = 0x0001;
    internal const uint ModShift = 0x0004;
    internal const uint ModControl = 0x0002;
    internal const uint ModNoRepeat = 0x4000;

    private const int TitleBarColor = 35;
    private const int TitleTextColor = 36;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    /// <summary>Windows 10 ignores it and keeps its own colors.</summary>
    internal static void SetTitleBarColors(IntPtr window, (byte R, byte G, byte B) background, (byte R, byte G, byte B) text)
    {
        foreach (var (attribute, color) in new[] { (TitleBarColor, background), (TitleTextColor, text) })
        {
            var value = color.R | color.G << 8 | color.B << 16;
            _ = DwmSetWindowAttribute(window, attribute, ref value, sizeof(int));
        }
    }

    internal const uint SourceCopy = 0x00CC0020;

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern IntPtr GetDC(IntPtr window);

    [DllImport("user32.dll")]
    internal static extern int ReleaseDC(IntPtr window, IntPtr context);

    [DllImport("gdi32.dll", SetLastError = true)]
    internal static extern IntPtr CreateCompatibleDC(IntPtr context);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool DeleteDC(IntPtr context);

    [DllImport("gdi32.dll", SetLastError = true)]
    internal static extern IntPtr CreateDIBSection(
        IntPtr context, ref BitmapHeader header, uint usage, out IntPtr pixels, IntPtr section, uint offset);

    [DllImport("gdi32.dll")]
    internal static extern IntPtr SelectObject(IntPtr context, IntPtr handle);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool DeleteObject(IntPtr handle);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool BitBlt(
        IntPtr target, int x, int y, int width, int height, IntPtr source, int sourceX, int sourceY, uint operation);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GdiFlush();

    [DllImport("user32.dll")]
    internal static extern short GetAsyncKeyState(int virtualKey);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetLastInputInfo(ref LastInputInformation information);

    /// <summary>Milliseconds since the mouse or the keyboard were last used.</summary>
    internal static long GetIdleTime()
    {
        var information = new LastInputInformation { Size = (uint)Marshal.SizeOf<LastInputInformation>() };
        return GetLastInputInfo(ref information) ? unchecked((uint)Environment.TickCount - information.Time) : 0;
    }

    internal const int ExtendedWindowStyleIndex = -20;
    internal const int ExtendedStyleTransparent = 0x00000020;
    internal const int ExtendedStyleToolWindow = 0x00000080;
    internal const int ExtendedStyleNoActivate = 0x08000000;

    internal const uint DefaultToNearestMonitor = 0x00000002;
    internal const uint RootWindow = 2;
    internal const uint DoNotResizeWindow = 0x0001;
    internal const uint DoNotChangeZOrder = 0x0004;
    internal const uint DoNotActivateWindow = 0x0010;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetPhysicalCursorPos(out NativePoint point);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetWindowRect(
        IntPtr windowHandle,
        out NativeRectangle rectangle);

    [DllImport("user32.dll")]
    internal static extern IntPtr WindowFromPoint(NativePoint point);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetForegroundWindow(IntPtr windowHandle);

    [DllImport("user32.dll", EntryPoint = "FindWindowExW", CharSet = CharSet.Unicode)]
    internal static extern IntPtr FindWindowEx(IntPtr parent, IntPtr previous, string className, string? title);

    [DllImport("user32.dll")]
    internal static extern IntPtr GetAncestor(IntPtr windowHandle, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern uint GetWindowThreadProcessId(
        IntPtr windowHandle,
        out uint processId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool RegisterHotKey(
        IntPtr windowHandle,
        int id,
        uint modifiers,
        uint virtualKey);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool UnregisterHotKey(IntPtr windowHandle, int id);

    /// <summary>
    /// Whether the keyboard in use writes something with Ctrl, Alt and a key. It is the same as AltGr, which writes
    /// signs as common as @ in many languages.
    /// </summary>
    internal static bool WritesWithControlAlt(uint virtualKey, bool shift)
    {
        const int Shift = 0x10, Control = 0x11, Alt = 0x12;
        const uint KeepKeyboardState = 4;
        var state = new byte[256];
        state[Control] = state[Alt] = 0x80;
        if (shift) state[Shift] = 0x80;
        var text = new char[8];
        // Below zero, it is an accent that waits for its letter.
        var length = ToUnicodeEx(virtualKey, 0, state, text, text.Length, KeepKeyboardState, GetKeyboardLayout(0));
        return length < 0 || (length > 0 && !char.IsControl(text[0]));
    }

    /// <summary>Changes each traditional character for its simplified form. The text keeps its length.</summary>
    internal static string ToSimplified(string text)
    {
        const uint SimplifiedChinese = 0x02000000;
        var result = new char[text.Length];
        var length = LCMapStringEx("zh-CN", SimplifiedChinese, text, text.Length, result, result.Length, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        return length == text.Length ? new string(result) : text;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int LCMapStringEx(
        string locale, uint flags, string source, int sourceLength, [Out] char[] destination, int destinationLength,
        IntPtr version, IntPtr reserved, IntPtr sortHandle);

    [DllImport("user32.dll")]
    private static extern IntPtr GetKeyboardLayout(uint threadId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ToUnicodeEx(
        uint virtualKey, uint scanCode, byte[] state, [Out] char[] text, int capacity, uint flags, IntPtr layout);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    internal static extern int GetWindowLong(IntPtr windowHandle, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    internal static extern int SetWindowLong(IntPtr windowHandle, int index, int newStyle);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetWindowPos(
        IntPtr windowHandle,
        IntPtr insertAfter,
        int x,
        int y,
        int width,
        int height,
        uint flags);

    [DllImport("user32.dll")]
    internal static extern uint GetDpiForWindow(IntPtr windowHandle);

    internal const uint ExcludeFromCapture = 0x00000011;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetWindowDisplayAffinity(IntPtr windowHandle, uint affinity);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetWindowDisplayAffinity(IntPtr windowHandle, out uint affinity);

    internal delegate bool EnumerateWindowsCallback(IntPtr windowHandle, IntPtr parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool EnumWindows(EnumerateWindowsCallback callback, IntPtr parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool EnumChildWindows(
        IntPtr parent, EnumerateWindowsCallback callback, IntPtr parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsWindowVisible(IntPtr windowHandle);

    internal const int WindowStyleIndex = -16;
    internal const int StyleMaximized = 0x01000000;
    internal const int StyleCaption = 0x00C00000;
    internal const uint OwnerWindow = 4;
    internal const int WindowIsCloaked = 14;

    [DllImport("user32.dll")]
    internal static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    internal static extern IntPtr GetWindow(IntPtr windowHandle, uint relation);

    [DllImport("user32.dll", EntryPoint = "GetWindowTextW", CharSet = CharSet.Unicode)]
    internal static extern int GetWindowText(IntPtr windowHandle, [Out] char[] text, int maximumLength);

    [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode)]
    internal static extern int GetClassName(IntPtr windowHandle, [Out] char[] text, int maximumLength);

    [DllImport("dwmapi.dll")]
    internal static extern int DwmGetWindowAttribute(IntPtr windowHandle, int attribute, out int value, int size);

    internal const uint MouseLeftDown = 0x0002;
    internal const uint MouseLeftUp = 0x0004;
    internal const uint MouseWheel = 0x0800;

    [DllImport("user32.dll")]
    internal static extern void mouse_event(uint flags, int x, int y, int data, UIntPtr extraInformation);

    [DllImport("user32.dll")]
    internal static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetMonitorInfo(
        IntPtr monitorHandle,
        ref MonitorInformation monitorInformation);

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativePoint
    {
        internal NativePoint(int x, int y)
        {
            X = x;
            Y = y;
        }

        internal int X;
        internal int Y;
    }

    /// <summary>BITMAPINFOHEADER.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct BitmapHeader
    {
        internal uint Size;
        internal int Width;
        internal int Height;
        internal ushort Planes;
        internal ushort BitCount;
        internal uint Compression;
        internal uint ImageSize;
        internal int HorizontalResolution;
        internal int VerticalResolution;
        internal uint ColorsUsed;
        internal uint ColorsImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct LastInputInformation
    {
        internal uint Size;
        internal uint Time;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeRectangle
    {
        internal int Left;
        internal int Top;
        internal int Right;
        internal int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct MonitorInformation
    {
        internal uint Size;
        internal NativeRectangle MonitorArea;
        internal NativeRectangle WorkArea;
        internal uint Flags;
    }
}
