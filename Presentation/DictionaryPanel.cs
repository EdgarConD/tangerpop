using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using ChineseView.Dictionary;

namespace ChineseView.Presentation;

/// <summary>
/// The dictionaries that can be downloaded. The first run has a box to choose each
/// one; the settings have a button that acts at once.
/// </summary>
internal sealed class DictionaryPanel : StackPanel
{
    private readonly OptionalDictionaries _dictionaries;
    private readonly Brush _textBrush;
    private readonly Brush _mutedBrush;
    private readonly List<Row> _rows = [];

    /// <summary>Raised when a box is ticked or cleared.</summary>
    public event Action? ChoiceChanged;

    public DictionaryPanel(OptionalDictionaries dictionaries, Brush textBrush, Brush mutedBrush, bool choosing)
    {
        _dictionaries = dictionaries;
        _textBrush = textBrush;
        _mutedBrush = mutedBrush;
        Children.Add(CreateText(UiText.Get("dictionaries.note"), 12, _mutedBrush));
        if (UiText.Code != "en" && dictionaries.Catalog.All(package => package.Code != UiText.Code))
        {
            var none = CreateText(UiText.Get("dictionaries.none", UiText.Get("language.name")), 12, _textBrush);
            none.Margin = new Thickness(0, 6, 0, 0);
            Children.Add(none);
        }

        foreach (var package in dictionaries.Catalog) AddRow(package, choosing);
        Refresh();
        Loaded += (_, _) =>
        {
            _dictionaries.Changed += Refresh;
            Refresh();
        };
        Unloaded += (_, _) => _dictionaries.Changed -= Refresh;
    }

    /// <summary>The ticked dictionaries that are not installed yet.</summary>
    public IReadOnlyList<DictionaryPackage> Chosen => _rows
        .Where(row => row.Box?.IsChecked == true && !_dictionaries.IsInstalled(row.Package))
        .Select(row => row.Package)
        .ToArray();

    public void Choose(IEnumerable<string> codes)
    {
        foreach (var row in _rows.Where(row => codes.Contains(row.Package.Code)))
            if (row.Box is not null) row.Box.IsChecked = true;
    }

    public static string DescribeSize(long bytes) => $"{Math.Max(1, bytes / 1_000_000d):0} MB";

    private void AddRow(DictionaryPackage package, bool choosing)
    {
        var text = new StackPanel();
        text.Children.Add(CreateText(package.Language, 13.5, _textBrush));
        text.Children.Add(CreateText(
            UiText.Get("dictionaries.details", $"{package.Entries:N0}", package.Name, package.License), 12, _mutedBrush));
        if (package.MachineTranslated)
            text.Children.Add(CreateText(UiText.Get("dictionaries.machine"), 12, _mutedBrush));
        var status = CreateText(string.Empty, 12, _mutedBrush);
        text.Children.Add(status);
        var progress = new ProgressBar { Maximum = 1, Height = 4, Margin = new Thickness(0, 4, 0, 0) };
        AutomationProperties.SetName(progress, package.Language);
        text.Children.Add(progress);

        CheckBox? box = null;
        Button? button = null;
        if (choosing)
        {
            box = new CheckBox
            {
                Content = text,
                Margin = new Thickness(0, 6, 0, 6),
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            AutomationProperties.SetName(box, package.Language);
            box.Checked += (_, _) => ChoiceChanged?.Invoke();
            box.Unchecked += (_, _) => ChoiceChanged?.Invoke();
            Children.Add(box);
        }
        else
        {
            button = FlatControls.CreateButton(string.Empty);
            button.Padding = new Thickness(12, 6, 12, 6);
            button.Foreground = _mutedBrush;
            button.Focusable = true;
            button.VerticalAlignment = VerticalAlignment.Center;
            button.Margin = new Thickness(12, 0, 0, 0);
            button.Click += (_, _) =>
            {
                if (_dictionaries.GetProgress(package) is not null) _dictionaries.Cancel(package);
                else if (_dictionaries.IsInstalled(package)) _dictionaries.Delete(package);
                else _ = _dictionaries.InstallAsync(package);
            };
            DockPanel.SetDock(button, Dock.Right);
            var line = new DockPanel { Margin = new Thickness(0, 6, 0, 6) };
            line.Children.Add(button);
            line.Children.Add(text);
            Children.Add(line);
        }

        _rows.Add(new Row(package, status, progress, box, button));
    }

    private void Refresh()
    {
        foreach (var row in _rows)
        {
            var package = row.Package;
            var installed = _dictionaries.IsInstalled(package);
            var progress = _dictionaries.GetProgress(package);
            var error = _dictionaries.GetError(package);
            row.Status.Foreground = error is null ? _mutedBrush : PopupPalette.WarningBrush;
            row.Status.Text = error ?? progress switch
            {
                >= 1 => UiText.Get("dictionaries.preparing"),
                { } value => UiText.Get("dictionaries.downloading", $"{value:P0}"),
                _ when installed => UiText.Get(
                    "dictionaries.installed", DescribeSize(_dictionaries.GetDiskBytes(package))),
                _ => UiText.Get(
                    "dictionaries.size", DescribeSize(package.DownloadBytes), DescribeSize(package.DiskBytes))
            };
            row.Progress.Visibility = progress is null ? Visibility.Collapsed : Visibility.Visible;
            row.Progress.Value = progress ?? 0;
            row.Progress.IsIndeterminate = progress >= 1;
            if (row.Box is not null)
            {
                row.Box.IsEnabled = !installed && progress is null;
                if (installed) row.Box.IsChecked = true;
            }

            if (row.Button is null) continue;
            var action = progress is not null ? UiText.Get("settings.cancel")
                : installed ? UiText.Get("dictionaries.delete")
                : UiText.Get("dictionaries.download");
            row.Button.Content = action;
            AutomationProperties.SetName(row.Button, $"{action}: {package.Language}");
        }
    }

    private static TextBlock CreateText(string text, double size, Brush brush) => new()
    {
        Text = text, FontSize = size, Foreground = brush, TextWrapping = TextWrapping.Wrap
    };

    private sealed record Row(
        DictionaryPackage Package, TextBlock Status, ProgressBar Progress, CheckBox? Box, Button? Button);
}
