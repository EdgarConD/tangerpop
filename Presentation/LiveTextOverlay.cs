using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ChineseView.Language;
using ChineseView.Models;
using ChineseView.Platform;
using ChineseView.Services;
using ChineseView.Settings;
using ChineseView.Utilities;

namespace ChineseView.Presentation;

/// <summary>
/// Marks the Chinese text of the screen. Clicks go through to the application below;
/// only while Ctrl is held over that text can it be selected by dragging.
/// </summary>
public sealed class LiveTextOverlay : Window
{
    private const int CopyHotKeyId = 0x4356;
    private const int KeyControl = 0x11;
    private const int KeyShift = 0x10;
    private const int KeyMenu = 0x12;
    private const uint KeyC = 0x43;
    private const double DragThreshold = 4d;
    private static readonly IntPtr TopmostWindows = new(-1);
    private readonly Surface _surface = new();
    private readonly DispatcherTimer _inputTimer;
    private IntPtr _handle;
    private CaptureBounds _bounds;
    private OcrSelectionModel? _model;
    private OcrSelectionHit? _anchor;
    private OcrSelectionHit? _end;
    private Point _dragOrigin;
    private bool _dragging;
    private bool _moved;
    private bool _acceptsMouse;
    private bool _waitForControlRelease;
    private bool _copyRegistered;

