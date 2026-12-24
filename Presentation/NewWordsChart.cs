using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using ChineseView.Vocabulary;

namespace ChineseView.Presentation;

/// <summary>How many words were looked up for the first time on each of the last seven days.</summary>
internal sealed class NewWordsChart : Grid
{
    private const int Days = 7;
    private const double BarHeight = 76;

    /// <param name="animated">Only the first time: a new word must not move all the bars.</param>
    public NewWordsChart(IReadOnlyList<SeenWord> words, DateTime today, Brush text, Brush muted, Brush line, Brush accent, bool animated)
    {
        var counts = Count(words, today);
        var total = counts.Sum();
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = 150 });
        ColumnDefinitions.Add(new ColumnDefinition());
        var summary = new StackPanel { Margin = new Thickness(0, 0, 24, 0), VerticalAlignment = VerticalAlignment.Bottom };
        summary.Children.Add(new TextBlock { Text = $"{total:N0}", FontSize = 40, FontWeight = FontWeights.SemiBold, Foreground = accent, Margin = new Thickness(0, 0, 0, -2) });
        summary.Children.Add(new TextBlock { Text = UiText.Get("home.new.week"), Foreground = text, Margin = new Thickness(0, 0, 0, 6) });
        foreach (var note in new[]
                 {
                     UiText.Get("home.new.today", $"{counts[^1]:N0}"), UiText.Get("home.new.total", $"{words.Count:N0}"),
                     UiText.Get("home.new.saved", $"{words.Count(word => word.IsSaved):N0}")
                 })
            summary.Children.Add(new TextBlock { Text = note, FontSize = 12, Foreground = muted });
        Children.Add(summary);

        var bars = new UniformGrid { Rows = 1, VerticalAlignment = VerticalAlignment.Bottom, MaxWidth = 330, HorizontalAlignment = HorizontalAlignment.Stretch };
        var names = CultureInfo.GetCultureInfo(UiText.Code).DateTimeFormat;
        var highest = Math.Max(1, counts.Max());
        for (var index = 0; index < Days; index++)
        {
            var isToday = index == Days - 1;
            var count = counts[index];
            var bar = new Border
            {
                Height = count == 0 ? 3 : Math.Max(6, BarHeight * count / highest),
                Width = 22,
                CornerRadius = count == 0 ? new CornerRadius(1.5) : new CornerRadius(4, 4, 0, 0),
                Background = count == 0 ? line : accent,
                Opacity = isToday || count == 0 || ContrastTheme.IsOn ? 1 : 0.55
            };
            if (animated && count > 0) Motion.Grow(bar, 60 + 45 * index);
            var day = today.AddDays(index - Days + 1);
            bars.Children.Add(new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Bottom,
                Children =
                {
                    new TextBlock { Text = count == 0 ? " " : $"{count:N0}", FontSize = 12, Foreground = text, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 0, 0, 3) },
                    bar,
                    new TextBlock
                    {
                        Text = names.GetAbbreviatedDayName(day.DayOfWeek), FontSize = 12, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 5, 0, 0),
                        Foreground = isToday ? text : muted, FontWeight = isToday ? FontWeights.SemiBold : FontWeights.Normal
                    }
                }
            });
        }

        SetColumn(bars, 1);
        Children.Add(bars);
        AutomationProperties.SetName(this, $"{total:N0} {UiText.Get("home.new.week")}");
    }

    /// <summary>The last one is today.</summary>
    public static int[] Count(IReadOnlyList<SeenWord> words, DateTime today)
    {
        var counts = new int[Days];
        foreach (var word in words)
        {
            var ago = (today - word.FirstSeen.LocalDateTime.Date).Days;
            if (ago is >= 0 and < Days) counts[Days - 1 - ago]++;
        }

        return counts;
    }
}
