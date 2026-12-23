using System.Windows.Input;
using System.Windows.Interop;
using ChineseView.Platform;
using ChineseView.Settings;

namespace ChineseView.Services;

/// <summary>The shortcuts that work in any application.</summary>
public sealed class GlobalHotKeyService : IDisposable
{
    private const int FirstId = 1;
    private const int TrialId = 100;
    private readonly IntPtr _windowHandle;
    private readonly HwndSource _source;
    private readonly HashSet<int> _registeredIds = [];
    private readonly HashSet<HotKeyCommand> _unavailable = [];
    private IReadOnlyDictionary<HotKeyCommand, Shortcut> _shortcuts = new Dictionary<HotKeyCommand, Shortcut>();
    private bool _disposed;

    public GlobalHotKeyService(IntPtr windowHandle)
    {
        _windowHandle = windowHandle;
        _source = HwndSource.FromHwnd(windowHandle)
            ?? throw new InvalidOperationException(UiText.Get("error.shortcuts"));
        _source.AddHook(WindowMessageHook);
    }

    public event Action<HotKeyCommand>? CommandReceived;

    /// <summary>Those that another application was already using. The rest and the tray menu keep working.</summary>
    public IReadOnlyCollection<HotKeyCommand> Unavailable => _unavailable;

    public void Apply(IReadOnlyDictionary<HotKeyCommand, Shortcut> shortcuts)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _shortcuts = shortcuts;
        Resume();
    }

    /// <summary>Lets the keys reach the windows of the program, to choose new ones.</summary>
    public void Suspend()
    {
        foreach (var id in _registeredIds) NativeMethods.UnregisterHotKey(_windowHandle, id);
        _registeredIds.Clear();
    }

    public void Resume()
    {
        Suspend();
        _unavailable.Clear();
        foreach (var (command, shortcut) in _shortcuts)
        {
            var id = FirstId + (int)command;
            if (TryRegister(id, shortcut)) _registeredIds.Add(id);
            else _unavailable.Add(command);
        }
    }

    /// <summary>Whether no other application uses it. The own ones have to be suspended.</summary>
    public bool IsFree(Shortcut shortcut)
    {
        if (!TryRegister(TrialId, shortcut)) return false;
        NativeMethods.UnregisterHotKey(_windowHandle, TrialId);
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        Suspend();
        _source.RemoveHook(WindowMessageHook);
        _disposed = true;
        GC.SuppressFinalize(this);
    }

    private IntPtr WindowMessageHook(
        IntPtr windowHandle,
        int message,
        IntPtr wordParameter,
        IntPtr longParameter,
        ref bool handled)
    {
        if (message != NativeMethods.WmHotKey || !_registeredIds.Contains((int)wordParameter)) return IntPtr.Zero;
        handled = true;
        CommandReceived?.Invoke((HotKeyCommand)((int)wordParameter - FirstId));
        return IntPtr.Zero;
    }

    private bool TryRegister(int id, Shortcut shortcut)
    {
        var modifiers = NativeMethods.ModNoRepeat;
        if (shortcut.Modifiers.HasFlag(ModifierKeys.Control)) modifiers |= NativeMethods.ModControl;
        if (shortcut.Modifiers.HasFlag(ModifierKeys.Alt)) modifiers |= NativeMethods.ModAlt;
        if (shortcut.Modifiers.HasFlag(ModifierKeys.Shift)) modifiers |= NativeMethods.ModShift;
        return NativeMethods.RegisterHotKey(
            _windowHandle, id, modifiers, (uint)KeyInterop.VirtualKeyFromKey(shortcut.Key));
    }
}