    public LiveTextOverlay()
    {
        Title = AppInfo.Name;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        Topmost = true;
        Cursor = Cursors.IBeam;
        Content = _surface;
        _inputTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(50) };
        _inputTimer.Tick += (_, _) => FollowKeys();
        _surface.MouseLeftButtonDown += OnMouseDown;
        _surface.MouseMove += OnMouseMove;
        _surface.MouseLeftButtonUp += OnMouseUp;
        _surface.MouseWheel += (_, eventArgs) =>
        {
            // Ctrl + wheel is zoom in most applications.
            var delta = eventArgs.Delta;
            PassToApplicationBelow(() => NativeMethods.mouse_event(NativeMethods.MouseWheel, 0, 0, delta, UIntPtr.Zero));
        };
        _surface.LostMouseCapture += (_, _) => _dragging = false;
        Closed += (_, _) =>
        {
            _inputTimer.Stop();
            SetCopyShortcut(false);
        };
    }

    /// <summary>The parts of a line to mark, by their place in the text.</summary>
    public Func<string, IReadOnlyList<(int Start, int Length)>> FindMarks { get; init; } = WordMarks.FindChinese;

    /// <summary>The text and the place of a finished selection.</summary>
    public event Action<string, ScreenPoint>? TextSelected;

    /// <summary>Whether captures leave this window out. Without it, the marks would be read as part of the screen.</summary>
    public bool IsExcludedFromCapture { get; private set; }

    public string SelectedText => _model is not null && _anchor is not null && _end is not null
        ? _model.GetSelectedText(_anchor, _end)
        : string.Empty;

    protected override void OnSourceInitialized(EventArgs eventArgs)
    {
        base.OnSourceInitialized(eventArgs);
        _handle = new WindowInteropHelper(this).Handle;
        IsExcludedFromCapture =
            NativeMethods.SetWindowDisplayAffinity(_handle, NativeMethods.ExcludeFromCapture) &&
            NativeMethods.GetWindowDisplayAffinity(_handle, out var affinity) &&
            affinity == NativeMethods.ExcludeFromCapture;
        NativeMethods.SetWindowLong(
            _handle,
            NativeMethods.ExtendedWindowStyleIndex,
            NativeMethods.GetWindowLong(_handle, NativeMethods.ExtendedWindowStyleIndex) |
            NativeMethods.ExtendedStyleTransparent |
            NativeMethods.ExtendedStyleToolWindow |
            NativeMethods.ExtendedStyleNoActivate);
        HwndSource.FromHwnd(_handle)?.AddHook(OnWindowMessage);
    }

    public void ApplySettings(AppSettings settings) => _surface.SetAccent(PopupPalette.GetMark(settings));

    public void Update(LiveText? text)
    {
        ClearSelection();
        if (text is null)
        {
            _model = null;
            _inputTimer.Stop();
            SetAcceptsMouse(false);
            _surface.Show([], [], _bounds);
            if (IsVisible) Hide();
            return;
        }

        new WindowInteropHelper(this).EnsureHandle();
        if (!IsExcludedFromCapture) return;
        _model = new OcrSelectionModel(text.Recognition, text.ScreenBounds);
        if (_bounds != text.ScreenBounds || !IsVisible)
        {
            _bounds = text.ScreenBounds;
            if (!IsVisible) Show();
            // The first move can change the monitor DPI and with it the window size.
            for (var pass = 0; pass < 2; pass++)
            {
                NativeMethods.SetWindowPos(
                    _handle, IntPtr.Zero, _bounds.X, _bounds.Y, _bounds.Width, _bounds.Height,
                    NativeMethods.DoNotChangeZOrder | NativeMethods.DoNotActivateWindow);
            }
        }

        RefreshMarks();
        _inputTimer.Start();
    }

    /// <summary>What to mark changed, but the screen did not.</summary>
    public void RefreshMarks()
    {
        if (_model is null) return;
        _surface.Show(
            _model.Regions.SelectMany(region => FindMarks(region.Text).Select(
                mark => _model.GetTextSpanPolygon(region.RegionIndex, mark.Start, mark.Length))).ToArray(),
            _model.Regions.Select(region => region.ScreenPolygon).ToArray(),
            _bounds);
    }

    private void FollowKeys()
    {
        static bool IsDown(int key) => (NativeMethods.GetAsyncKeyState(key) & 0x8000) != 0;
        var control = IsDown(KeyControl);
        if (_dragging) return;
        if (!control) _waitForControlRelease = false;
        // A normal click anywhere ends the selection, as in any text.
        if (!control && IsDown(1)) ClearSelection();
        SetAcceptsMouse(control && !_waitForControlRelease && !IsDown(KeyShift) && !IsDown(KeyMenu) &&
            (_acceptsMouse || !IsDown(1)) && GetHitUnderCursor() is not null);
    }

    private OcrSelectionHit? GetHitUnderCursor() =>
        NativeMethods.GetPhysicalCursorPos(out var cursor)
            ? _model?.HitTest(new ScreenPoint(cursor.X, cursor.Y))
            : null;

    private void SetAcceptsMouse(bool accepts)
    {
        if (_acceptsMouse == accepts || _handle == IntPtr.Zero) return;
        _acceptsMouse = accepts;
        if (accepts) RaiseAboveApplication();
        var style = NativeMethods.GetWindowLong(_handle, NativeMethods.ExtendedWindowStyleIndex);
        NativeMethods.SetWindowLong(
            _handle,
            NativeMethods.ExtendedWindowStyleIndex,
            accepts
                ? style & ~NativeMethods.ExtendedStyleTransparent
                : style | NativeMethods.ExtendedStyleTransparent);
        _surface.SetInteractive(accepts);
    }

    /// <summary>Clicking another window that is always on top leaves it above the marks.</summary>
    private void RaiseAboveApplication()
    {
        if (!NativeMethods.GetPhysicalCursorPos(out var cursor)) return;
        _ = NativeMethods.GetWindowThreadProcessId(NativeMethods.WindowFromPoint(cursor), out var process);
        if (process == Environment.ProcessId) return;
        NativeMethods.SetWindowPos(
            _handle, TopmostWindows, _bounds.X, _bounds.Y, _bounds.Width, _bounds.Height,
            NativeMethods.DoNotActivateWindow);
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs eventArgs)
    {
        ClearSelection();
        _anchor = _end = GetHitUnderCursor();
        _dragOrigin = eventArgs.GetPosition(_surface);
        _moved = false;
        _dragging = _anchor is not null && _surface.CaptureMouse();
        eventArgs.Handled = true;
    }

    private void OnMouseMove(object sender, MouseEventArgs eventArgs)
    {
        if (!_dragging) return;
        _moved |= (eventArgs.GetPosition(_surface) - _dragOrigin).Length > DragThreshold;
        if (!_moved || GetHitUnderCursor() is not { } hit) return;
        _end = hit;
        ShowSelection();
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs eventArgs)
    {
        var wasDragging = _dragging;
        _dragging = false;
        _surface.ReleaseMouseCapture();
        eventArgs.Handled = true;
        if (!wasDragging) return;
        if (!_moved)
        {
            ClearSelection();
            PassToApplicationBelow(() =>
            {
                NativeMethods.mouse_event(NativeMethods.MouseLeftDown, 0, 0, 0, UIntPtr.Zero);
                NativeMethods.mouse_event(NativeMethods.MouseLeftUp, 0, 0, 0, UIntPtr.Zero);
            });
            return;
        }

        if (SelectedText.Length == 0) return;
        SetCopyShortcut(true);
        if (NativeMethods.GetPhysicalCursorPos(out var cursor))
            TextSelected?.Invoke(SelectedText, new ScreenPoint(cursor.X, cursor.Y));
    }

    /// <summary>Repeats an action of the mouse for the window below, until Ctrl is released.</summary>
    private void PassToApplicationBelow(Action repeat)
    {
        _waitForControlRelease = true;
        SetAcceptsMouse(false);
        Dispatcher.BeginInvoke(DispatcherPriority.Background, repeat);
    }

    internal void Select(OcrSelectionHit anchor, OcrSelectionHit end)
    {
        (_anchor, _end) = (anchor, end);
        ShowSelection();
    }

    private void ShowSelection() => _surface.ShowSelection(
        _anchor is not null && _end is not null ? _model!.GetSelectionHighlightPolygons(_anchor, _end) : []);

    private void ClearSelection()
    {
        SetCopyShortcut(false);
        if (_anchor is null) return;
        if (_dragging) _surface.ReleaseMouseCapture();
        _dragging = false;
        _anchor = _end = null;
        ShowSelection();
    }

    /// <summary>Ctrl + C belongs to this window only while it has a selection.</summary>
    private void SetCopyShortcut(bool enabled)
    {
        if (_copyRegistered == enabled) return;
        if (enabled)
        {
            _copyRegistered = NativeMethods.RegisterHotKey(
                _handle, CopyHotKeyId, NativeMethods.ModControl | NativeMethods.ModNoRepeat, KeyC);
            return;
        }

        NativeMethods.UnregisterHotKey(_handle, CopyHotKeyId);
        _copyRegistered = false;
    }

    private IntPtr OnWindowMessage(IntPtr handle, int message, IntPtr wordParameter, IntPtr longParameter, ref bool handled)
    {
        if (message != NativeMethods.WmHotKey || wordParameter.ToInt64() != CopyHotKeyId) return IntPtr.Zero;
        handled = true;
        if (ClipboardHelper.TrySetText(SelectedText)) ClearSelection();
        return IntPtr.Zero;
    }

    private sealed class Surface : FrameworkElement
    {
        // Almost invisible, but enough for the mouse to notice the text.
        private static readonly Brush HitBrush = Freeze(new SolidColorBrush(Color.FromArgb(1, 128, 128, 128)));
        private IReadOnlyList<IReadOnlyList<OcrPoint>> _words = [];
        private IReadOnlyList<IReadOnlyList<OcrPoint>> _lines = [];
        private IReadOnlyList<IReadOnlyList<OcrPoint>> _selection = [];
        private CaptureBounds _screen;
        private bool _interactive;
        private Brush _wordFill = Brushes.Transparent;
        private Brush _activeFill = Brushes.Transparent;
        private Brush _selectionFill = Brushes.Transparent;
        private Pen? _underline;

        public void SetAccent(Color accent)
        {
            Brush WithAlpha(byte alpha) => Freeze(new SolidColorBrush(Color.FromArgb(alpha, accent.R, accent.G, accent.B)));
            _wordFill = WithAlpha(20);
            // With a contrast theme the line stands out, and what is filled stays easy to read.
            _activeFill = WithAlpha(ContrastTheme.IsOn ? (byte)36 : (byte)56);
            _selectionFill = WithAlpha(ContrastTheme.IsOn ? (byte)70 : (byte)110);
            _underline = ContrastTheme.IsOn ? new Pen(WithAlpha(255), 2) : new Pen(WithAlpha(150), 1.5);
            _underline.Freeze();
            InvalidateVisual();
        }

        public void Show(
            IReadOnlyList<IReadOnlyList<OcrPoint>> words,
            IReadOnlyList<IReadOnlyList<OcrPoint>> lines,
            CaptureBounds screen)
        {
            (_words, _lines, _screen) = (words, lines, screen);
            InvalidateVisual();
        }

        public void ShowSelection(IReadOnlyList<IReadOnlyList<OcrPoint>> selection)
        {
            _selection = selection;
            InvalidateVisual();
        }

        public void SetInteractive(bool interactive)
        {
            _interactive = interactive;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext drawing)
        {
            if (_screen.Width <= 0 || ActualWidth <= 0) return;
            if (_interactive) foreach (var line in _lines) Fill(drawing, HitBrush, line);
            foreach (var word in _words)
            {
                if (word.Count < 4) continue;
                Fill(drawing, _interactive ? _activeFill : _wordFill, word);
                // The polygon goes around the text: the last side is the lower one.
                drawing.DrawLine(_underline, ToLocal(word[3]), ToLocal(word[2]));
            }

            foreach (var part in _selection) Fill(drawing, _selectionFill, part);
        }

        private void Fill(DrawingContext drawing, Brush brush, IReadOnlyList<OcrPoint> polygon)
        {
            if (polygon.Count < 3) return;
            var geometry = new StreamGeometry();
            using (var context = geometry.Open())
            {
                context.BeginFigure(ToLocal(polygon[0]), true, true);
                context.PolyLineTo(polygon.Skip(1).Select(ToLocal).ToArray(), false, false);
            }

            geometry.Freeze();
            drawing.DrawGeometry(brush, null, geometry);
        }

        private Point ToLocal(OcrPoint point) => new(
            (point.X - _screen.X) * ActualWidth / _screen.Width,
            (point.Y - _screen.Y) * ActualHeight / _screen.Height);

        private static Brush Freeze(Brush brush)
        {
            brush.Freeze();
            return brush;
        }
    }
}
