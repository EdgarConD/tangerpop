using System.Drawing;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ChineseView.Services;

/// <summary>The icon next to the clock. Its menu is a window of the application.</summary>
public sealed class TrayIconService : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private bool _isPaused;
    private bool _disposed;

    public TrayIconService()
    {
        _notifyIcon = new NotifyIcon { Icon = LoadIcon(), Visible = true };
        // Windows sends the same for the menu key of the keyboard.
        _notifyIcon.MouseUp += (_, eventArgs) =>
        {
            if (eventArgs.Button == MouseButtons.Left) OpenRequested?.Invoke();
            else if (eventArgs.Button == MouseButtons.Right) MenuRequested?.Invoke();
        };
        SystemEvents.UserPreferenceChanged += OnWindowsPreferenceChanged;
        ApplyLanguage();
    }

    /// <summary>Raised to show the window, with a click on the icon.</summary>
    public event Action? OpenRequested;

    /// <summary>Raised to show the menu, at the cursor.</summary>
    public event Action? MenuRequested;

    /// <summary>What the icon says when the cursor is over it.</summary>
    public string Tip => _notifyIcon.Text;

    public void ApplyLanguage() => _notifyIcon.Text = UiText.Get(_isPaused ? "tray.tip.paused" : "tray.tip");

    public void SetPaused(bool isPaused)
    {
        ThrowIfDisposed();
        _isPaused = isPaused;
        ApplyLanguage();
    }

    /// <summary>
    /// Muestra una notificación breve desde la bandeja del sistema.
    /// </summary>
    public void ShowNotification(string title, string message, ToolTipIcon icon = ToolTipIcon.Info)
    {
        ThrowIfDisposed();
        _notifyIcon.ShowBalloonTip(3_000, title, message, icon);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        SystemEvents.UserPreferenceChanged -= OnWindowsPreferenceChanged;
        _notifyIcon.Visible = false;
        _notifyIcon.Icon?.Dispose();
        _notifyIcon.Dispose();
        _disposed = true;
        GC.SuppressFinalize(this);
    }

    /// <summary>The icon that can be seen on the taskbar, which has its own light or dark theme.</summary>
    private static Icon LoadIcon()
    {
        var isLight = Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 0) is 1;
        using var file = typeof(TrayIconService).Assembly.GetManifestResourceStream(isLight ? "tray-light.ico" : "tray-dark.ico")!;
        return new Icon(file, SystemInformation.SmallIconSize);
    }

    private void OnWindowsPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (_disposed || e.Category != UserPreferenceCategory.General) return;
        var previous = _notifyIcon.Icon;
        _notifyIcon.Icon = LoadIcon();
        previous?.Dispose();
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
