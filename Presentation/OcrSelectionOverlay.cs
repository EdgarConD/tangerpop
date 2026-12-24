using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ChineseView.Models;
using ChineseView.Platform;
using ChineseView.Services;
using ChineseView.Settings;
using ChineseView.Utilities;

namespace ChineseView.Presentation;

/// <summary>
/// An explicit reading session over a frozen, in-memory capture. No screen
/// scraping or OCR runs while the user interacts with this window.
/// </summary>
public sealed class OcrSelectionOverlay : Window
{
    private readonly OcrVisualMap _map;
    private readonly OcrSelectionModel _selection;
    private readonly MapSurface _surface;
    private readonly Border _toolbar;
    private readonly Button _copyButton;
    private readonly Button _lookupSelectionButton;
    private ScreenPoint _selectionOrigin;
    private readonly TextBlock _feedback;
    private OcrSelectionHit? _anchor;
    private OcrSelectionHit? _end;
    private OcrSelectionHit? _hover;
    private IReadOnlyList<OcrPoint> _hoverPolygon = Array.Empty<OcrPoint>();
    private readonly Func<TextContext, WordMatch?>? _wordResolver;
    private Point _dragOrigin;
    private bool _dragging;
    private bool _moved;
    private bool _closing;

    public event Action<ScreenPoint>? LookupRequested;
    public event Action? InteractionStarted;
    public event Action<string, ScreenPoint>? SelectionLookupRequested;

    public OcrVisualMap Map => _map;
    public bool HasSelectableText => _selection.Regions.Count > 0;
    public bool CanAutoLookup => !_dragging && !_moved && !_toolbar.IsMouseOver;
    public string SelectedText => _anchor is not null && _end is not null
        ? _selection.GetSelectedText(_anchor, _end)
        : string.Empty;

