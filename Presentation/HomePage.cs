using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using ChineseView.Language;
using ChineseView.Models;
using ChineseView.Settings;
using ChineseView.Vocabulary;

namespace ChineseView.Presentation;

/// <summary>
/// The first section. It finds a word that is not on the screen, and without a search it has the
/// saved words and how many new ones there are, next to the button that pauses the application.
/// The popup shows the word that is chosen.
/// </summary>
public sealed class HomePage : AppPage
{
    private const double PopupWidth = 440;
    private const int Rows = 5;
    private readonly Func<string, IReadOnlyList<WordSearchSection>> _find;
    private readonly Func<WordSearchHit, WordCard> _createCard;
    private readonly Func<IReadOnlyList<SeenWord>>? _readWords;
    private readonly Func<SeenWord, WordCard>? _createSeenCard;
    private readonly TextBox _query = new() { FontSize = 16, MaxLength = 200, Padding = new Thickness(12, 8, 12, 9), VerticalContentAlignment = VerticalAlignment.Center };
    private readonly ListBox _list = new();
    private readonly TextBlock _note;
    private readonly TextBlock _help;
    private readonly ScrollViewer _start;
    private readonly CheckBox _running;
    private readonly CheckBox _hover;
    private readonly CheckBox _liveText;
    private readonly TextBlock _state;
    private readonly TextBlock _stateNote;
    private readonly Button _image;
    private readonly ItemsControl _saved;
    private readonly TextBlock _nothingSaved;
    private readonly TextBlock _recentTitle;
    private readonly ItemsControl _recent;
    private readonly FrameworkElement _searchArea;
    private readonly StackPanel _savedArea;
    private readonly StackPanel _powerArea;
    private readonly StackPanel _waysArea;
    private readonly StackPanel _new = new() { Margin = new Thickness(0, 26, 0, 0) };
    private readonly Brush _textBrush;
    private readonly Brush _mutedBrush;
    private readonly Brush _lineBrush;
    private readonly Brush _accentBrush;
    private IReadOnlyList<SeenWord>? _words;
    private readonly DispatcherTimer _typing = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(180) };
    private int _search;

    /// <param name="find">It runs outside of the thread of the window.</param>
    /// <param name="readWords">All the words, the most recent first, or nothing without a list of words.</param>
    public HomePage(
        AppSettings settings,
        Func<string, IReadOnlyList<WordSearchSection>> find,
        Func<WordSearchHit, WordCard> createCard,
        Func<IReadOnlyList<SeenWord>>? readWords = null,
        Func<SeenWord, WordCard>? createSeenCard = null,
        bool isPaused = false)
    {
        _find = find;
        _createCard = createCard;
        _readWords = readWords;
        _createSeenCard = createSeenCard;
        var palette = PopupPalette.For(settings.Theme);
        var text = new SolidColorBrush(palette.Text);
        var muted = new SolidColorBrush(palette.Muted);
        var accent = new SolidColorBrush(PopupPalette.GetAccent(settings));
        var line = new SolidColorBrush(palette.Line);
        var panel = new SolidColorBrush(palette.Background);
        (_textBrush, _mutedBrush, _lineBrush, _accentBrush) = (text, muted, line, accent);
        Foreground = text;

        var hint = CreateNote(UiText.Get("search.hint"), muted);
        hint.FontSize = 16;
        hint.Margin = new Thickness(16, 0, 0, 1);
        hint.VerticalAlignment = VerticalAlignment.Center;
        hint.IsHitTestVisible = false;
        AutomationProperties.SetName(_query, UiText.Get("search.hint"));
        _query.TextChanged += (_, _) =>
        {
            hint.Visibility = _query.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;
            _typing.Stop();
            _typing.Start();
            QueryChanged?.Invoke();
        };
        _typing.Tick += async (_, _) => await SearchAsync();
        var box = new Grid { Margin = new Thickness(0, 0, 0, 12), Children = { _query, hint } };
        _searchArea = box;

        _note = CreateNote(UiText.Get("words.empty.filter"), muted);
        _note.Margin = new Thickness(24, 24, 24, 0);
        _note.TextAlignment = TextAlignment.Center;
        _note.Visibility = Visibility.Collapsed;

        var all = FlatControls.CreateButton(UiText.Get("home.recent.all"));
        all.Foreground = accent;
        all.Focusable = true;
        all.Margin = new Thickness(0, 0, -8, 0);
        all.Click += (_, _) => WordsRequested?.Invoke();
        DockPanel.SetDock(all, Dock.Right);
        _nothingSaved = CreateNote(UiText.Get("home.saved.empty"), muted);
        _nothingSaved.Margin = new Thickness(0, 4, 0, 0);
        _saved = CreateWords();
        _recentTitle = CreateTitle(UiText.Get("home.recent"));
        _recentTitle.Margin = new Thickness(0, 22, 0, 4);
        _recent = CreateWords();
        _help = CreateNote(UiText.Get("search.start"), muted);
        _savedArea = new StackPanel
        {
            Children = { new DockPanel { Margin = new Thickness(0, 0, 0, 4), Children = { all, CreateTitle(UiText.Get("home.saved")) } }, _saved, _nothingSaved }
        };
        _start = new ScrollViewer
        {
            Focusable = false,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = new StackPanel
            {
                // The rows reach out of the text, for when the cursor is over one.
                Margin = new Thickness(10, 6, 10, 20),
                Children =
                {
                    _savedArea, _recentTitle, _recent, _new, _help
                }
            },
            Margin = new Thickness(-10, 0, -10, 0)
        };
        if (readWords is null) _savedArea.Visibility = Visibility.Collapsed;

        _running = new CheckBox
        {
            Width = 104,
            Height = 104,
            MinWidth = 0,
            HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = muted,
            BorderBrush = accent,
            Background = panel,
            Cursor = Cursors.Hand,
            Template = (ControlTemplate)Templates["Power"]
        };
        AutomationProperties.SetName(_running, AppInfo.Name);
        _running.Click += (_, _) => PauseChanged?.Invoke(_running.IsChecked != true);
        _running.Checked += (_, _) => AnimateState(isOn: true);
        _running.Unchecked += (_, _) => AnimateState(isOn: false);
        _state = new TextBlock { FontSize = 17, FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 3) };
        _stateNote = CreateNote(string.Empty, muted);
        _stateNote.FontSize = 12;
        // Two lines, so that nothing below moves when the text changes.
        _stateNote.MinHeight = 32;
        _stateNote.TextAlignment = TextAlignment.Center;
        _hover = CreateSwitch(UiText.Get("settings.hover"), isOn => HoverChanged?.Invoke(isOn));
        _liveText = CreateSwitch(UiText.Get("settings.liveText"), isOn => LiveTextChanged?.Invoke(isOn));
        _image = new Button
        {
            Content = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = UiText.Get("settings.shortcuts.image"), FontSize = 12.5 },
                    new TextBlock { Text = $"{settings.GetShortcuts()[HotKeyCommand.SelectImage]}", FontSize = 12, Foreground = muted }
                }
            },
            Foreground = text,
            BorderBrush = muted,
            // The theme leaves a button as wide as its text.
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(-10, 2, -10, 0),
            Cursor = Cursors.Hand,
            Template = (ControlTemplate)Templates["Action"]
        };
        AutomationProperties.SetName(_image, UiText.Get("settings.shortcuts.image"));
        _image.Click += (_, _) => ImageRequested?.Invoke();
        _powerArea = new StackPanel { Children = { _running, _state, _stateNote } };
        _waysArea = new StackPanel { Children = { _hover, _liveText, _image } };
        var state = new Border
        {
            Width = 236,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(32, 0, 0, 20),
            Padding = new Thickness(20, 22, 20, 12),
            CornerRadius = new CornerRadius(14),
            Background = panel,
            BorderBrush = line,
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Children =
                {
                    _powerArea,
                    new Border { Height = 1, Background = line, Margin = new Thickness(0, 18, 0, 10) },
                    _waysArea
                }
            }
        };

        TextBlock CreateTitle(string title) => new()
        {
            Text = title, FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center
        };

        CheckBox CreateSwitch(string title, Action<bool> changed)
        {
            var option = FlatControls.CreateSwitch(title, null, value: false, text, muted, accent, panel);
            option.FontSize = 12.5;
            option.Click += (_, _) => changed(option.IsChecked == true);
            return option;
        }

        ItemsControl CreateWords()
        {
            var words = new ItemsControl { Focusable = false, Margin = new Thickness(-10, 0, -10, 0), ItemTemplate = (DataTemplate)Templates["Recent"] };
            words.AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, new RoutedEventHandler((_, eventArgs) =>
            {
                if (eventArgs.OriginalSource is Button { DataContext: WordCard card } button) SeenWordChosen?.Invoke(card.Seen, FindPlace(button));
            }));
            return words;
        }

        _list.Background = Brushes.Transparent;
        _list.BorderThickness = new Thickness(0);
        _list.Padding = new Thickness(0, 0, 0, 8);
        _list.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        _list.ItemTemplate = (DataTemplate)Templates["Word"];
        _list.ItemContainerStyle = ContrastTheme.IsOn ? CreateOutlinedRow() : (Style)Templates["Row"];
        _list.GroupStyle.Add(new GroupStyle { HeaderTemplate = (DataTemplate)Templates["Section"] });
        _list.Visibility = Visibility.Collapsed;
        Resources["Accent"] = accent;
        Resources["Muted"] = muted;
        Resources["RecentText"] = text;
        Resources["Action"] = Templates["Action"];
        Resources["Hanzi"] = settings.CreateHanziFont();
        AutomationProperties.SetName(_list, UiText.Get("search.title"));
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetIsVirtualizingWhenGrouping(_list, true);
        VirtualizingPanel.SetVirtualizationMode(_list, VirtualizationMode.Recycling);
        _list.PreviewMouseLeftButtonUp += (_, eventArgs) =>
        {
            if (eventArgs.OriginalSource is FrameworkElement { DataContext: Row row }) Choose(row);
            else if (eventArgs.OriginalSource is FrameworkContentElement { DataContext: Row text }) Choose(text);
        };

        var root = new DockPanel { MaxWidth = 900, Margin = new Thickness(36, 26, 32, 0) };
        DockPanel.SetDock(state, Dock.Right);
        root.Children.Add(state);
        DockPanel.SetDock(box, Dock.Top);
        root.Children.Add(box);
        root.Children.Add(new Grid { Children = { _start, _list, _note } });
        Content = root;

        PreviewKeyDown += OnPreviewKeyDown;
        ShowState(settings, isPaused);
        RefreshWords();
    }

    /// <summary>A word was chosen. The point is where its popup fits, in pixels of the screen.</summary>
    public event Action<WordSearchHit, ScreenPoint>? WordChosen;

    /// <summary>One of the words of the user was chosen, with the same kind of point.</summary>
    public event Action<SeenWord, ScreenPoint>? SeenWordChosen;

    public event Action? QueryChanged;

    public event Action<bool>? PauseChanged;

    public event Action<bool>? HoverChanged;

    public event Action<bool>? LiveTextChanged;

    public event Action? ImageRequested;

    public event Action? WordsRequested;

    public override void OnWindowActivated()
    {
        RefreshWords();
        // Unless the user is already going through the page with the keyboard.
        if (!IsKeyboardFocusWithin) _query.Focus();
    }

    public override void OnLeft() => _typing.Stop();

    public override FrameworkElement? FindSpot(TourSpot spot) => spot switch
    {
        TourSpot.Power => _powerArea,
        TourSpot.Ways => _waysArea,
        TourSpot.Search => _searchArea,
        TourSpot.Saved => _savedArea,
        _ => null
    };

    /// <summary>For the shortcut of the search, when this page may already be open.</summary>
    public void StartSearch()
    {
        _query.Focus();
        _query.SelectAll();
    }

    /// <summary>These also change in the menu next to the clock.</summary>
    public void ShowState(AppSettings settings, bool isPaused)
    {
        _state.Text = UiText.Get(isPaused ? "home.state.paused" : "home.state.on");
        _stateNote.Text = UiText.Get(isPaused ? "home.paused" : settings.EnableHoverLookup ? "home.hover" : "home.shortcut").Replace(" + ", "\u00A0+\u00A0");
        _running.IsChecked = !isPaused;
        _hover.IsChecked = settings.EnableHoverLookup;
        _liveText.IsChecked = settings.EnableLiveText;
        _hover.IsEnabled = _liveText.IsEnabled = _image.IsEnabled = !isPaused;
    }

    /// <summary>The words may change while the page is open, also from the popup.</summary>
    public void RefreshWords()
    {
        var words = _readWords?.Invoke() ?? [];
        if (_words is not null && words.SequenceEqual(_words)) return;
        var isFirst = _words is null;
        _words = words;
        var saved = words.Where(word => word.IsSaved).Take(Rows).ToArray();
        var recent = words.Where(word => !word.IsSaved).Take(Rows - saved.Length).ToArray();
        Fill(_saved, saved);
        Fill(_recent, recent);
        _recentTitle.Visibility = _recent.Visibility;
        _nothingSaved.Visibility = saved.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _help.Visibility = words.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        _new.Children.Clear();
        if (words.Count == 0) return;
        _new.Children.Add(new TextBlock { Text = UiText.Get("home.new"), FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) });
        _new.Children.Add(new NewWordsChart(words, DateTime.Today, _textBrush, _mutedBrush, _lineBrush, _accentBrush, animated: isFirst));
    }

    private void Fill(ItemsControl list, SeenWord[] words)
    {
        list.ItemsSource = _createSeenCard is null ? null : words.Select(_createSeenCard).ToArray();
        list.Visibility = words.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The button of the application answers to its own click, to the shortcut and to the menu next to the clock.</summary>
    private void AnimateState(bool isOn)
    {
        if (!_running.IsVisible || Motion.FindPart<UIElement>(_running, "On") is not { } on) return;
        Motion.Fade(on, isOn ? 0 : 1, isOn ? 1 : 0);
        Motion.ScaleFrom(_running, 0.88, 380, bounces: true);
        if (isOn && Motion.FindPart<UIElement>(_running, "Ring") is { } ring) Motion.Pulse(ring);
        Motion.Fade(_state, 0, 1);
        Motion.Fade(_stateNote, 0, 1);
    }

    private async Task SearchAsync()
    {
        _typing.Stop();
        var search = ++_search;
        var query = _query.Text;
        var sections = await Task.Run(() => _find(query));
        // Something else was written, and its search is on the way.
        if (search != _search || _typing.IsEnabled) return;
        var view = new ListCollectionView(sections
            .SelectMany(section => section.Hits.Select(hit => new Row(GetName(section.Kind), hit, _createCard(hit)))).ToArray());
        if (sections.Count > 1) view.GroupDescriptions!.Add(new PropertyGroupDescription(nameof(Row.Section)));
        _list.ItemsSource = view;
        _list.SelectedIndex = view.Count > 0 ? 0 : -1;
        if (view.Count > 0) _list.ScrollIntoView(_list.Items[0]);
        var isEmpty = string.IsNullOrWhiteSpace(query);
        _start.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
        _list.Visibility = view.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _note.Visibility = isEmpty || view.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private static string GetName(WordSearchKind kind) =>
        UiText.Get(kind == WordSearchKind.Meaning ? "search.meaning" : "settings.pinyin");

    /// <summary>The keyboard stays in the text, and the arrows move through the words.</summary>
    private void OnPreviewKeyDown(object sender, KeyEventArgs eventArgs)
    {
        var step = eventArgs.Key switch { Key.Down => 1, Key.Up => -1, Key.PageDown => 6, Key.PageUp => -6, _ => 0 };
        if (step != 0 && _list.Items.Count > 0)
        {
            _list.SelectedIndex = Math.Clamp(_list.SelectedIndex + step, 0, _list.Items.Count - 1);
            _list.ScrollIntoView(_list.SelectedItem);
        }
        else if (eventArgs.Key == Key.Enter && _list.SelectedItem is Row row) Choose(row);
        else if (eventArgs.Key == Key.Escape && _query.Text.Length > 0) _query.Clear();
        else return;
        eventArgs.Handled = true;
    }

    private void Choose(Row row)
    {
        _list.SelectedItem = row;
        // A result that is not in view has no place of its own.
        WordChosen?.Invoke(row.Hit, FindPlace(_list.ItemContainerGenerator.ContainerFromItem(row) as FrameworkElement ?? _query));
    }

    /// <summary>Next to the window, or below the word when the window leaves no room there.</summary>
    private ScreenPoint FindPlace(FrameworkElement line)
    {
        var window = Window.GetWindow(this)!;
        var isBeside = window.WindowState == WindowState.Normal && window.Left + window.ActualWidth + PopupWidth <= SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth;
        var corner = PointToScreen(isBeside
            ? new Point(ActualWidth, line.TranslatePoint(new Point(), this).Y)
            : line.TranslatePoint(new Point(line.ActualWidth / 3, line.ActualHeight), this));
        return new ScreenPoint((int)corner.X, (int)corner.Y);
    }

    private static Style CreateOutlinedRow()
    {
        var style = new Style(typeof(ListBoxItem), FlatControls.OutlinedRowStyle);
        // The keyboard stays in the text.
        style.Setters.Add(new Setter(FocusableProperty, false));
        style.Setters.Add(new Setter(CursorProperty, Cursors.Hand));
        style.Setters.Add(new Setter(PaddingProperty, new Thickness(8, 1, 8, 1)));
        return style;
    }

    private static TextBlock CreateNote(string text, Brush brush) => new()
    {
        Text = text, Foreground = brush, TextWrapping = TextWrapping.Wrap
    };

    private sealed record Row(string Section, WordSearchHit Hit, WordCard Card)
    {
        // What a screen reader says.
        public override string ToString() => $"{Card.Word} {Card.Pinyin} {Card.Meaning}";
    }

    private static readonly ResourceDictionary Templates = (ResourceDictionary)XamlReader.Parse("""
        <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <!-- The one of the theme fills it with the accent, and the gray texts cannot be read over it. -->
          <Style x:Key="Row" TargetType="ListBoxItem">
            <Setter Property="Focusable" Value="False" />
            <Setter Property="Template">
              <Setter.Value>
                <ControlTemplate TargetType="ListBoxItem">
                  <Grid Background="Transparent" Cursor="Hand">
                    <Border x:Name="Fill" CornerRadius="6" Opacity="0" Background="{DynamicResource Muted}" />
                    <Border x:Name="Mark" Width="3" Margin="0,10" CornerRadius="1.5" HorizontalAlignment="Left"
                            Background="{DynamicResource Accent}" Visibility="Hidden" />
                    <ContentPresenter Margin="10,3" />
                  </Grid>
                  <ControlTemplate.Triggers>
                    <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Fill" Property="Opacity" Value="0.08" /></Trigger>
                    <Trigger Property="IsSelected" Value="True">
                      <Setter TargetName="Fill" Property="Opacity" Value="0.14" />
                      <Setter TargetName="Mark" Property="Visibility" Value="Visible" />
                    </Trigger>
                  </ControlTemplate.Triggers>
                </ControlTemplate>
              </Setter.Value>
            </Setter>
          </Style>
          <!-- Large and filled while the application runs, and only an outline while it is paused. -->
          <ControlTemplate x:Key="Power" TargetType="CheckBox">
            <Grid Background="Transparent">
              <Ellipse x:Name="Ring" Margin="8" Stroke="{TemplateBinding BorderBrush}" StrokeThickness="3" Opacity="0" IsHitTestVisible="False" />
              <Ellipse x:Name="Focus" Margin="2" Stroke="{TemplateBinding BorderBrush}" StrokeThickness="2" Visibility="Hidden" />
              <Ellipse x:Name="Shade" Margin="8" Fill="{TemplateBinding Foreground}" Opacity="0.08" />
              <Ellipse Margin="8" Stroke="{TemplateBinding Foreground}" StrokeThickness="2" />
              <TextBlock Text="&#xE7E8;" FontFamily="Segoe Fluent Icons, Segoe MDL2 Assets" FontSize="34" Foreground="{TemplateBinding Foreground}"
                         HorizontalAlignment="Center" VerticalAlignment="Center" />
              <Grid x:Name="On" Opacity="0">
                <Ellipse Margin="8" Fill="{TemplateBinding BorderBrush}" />
                <TextBlock Text="&#xE7E8;" FontFamily="Segoe Fluent Icons, Segoe MDL2 Assets" FontSize="34" Foreground="{TemplateBinding Background}"
                           HorizontalAlignment="Center" VerticalAlignment="Center" />
              </Grid>
            </Grid>
            <ControlTemplate.Triggers>
              <Trigger Property="IsChecked" Value="True"><Setter TargetName="On" Property="Opacity" Value="1" /></Trigger>
              <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Shade" Property="Opacity" Value="0.18" /></Trigger>
              <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Focus" Property="Visibility" Value="Visible" /></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
          <ControlTemplate x:Key="Action" TargetType="Button">
            <Grid Background="Transparent">
              <Border x:Name="Fill" CornerRadius="6" Opacity="0" Background="{TemplateBinding Foreground}" />
              <DockPanel Margin="10,9">
                <TextBlock DockPanel.Dock="Right" Text="{TemplateBinding Tag}" FontSize="12.5" Foreground="{TemplateBinding BorderBrush}"
                           VerticalAlignment="Center" />
                <ContentPresenter VerticalAlignment="Center" />
              </DockPanel>
            </Grid>
            <ControlTemplate.Triggers>
              <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Fill" Property="Opacity" Value="0.08" /></Trigger>
              <Trigger Property="IsPressed" Value="True"><Setter TargetName="Fill" Property="Opacity" Value="0.14" /></Trigger>
              <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.4" /></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
          <DataTemplate x:Key="Recent">
            <Button Template="{DynamicResource Action}" Foreground="{DynamicResource RecentText}" BorderBrush="{DynamicResource Muted}"
                    HorizontalAlignment="Stretch" Cursor="Hand" Tag="{Binding HskLabel}" AutomationProperties.Name="{Binding Word}">
              <TextBlock TextTrimming="CharacterEllipsis" Margin="0,0,16,0">
                <Run Text="{Binding Word, Mode=OneWay}" FontFamily="{DynamicResource Hanzi}" FontSize="21" /><Run Text="&#x2002;" />
                <Run Text="{Binding Pinyin, Mode=OneWay}" FontSize="15" Foreground="{DynamicResource Accent}" /><Run Text="&#x2002;" />
                <Run Text="{Binding Meaning, Mode=OneWay}" />
              </TextBlock>
            </Button>
          </DataTemplate>
          <DataTemplate x:Key="Section">
            <TextBlock Text="{Binding Name}" Margin="12,10,0,4" FontSize="12" FontWeight="SemiBold"
                       Foreground="{DynamicResource Muted}" />
          </DataTemplate>
          <DataTemplate x:Key="Word">
            <Grid Margin="4,5,4,5" Background="Transparent">
              <Grid.ColumnDefinitions><ColumnDefinition /><ColumnDefinition Width="Auto" /></Grid.ColumnDefinitions>
              <Grid.RowDefinitions><RowDefinition Height="Auto" /><RowDefinition Height="Auto" /></Grid.RowDefinitions>
              <TextBlock TextTrimming="CharacterEllipsis">
                <Run Text="{Binding Card.Word, Mode=OneWay}" FontFamily="{DynamicResource Hanzi}" FontSize="21" />
                <Run Text="{Binding Card.OtherScript, Mode=OneWay}" FontFamily="{DynamicResource Hanzi}" FontSize="15" Foreground="{DynamicResource Muted}" />
                <Run Text="{Binding Card.Pinyin, Mode=OneWay}" FontSize="15" Foreground="{DynamicResource Accent}" />
              </TextBlock>
              <TextBlock Grid.Column="1" Text="{Binding Card.Level}" Margin="12,0,0,0" FontSize="12"
                         Foreground="{DynamicResource Muted}" VerticalAlignment="Center" />
              <TextBlock Grid.Row="1" Grid.ColumnSpan="2" Text="{Binding Card.Meaning}" TextTrimming="CharacterEllipsis" />
            </Grid>
          </DataTemplate>
        </ResourceDictionary>
        """);
}
