using System.Windows.Interop;
using System.Windows.Threading;
using ChineseView.Platform;

namespace ChineseView.Services;

public enum PopupKey
{
    Close,
    Listen,
    Save,
    Examples
}

/// <summary>
/// Esc, 1, 2 and 3 for the open popup. It never has the keyboard, so they are taken from the application below:
/// only for a moment, and never from someone who is typing.
/// </summary>
public sealed class PopupKeyService : IDisposable
{
    private const int FirstId = 0x5050;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);
    // Esc and the digits of the upper row.
    private static readonly (PopupKey Key, uint Code)[] Keys =
        [(PopupKey.Close, 0x1B), (PopupKey.Listen, 0x31), (PopupKey.Save, 0x32), (PopupKey.Examples, 0x33)];
    // Letters, space, Enter, backspace, and the digits without a use.
    private static readonly int[] TypingKeys = [0x08, 0x0D, 0x20, 0x30, .. Enumerable.Range(0x34, 6), .. Enumerable.Range(0x41, 26)];
    private readonly IntPtr _window;
    private readonly HwndSource _source;
    private readonly HashSet<PopupKey> _taken = [];
    private readonly HashSet<int> _heldFromBefore = [];
    private readonly DispatcherTimer _timer;
    private long _until;

    public PopupKeyService(IntPtr window)
    {
        _window = window;
        _source = HwndSource.FromHwnd(window) ?? throw new ArgumentException("The window has no handle.", nameof(window));
        _source.AddHook(OnMessage);
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(50) };
        _timer.Tick += (_, _) => FollowTyping();
    }

    public event Action<PopupKey>? Pressed;

    public IReadOnlyCollection<PopupKey> Taken => _taken;

    /// <param name="all">Esc alone takes nothing from someone who is writing numbers.</param>
    public void Take(bool all)
    {
        Release();
        foreach (var (key, code) in Keys)
        {
            if ((all || key == PopupKey.Close) && NativeMethods.RegisterHotKey(_window, FirstId + (int)key, NativeMethods.ModNoRepeat, code))
                _taken.Add(key);
        }

        // The keys of the shortcut that opened the popup may still be down.
        _heldFromBefore.UnionWith(TypingKeys.Where(IsDown));
        _until = Environment.TickCount64 + (long)Limit.TotalMilliseconds;
        _timer.Start();
    }

    public void Release()
    {
        _timer.Stop();
        _heldFromBefore.Clear();
        foreach (var key in _taken) NativeMethods.UnregisterHotKey(_window, FirstId + (int)key);
        _taken.Clear();
    }

    public void Dispose()
    {
        Release();
        _source.RemoveHook(OnMessage);
    }

    private void FollowTyping()
    {
        _heldFromBefore.RemoveWhere(key => !IsDown(key));
        if (Environment.TickCount64 > _until || TypingKeys.Any(key => !_heldFromBefore.Contains(key) && IsDown(key))) Release();
    }

    private IntPtr OnMessage(IntPtr window, int message, IntPtr wordParameter, IntPtr longParameter, ref bool handled)
    {
        var key = (PopupKey)((int)wordParameter - FirstId);
        if (message != NativeMethods.WmHotKey || !_taken.Contains(key)) return IntPtr.Zero;
        handled = true;
        _until = Environment.TickCount64 + (long)Limit.TotalMilliseconds;
        Pressed?.Invoke(key);
        return IntPtr.Zero;
    }

    // The low bit tells whether it was pressed and released since the last look.
    private static bool IsDown(int key) => (NativeMethods.GetAsyncKeyState(key) & 0x8001) != 0;
}