    public OcrSelectionOverlay(
        OcrVisualMap map,
        AppSettings settings,
        Func<TextContext, WordMatch?>? wordResolver = null)
    {
        _map = map;
        _wordResolver = wordResolver;
        _selection = new OcrSelectionModel(map.Recognition, map.ScreenBounds);
        Title = $"{AppInfo.Name} · {UiText.Get("selection.title")}";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Background = Brushes.Black;
        Width = map.ScreenBounds.Width;
        Height = map.ScreenBounds.Height;
        var accent = PopupPalette.GetMark(settings);
        _surface = new MapSurface(this, accent);
        var contrast = ContrastTheme.Current;
        var toolbarText = new SolidColorBrush(contrast?.Text ?? Colors.White);
        _surface.MouseMove += OnMapMouseMove;
        _surface.MouseLeftButtonDown += OnMapMouseDown;
        _surface.MouseLeftButtonUp += OnMapMouseUp;
        _surface.LostMouseCapture += (_, _) => _dragging = false;

        _feedback = new TextBlock
        {
            Text = UiText.Get("selection.start"),
            Foreground = toolbarText,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 6)
        };
        _copyButton = CreateButton(UiText.Get("selection.copy"), toolbarText);
        _copyButton.IsEnabled = false;
        _copyButton.Click += (_, _) => CopySelection();
        _lookupSelectionButton = CreateButton(UiText.Get("selection.lookup"), toolbarText);
        _lookupSelectionButton.IsEnabled = false;
        _lookupSelectionButton.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(SelectedText))
                SelectionLookupRequested?.Invoke(SelectedText, _selectionOrigin);
        };
        var closeButton = CreateButton(UiText.Get("common.exit"), toolbarText);
        closeButton.Click += (_, _) => Close();
        var hideControlsButton = CreateButton(UiText.Get("selection.hide"), toolbarText);
        closeButton.ToolTip = "Esc";
        hideControlsButton.ToolTip = UiText.Get("selection.hide.tip");
        var actions = new WrapPanel { Margin = new Thickness(-8, 0, -8, 0) };
        actions.Children.Add(_copyButton);
        actions.Children.Add(_lookupSelectionButton);
        actions.Children.Add(hideControlsButton);
        actions.Children.Add(closeButton);
        var toolbarContent = new StackPanel();
        toolbarContent.Children.Add(_feedback);
        toolbarContent.Children.Add(actions);
        _toolbar = new Border
        {
            Padding = new Thickness(14, 10, 14, 10),
            Margin = new Thickness(14),
            CornerRadius = new CornerRadius(12),
            Background = new SolidColorBrush(contrast?.Page ?? Color.FromArgb(245, 27, 30, 37)),
            BorderBrush = toolbarText,
            BorderThickness = new Thickness(contrast is null ? 0 : 1),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Child = toolbarContent
        };
        hideControlsButton.Click += (_, _) => _toolbar.Visibility = Visibility.Collapsed;
        var content = new Grid();
        content.Children.Add(_surface);
        content.Children.Add(_toolbar);
        Content = content;

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();
            }
            else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                CopySelection();
            }
            else if (e.Key == Key.Tab)
            {
                e.Handled = true;
                _toolbar.Visibility = _toolbar.Visibility == Visibility.Visible
                    ? Visibility.Collapsed : Visibility.Visible;
            }
        };
        SizeChanged += (_, _) => _surface.InvalidateVisual();
        Deactivated += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (_closing || !IsVisible) return;
            var foreground = GetForegroundWindow();
            if (foreground != IntPtr.Zero)
            {
                _ = NativeMethods.GetWindowThreadProcessId(foreground, out var processId);
                // Opening our dictionary/character panel is not leaving selection.
                if (processId != Environment.ProcessId) Close();
            }
        });
        Closed += (_, _) =>
        {
            _closing = true;
            _surface.ReleaseMouseCapture();
        };
    }

    public void ShowMap(ScreenPoint cursor)
    {
        Opacity = 0;
        Show();
        var handle = new WindowInteropHelper(this).Handle;
        var bounds = _map.ScreenBounds;
        // Move first so Windows applies the target monitor's DPI before sizing.
        NativeMethods.SetWindowPos(handle, IntPtr.Zero, bounds.X, bounds.Y, 0, 0,
            NativeMethods.DoNotResizeWindow | NativeMethods.DoNotChangeZOrder |
            NativeMethods.DoNotActivateWindow);
        var dpi = NativeMethods.GetDpiForWindow(handle);
        var scale = dpi == 0 ? 1d : dpi / 96d;
        Width = bounds.Width / scale;
        Height = bounds.Height / scale;
        NativeMethods.SetWindowPos(handle, IntPtr.Zero, bounds.X, bounds.Y,
            bounds.Width, bounds.Height, NativeMethods.DoNotChangeZOrder |
            NativeMethods.DoNotActivateWindow);
        _toolbar.MaxWidth = Math.Max(160, Width - 28);
        PlaceToolbar();
        _hover = _selection.HitTest(cursor);
        UpdateHoverPolygon(_hover);
        UpdateLayout();
        _surface.InvalidateVisual();
        Opacity = 1;
        Activate();
        Focus();
    }

    public bool ContainsTextAt(ScreenPoint point) => _selection.HitTest(point) is not null;

    public TextContext? GetTextContextAt(ScreenPoint point)
    {
        var hit = _selection.HitTest(point);
        if (hit is null) return null;
        var region = _selection.Regions[hit.RegionIndex];
        return new TextContext(region.Text, hit.CharacterStart, hit.CharacterLength);
    }

    private void PlaceToolbar()
    {
        _toolbar.Measure(new Size(Math.Max(160, Width - 28), double.PositiveInfinity));
        var width = _toolbar.DesiredSize.Width * _map.ScreenBounds.Width / Width;
        var height = _toolbar.DesiredSize.Height * _map.ScreenBounds.Height / Height;
        var bounds = _map.ScreenBounds;
        var corners = new[]
        {
            (HorizontalAlignment.Right, VerticalAlignment.Top, bounds.Right - width, (double)bounds.Y),
            (HorizontalAlignment.Left, VerticalAlignment.Top, (double)bounds.X, (double)bounds.Y),
            (HorizontalAlignment.Right, VerticalAlignment.Bottom, bounds.Right - width, bounds.Bottom - height),
            (HorizontalAlignment.Left, VerticalAlignment.Bottom, (double)bounds.X, bounds.Bottom - height)
        };
        var best = corners.OrderBy(corner => _selection.Regions.Sum(region =>
        {
            var rectangle = region.ScreenBounds;
            return Math.Max(0, Math.Min(rectangle.Right, corner.Item3 + width) - Math.Max(rectangle.X, corner.Item3)) *
                Math.Max(0, Math.Min(rectangle.Bottom, corner.Item4 + height) - Math.Max(rectangle.Y, corner.Item4));
        })).First();
        _toolbar.HorizontalAlignment = best.Item1;
        _toolbar.VerticalAlignment = best.Item2;
    }

    private ScreenPoint ToScreenPoint(Point local) => new(
        _map.ScreenBounds.X + (int)Math.Round(local.X * _map.ScreenBounds.Width / Math.Max(1, _surface.ActualWidth)),
        _map.ScreenBounds.Y + (int)Math.Round(local.Y * _map.ScreenBounds.Height / Math.Max(1, _surface.ActualHeight)));

    private void OnMapMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragOrigin = e.GetPosition(_surface);
        BeginSelection(ToScreenPoint(_dragOrigin));
        _moved = false;
        _dragging = _anchor is not null;
        if (_dragging) _surface.CaptureMouse();
        e.Handled = true;
    }

    private void OnMapMouseMove(object sender, MouseEventArgs e)
    {
        var point = e.GetPosition(_surface);
        var hit = _selection.HitTest(ToScreenPoint(point));
        var hoverChanged = !Equals(_hover, hit);
        _hover = hit;
        if (hoverChanged) UpdateHoverPolygon(hit);
        _surface.Cursor = hit is null ? Cursors.Arrow : Cursors.IBeam;
        if (_dragging && e.LeftButton == MouseButtonState.Pressed)
        {
            _moved |= (point - _dragOrigin).Length > 4;
            ExtendSelection(ToScreenPoint(point));
        }
        if (hoverChanged) _surface.InvalidateVisual();
    }

    private void UpdateHoverPolygon(OcrSelectionHit? hit)
    {
        _hoverPolygon = Array.Empty<OcrPoint>();
        if (hit is null) return;
        var region = _selection.Regions[hit.RegionIndex];
        if (_wordResolver is not null)
        {
            var match = _wordResolver(new TextContext(
                region.Text, hit.CharacterStart, hit.CharacterLength));
            if (match is not null)
            {
                _hoverPolygon = _selection.GetTextSpanPolygon(
                    hit.RegionIndex, match.Start, match.Length);
            }
        }
        if (_hoverPolygon.Count == 0) _hoverPolygon = hit.CharacterPolygon;
    }

    private void OnMapMouseUp(object sender, MouseButtonEventArgs e)
    {
        var wasDragging = _dragging;
        _dragging = false;
        _surface.ReleaseMouseCapture();
        if (wasDragging && !_moved && _anchor is not null)
        {
            RequestLookup(ToScreenPoint(e.GetPosition(_surface)));
        }
        else if (wasDragging && _moved)
        {
            UpdateSelectionFeedback();
        }
        e.Handled = true;
    }

    internal void BeginSelection(ScreenPoint point)
    {
        _selectionOrigin = point;
        InteractionStarted?.Invoke();
        _anchor = _selection.HitTest(point);
        _end = _anchor;
        UpdateSelectionFeedback();
    }

    internal void ExtendSelection(ScreenPoint point)
    {
        var hit = _selection.HitTest(point);
        if (_anchor is null || hit is null || Equals(_end, hit)) return;
        _end = hit;
        UpdateSelectionFeedback(includeSelectedText: false);
    }

    internal void RequestLookup(ScreenPoint point)
    {
        if (ContainsTextAt(point)) LookupRequested?.Invoke(point);
    }

    private void UpdateSelectionFeedback(bool includeSelectedText = true)
    {
        if (!includeSelectedText)
        {
            _lookupSelectionButton.IsEnabled = false;
            _copyButton.IsEnabled = _anchor is not null && _end is not null;
            _feedback.Text = UiText.Get("selection.dragging");
            _surface.InvalidateVisual();
            return;
        }

        var text = SelectedText;
        _lookupSelectionButton.IsEnabled = !string.IsNullOrWhiteSpace(text);
        _copyButton.IsEnabled = !string.IsNullOrWhiteSpace(text);
        _feedback.Text = text.Length == 0
            ? UiText.Get("selection.help")
            : UiText.Get("selection.selected", text.Length > 75 ? text[..75] + "…" : text.ReplaceLineEndings(" · "));
        _surface.InvalidateVisual();
    }

    private void CopySelection()
    {
        var text = SelectedText;
        if (string.IsNullOrWhiteSpace(text)) return;
        if (ClipboardHelper.TrySetText(text))
        {
            _feedback.Text = UiText.Get("selection.copied");
        }
        else
        {
            _feedback.Text = UiText.Get("common.clipboard.busy");
        }
    }

    private static Button CreateButton(string label, Brush text)
    {
        var button = FlatControls.CreateButton(label);
        button.Foreground = text;
        button.FontSize = 12.5;
        return button;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    private sealed class MapSurface(OcrSelectionOverlay owner, Color accent) : FrameworkElement
    {
        private readonly Brush _regionFill = FrozenBrush(accent, 18);
        private readonly Brush _hoverFill = FrozenBrush(accent, ContrastTheme.IsOn ? (byte)50 : (byte)90);
        private readonly Brush _selectionFill = FrozenBrush(accent, ContrastTheme.IsOn ? (byte)70 : (byte)115);
        private readonly Pen _border = new(FrozenBrush(accent, ContrastTheme.IsOn ? (byte)255 : (byte)155), ContrastTheme.IsOn ? 2 : 0.8);
        private readonly IReadOnlyList<OcrSelectionHighlight> _ambientHighlights =
            SelectAmbientHighlights(owner._selection.Highlights);
        private DrawingGroup? _staticLayer;
        private Size _staticLayerSize;

        protected override void OnRender(DrawingContext drawing)
        {
            drawing.DrawDrawing(GetStaticLayer());
            drawing.PushClip(new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight)));
            if (owner._hover is not null)
                DrawPolygon(drawing, _hoverFill, _border, owner._hoverPolygon);
            if (owner._anchor is not null && owner._end is not null)
                foreach (var polygon in owner._selection.GetSelectionHighlightPolygons(owner._anchor, owner._end))
                    DrawPolygon(drawing, _selectionFill, _border, polygon);
            drawing.Pop();
        }

        private DrawingGroup GetStaticLayer()
        {
            var size = new Size(ActualWidth, ActualHeight);
            if (_staticLayer is not null && size == _staticLayerSize) return _staticLayer;

            var layer = new DrawingGroup();
            using (var drawing = layer.Open())
            {
                drawing.DrawImage(owner._map.Screenshot, new Rect(0, 0, size.Width, size.Height));
                drawing.PushClip(new RectangleGeometry(new Rect(0, 0, size.Width, size.Height)));
                foreach (var highlight in _ambientHighlights)
                    DrawPolygon(drawing, _regionFill, null, highlight.ScreenPolygon);
                drawing.Pop();
            }

            layer.Freeze();
            _staticLayer = layer;
            _staticLayerSize = size;
            return layer;
        }

        private static IReadOnlyList<OcrSelectionHighlight> SelectAmbientHighlights(
            IReadOnlyList<OcrSelectionHighlight> highlights)
        {
            var hanHighlights = highlights
                .Where(highlight => ChineseDetector.ContainsHan(highlight.Text))
                .ToArray();
            if (hanHighlights.Length < 24) return highlights;

            var heights = hanHighlights
                .Select(highlight => highlight.ScreenBounds.Height)
                .OrderBy(height => height)
                .ToArray();
            var medianHanHeight = heights[heights.Length / 2];
            return highlights
                .Where(highlight =>
                    ChineseDetector.ContainsHan(highlight.Text) ||
                    (highlight.Text.Any(char.IsLetterOrDigit) &&
                     highlight.ScreenBounds.Height >= medianHanHeight * 0.8f))
                .ToArray();
        }

        private void DrawPolygon(
            DrawingContext drawing,
            Brush fill,
            Pen? pen,
            IReadOnlyList<OcrPoint> polygon)
        {
            if (polygon.Count < 3) return;
            var geometry = new StreamGeometry();
            using (var context = geometry.Open())
            {
                context.BeginFigure(ToLocal(polygon[0]), true, true);
                for (var index = 1; index < polygon.Count; index++)
                {
                    context.LineTo(ToLocal(polygon[index]), true, false);
                }
            }
            geometry.Freeze();
            drawing.DrawGeometry(fill, pen, geometry);
        }

        private Point ToLocal(OcrPoint point)
        {
            var screen = owner._map.ScreenBounds;
            return new Point(
                (point.X - screen.X) * ActualWidth / screen.Width,
                (point.Y - screen.Y) * ActualHeight / screen.Height);
        }

        private static Brush FrozenBrush(Color color, byte alpha)
        {
            color.A = alpha;
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }
    }
}
