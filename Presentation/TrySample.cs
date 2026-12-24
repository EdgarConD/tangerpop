using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using ChineseView.Models;
using ChineseView.Settings;

namespace ChineseView.Presentation;

/// <summary>
/// A sentence to try the application on, with the option that looks up without the shortcut.
/// It is the only place of its own windows where resting the cursor looks up a word.
/// </summary>
internal sealed class TrySample : StackPanel
{
    private const string Sentence = "我和朋友在图书馆学习。";
    private const string SentenceTraditional = "我和朋友在圖書館學習。";
    private readonly TextBox _sentence;
    private readonly TextBlock _hint;

    public TrySample(AppSettings settings, Brush text, Brush muted, Brush line, Brush accent, Brush page)
    {
        _hint = new TextBlock { FontSize = 12, Foreground = muted, TextWrapping = TextWrapping.Wrap };
        // A text box tells Windows where each character is; a label does not.
        _sentence = new TextBox
        {
            Text = settings.PrefersTraditional ? SentenceTraditional : Sentence,
            FontFamily = settings.CreateHanziFont(),
            FontSize = 26,
            Foreground = text,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Margin = new Thickness(0, 6, 0, 0),
            IsReadOnly = true,
            IsTabStop = false,
            Style = null
        };
        Children.Add(new Border
        {
            Child = new StackPanel { Children = { _hint, _sentence } },
            BorderBrush = line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(16, 12, 16, 14)
        });
        var hover = FlatControls.CreateSwitch(
            UiText.Get("settings.hover"), UiText.Get("settings.hover.note"), settings.EnableHoverLookup, text, muted, accent, page);
        hover.Margin = new Thickness(0, 14, 0, 0);
        hover.Click += (_, _) =>
        {
            ShowHint(hover.IsChecked == true);
            Motion.Fade(_hint, 0, 1);
            HoverChanged?.Invoke(hover.IsChecked == true);
        };
        Children.Add(hover);
        ShowHint(settings.EnableHoverLookup);
    }

    public event Action<bool>? HoverChanged;

    /// <param name="point">In pixels of the screen.</param>
    public bool Contains(ScreenPoint point) =>
        _sentence.IsVisible && PresentationSource.FromVisual(_sentence) is not null &&
        new Rect(_sentence.RenderSize).Contains(_sentence.PointFromScreen(new Point(point.X, point.Y)));

    private void ShowHint(bool withHover)
    {
        _hint.Text = UiText.Get(withHover ? "setup.guide.try.hover" : "setup.guide.try");
        AutomationProperties.SetName(_sentence, _hint.Text);
    }
}
