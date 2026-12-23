using System.Drawing;
using System.Windows.Forms;
using ChineseView.Settings;
using Microsoft.Win32;
using Shortcut = ChineseView.Settings.Shortcut;

namespace ChineseView.Services;

/// <summary>
/// Mantiene el icono y el menú de ChineseView en la bandeja del sistema.
/// La clase comunica las acciones mediante eventos para que la aplicación
/// conserve el control de su estado y ciclo de vida.
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _analyzeItem;
    private readonly ToolStripMenuItem _selectImageItem;
    private readonly ToolStripMenuItem _wordsItem;
    private readonly ToolStripMenuItem _settingsItem;
    private readonly ToolStripMenuItem _exitItem;
    private readonly ToolStripMenuItem _pauseItem;
    private readonly ToolStripMenuItem _pronounceItem;
    private readonly ToolStripMenuItem _startWithWindowsItem;
    private readonly ToolStripMenuItem _liveTextItem;
    private string? _word;
    private bool _isPaused;
    private bool _startWithWindowsEnabled;
    private bool _disposed;

    public TrayIconService()
    {
        _analyzeItem = new ToolStripMenuItem();
        _analyzeItem.Click += (_, _) => AnalyzeRequested?.Invoke();
        _selectImageItem = new ToolStripMenuItem();
        _selectImageItem.Click += (_, _) => SelectImageRequested?.Invoke();

        _wordsItem = new ToolStripMenuItem();
        _wordsItem.Click += (_, _) => WordsRequested?.Invoke();
        _settingsItem = new ToolStripMenuItem();
        _settingsItem.Click += (_, _) => SettingsRequested?.Invoke();

        _pauseItem = new ToolStripMenuItem();
        _pauseItem.Click += (_, _) =>
        {
            SetPaused(!_isPaused);
            PauseChanged?.Invoke(_isPaused);
        };

        _liveTextItem = new ToolStripMenuItem();
        _liveTextItem.Click += (_, _) => LiveTextChanged?.Invoke(!_liveTextItem.Checked);

        _pronounceItem = new ToolStripMenuItem
        {
            Enabled = false
        };
        _pronounceItem.Click += (_, _) => PronounceRequested?.Invoke();

        _startWithWindowsItem = new ToolStripMenuItem();
        _startWithWindowsItem.Click += (_, _) =>
        {
            SetStartWithWindowsEnabled(!_startWithWindowsEnabled);
            StartWithWindowsChanged?.Invoke(_startWithWindowsEnabled);
        };

        _exitItem = new ToolStripMenuItem();
        _exitItem.Click += (_, _) => ExitRequested?.Invoke();

        _menu = new ContextMenuStrip();
        _menu.Items.Add(_analyzeItem);
        _menu.Items.Add(_selectImageItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(_wordsItem);
        _menu.Items.Add(_settingsItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(_pauseItem);
        _menu.Items.Add(_liveTextItem);
        _menu.Items.Add(_pronounceItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(_startWithWindowsItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(_exitItem);

        _notifyIcon = new NotifyIcon
        {
            ContextMenuStrip = _menu,
            Icon = LoadIcon(),
            Visible = true
        };
        _notifyIcon.DoubleClick += (_, _) => SettingsRequested?.Invoke();
        SystemEvents.UserPreferenceChanged += OnWindowsPreferenceChanged;
        ApplyLanguage();
    }

    public event Action? AnalyzeRequested;
    public event Action? SelectImageRequested;

    public event Action? WordsRequested;

    public event Action? SettingsRequested;

    public event Action<bool>? PauseChanged;

    public event Action<bool>? LiveTextChanged;

    public event Action? PronounceRequested;

    public event Action<bool>? StartWithWindowsChanged;

    public event Action? ExitRequested;

    /// <summary>Escribe el menú en el idioma actual de la interfaz.</summary>
    public void ApplyLanguage()
    {
        _analyzeItem.Text = UiText.Get("tray.lookup");
        _selectImageItem.Text = UiText.Get("tray.selectImage");
        _wordsItem.Text = UiText.Get("words.title");
        _settingsItem.Text = UiText.Get("tray.settings");
        _liveTextItem.Text = UiText.Get("tray.liveText");
        _startWithWindowsItem.Text = UiText.Get("tray.startWithWindows");
        _exitItem.Text = UiText.Get("common.exit");
        _pauseItem.Text = UiText.Get(_isPaused ? "tray.resume" : "tray.pause");
        _notifyIcon.Text = UiText.Get(_isPaused ? "tray.tip.paused" : "tray.tip");
        _pronounceItem.Text = _word is null
            ? UiText.Get("tray.pronounceLast")
            : UiText.Get("tray.pronounce", Truncate(_word, 16));
    }

    /// <summary>Writes the keys of each action next to it.</summary>
    public void ApplyShortcuts(IReadOnlyDictionary<HotKeyCommand, Shortcut> shortcuts)
    {
        ThrowIfDisposed();
        _analyzeItem.ShortcutKeyDisplayString = $"{shortcuts[HotKeyCommand.Analyze]}";
        _selectImageItem.ShortcutKeyDisplayString = $"{shortcuts[HotKeyCommand.SelectImage]}";
        _settingsItem.ShortcutKeyDisplayString = $"{shortcuts[HotKeyCommand.Settings]}";
        _exitItem.ShortcutKeyDisplayString = $"{shortcuts[HotKeyCommand.Exit]}";
    }

    /// <summary>
    /// Sincroniza el texto y la marca del menú con el estado real de la app.
    /// Puede usarse para revertir visualmente una acción que haya fallado.
    /// </summary>
    public void SetPaused(bool isPaused)
    {
        ThrowIfDisposed();
        _isPaused = isPaused;
        _pauseItem.Checked = isPaused;
        ApplyLanguage();
    }

    /// <summary>
    /// Sincroniza la marca del menú; no escribe por sí solo en el Registro.
    /// </summary>
    public void SetStartWithWindowsEnabled(bool isEnabled)
    {
        ThrowIfDisposed();
        _startWithWindowsEnabled = isEnabled;
        _startWithWindowsItem.Checked = isEnabled;
    }

    public void SetLiveTextEnabled(bool isEnabled)
    {
        ThrowIfDisposed();
        _liveTextItem.Checked = isEnabled;
    }

    /// <summary>
    /// Activa la pronunciación cuando ya existe una palabra consultada.
    /// </summary>
    public void SetPronunciationAvailable(bool isAvailable, string? word = null)
    {
        ThrowIfDisposed();
        _pronounceItem.Enabled = isAvailable;
        _word = isAvailable && !string.IsNullOrWhiteSpace(word) ? word.Trim() : null;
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
        _menu.Dispose();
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

    private static string Truncate(string value, int maximumLength)
    {
        return value.Length <= maximumLength
            ? value
            : $"{value[..(maximumLength - 1)]}…";
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
