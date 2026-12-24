using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using ChineseView.Settings;
using ChineseView.Vocabulary;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;

namespace ChineseView.Presentation;

/// <summary>The words that were looked up and those that were saved, and how to take them to Anki.</summary>
public sealed class WordsPage : AppPage
{
    private readonly WordHistory _history;
    private readonly AppSettings _settings;
    private readonly Action _saveSettings;
    private readonly Func<SeenWord, WordCard> _createCard;
    private readonly Action<string>? _speak;
    private readonly AnkiConnect _connection;
    private readonly AnkiSender _sender;
    private readonly Brush _textBrush;
    private readonly Brush _mutedBrush;
    private readonly Brush _accentBrush;
    private readonly RadioButton _historyTab;
    private readonly StackPanel _ankiActions = new() { Orientation = Orientation.Horizontal };
    private readonly RadioButton _savedTab;
    private readonly TextBox _search;
    private readonly ComboBox _level = new() { MinWidth = 130 };
    private readonly ComboBox _order = new() { MinWidth = 150, Margin = new Thickness(8, 0, 0, 0) };
    private readonly TextBlock _count;
    private readonly TextBlock _empty;
    private readonly ListBox _list;
    private readonly ComboBox _deck = new() { IsEditable = true, Width = 240, Visibility = Visibility.Collapsed };
    private readonly Button _send = new() { Padding = new Thickness(14, 6, 14, 6) };
    private readonly Button _export;
    private readonly TextBlock _feedback;
    private readonly TextBlock _deckNote;
    /// <summary>Where the words go, when Anki does not say which decks it has.</summary>
    private readonly TextBox _deckText = new() { Width = 240 };
    private readonly Button _confirm = new() { Padding = new Thickness(14, 6, 14, 6) };
    private readonly Border _anki;
    private readonly TextBlock _ankiTitle;
    private readonly TextBlock _ankiNote;
    private readonly TextBlock _ankiScope;
    private readonly Border _footer;
    private AnkiStep _step;
    private readonly DispatcherTimer _refresh = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(300) };
    private IReadOnlyList<WordCard> _words = [];
    private bool _changing;
    private readonly WrapPanel _decks = new() { Margin = new Thickness(0, 12, 0, 0) };
    private readonly TextBox _deckName = new() { MaxLength = 60 };
    private readonly Grid _deckEditor;
    private IReadOnlyList<string> _deckNames = [];
    /// <summary>Nothing for all the words, and an empty text for those without a deck.</summary>
    private string? _shownDeck;
    /// <summary>The deck that is being named: an existing one, or a new one for these words.</summary>
    private (string? Renamed, IReadOnlyList<WordCard> Words)? _naming;

    /// <param name="settings">The history and the deck change here, and are kept with <paramref name="saveSettings"/>.</param>
    public WordsPage(
        WordHistory history,
        AppSettings settings,
        Action saveSettings,
        Func<SeenWord, WordCard> createCard,
        Action<string>? speak = null,
        AnkiConnect? connection = null,
        Func<string, bool>? tryOpen = null,
        bool showSaved = false)
    {
        _history = history;
        _settings = settings;
        _saveSettings = saveSettings;
        _createCard = createCard;
        _speak = speak;
        _connection = connection ?? new AnkiConnect();
        _sender = new AnkiSender(_connection, tryOpen);
        var palette = PopupPalette.For(settings.Theme);
        _textBrush = new SolidColorBrush(palette.Text);
        _mutedBrush = new SolidColorBrush(palette.Muted);
        var line = new SolidColorBrush(palette.Line);
        _accentBrush = new SolidColorBrush(PopupPalette.GetAccent(settings));
        Foreground = _textBrush;

        Resources["OtherTabs"] = ContrastTheme.IsOn ? 1d : 0.6;
        _historyTab = CreateTab(UiText.Get("words.history"));
        _savedTab = CreateTab(UiText.Get("words.saved"));
        (showSaved ? _savedTab : _historyTab).IsChecked = true;
        _search = new TextBox();
        _count = CreateText(12);
        _feedback = CreateText(12);
        _deckNote = CreateText(12);
        _deckNote.Margin = new Thickness(0, 8, 0, 0);
        _ankiTitle = CreateText(16);
        _ankiTitle.Foreground = _textBrush;
        _ankiTitle.FontWeight = FontWeights.SemiBold;
        _ankiNote = CreateText(13);
        _ankiNote.Margin = new Thickness(0, 3, 0, 0);
        _ankiScope = CreateText(13);
        _ankiScope.Text = UiText.Get("words.anki.scope");
        _empty = CreateText(14);
        _empty.TextAlignment = TextAlignment.Center;
        _empty.MaxWidth = 420;
        _empty.VerticalAlignment = VerticalAlignment.Center;
        _export = CreateQuietButton(UiText.Get("words.anki.export"));
        _export.ToolTip = UiText.Get("words.anki.export.tip");
        _list = CreateList();
        _deckEditor = CreateHintedBox(_deckName, UiText.Get("words.deck.name"), 170);
        _deckEditor.Margin = new Thickness(0, 0, 16, 0);
        _deckName.KeyDown += (_, eventArgs) =>
        {
            if (eventArgs.Key != Key.Enter) return;
            eventArgs.Handled = true;
            FinishNaming(keep: true);
        };
        _deckName.LostKeyboardFocus += (_, _) => FinishNaming(keep: true);

        var root = new DockPanel();
        var header = CreateHeader();
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        var footer = new Border
        {
            BorderBrush = line, BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(24, 12, 24, 12), Child = CreateFooter()
        };
        _anki = new Border
        {
            Background = new SolidColorBrush(palette.Background), BorderBrush = line, BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(24, 16, 24, 18), Child = CreateAnkiStep(), Visibility = Visibility.Collapsed
        };
        DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock)).AddValueChanged(_feedback, (_, _) => ShowFooter());
        _footer = footer;
        DockPanel.SetDock(footer, Dock.Bottom);
        DockPanel.SetDock(_anki, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(_anki);
        var body = new Grid();
        body.Children.Add(_list);
        body.Children.Add(_empty);
        root.Children.Add(body);
        Content = root;

        _historyTab.Checked += (_, _) => ShowDecks();
        _savedTab.Checked += (_, _) => ShowDecks();
        _search.TextChanged += (_, _) => ScheduleRefresh();
        _level.SelectionChanged += (_, _) => ShowWords();
        _order.SelectionChanged += (_, _) => ShowWords();
        _refresh.Tick += (_, _) =>
        {
            _refresh.Stop();
            Reload();
        };
        _history.Changed += OnHistoryChanged;
        PreviewKeyDown += (_, eventArgs) =>
        {
            if (eventArgs.Key != Key.Escape || _naming is null && _step == AnkiStep.None) return;
            eventArgs.Handled = true;
            if (_naming is not null) FinishNaming(keep: false);
            else ShowAnkiStep(AnkiStep.None);
        };
        Loaded += async (_, _) => await FindDecksAsync();
        Reload();
    }

    public override void OnLeft()
    {
        _refresh.Stop();
        _history.Changed -= OnHistoryChanged;
        _connection.Dispose();
    }

    /// <summary>The words on the list, in order.</summary>
    public IReadOnlyList<WordCard> VisibleWords => _list.Items.Cast<WordCard>().ToArray();

    private void OnHistoryChanged()
    {
        if (!_changing) ScheduleRefresh();
    }

    private void ScheduleRefresh()
    {
        _refresh.Stop();
        _refresh.Start();
    }

    private void Reload()
    {
        _words = Try(_history.Read)?.Select(_createCard).ToArray() ?? [];
        _deckNames = Try(_history.ReadDecks) ?? [];
        ShowDecks();
    }

    /// <summary>The row of decks is only for the saved words, and it is just a button until there is one.</summary>
    private void ShowDecks()
    {
        if (_shownDeck is not null && (_deckNames.Count == 0 || _shownDeck.Length > 0 && !_deckNames.Contains(_shownDeck))) _shownDeck = null;
        _decks.Visibility = _savedTab.IsChecked == true || _naming is not null ? Visibility.Visible : Visibility.Collapsed;
        // Rebuilding the row would take the keyboard from a name that is being written.
        if (_naming is null || !_decks.Children.Contains(_deckEditor)) FillDecks();
        ShowWords();
    }

    private void FillDecks()
    {
        _decks.Children.Clear();
        if (_deckNames.Count > 0)
        {
            foreach (var (deck, name) in _deckNames.Select(name => ((string?)name, name))
                         .Prepend((string.Empty, UiText.Get("words.deck.none"))).Prepend((null, UiText.Get("words.deck.all"))))
            {
                if (deck is not null && deck == _naming?.Renamed) _decks.Children.Add(_deckEditor);
                else _decks.Children.Add(CreateDeckTab(deck, name));
            }
        }

        if (_naming is { Renamed: null }) _decks.Children.Add(_deckEditor);
        else
        {
            var create = CreateQuietButton($"+ {UiText.Get("words.deck.new")}");
            create.Padding = new Thickness(8, 3, 8, 5);
            create.Margin = new Thickness(-8, 0, 0, 0);
            create.Click += (_, _) => NameDeck(null, []);
            _decks.Children.Add(create);
        }
    }

    private RadioButton CreateDeckTab(string? deck, string name)
    {
        var tab = CreateTab(name);
        tab.Content = new TextBlock { Text = name, MaxWidth = 200, TextTrimming = TextTrimming.CharacterEllipsis };
        tab.GroupName = "Decks";
        tab.FontSize = 13.5;
        tab.Margin = new Thickness(0, 0, 16, 0);
        tab.IsChecked = deck == _shownDeck;
        AutomationProperties.SetName(tab, name);
        tab.Checked += (_, _) =>
        {
            _shownDeck = deck;
            ShowWords();
        };
        if (string.IsNullOrEmpty(deck)) return tab;
        tab.ContextMenu = new ContextMenu();
        foreach (var item in CreateDeckOptions(() => deck)) tab.ContextMenu.Items.Add(item);
        return tab;
    }

    private MenuItem[] CreateDeckOptions(Func<string?> getDeck)
    {
        var rename = new MenuItem { Header = UiText.Get("words.deck.rename") };
        rename.Click += (_, _) => NameDeck(getDeck(), []);
        var delete = new MenuItem { Header = UiText.Get("words.deck.delete") };
        delete.Click += (_, _) => DeleteDeck(getDeck()!);
        return [rename, delete];
    }

    /// <summary>The name is written in the row of decks, where the deck will be.</summary>
    private void NameDeck(string? renamed, IReadOnlyList<WordCard> words)
    {
        FinishNaming(keep: true);
        _naming = (renamed, words);
        _deckName.Text = renamed ?? string.Empty;
        ShowDecks();
        // A menu that closes returns the keyboard to where it was.
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>
        {
            _deckName.Focus();
            _deckName.SelectAll();
        });
    }

    private void FinishNaming(bool keep)
    {
        if (_naming is not var (renamed, words)) return;
        // Taking the box away also takes the keyboard from it.
        _naming = null;
        _feedback.Text = string.Empty;
        var name = _deckName.Text.Trim();
        if (keep && name.Length > 0 && name != renamed)
        {
            if (renamed is null)
            {
                if (Try(() => _history.CreateDeck(name)) is { } created)
                {
                    if (words.Count > 0) MoveToDeck(words, created);
                    else _shownDeck = created;
                }
            }
            else if (Try(() => _history.RenameDeck(renamed, name) ? "renamed" : "exists") is { } result)
            {
                if (result == "exists") _feedback.Text = UiText.Get("words.deck.exists", name);
                else if (_shownDeck == renamed) _shownDeck = name;
            }
        }

        Reload();
    }

    private void DeleteDeck(string deck)
    {
        var count = _words.Count(word => word.Deck == deck);
        if (count > 0 && MessageBox.Show(Window.GetWindow(this)!, UiText.Get("words.deck.delete.confirm", deck, $"{count:N0}"), UiText.Get("words.title"),
                MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
        Try(() =>
        {
            _history.RemoveDeck(deck);
            return true;
        });
        Reload();
    }

    private void MoveToDeck(IReadOnlyList<WordCard> words, string? deck)
    {
        Try(() =>
        {
            _history.SetDeck(words.Select(word => word.Seen), deck, DateTimeOffset.Now);
            return true;
        });
        Reload();
    }

    private void FillWithDecks(ItemCollection items, IReadOnlyList<WordCard> words)
    {
        items.Clear();
        MenuItem Add(string text, bool isChecked, Action action)
        {
            // As a text of its own, an underscore of the name is not a shortcut.
            var item = new MenuItem { Header = new TextBlock { Text = text }, IsChecked = isChecked };
            item.Click += (_, _) => action();
            items.Add(item);
            return item;
        }

        foreach (var deck in _deckNames) Add(deck, words.All(word => word.Deck == deck), () => MoveToDeck(words, deck));
        if (words.Any(word => word.Deck is not null)) Add(UiText.Get("words.deck.none"), false, () => MoveToDeck(words, null));
        if (items.Count > 0) items.Add(new Separator());
        Add($"+ {UiText.Get("words.deck.new")}", false, () => NameDeck(null, words));
    }

    private void ShowWords()
    {
        // The filters raise this while they are being filled.
        if (_order.SelectedItem is not Choice { Value: var order } || _level.SelectedItem is not Choice { Value: var level }) return;
        var query = _search.Text.Trim();
        var words = _words.Where(word =>
            (_savedTab.IsChecked != true || word.IsSaved && (_shownDeck is null || (word.Deck ?? string.Empty) == _shownDeck)) &&
            (level is null || (level == 0 ? word.HskLevel is null : level == Math.Min(word.HskLevel ?? 0, 7))) &&
            (query.Length == 0 || word.Matches(query)));
        words = order switch
        {
            1 => words.OrderByDescending(word => word.Seen.Lookups),
            2 => words.OrderBy(word => word.HskLevel ?? int.MaxValue),
            _ => words
        };
        var selected = _list.SelectedItems.Cast<WordCard>().Select(word => word.Seen.Simplified).ToHashSet();
        var view = new ListCollectionView(words.ToArray());
        if (order is null or 0) view.GroupDescriptions!.Add(new PropertyGroupDescription("Seen.LastSeen", new PeriodConverter()));
        _list.ItemsSource = view;
        foreach (var word in view.Cast<WordCard>().Where(word => selected.Contains(word.Seen.Simplified))) _list.SelectedItems.Add(word);
        _empty.Text = view.Count > 0 ? string.Empty
            : _words.Count > 0 && (query.Length > 0 || level is not null) ? UiText.Get("words.empty.filter")
            : _savedTab.IsChecked == true ? UiText.Get(_shownDeck?.Length > 0 ? "words.deck.empty" : _words.Any(word => word.IsSaved) ? "words.empty.filter" : "words.empty.saved")
            : UiText.Get(_settings.KeepHistory ? "words.empty.history" : "words.empty.paused");
        _count.Text = view.Count == 1 ? UiText.Get("words.count.one") : UiText.Get("words.count.other", $"{view.Count:N0}");
        if (!_settings.KeepHistory) _count.Text += $"  ·  {UiText.Get("words.paused")}";
        RefreshTarget();
    }

    private WordCard[] GetTarget() => (_list.SelectedItems.Count > 0
        ? _list.Items.Cast<WordCard>().Where(_list.SelectedItems.Contains)
        : _list.Items.Cast<WordCard>()).ToArray();

    private void RefreshTarget()
    {
        var count = _list.SelectedItems.Count > 0 ? _list.SelectedItems.Count : _list.Items.Count;
        _send.IsEnabled = _export.IsEnabled = _confirm.IsEnabled = count > 0;
        if (count == 0) ShowAnkiStep(AnkiStep.None);
        ShowFooter();
        var words = count == 1 ? UiText.Get("words.count.one") : UiText.Get("words.count.other", $"{count:N0}");
        _ankiTitle.Text = UiText.Get(_step == AnkiStep.Export ? "words.anki.export.title" : "words.anki.send.title", words);
        _ankiScope.Visibility = _list.SelectedItems.Count > 0 || count == 1 ? Visibility.Collapsed : Visibility.Visible;
        _confirm.Content = _step == AnkiStep.Export ? UiText.Get("words.anki.export.choose")
            : count == 1 ? UiText.Get("words.anki.send.one") : UiText.Get("words.anki.send.other", $"{count:N0}");
        ShowDeckNote();
    }

    /// <summary>Anki shows the decks of the user inside of another one, which would be a surprise there.</summary>
    private void ShowDeckNote()
    {
        var deck = GetTarget().Select(word => word.Deck).FirstOrDefault(deck => deck is not null);
        _deckNote.Visibility = deck is null ? Visibility.Collapsed : Visibility.Visible;
        if (deck is not null) _deckNote.Text = UiText.Get("words.anki.deck.inside", GetAnkiDeck(), deck);
    }

    private string AnkiDeckText
    {
        get => _deck.Visibility == Visibility.Visible ? _deck.Text : _deckText.Text;
        set => _deck.Text = _deckText.Text = value;
    }

    private string GetAnkiDeck() => AnkiDeckText.Trim() is { Length: > 0 } deck ? deck : UiText.Get("words.anki.deck.default");

    private DockPanel CreateHeader()
    {
        var tabs = new StackPanel { Orientation = Orientation.Horizontal };
        tabs.Children.Add(_savedTab);
        tabs.Children.Add(_historyTab);
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(CreateHintedBox(_search, UiText.Get("words.search"), 220));
        right.Children.Add(CreateMenuButton());
        var first = new DockPanel();
        DockPanel.SetDock(right, Dock.Right);
        first.Children.Add(right);
        first.Children.Add(tabs);

        AutomationProperties.SetName(_level, UiText.Get("words.level"));
        AutomationProperties.SetName(_order, UiText.Get("words.order"));
        _level.ItemsSource = new[] { new Choice(null, UiText.Get("words.level.all")) }
            .Concat(Enumerable.Range(1, 6).Select(level => new Choice(level, $"HSK {level}")))
            .Append(new Choice(7, "HSK 7-9"))
            .Append(new Choice(0, UiText.Get("words.level.none"))).ToArray();
        _level.SelectedIndex = 0;
        _order.ItemsSource = new[]
        {
            new Choice(0, UiText.Get("words.order.recent")), new Choice(1, UiText.Get("words.order.lookups")),
            new Choice(2, UiText.Get("words.order.level"))
        };
        _order.SelectedIndex = 0;
        var filters = new StackPanel { Orientation = Orientation.Horizontal };
        filters.Children.Add(_level);
        filters.Children.Add(_order);
        DockPanel.SetDock(filters, Dock.Right);
        _count.VerticalAlignment = VerticalAlignment.Center;
        var second = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        second.Children.Add(filters);
        second.Children.Add(_count);

        var header = new DockPanel { Margin = new Thickness(24, 18, 24, 12) };
        DockPanel.SetDock(first, Dock.Top);
        header.Children.Add(first);
        DockPanel.SetDock(_decks, Dock.Top);
        header.Children.Add(_decks);
        header.Children.Add(second);
        return header;
    }

    private Grid CreateHintedBox(TextBox box, string text, double width)
    {
        box.Width = width;
        box.VerticalContentAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(box, text);
        var hint = CreateText(13);
        hint.Text = text;
        hint.Margin = new Thickness(12, 0, 0, 0);
        hint.VerticalAlignment = VerticalAlignment.Center;
        hint.IsHitTestVisible = false;
        box.TextChanged += (_, _) => hint.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;
        var grid = new Grid();
        grid.Children.Add(box);
        grid.Children.Add(hint);
        return grid;
    }

    private Button CreateMenuButton()
    {
        var button = FlatControls.CreateIconButton("\uE712");
        button.Foreground = _mutedBrush;
        button.Focusable = true;
        button.Margin = new Thickness(8, 0, -8, 0);
        FlatControls.Describe(button, UiText.Get("words.menu"), UiText.Get("words.menu"));
        var record = new MenuItem { Header = UiText.Get("words.record"), IsCheckable = true };
        record.Click += (_, _) =>
        {
            _settings.KeepHistory = record.IsChecked;
            _saveSettings();
            ShowWords();
        };
        var clear = new MenuItem { Header = UiText.Get("words.clear") };
        clear.Click += (_, _) => ClearHistory();
        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        var deckOptions = CreateDeckOptions(() => _shownDeck).Append<Control>(new Separator()).ToArray();
        foreach (var option in deckOptions) menu.Items.Add(option);
        menu.Items.Add(record);
        menu.Items.Add(clear);
        button.ContextMenu = menu;
        menu.Opened += (_, _) =>
        {
            var inDeck = _savedTab.IsChecked == true && !string.IsNullOrEmpty(_shownDeck);
            foreach (var option in deckOptions) option.Visibility = inDeck ? Visibility.Visible : Visibility.Collapsed;
            record.IsChecked = _settings.KeepHistory;
            clear.IsEnabled = _words.Any(word => !word.IsSaved);
        };
        button.Click += (_, _) => menu.IsOpen = true;
        return button;
    }

    private void ClearHistory()
    {
        var count = _words.Count(word => !word.IsSaved);
        if (MessageBox.Show(Window.GetWindow(this)!, UiText.Get("words.clear.confirm", $"{count:N0}"), UiText.Get("words.title"),
                MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
        Try(() =>
        {
            _history.Clear();
            return true;
        });
        Reload();
    }

    private ListBox CreateList()
    {
        var list = new ListBox
        {
            SelectionMode = SelectionMode.Extended,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(16, 0, 16, 0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            ItemTemplate = (DataTemplate)Templates["Word"]
        };
        if (ContrastTheme.IsOn) list.ItemContainerStyle = FlatControls.OutlinedRowStyle;
        list.Resources["Accent"] = _accentBrush;
        list.Resources["Muted"] = _mutedBrush;
        list.Resources["Hanzi"] = _settings.CreateHanziFont();
        list.Resources["ButtonStyle"] = FlatControls.IconButtonStyle;
        list.Resources["Speaks"] = _speak is null ? Visibility.Collapsed : Visibility.Visible;
        list.GroupStyle.Add(new GroupStyle { HeaderTemplate = (DataTemplate)Templates["Period"] });
        AutomationProperties.SetName(list, UiText.Get("words.title"));
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetIsVirtualizingWhenGrouping(list, true);
        VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
        list.SelectionChanged += (_, _) => RefreshTarget();
        list.AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, new RoutedEventHandler((_, eventArgs) =>
        {
            if (eventArgs.OriginalSource is not Button { DataContext: WordCard word } button) return;
            if (Equals(button.Tag, "Save"))
            {
                SetSaved([word], !word.IsSaved);
                Motion.ScaleFrom(button, 0.6, 320, bounces: true);
            }
            else if (Equals(button.Tag, "Deck"))
            {
                button.ContextMenu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
                button.ContextMenu.Closed += (_, _) => button.ContextMenu = null;
                FillWithDecks(button.ContextMenu.Items, list.SelectedItems.Contains(word) ? GetTarget() : [word]);
                button.ContextMenu.IsOpen = true;
            }
            else _speak?.Invoke(word.Word);
        }));

        var save = new MenuItem();
        save.Click += (_, _) => SetSaved(GetTarget(), !GetTarget().All(word => word.IsSaved));
        var remove = new MenuItem { Header = UiText.Get("words.remove"), InputGestureText = UiText.Get("words.remove.key") };
        remove.Click += (_, _) => RemoveSelected();
        var move = new MenuItem { Header = UiText.Get("words.deck.move") };
        list.ContextMenu = new ContextMenu { Items = { save, move, remove } };
        list.ContextMenuOpening += (_, eventArgs) =>
        {
            eventArgs.Handled = list.SelectedItems.Count == 0;
            FillWithDecks(move.Items, GetTarget());
            save.Header = UiText.Get(GetTarget().All(word => word.IsSaved) ? "popup.unsave" : "popup.save");
        };
        list.KeyDown += (_, eventArgs) =>
        {
            if (eventArgs.Key == Key.Delete) RemoveSelected();
        };
        return list;
    }

    private void SetSaved(IReadOnlyList<WordCard> words, bool saved)
    {
        // The row stays where it is, so that a slip can be undone.
        _changing = true;
        foreach (var word in words)
        {
            if (Try(() =>
                {
                    _history.SetSaved(word.Seen.Simplified, word.Seen.Traditional, saved, null, DateTimeOffset.Now);
                    return true;
                })) word.IsSaved = saved;
        }

        _changing = false;
    }

    private void RemoveSelected()
    {
        var words = _list.SelectedItems.Cast<WordCard>().ToArray();
        if (words.Length == 0) return;
        if ((words.Length > 1 || words[0].IsSaved) &&
            MessageBox.Show(Window.GetWindow(this)!, UiText.Get("words.remove.confirm", $"{words.Length:N0}"), UiText.Get("words.title"),
                MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
        _list.SelectedItems.Clear();
        foreach (var word in words)
        {
            Try(() =>
            {
                _history.Remove(word.Seen.Simplified, word.Seen.Traditional);
                return true;
            });
        }
    }

    /// <summary>Both ways to take the words out. Each one explains itself before doing anything.</summary>
    private DockPanel CreateFooter()
    {
        _send.SetResourceReference(StyleProperty, "AccentButtonStyle");
        _send.Content = UiText.Get("words.anki.send");
        _send.ToolTip = UiText.Get("words.anki.send.tip");
        _send.Click += (_, _) => ShowAnkiStep(AnkiStep.Send);
        _export.Click += (_, _) => ShowAnkiStep(AnkiStep.Export);
        _export.Margin = new Thickness(8, 0, 8, 0);
        _ankiActions.Children.Add(_export);
        _ankiActions.Children.Add(_send);
        DockPanel.SetDock(_ankiActions, Dock.Right);
        _feedback.VerticalAlignment = VerticalAlignment.Center;
        _feedback.Margin = new Thickness(0, 0, 16, 0);
        AutomationProperties.SetLiveSetting(_feedback, AutomationLiveSetting.Polite);
        return new DockPanel { Children = { _ankiActions, _feedback } };
    }

    /// <summary>What will be sent and to which deck, over the buttons that ask for it.</summary>
    private StackPanel CreateAnkiStep()
    {
        AnkiDeckText = _settings.AnkiDeck ?? UiText.Get("words.anki.deck.default");
        _deck.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => ShowDeckNote()));
        _deckText.TextChanged += (_, _) => ShowDeckNote();
        foreach (var control in new Control[] { _deck, _deckText }) AutomationProperties.SetName(control, UiText.Get("words.anki.deck"));
        var label = CreateText(13);
        label.Foreground = _textBrush;
        label.Text = UiText.Get("words.anki.deck");
        label.VerticalAlignment = VerticalAlignment.Center;
        label.Margin = new Thickness(0, 0, 12, 0);
        var cancel = CreateQuietButton(UiText.Get("settings.cancel"));
        cancel.Margin = new Thickness(8, 0, 8, 0);
        cancel.Click += (_, _) => ShowAnkiStep(AnkiStep.None);
        _confirm.SetResourceReference(StyleProperty, "AccentButtonStyle");
        _confirm.Click += async (_, _) => await (_step == AnkiStep.Export ? ExportAsync() : SendAsync());
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Children = { cancel, _confirm } };
        DockPanel.SetDock(actions, Dock.Right);
        var deck = new StackPanel { Orientation = Orientation.Horizontal, Children = { label, _deck, _deckText } };
        return new StackPanel
        {
            Children = { _ankiTitle, _ankiNote, _ankiScope, new DockPanel { Margin = new Thickness(0, 14, 0, 0), Children = { actions, deck } }, _deckNote }
        };
    }

    private void ShowAnkiStep(AnkiStep step)
    {
        if (_step == step) return;
        var wasOpen = _step != AnkiStep.None;
        _step = step;
        _anki.Visibility = step == AnkiStep.None ? Visibility.Collapsed : Visibility.Visible;
        ShowFooter();
        if (step == AnkiStep.None) return;
        _feedback.Text = string.Empty;
        DescribeAnkiStep();
        RefreshTarget();
        if (!wasOpen) Motion.Appear(_anki, rise: 24);
        _ = FindDecksAsync();
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            // The list selects its text by itself.
            if (_deck.IsVisible) _deck.Focus();
            else if (_deckText.Focus()) _deckText.SelectAll();
        });
    }

    /// <summary>While a step is open its own button is the only one. What happened is said below it.</summary>
    private void ShowFooter()
    {
        _ankiActions.Visibility = _step != AnkiStep.None ? Visibility.Collapsed : _list.Items.Count > 0 ? Visibility.Visible : Visibility.Hidden;
        _footer.Visibility = _step != AnkiStep.None && _feedback.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void DescribeAnkiStep() => _ankiNote.Text = UiText.Get(
        _step == AnkiStep.Export ? "words.anki.export.note" : _deck.Visibility == Visibility.Visible ? "words.anki.send.connected" : "words.anki.send.note");

    /// <summary>Without an answer of Anki there is no list to choose from, only a name to write.</summary>
    private async Task FindDecksAsync()
    {
        if (await _connection.FindDecksAsync() is not { Count: > 0 } decks) return;
        var text = AnkiDeckText;
        _deck.ItemsSource = decks;
        _deck.Visibility = Visibility.Visible;
        _deckText.Visibility = Visibility.Collapsed;
        AnkiDeckText = text;
        DescribeAnkiStep();
    }

    private async Task SendAsync()
    {
        var words = GetTarget();
        if (words.Length == 0) return;
        var deck = RememberDeck();
        await RunAsync(async () =>
        {
            var cards = words.Select(word => word.CreateAnkiCard()).ToArray();
            var delivery = await _sender.SendAsync(deck, cards);
            // Without Anki on this computer, the file is what is left.
            ShowAnkiStep(delivery == AnkiDelivery.NotInstalled ? AnkiStep.Export : AnkiStep.None);
            return delivery switch
            {
                AnkiDelivery.Imported => UiText.Get("words.anki.imported", cards.Select(card => card.GetDeck(deck)).Distinct().ToArray() is [var only] ? only : deck),
                AnkiDelivery.Opened => UiText.Get("words.anki.opened"),
                _ => UiText.Get("words.anki.missing")
            };
        });
        await FindDecksAsync();
    }

    private async Task ExportAsync()
    {
        var words = GetTarget();
        var deck = RememberDeck();
        var name = string.Concat(deck.Select(character => Path.GetInvalidFileNameChars().Contains(character) ? '-' : character));
        var dialog = new SaveFileDialog { FileName = $"{name}.apkg", Filter = "Anki (*.apkg)|*.apkg", DefaultExt = ".apkg" };
        if (words.Length == 0 || dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        await RunAsync(async () =>
        {
            var cards = words.Select(word => word.CreateAnkiCard()).ToArray();
            await Task.Run(() => AnkiPackage.Write(dialog.FileName, deck, cards));
            ShowAnkiStep(AnkiStep.None);
            return UiText.Get("words.anki.exported", Path.GetFileName(dialog.FileName));
        });
    }

    private string RememberDeck()
    {
        var deck = GetAnkiDeck();
        AnkiDeckText = deck;
        _settings.AnkiDeck = deck;
        _saveSettings();
        return deck;
    }

    private async Task RunAsync(Func<Task<string>> action)
    {
        _send.IsEnabled = _export.IsEnabled = _confirm.IsEnabled = false;
        _feedback.Text = UiText.Get("words.anki.working");
        try
        {
            _feedback.Text = await action();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SqliteException)
        {
            _feedback.Text = UiText.Get("words.anki.failed", exception.Message);
        }

        RefreshTarget();
    }

    /// <summary>The disk may be full, or another program may be using the file.</summary>
    private T? Try<T>(Func<T> action)
    {
        try
        {
            return action();
        }
        catch (SqliteException exception)
        {
            _feedback.Text = UiText.Get("notice.words.failed", exception.Message);
            return default;
        }
    }

    private RadioButton CreateTab(string text) => new()
    {
        Content = text,
        GroupName = "Words",
        MinWidth = 0,
        FontSize = 16,
        Foreground = _textBrush,
        BorderBrush = _accentBrush,
        Margin = new Thickness(0, 0, 20, 0),
        Cursor = Cursors.Hand,
        Template = (ControlTemplate)Templates["Tab"]
    };

    private TextBlock CreateText(double size) => new()
    {
        FontSize = size, Foreground = _mutedBrush, TextWrapping = TextWrapping.Wrap
    };

    private Button CreateQuietButton(string text)
    {
        var button = FlatControls.CreateButton(text);
        button.Padding = new Thickness(12, 6, 12, 6);
        button.Foreground = _mutedBrush;
        button.Focusable = true;
        return button;
    }

    private enum AnkiStep
    {
        None,
        Send,
        Export
    }

    private sealed record Choice(int? Value, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed class PeriodConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object? parameter, System.Globalization.CultureInfo culture)
        {
            var days = (DateTime.Today - ((DateTimeOffset)value).LocalDateTime.Date).Days;
            return UiText.Get(days switch
            {
                <= 0 => "words.period.today",
                1 => "words.period.yesterday",
                < 7 => "words.period.week",
                < 30 => "words.period.month",
                _ => "words.period.earlier"
            });
        }

        public object ConvertBack(object value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
            throw new NotSupportedException();
    }

    private static readonly ResourceDictionary Templates = (ResourceDictionary)XamlReader.Parse("""
        <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <ControlTemplate x:Key="Tab" TargetType="RadioButton">
            <Grid Background="Transparent">
              <ContentPresenter x:Name="Text" Margin="0,2,0,7" Opacity="{DynamicResource OtherTabs}" />
              <Border x:Name="Mark" Height="2" CornerRadius="1" VerticalAlignment="Bottom"
                      Background="{TemplateBinding BorderBrush}" Visibility="Hidden" />
            </Grid>
            <ControlTemplate.Triggers>
              <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Text" Property="Opacity" Value="1" /></Trigger>
              <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Mark" Property="Visibility" Value="Visible" /></Trigger>
              <Trigger Property="IsChecked" Value="True">
                <Setter TargetName="Text" Property="Opacity" Value="1" />
                <Setter TargetName="Mark" Property="Visibility" Value="Visible" />
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
          <DataTemplate x:Key="Period">
            <TextBlock Text="{Binding Name}" Margin="12,14,0,4" FontSize="12" FontWeight="SemiBold"
                       Foreground="{DynamicResource Muted}" />
          </DataTemplate>
          <DataTemplate x:Key="Word">
            <Grid Margin="4,6,0,6">
              <Grid.ColumnDefinitions>
                <ColumnDefinition /><ColumnDefinition Width="Auto" /><ColumnDefinition Width="Auto" />
              </Grid.ColumnDefinitions>
              <Grid.RowDefinitions><RowDefinition Height="Auto" /><RowDefinition Height="Auto" /><RowDefinition Height="Auto" /></Grid.RowDefinitions>
              <TextBlock TextTrimming="CharacterEllipsis">
                <Run Text="{Binding Word, Mode=OneWay}" FontFamily="{DynamicResource Hanzi}" FontSize="21" />
                <Run Text="{Binding OtherScript, Mode=OneWay}" FontFamily="{DynamicResource Hanzi}" FontSize="15" Foreground="{DynamicResource Muted}" />
                <Run Text="{Binding Pinyin, Mode=OneWay}" FontSize="15" Foreground="{DynamicResource Accent}" />
              </TextBlock>
              <StackPanel Grid.Column="1" Margin="16,2,8,0" ToolTip="{Binding Dates}">
                <TextBlock Text="{Binding Lookups}" FontSize="12" HorizontalAlignment="Right" />
              </StackPanel>
              <TextBlock x:Name="Deck" Grid.Row="2" Grid.Column="1" Text="{Binding Deck}" Margin="16,3,8,0" MaxWidth="180" FontSize="12"
                         Foreground="{DynamicResource Accent}" HorizontalAlignment="Right" TextTrimming="CharacterEllipsis" />
              <TextBlock Grid.Row="1" Text="{Binding Meaning}" ToolTip="{Binding Meaning}" TextTrimming="CharacterEllipsis" />
              <TextBlock Grid.Row="1" Grid.Column="1" Text="{Binding Level}" Margin="16,0,8,0" FontSize="12"
                         Foreground="{DynamicResource Muted}" HorizontalAlignment="Right" VerticalAlignment="Center" />
              <TextBlock x:Name="Sentence" Grid.Row="2" Margin="0,3,8,0" FontFamily="{DynamicResource Hanzi}"
                         FontSize="13" Foreground="{DynamicResource Muted}" TextTrimming="CharacterEllipsis"><Run
                Text="{Binding Before, Mode=OneWay}" /><Run Text="{Binding Marked, Mode=OneWay}" Foreground="{DynamicResource Accent}" /><Run
                Text="{Binding After, Mode=OneWay}" /></TextBlock>
              <StackPanel Grid.Column="2" Grid.RowSpan="3" Orientation="Horizontal" VerticalAlignment="Center">
                <Button x:Name="Folder" Tag="Deck" Style="{DynamicResource ButtonStyle}" Foreground="{DynamicResource Muted}"
                        FontSize="15" Padding="8" Content="&#xE8B7;"
                        ToolTip="{Binding MoveLabel}" AutomationProperties.Name="{Binding MoveLabel}" />
                <Button Style="{DynamicResource ButtonStyle}" Visibility="{DynamicResource Speaks}" Foreground="{DynamicResource Muted}"
                        FontSize="15" Padding="8" Content="&#xE767;"
                        ToolTip="{Binding ListenLabel}" AutomationProperties.Name="{Binding ListenLabel}" />
                <Button x:Name="Star" Tag="Save" Style="{DynamicResource ButtonStyle}" Foreground="{DynamicResource Muted}"
                        FontSize="15" Padding="8" Content="&#xE734;"
                        ToolTip="{Binding SaveLabel}" AutomationProperties.Name="{Binding SaveLabel}" />
              </StackPanel>
            </Grid>
            <DataTemplate.Triggers>
              <DataTrigger Binding="{Binding IsSaved}" Value="True">
                <Setter TargetName="Star" Property="Content" Value="&#xE735;" />
                <Setter TargetName="Star" Property="Foreground" Value="{DynamicResource Accent}" />
              </DataTrigger>
              <DataTrigger Binding="{Binding IsSaved}" Value="False">
                <Setter TargetName="Folder" Property="Visibility" Value="Hidden" />
              </DataTrigger>
              <DataTrigger Binding="{Binding Deck}" Value="{x:Null}">
                <Setter TargetName="Deck" Property="Visibility" Value="Collapsed" />
                <Setter TargetName="Sentence" Property="Grid.ColumnSpan" Value="2" />
              </DataTrigger>
              <DataTrigger Binding="{Binding HasSentence}" Value="False">
                <Setter TargetName="Sentence" Property="Visibility" Value="Collapsed" />
              </DataTrigger>
            </DataTemplate.Triggers>
          </DataTemplate>
        </ResourceDictionary>
        """);
}
