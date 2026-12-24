using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using ChineseView.Platform;
using ChineseView.Services;
using ChineseView.Settings;
using ChineseView.Utilities;
using ShapePath = System.Windows.Shapes.Path;

namespace ChineseView.Presentation;

public sealed class StrokeOrderWindow : Window
{
    private readonly StrokeOrderService _service;
    private readonly string[] _characters;
    private readonly Canvas _strokeCanvas;
    private readonly WrapPanel _characterSelector;
    private readonly TextBlock _status;
    private readonly Button _playButton;
    private readonly Button _previousStrokeButton;
    private readonly Button _nextStrokeButton;
    private readonly DispatcherTimer _animationTimer;
    private readonly Brush _accentBrush;
    private readonly Brush _primaryBrush;
    private readonly Brush _mutedBrush;
    private readonly SolidColorBrush _paperBrush;
    private readonly FontFamily _hanziFont;
    private readonly List<ShapePath> _strokePaths = [];
    private readonly List<TextBlock> _strokeNumbers = [];
    private CancellationTokenSource? _loadCancellation;
    private int _selectedCharacterIndex;
    private int _visibleStrokeCount;

    public StrokeOrderWindow(
        string word,
        StrokeOrderService service,
        AppSettings? settings = null,
        int selectedCharacterIndex = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(word);
        ArgumentNullException.ThrowIfNull(service);

        _service = service;
        _characters = word.EnumerateRunes()
            .Where(ChineseDetector.IsHan)
            .Select(rune => rune.ToString())
            .ToArray();
        if (_characters.Length == 0)
        {
            _characters = [word.EnumerateRunes().First().ToString()];
        }
        _selectedCharacterIndex = Math.Clamp(
            selectedCharacterIndex,
            0,
            _characters.Length - 1);

        var normalized = (settings ?? AppSettings.CreateDefault()).NormalizedClone();
        var palette = PopupPalette.For(normalized.Theme);
        _accentBrush = new SolidColorBrush(PopupPalette.GetAccent(normalized));
        _primaryBrush = new SolidColorBrush(palette.Text);
        _mutedBrush = new SolidColorBrush(palette.Muted);
        // The strokes are drawn on white paper, unless Windows has colors for everything.
        _paperBrush = new SolidColorBrush(ContrastTheme.Current?.Page ?? Colors.White);
        _hanziFont = normalized.CreateHanziFont();

        Title = UiText.Get("strokes.title", word);
        Width = 400;
        SizeToContent = SizeToContent.Height;
        MaxHeight = Math.Min(590, SystemParameters.WorkArea.Height - 16);
        WindowStartupLocation = WindowStartupLocation.Manual;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Foreground = _primaryBrush;
        FontFamily = new FontFamily("Segoe UI");
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;

        _characterSelector = new WrapPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 10)
        };
        _strokeCanvas = new Canvas
        {
            Width = 1024,
            Height = 1024,
            Background = Brushes.Transparent
        };
        _status = new TextBlock
        {
            Margin = new Thickness(0, 10, 0, 0),
            Foreground = _mutedBrush,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };
        _playButton = CreateButton(UiText.Get("strokes.play"));
        _previousStrokeButton = CreateButton(UiText.Get("strokes.previous"));
        _nextStrokeButton = CreateButton(UiText.Get("strokes.next"));
        _playButton.Click += (_, _) => Replay();
        _previousStrokeButton.Click += (_, _) => ShowPreviousStroke();
        _nextStrokeButton.Click += (_, _) => ShowNextStroke();

        _animationTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(480)
        };
        _animationTimer.Tick += (_, _) => ShowNextStroke();

        Content = BuildLayout(palette);
        BuildCharacterSelector();
        SourceInitialized += (_, _) => ConfigureAsPopupWindow();
        Loaded += async (_, _) => await LoadCharacterAsync(_selectedCharacterIndex);
        Closed += (_, _) =>
        {
            _animationTimer.Stop();
            _loadCancellation?.Cancel();
            _loadCancellation?.Dispose();
        };
    }

    public void ShowAdjacentTo(Window anchor)
    {
        ArgumentNullException.ThrowIfNull(anchor);

        Opacity = 0;
        if (!IsVisible)
        {
            Show();
        }

        UpdateLayout();
        PositionAdjacentTo(anchor);
        Opacity = 1;
    }

    private UIElement BuildLayout(PopupPalette palette)
    {
        var borderColor = palette.Line;
        var root = new Grid { Margin = new Thickness(18, 15, 18, 15) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        Grid.SetRow(_characterSelector, 1);
        root.Children.Add(_characterSelector);

        var drawingSurface = new Grid
        {
            Width = 300,
            Height = 300
        };
        var guideCanvas = CreateGuideCanvas(borderColor, _paperBrush);
        drawingSurface.Children.Add(new Viewbox
        {
            Stretch = Stretch.Uniform,
            Child = guideCanvas
        });
        drawingSurface.Children.Add(new Viewbox
        {
            Stretch = Stretch.Uniform,
            Child = _strokeCanvas
        });
        var drawingBorder = new Border
        {
            Padding = new Thickness(8),
            CornerRadius = new CornerRadius(12),
            Background = _paperBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = drawingSurface
        };
        Grid.SetRow(drawingBorder, 2);
        root.Children.Add(drawingBorder);

        var controls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 12, 0, 0)
        };
        controls.Children.Add(_previousStrokeButton);
        controls.Children.Add(_playButton);
        controls.Children.Add(_nextStrokeButton);
        Grid.SetRow(controls, 3);
        root.Children.Add(controls);

        Grid.SetRow(_status, 4);
        root.Children.Add(_status);
        return new Border
        {
            Padding = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(palette.Line),
            Background = new SolidColorBrush(palette.Background),
            Child = root,
            Effect = new DropShadowEffect
            {
                BlurRadius = 14,
                ShadowDepth = 2,
                Opacity = 0.3
            }
        };
    }

    private Canvas CreateGuideCanvas(Color borderColor, Brush paper)
    {
        var canvas = new Canvas
        {
            Width = 1024,
            Height = 1024,
            Background = paper
        };
        var brush = new SolidColorBrush(borderColor) { Opacity = 0.55 };
        AddGuide(512, 0, 512, 1024);
        AddGuide(0, 512, 1024, 512);
        AddGuide(0, 0, 1024, 1024);
        AddGuide(1024, 0, 0, 1024);
        return canvas;

        void AddGuide(double x1, double y1, double x2, double y2)
        {
            canvas.Children.Add(new Line
            {
                X1 = x1,
                Y1 = y1,
                X2 = x2,
                Y2 = y2,
                Stroke = brush,
                StrokeThickness = 2,
                StrokeDashArray = [8, 8]
            });
        }
    }

    private void BuildCharacterSelector()
    {
        _characterSelector.Children.Clear();
        for (var index = 0; index < _characters.Length; index++)
        {
            var characterIndex = index;
            var button = CreateButton(_characters[index]);
            button.FontFamily = _hanziFont;
            button.FontSize = 24;
            button.Click += async (_, _) => await LoadCharacterAsync(characterIndex);
            _characterSelector.Children.Add(button);
        }

        UpdateCharacterSelector();
    }

    private async Task LoadCharacterAsync(int index)
    {
        if (index < 0 || index >= _characters.Length)
        {
            return;
        }

        _selectedCharacterIndex = index;
        UpdateCharacterSelector();
        _animationTimer.Stop();
        _strokeCanvas.Children.Clear();
        _strokePaths.Clear();
        _strokeNumbers.Clear();
        _visibleStrokeCount = 0;
        SetControlsEnabled(false);
        _status.Text = UiText.Get("strokes.loading", _characters[index]);

        _loadCancellation?.Cancel();
        _loadCancellation?.Dispose();
        var loadCancellation = new CancellationTokenSource();
        _loadCancellation = loadCancellation;
        var cancellationToken = loadCancellation.Token;

        try
        {
            var data = await _service.FindAsync(
                _characters[index],
                cancellationToken);
            if (cancellationToken.IsCancellationRequested ||
                !ReferenceEquals(_loadCancellation, loadCancellation))
            {
                return;
            }

            if (data is null)
            {
                _status.Text = _service.IsAvailable
                    ? UiText.Get("strokes.none", _characters[index])
                    : UiText.Get("strokes.missingFile");
                return;
            }

            BuildStrokes(data);
            SetControlsEnabled(true);
            Replay();
            _ = PreloadWordCharactersAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            _status.Text = UiText.Get("strokes.failed", exception.Message);
        }
    }

    private async Task PreloadWordCharactersAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _service.PreloadAsync(_characters, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch
        {
            // Preloading is only an optimization; the selected character has
            // already loaded and later clicks can retry normally.
        }
    }

    private void BuildStrokes(StrokeOrderData data)
    {
        for (var index = 0; index < data.Strokes.Count; index++)
        {
            var path = new ShapePath
            {
                Data = Geometry.Parse(data.Strokes[index]),
                Fill = _accentBrush,
                Stretch = Stretch.None,
                RenderTransform = new MatrixTransform(1, 0, 0, -1, 0, 900),
                Visibility = Visibility.Collapsed
            };
            _strokePaths.Add(path);
            _strokeCanvas.Children.Add(path);

            var number = new TextBlock
            {
                Text = (index + 1).ToString(),
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 34,
                FontWeight = FontWeights.Bold,
                Foreground = ContrastTheme.IsOn ? _primaryBrush : new SolidColorBrush(Color.FromRgb(239, 68, 68)),
                Background = new SolidColorBrush(_paperBrush.Color) { Opacity = 0.76 },
                Visibility = Visibility.Collapsed
            };
            var point = index < data.Medians.Count
                ? data.Medians[index].FirstOrDefault()
                : null;
            Canvas.SetLeft(number, Math.Clamp((point?.X ?? 512) - 17, 0, 980));
            Canvas.SetTop(number, Math.Clamp(900 - (point?.Y ?? 450) - 20, 0, 980));
            _strokeNumbers.Add(number);
            _strokeCanvas.Children.Add(number);
        }

        UpdateStatus();
    }

    private void Replay()
    {
        _animationTimer.Stop();
        _visibleStrokeCount = 0;
        foreach (var path in _strokePaths)
        {
            path.Visibility = Visibility.Collapsed;
        }

        foreach (var number in _strokeNumbers)
        {
            number.Visibility = Visibility.Collapsed;
        }

        UpdateStatus();
        if (_strokePaths.Count > 0)
        {
            _animationTimer.Start();
        }
    }

    private void ShowNextStroke()
    {
        if (_visibleStrokeCount >= _strokePaths.Count)
        {
            _animationTimer.Stop();
            return;
        }

        _strokePaths[_visibleStrokeCount].Visibility = Visibility.Visible;
        _strokeNumbers[_visibleStrokeCount].Visibility = Visibility.Visible;
        _visibleStrokeCount++;
        UpdateStatus();
        if (_visibleStrokeCount >= _strokePaths.Count)
        {
            _animationTimer.Stop();
        }
    }

    private void ShowPreviousStroke()
    {
        _animationTimer.Stop();
        if (_visibleStrokeCount <= 0)
        {
            return;
        }

        _visibleStrokeCount--;
        _strokePaths[_visibleStrokeCount].Visibility = Visibility.Collapsed;
        _strokeNumbers[_visibleStrokeCount].Visibility = Visibility.Collapsed;
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        _status.Text = _strokePaths.Count == 0
            ? string.Empty
            : UiText.Get("strokes.progress",
                _characters[_selectedCharacterIndex], _visibleStrokeCount, _strokePaths.Count);
    }

    private void UpdateCharacterSelector()
    {
        for (var index = 0; index < _characterSelector.Children.Count; index++)
        {
            if (_characterSelector.Children[index] is not Button button)
            {
                continue;
            }

            var selected = index == _selectedCharacterIndex;
            button.Foreground = selected ? _accentBrush : _mutedBrush;
        }
    }

    private void SetControlsEnabled(bool enabled)
    {
        _playButton.IsEnabled = enabled;
        _previousStrokeButton.IsEnabled = enabled;
        _nextStrokeButton.IsEnabled = enabled;
    }

    private Button CreateButton(string text)
    {
        var button = FlatControls.CreateButton(text);
        button.Foreground = _mutedBrush;
        return button;
    }

    private void PositionAdjacentTo(Window anchor)
    {
        var anchorHandle = new WindowInteropHelper(anchor).Handle;
        var handle = new WindowInteropHelper(this).Handle;
        if (anchorHandle == IntPtr.Zero ||
            handle == IntPtr.Zero ||
            !NativeMethods.GetWindowRect(anchorHandle, out var anchorRectangle))
        {
            Left = anchor.Left + anchor.ActualWidth + 8;
            Top = anchor.Top;
            return;
        }

        var center = new NativeMethods.NativePoint(
            anchorRectangle.Left +
            (anchorRectangle.Right - anchorRectangle.Left) / 2,
            anchorRectangle.Top +
            (anchorRectangle.Bottom - anchorRectangle.Top) / 2);
        var monitor = NativeMethods.MonitorFromPoint(
            center,
            NativeMethods.DefaultToNearestMonitor);
        var monitorInformation = new NativeMethods.MonitorInformation
        {
            Size = (uint)Marshal.SizeOf<NativeMethods.MonitorInformation>()
        };
        var workArea = monitor != IntPtr.Zero &&
            NativeMethods.GetMonitorInfo(monitor, ref monitorInformation)
                ? monitorInformation.WorkArea
                : new NativeMethods.NativeRectangle
                {
                    Left = 0,
                    Top = 0,
                    Right = (int)SystemParameters.PrimaryScreenWidth,
                    Bottom = (int)SystemParameters.PrimaryScreenHeight
                };

        var dpi = NativeMethods.GetDpiForWindow(handle);
        var scale = dpi == 0 ? 1d : dpi / 96d;
        var popupWidth = ActualWidth * scale;
        var popupHeight = ActualHeight * scale;
        const double gap = 8;

        var availableRight = workArea.Right - anchorRectangle.Right;
        var availableLeft = anchorRectangle.Left - workArea.Left;
        double left;
        if (availableRight >= popupWidth + gap)
        {
            left = anchorRectangle.Right + gap;
        }
        else if (availableLeft >= popupWidth + gap)
        {
            left = anchorRectangle.Left - popupWidth - gap;
        }
        else
        {
            left = availableRight >= availableLeft
                ? workArea.Right - popupWidth - gap
                : workArea.Left + gap;
        }

        var top = Math.Clamp(
            (double)anchorRectangle.Top,
            workArea.Top + gap,
            Math.Max(workArea.Top + gap, workArea.Bottom - popupHeight - gap));
        left = Math.Clamp(
            left,
            workArea.Left + gap,
            Math.Max(workArea.Left + gap, workArea.Right - popupWidth - gap));

        NativeMethods.SetWindowPos(
            handle,
            IntPtr.Zero,
            (int)Math.Round(left),
            (int)Math.Round(top),
            0,
            0,
            NativeMethods.DoNotResizeWindow |
            NativeMethods.DoNotChangeZOrder |
            NativeMethods.DoNotActivateWindow);
    }

    private void ConfigureAsPopupWindow()
    {
        var handle = new WindowInteropHelper(this).Handle;
        var style = NativeMethods.GetWindowLong(
            handle,
            NativeMethods.ExtendedWindowStyleIndex);
        NativeMethods.SetWindowLong(
            handle,
            NativeMethods.ExtendedWindowStyleIndex,
            style |
            NativeMethods.ExtendedStyleToolWindow |
            NativeMethods.ExtendedStyleNoActivate);
    }

}
