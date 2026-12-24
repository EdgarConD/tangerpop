using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ChineseView;
using ChineseView.Dictionary;
using ChineseView.Language;
using ChineseView.Localization;
using ChineseView.Models;
using ChineseView.Platform;
using ChineseView.Presentation;
using ChineseView.Services;
using ChineseView.Settings;
using ChineseView.Vocabulary;
using Selection = ChineseView.Language.TextSelection;

internal static class FunctionalTests
{
    private static int _passed;

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Contains("--stage")) return ShowStage();
        Console.OutputEncoding = Encoding.UTF8;
        if (!args.Contains("--ui") && args.Any(option => option is "--screen" or "--live" or "--input"))
        {
            Console.Error.WriteLine("--screen, --live and --input also need --ui.");
            return 1;
        }

        try
        {
            LanguageTests.TestFiles(Check);
            LanguageTests.TestChoice(Check);
            // The rest of the tests looks for the Spanish texts.
            UiText.Use("es");
            DictionaryTests.TestReadings(Check);
            DictionaryTests.TestInstallation(Check);
            if (args.Contains("--download")) DictionaryTests.TestSources(Check);
            var data = Path.Combine(AppContext.BaseDirectory, "Data");
            var dictionary = new InMemoryChineseDictionary(CedictParser.ParseFile(Path.Combine(data, "cedict_ts.u8")));
            var matcher = new WordMatcher(dictionary);
            var middle = new TextContext("女朋友", 1, 1);
            var alternatives = matcher.FindAlternatives(middle);
            Check(alternatives.Any(m => m.Text == "女朋友" && m.Start == 0 && m.Length == 3), "Full word is available from its middle character");
            Check(alternatives.Any(m => m.Text == "朋友" && m.Start == 1 && m.Length == 2), "Shorter word remains an alternative");
            Check(alternatives.Any(m => m.Text == "朋"), "Single character remains available");
            var research = matcher.FindAlternatives(new TextContext("研究生命的起源", 0, 1));
            Check(research.Any(m => m.Text == "研究"), "Ambiguous graduate-student match can be corrected to research");
            Check(research.Any(m => m.Text == "研究生"), "Correction does not discard the original reading");
            Check(matcher.FindAlternatives(new TextContext("銀行", 1, 1)).Any(m => m.Text == "銀行"), "Traditional words keep their source spelling");
            Check(matcher.FindAlternatives(new TextContext("abc", 0, 1)).Count == 0, "Chinese alternatives do not reinterpret English");
            var annotated = "女nü3朋peng2友";
            Check(matcher.FindAlternatives(new TextContext(annotated, annotated.IndexOf('朋'), 1))
                .Any(m => m.Text == "女朋友" && m.Start == 0 && m.Length == annotated.Length), "Annotated text keeps original selection offsets");

            Check(new AppSettings().LexicalSelection == LexicalSelectionMode.ContainingCharacter, "The full word is looked up by default");
            Check(matcher.Match(new TextContext("朋友", 1, 1), new AppSettings().LexicalSelection)?.Text == "朋友", "Default lookup finds the word from its last character");
            TestSegmentation(new WordMatcher(dictionary, WordDifficultyService.LoadFromAppDirectory()));
            Check(WordDifficultyService.LoadFromAppDirectory().Lookup("会")?.HskLevel == 1,
                "Words that the HSK teaches in several levels have the first one");
            var examples = ExampleSentenceService.LoadFromAppDirectory();
            examples.Loaded.GetAwaiter().GetResult();
            TestExamples(examples);
            foreach (var (word, reading) in new[]
                     {
                         ("都", "dou1"), ("还", "hai2"), ("車", "che1"), ("那", "na4"), ("比", "bi3"),
                         ("呢", "ne5"), ("和", "he2"), ("强", "qiang2"), ("汤", "tang1"), ("行", "xing2"),
                         ("大学", "da4 xue2"), ("周日", "Zhou1 ri4"), ("北京", "Bei3 jing1")
                     })
                Check(dictionary.Find(word)[0].PinyinNumeric == reading, $"{word} shows its everyday reading first");
            Check(dictionary.Find("都").Any(e => e.PinyinNumeric == "Du1"), "Surnames remain available after common meanings");
            var databaseDirectory = Path.Combine(Path.GetTempPath(), "ChineseView-tests-" + Guid.NewGuid());
            try
            {
                var database = DictionaryDatabaseInitializer.EnsureInitialized(
                    Path.Combine(data, "cedict_ts.u8"), Path.Combine(databaseDirectory, "dictionary.sqlite3"));
                using var sqlite = new SqliteChineseDictionary(database.DatabasePath);
                Check(new[] { "都", "还", "强" }.All(word => sqlite.Find(word).Select(e => e.PinyinNumeric)
                    .SequenceEqual(dictionary.Find(word).Select(e => e.PinyinNumeric))), "The app database uses the same order");
                SearchTests.TestSearch(Check, dictionary, sqlite);
            }
            finally { if (Directory.Exists(databaseDirectory)) Directory.Delete(databaseDirectory, true); }

            var range = new TextContext("女朋友", 1, 2);
            Check(Selection.Adjust(range, true, true)?.Character == "女朋友", "Expand left");
            Check(Selection.Adjust(range, true, false)?.Character == "友", "Shrink left");
            Check(Selection.Adjust(range, false, false)?.Character == "朋", "Shrink right");
            Check(Selection.Adjust(range, false, true) is null, "Cannot expand past the text");
            Check(Selection.Adjust(new TextContext("字", 0, 1), false, false) is null, "Cannot shrink to an empty selection");
            Check(Selection.Adjust(new TextContext("字\n字", 0, 1), false, true) is null, "Selection correction stays on one line");
            var astral = new TextContext("𠀀朋友", 2, 2);
            Check(Selection.Adjust(astral, true, true)?.Character == "𠀀朋友", "Expand across a supplementary Han character");
            Check(Selection.Adjust(new TextContext("𠀀朋友", 0, 4), true, false)?.Character == "朋友", "Remove a full surrogate pair");

            var tracker = new HoverLookupTracker();
            var point = new ScreenPoint(-200, 100);
            Check(!tracker.Observe(point, 0, 650), "Movement starts a dwell");
            Check(!tracker.Observe(new ScreenPoint(-198, 102), 649, 650), "Jitter does not trigger early");
            Check(tracker.Observe(point, 650, 650), "Settled cursor triggers after configured delay");
            Check(!tracker.Observe(point, 5000, 650), "An unchanged cursor is not queried repeatedly");
            tracker.Suppress(point, 5100);
            Check(!tracker.Observe(point, 10000, 650), "Closing or pausing suppresses automatic reopening");
            Check(!tracker.Observe(new ScreenPoint(-180, 100), 10000, 650), "A new position restarts the delay");
            Check(tracker.Observe(new ScreenPoint(-180, 100), 10650, 650), "A new settled position can be queried");
            Check(HoverLookupTracker.HasMoved(new ScreenPoint(int.MinValue, 0), new ScreenPoint(int.MaxValue, 0)), "Movement arithmetic does not overflow");

            Check(new AppSettings { EnableLiveText = false }.Clone() is { EnableLiveText: false }, "Settings clone preserves live text");
            var settings = new AppSettings { EnableHoverLookup = true, HoverDelayMilliseconds = 1000, Language = "en" };
            Check(new AppSettings().Language is null && settings.Clone().Language == "en", "The interface follows Windows until a language is chosen");
            Check(settings.Clone().EnableHoverLookup && settings.Clone().HoverDelayMilliseconds == 1000, "Settings clone preserves automatic lookup");
            Check(new AppSettings() is { GameMode: false, ExcludedApplications.Count: 0 }, "Nothing is left out by default");
            var quiet = new AppSettings { GameMode = true, ExcludedApplications = [" juego ", "JUEGO", ""] };
            var quietCopy = quiet.NormalizedClone();
            quietCopy.ExcludedApplications.Add("otro");
            Check(quietCopy.GameMode && quietCopy.ExcludedApplications.SequenceEqual(["juego", "otro"]) &&
                quiet.ExcludedApplications.Count == 3, "Excluded applications are cleaned and copied");
            Check(new AppSettings { ExcludedApplications = null! }.NormalizedClone().ExcludedApplications.Count == 0, "Missing exclusions are an empty list");
            Check(new AppSettings { PopupOpacity = 0.55 }.Normalize().PopupOpacity == AppSettings.MinimumPopupOpacity, "An old, very transparent popup becomes readable");
            Check(new AppSettings { AccentColor = "#37c4b5" }.Normalize().AccentColor == AppSettings.DefaultAccentColor &&
                new AppSettings { AccentColor = "#8B5CF6" }.Normalize().AccentColor == "#8B5CF6", "The old original color becomes the new one, and a chosen color stays");
            Check(new AppSettings { HoverDelayMilliseconds = -1 }.Normalize().HoverDelayMilliseconds == AppSettings.MinimumHoverDelay, "Invalid dwell values are clamped");
            var settingsPath = Path.Combine(Path.GetTempPath(), "ChineseView-tests-" + Guid.NewGuid() + ".json");
            try
            {
                var service = new SettingsService(settingsPath);
                Check(service.TrySave(settings, out _), "Save hover preferences");
                Check(service.Load().EnableHoverLookup && service.Load().HoverDelayMilliseconds == 1000 && service.Load().Language == "en", "Reload preferences");
                // Options that no longer exist in the file are ignored.
                File.WriteAllText(settingsPath, "{\"autoHideSeconds\":5,\"ocrScanArea\":\"CurrentMonitor\",\"maxPronunciations\":3}");
                Check(!service.Load().EnableHoverLookup && service.Load().AutoHideSeconds == 5, "Old preferences migrate with automatic lookup disabled");
                Check(new AppSettings() is { AutoHideSeconds: 3, HoverDelayMilliseconds: 200, PinyinAboveHanzi: true, EnableHoverLookup: false, AutoPronounce: false },
                    "At first, the results are fast and have the pinyin above");
                File.WriteAllText(settingsPath, "{\"autoHideSeconds\":5,\"hoverDelayMilliseconds\":650,\"pinyinAboveHanzi\":false}");
                Check(service.Load() is { AutoHideSeconds: 5, HoverDelayMilliseconds: 650, PinyinAboveHanzi: false }, "What the user already had stays the same");
            }
            finally { if (File.Exists(settingsPath)) File.Delete(settingsPath); }

            Check(AppPackage.FamilyName is null && AppPackage.SharedTempPath == Path.GetTempPath(), "Without a package, the usual folders are used");
            Check(new StartupService().GetStatus().Success, "Starting with Windows can be read");

            TestOcrGeometry();
            TestCharacterBounds();
            LiveTextTests.TestChanges(Check);
            SearchTests.TestMarks(Check);
            SearchTests.TestPinyinAbove(Check);
            WordsTests.TestSentences(Check);
            WordsTests.TestHistory(Check);
            WordsTests.TestAnki(Check);
            if (args.Contains("--ui"))
            {
                // The pictures show the final state. TestMainWindow looks at the animations.
                Motion.Simulated = false;
                TestPopup(matcher, examples, args);
                TestHighlight();
                TestMainWindow(matcher, dictionary, args);
                TestSettingsWindow(args);
                TestMissingVoice(args);
                TestShortcuts(args);
                TestWords(matcher, args);
                TestSearchWindow(dictionary, args);
                TestStartNotice(args);
                TestTrayMenu();
                TestOverlay();
                TestStrokeOrder(args);
                TestContrastThemes(matcher, dictionary, examples, args);
                TestLanguageChange(matcher, examples, args);
                DictionaryTests.WithServer((dictionaries, german) => TestDictionaryWindows(matcher, dictionaries, german, args));
                if (args.Contains("--sample"))
                {
                    TestSample(matcher);
                    TestTrayMenuOnScreen(args);
                }

                if (args.Contains("--film")) Film(matcher, dictionary, args);
                if (args.Contains("--screen")) TestOnScreen(matcher, args);
                if (args.Contains("--live")) TestLiveText(args);
            }
            if (args.Contains("--ocr")) TestRecognition();
            Console.WriteLine($"PASS: {_passed} checks");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("FAIL: " + message);
        _passed++;
        Console.WriteLine("PASS: " + message);
    }

    private static void TestSegmentation(WordMatcher matcher)
    {
        // The occurrence is the first one of the character in the sentence.
        foreach (var (sentence, character, expected) in new[]
                 {
                     ("他从马上下来", "上", "马上"), ("他从马上下来", "下", "下来"),
                     ("研究生命的起源", "究", "研究"), ("研究生命的起源", "生", "生命"),
                     ("把手机给我", "手", "手机"), ("南京市长江大桥", "市", "南京市"),
                     ("結婚的和尚未結婚的", "和", "和"), ("結婚的和尚未結婚的", "尚", "尚未"),
                     ("我的女朋友很好", "朋", "女朋友"), ("他在銀行工作", "行", "銀行")
                 })
        {
            var context = new TextContext(sentence, sentence.IndexOf(character, StringComparison.Ordinal), 1);
            var found = matcher.Match(context, LexicalSelectionMode.ContainingCharacter)?.Text;
            Check(found == expected, $"{character} in {sentence} belongs to {expected} (found {found})");
        }

        var inside = new TextContext("我的女朋友很好", 3, 1);
        Check(matcher.Match(inside, LexicalSelectionMode.StartingAtCharacter)?.Text == "朋友",
            "Starting at a character still finds the shorter word inside a longer one");
        Check(matcher.Match(inside, LexicalSelectionMode.CharacterOnly)?.Text == "朋",
            "Single character lookup ignores word boundaries");
    }

    private static void TestOcrGeometry()
    {
        var recognition = new OcrRecognitionResult("女朋友", [new OcrTextRegion("女朋友", .99f,
            new OcrBounds(10, 10, 150, 50), 0,
            [new(10, 10), new(160, 10), new(160, 60), new(10, 60)])], 300, 100);
        var model = new OcrSelectionModel(recognition, new CaptureBounds(-600, 200, 600, 200));
        var first = model.HitTest(new ScreenPoint(-560, 250));
        var last = model.HitTest(new ScreenPoint(-310, 250));
        Check(first?.CharacterStart == 0 && last?.CharacterStart == 2, "OCR hit testing supports scaling and negative monitor coordinates");
        Check(model.GetSelectedText(first!, last!) == "女朋友", "Image drag selects the full word");
        Check(model.GetSelectedText(last!, first!) == "女朋友", "Reverse image drag gives the same text");
        Check(model.GetSelectionHighlightPolygons(first!, last!).Count > 0, "Image selection has visible highlights");
    }

    private static void TestCharacterBounds()
    {
        // A line that mixes Latin and Hanzi: Latin letters are narrower.
        var recognition = new OcrRecognitionResult("打开Chrome浏览器", [new OcrTextRegion("打开Chrome浏览器", .99f,
            new OcrBounds(0, 0, 880, 100), 0,
            [new(0, 0), new(880, 0), new(880, 100), new(0, 100)])], 1000, 200);
        var screen = new CaptureBounds(100, 50, 500, 100);
        var result = new OcrTextContextBuilder().BuildHoverResult(recognition, screen, new ScreenPoint(465, 75))!;
        Check(result.Character is "览", $"The cursor finds the Hanzi after Latin letters (found {result.Character})");
        var word = CharacterBounds.GetSpan(result.CharacterBounds, 8, 3)!;
        Check(Math.Abs(word.Right - 540) < 1 && word.X is > 360 and < 420 && word.Y == 50 && word.Height == 50,
            $"The word box is given in screen pixels (found {word})");
        Check(CharacterBounds.GetSpan(result.CharacterBounds, 9, 3) is null, "A span with unknown characters has no box");
        Check(CharacterBounds.GetSpan(null, 0, 1) is null, "Text without positions has no box");

        // Four Hanzi that go up to the right, 100 pixels in 400.
        var tilted = new OcrRecognitionResult("中秋快乐", [new OcrTextRegion("中秋快乐", .99f,
            new OcrBounds(0, 0, 400, 200), -14,
            [new(0, 100), new(400, 0), new(400, 100), new(0, 200)])], 400, 200);
        var last = new OcrTextContextBuilder().BuildHoverResult(tilted, new CaptureBounds(0, 0, 400, 200), new ScreenPoint(360, 60))!;
        var end = CharacterBounds.GetSpan(last.CharacterBounds, 2, 2)!;
        Check(last.Character == "乐" && end.X > 195 && end.Right < 405 && end.Y < 1 && end.Bottom < 155,
            $"The box of a word follows a tilted line (found {last.Character}, {end})");
    }

    private static void TestExamples(ExampleSentenceService examples)
    {
        var library = examples.Find("图书馆", "es");
        Check(library.Count == 3 && library.All(e => e.Text.Substring(e.WordStart, e.WordLength) is "图书馆" or "圖書館"),
            "Example sentences point at the word, simplified or traditional");
        Check(library.All(e => new[] { e.Number, e.Author, e.Translation, e.TranslationNumber, e.Translator }
            .All(field => field.Length > 0)), "Example sentences credit their authors");
        Check(examples.Find("上", "es").All(e => !e.Text.Contains("马上")), "A character is not illustrated with a longer word");
        Check(examples.Find("没有这个词", "es").Count == 0, "Unknown words have no examples");
        Check(examples.Find("朋友", "es").Any(e => e.Language == "es") && examples.Find("朋友", "en").All(e => e.Language == "en"),
            "Translations are in the language of the interface or in English");
        Check(examples.Find("图书馆", "en").Count == 3, "English has its own three sentences");
        var missing = new ExampleSentenceService(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".gz"));
        try { missing.Loaded.Wait(); }
        catch (AggregateException) { }
        Check(missing.Find("朋友", "es").Count == 0, "A missing file only removes the examples");
    }

    private static void TestPopup(WordMatcher matcher, ExampleSentenceService examples, string[] args)
    {
        var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        // The clicks of the tests do not go through the loop of WPF, which does this in the application.
        SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext(application.Dispatcher));
        // Most of the checks look for the pinyin next to the meaning. The ones of the pinyin above are at the end.
        var settings = new AppSettings { PinyinAboveHanzi = false };
        var difficulties = WordDifficultyService.LoadFromAppDirectory();
        var popup = new HoverPopup(settings)
        {
            AlternativesProvider = matcher.FindAlternatives,
            CanPronounce = () => true,
            // They would be taken from whoever is using the computer.
            KeysAllowed = () => false
        };
        // Outside of every monitor: the window is real, but nobody sees it.
        var far = new ScreenPoint(-20000, -20000);
        HoverResult Read(string sentence, string character)
        {
            var context = new TextContext(sentence, sentence.IndexOf(character, StringComparison.Ordinal), character.Length);
            return new HoverResult(far, "test", "Text", "", sentence, character, true, context);
        }
        WordMatch Show(string sentence, string character)
        {
            var result = Read(sentence, character);
            var match = matcher.Match(result.TextContext!, LexicalSelectionMode.StartingAtCharacter)!;
            popup.ShowResult(result, match, difficulties.Lookup(match.Entry.Simplified, match.Entry.Traditional));
            return match;
        }
        var root = (FrameworkElement)popup.Content;
        Button[] Buttons() => Descendants(root).OfType<Button>().Where(IsShown).ToArray();
        void Click(string name) => Buttons()
            .Single(b => Equals(b.Content, name) || AutomationProperties.GetName(b) == name)
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        bool Shows(string text) => Descendants(root).OfType<TextBlock>().Any(b => IsShown(b) &&
            string.Concat(b.Inlines.OfType<System.Windows.Documents.Run>().Select(run => run.Text)).Contains(text));

        // The application asks for the handle at the start, long before the first lookup.
        new System.Windows.Interop.WindowInteropHelper(popup).EnsureHandle();
        Show("女朋友", "朋");
        var word = Descendants(root).OfType<TextBlock>().First();
        var header = (FrameworkElement)((FrameworkElement)word.Parent).Parent;
        Check(System.Windows.Controls.Primitives.LayoutInformation.GetLayoutClip((FrameworkElement)word.Parent) is null && header.ActualHeight >= word.ActualHeight,
            $"The first word is shown whole (found {word.ActualHeight:F1} in {header.ActualHeight:F1})");
        Render(args, "popup", root);
        Check(Buttons().Length == 2, $"A result only has two buttons (found {Buttons().Length})");
        Check(Shows("friend"), "The definition is visible at once");
        Check(Shows("Clasificador: 个 gè, 位 wèi") && !Shows("CL:"), "Measure words are shown in readable form");
        Check(!Shows("Caracteres"), "Character details start closed");
        var voice = false;
        popup.PronounceRequested += () => voice = true;
        Click("Escuchar");
        Check(voice, "Listen action is wired");

        popup.ExamplesProvider = word => examples.Find(word, UiText.Code);
        Show("女朋友", "朋");
        Check(Buttons().Length == 3 && !Shows("Ejemplos"), "Words with examples get a button, closed at first");
        Render(args, "popup-con-boton", root);
        Click("Ejemplos");
        Check(Shows("Ejemplos") && Shows("Tatoeba, CC BY 2.0 FR"), "The button shows sentences and their authors");
        Render(args, "popup-ejemplos", root);
        Show("女朋友", "女");
        Check(Shows("Ejemplos"), "The examples stay open for the next word");
        Click("Ejemplos");
        Check(!Shows("Tatoeba"), "The button closes the examples");
        TestPopupKeys(popup, () => Show("女朋友", "朋"), () => Shows("Tatoeba"));
        popup.ExamplesProvider = _ => [];
        Show("女朋友", "朋");
        Check(Buttons().Length == 2, "Words without examples have no button");

        Click("Más");
        Check(Shows("Caracteres"), "More shows the meaning of each character");
        Render(args, "popup-mas", root);
        Click("Fijar");
        Check(popup.IsPinned && Buttons().Any(b => Equals(b.Content, "Soltar")), "Pin action is wired and shows its state");
        Click("Soltar");
        Check(Buttons().Select(b => b.Content).OfType<string>().TakeLast(4).SequenceEqual(["Copiar", "Trazos", "Fijar", "Otras acciones…"]),
            "Only the most used actions are in view");
        Click("Otras acciones…");
        Check(Buttons().Any(b => Equals(b.Content, "Copiar ficha")) && Buttons().All(b => !Equals(b.Content, "Otras acciones…")), "The others are one step away");
        Render(args, "popup-otras-acciones", root);
        Click("Ajustar");
        Render(args, "popup-ajustar", root);
        TextContext? requested = null;
        WordMatch? candidate = null;
        popup.SelectionLookupRequested += (selection, word) => { requested = selection; candidate = word; };
        Click("女朋友");
        Check(requested?.Character == "女朋友" && candidate?.Text == "女朋友", "Alternative button requests the exact source span");
        Click("＋ izquierda");
        Check(requested?.Character == "女朋友" && candidate is null, "Boundary button requests an exact lookup");
        var image = false;
        popup.SelectImageRequested += _ => image = true;
        Click("Leer imagen");
        Check(image, "Image selection action is wired");

        popup.NavigateTo(matcher.LookupExact("友")!);
        Check(Buttons().Any(b => AutomationProperties.GetName(b) == "Atrás"), "A second word can go back");
        Click("Atrás");
        Check(Shows("朋友") && Buttons().All(b => AutomationProperties.GetName(b) != "Atrás"), "Back returns to the first word");
        Click("Más");

        Show("请打开这个文件", "打");
        Render(args, "popup-largo", root);
        var before = Descendants(root).OfType<TextBlock>().Count(IsShown);
        Buttons().Single(b => b.Content is string text && text.EndsWith("más")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(Descendants(root).OfType<TextBlock>().Count(IsShown) > before, "Long entries open on request");

        Show("女朋友", "朋");
        Click("Más");
        Check(Buttons().Any(b => Equals(b.Content, "Otras acciones…")) && Buttons().All(b => !Equals(b.Content, "Copiar ficha")), "The next word starts with the short menu");
        // Its characters have their own pinyin.
        Click("Más");
        settings.PinyinAboveHanzi = true;
        foreach (var (mode, name) in new[] { (DifficultyColorMode.None, "un-color"), (DifficultyColorMode.Tone, "tonos") })
        {
            settings.DifficultyColors = mode;
            popup.ApplySettings(settings);
            Show("女朋友", "女");
            var syllables = Descendants(root).OfType<TextBlock>().First().Inlines.OfType<System.Windows.Documents.InlineUIContainer>()
                .Select(piece => string.Join("", ((StackPanel)piece.Child).Children.OfType<TextBlock>().Select(text => text.Text))).ToArray();
            Check(syllables.SequenceEqual(["nǚ女", "péng朋", "you友"]), $"The pinyin goes over each character (found {string.Join(" ", syllables)})");
            // The title contains the ones that go over it.
            var above = Descendants(Descendants(root).OfType<TextBlock>().First()).ToHashSet();
            var below = Descendants(root).OfType<TextBlock>().Where(b => IsShown(b) && !above.Contains(b))
                .Select(b => string.Concat(b.Inlines.OfType<System.Windows.Documents.Run>().Select(run => run.Text)))
                .Where(text => text.Contains("péng")).ToArray();
            Check(below.Length == 0, $"And not again below (found {string.Join(" | ", below)})");
            Render(args, $"popup-pinyin-arriba-{name}", root);
        }

        Show("长大", "长");
        Render(args, "popup-pinyin-arriba-corta", root);
        Show("一不做，二不休", "一不做");
        Render(args, "popup-pinyin-arriba-larga", root);
        settings.PinyinAboveHanzi = false;
        settings.DifficultyColors = DifficultyColorMode.None;

        // Long words are smaller.
        Show("女朋友", "朋");
        settings.HanziFont = "KaiTi";
        settings.HanziFontSize = 60;
        popup.ApplySettings(settings);
        var title = Descendants(root).OfType<TextBlock>().First();
        Check(title.FontFamily.Source.StartsWith("KaiTi") && title.FontSize == 60, "The Hanzi font can be changed");
        settings.Theme = AppTheme.Light;
        popup.ApplySettings(settings);
        Show("他在图书馆学习汉语", "图");
        Render(args, "popup-kaiti-claro", root);
        popup.ShowStatus("Texto no reconocido", "No hay texto legible cerca del cursor.", far);
        Render(args, "popup-aviso", root);
        popup.Close();
    }

    private static void TestSettingsWindow(string[] args)
    {
        var path = Path.Combine(Path.GetTempPath(), "ChineseView-tests-" + Guid.NewGuid() + ".json");
        try
        {
            foreach (var theme in new[] { AppTheme.Dark, AppTheme.Light })
            {
                var service = new SettingsService(path);
                var settings = new AppSettings { Theme = theme, EnableHoverLookup = true, ExcludedApplications = ["juego", "chrome"] };
                var settingsPage = new SettingsPage(settings, service,
                    ["Voz de prueba"], (_, _) => throw new NotSupportedException(), [HotKeyCommand.SelectImage]);
                AppSettings? saved = null;
                settingsPage.SettingsChanged += changed => saved = changed;
                var window = Open(settingsPage, settings, MainSection.Settings);
                var root = (FrameworkElement)window.Content;
                var fonts = Descendants(root).OfType<ComboBox>()
                    .Single(c => AutomationProperties.GetName(c) == "Fuente china");
                var limit = Environment.TickCount64 + 15000;
                while (fonts.Items.Count < 2 && Environment.TickCount64 < limit) { Pump(); Thread.Sleep(20); }
                Check(fonts.Items.Count > 1, $"Installed Chinese fonts are listed (found {fonts.Items.Count})");
                var pages = Descendants(root).OfType<RadioButton>().Where(tab => tab.GroupName == "Page").ToArray();
                Check(pages.Select(tab => tab.Content).SequenceEqual(["General", "Consulta", "Apariencia", "Audio", "Atajos"]) &&
                    pages[0].IsChecked == true, "The settings are split into a few pages");
                Descendants(root).OfType<Expander>().Single().IsExpanded = true;
                foreach (var page in pages)
                {
                    page.IsChecked = true;
                    Pump();
                    // The popup of the preview has its own.
                    Check(Descendants(root).OfType<ScrollViewer>().Count(viewer => viewer.Parent is DockPanel && IsShown(viewer)) == 1, $"Only the page {page.Content} is shown");
                    Render(args, $"configuracion-{theme}-{page.Content}", root);
                }

                pages[2].IsChecked = true;
                Pump();
                var scroller = Descendants(root).OfType<ScrollViewer>().Single(viewer => viewer.Parent is DockPanel && IsShown(viewer));
                scroller.ScrollToEnd();
                scroller.UpdateLayout();
                Render(args, $"configuracion-{theme}-Apariencia-2", root);
                pages[1].IsChecked = true;
                Pump();
                var accent = theme == AppTheme.Dark ? "#FFB88A" : "#B1480F";
                Check(window.Resources.Values.OfType<SolidColorBrush>().Any(brush =>
                    $"#{brush.Color.R:X2}{brush.Color.G:X2}{brush.Color.B:X2}" == accent), "The controls use the chosen accent");
                Check(window.Resources.Values.OfType<GradientBrush>().Any(brush => brush.GradientStops.Any(stop =>
                    $"#{stop.Color.R:X2}{stop.Color.G:X2}{stop.Color.B:X2}" == accent)), "Also the text boxes");
                if (theme == AppTheme.Dark) TestExcludedApplications(root);
                Check(Descendants(root).OfType<Button>().All(b => b.Content is not ("Guardar" or "Aplicar" or "Cancelar")), "There is nothing to confirm");
                saved = null;
                fonts.SelectedIndex = fonts.SelectedIndex == 0 ? 1 : 0;
                var font = AutomationProperties.GetName(fonts) + fonts.SelectedItem;
                Wait(300);
                Check(window.IsVisible && saved is not null && font.Contains(saved.HanziFont) && service.Load().HanziFont == saved.HanziFont,
                    "A change is saved and applied at once");
                Toggle(root, "Modo juego");
                window.Close();
                Check(saved!.GameMode && service.Load().GameMode, "Closing at once does not lose the last change");
            }
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    private static double NaturalWidth(TextBlock label) => new FormattedText(
        label.Text, System.Globalization.CultureInfo.CurrentUICulture, label.FlowDirection,
        new Typeface(label.FontFamily, label.FontStyle, label.FontWeight, label.FontStretch), label.FontSize, Brushes.Black, 1).Width;

    /// <summary>The window of the application with one page. It is real, but outside of every monitor.</summary>
    private static MainWindow Open(AppPage page, AppSettings settings, MainSection section)
    {
        var window = new MainWindow(settings, _ => page)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowActivated = false
        };
        window.Open(section);
        return window;
    }

    /// <summary>The first section, and how the window goes from one to another.</summary>
    private static void TestMainWindow(WordMatcher matcher, IChineseDictionary dictionary, string[] args)
    {
        var difficulties = WordDifficultyService.LoadFromAppDirectory();
        var search = new WordSearch(dictionary, difficulties);
        static void Click(FrameworkElement control)
        {
            if (control is CheckBox box) box.IsChecked = box.IsChecked != true;
            control.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, control));
        }

        WordCard CreateCard(SeenWord word) => new(word, () => WordReadings.Merge(matcher.LookupExact(word.Simplified)!.Entries, [], true),
            difficulties.Lookup(word.Simplified, word.Traditional), prefersTraditional: false);
        WordsTests.InFolder(folder =>
        {
            using var history = new WordHistory(Path.Combine(folder, "words.sqlite3"));
            string[] words = ["蝴蝶", "朋友", "环境", "图书馆", "学习", "电影", "天气", "咖啡", "火车", "音乐", "春天", "月亮"];
            for (var index = 0; index < words.Length; index++)
                history.Record(words[index], dictionary.Find(words[index])[0].Traditional, null, DateTimeOffset.Now.AddDays(-(index * index / 14)));
            foreach (var word in words[1..4]) history.SetSaved(word, dictionary.Find(word)[0].Traditional, true, null, DateTimeOffset.Now);
            var path = Path.Combine(folder, "settings.json");
            foreach (var theme in new[] { AppTheme.Light, AppTheme.Dark })
            {
                var settings = new AppSettings { Theme = theme, EnableLiveText = true };
                var events = new List<string>();
                AppSettings? saved = null;
                HomePage CreateHome()
                {
                    var page = new HomePage(settings, search.Find, hit => CreateCard(
                        new SeenWord(hit.Entry.Simplified, hit.Entry.Traditional, 0, default, default, null, IsSaved: false)),
                        history.Read, CreateCard);
                    page.PauseChanged += paused => events.Add($"pausa {paused}");
                    page.HoverChanged += isOn => events.Add($"cursor {isOn}");
                    page.LiveTextChanged += isOn => events.Add($"marcas {isOn}");
                    page.ImageRequested += () => events.Add("imagen");
                    page.WordsRequested += () => events.Add("palabras");
                    page.SeenWordChosen += (word, _) => events.Add(word.Simplified);
                    return page;
                }

                GuidePage CreateGuide()
                {
                    var page = new GuidePage(settings);
                    page.HoverChanged += isOn => events.Add($"guía {isOn}");
                    page.WordsRequested += () => events.Add("guía palabras");
                    page.TourRequested += () => events.Add("recorrido");
                    return page;
                }

                SettingsPage CreateSettings()
                {
                    var page = new SettingsPage(settings, new SettingsService(path), ["Voz de prueba"]);
                    page.SettingsChanged += changed => saved = changed;
                    return page;
                }

                var window = new MainWindow(settings, section => section switch
                {
                    MainSection.Words => new WordsPage(history, settings, () => { }, CreateCard),
                    MainSection.Settings => CreateSettings(),
                    MainSection.Guide => CreateGuide(),
                    _ => CreateHome()
                })
                {
                    WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowActivated = false
                };
                window.Open();
                Pump();
                var root = (FrameworkElement)window.Content;
                T Find<T>(string name) where T : FrameworkElement => VisualDescendants(root).OfType<T>()
                    .Single(control => control.IsVisible && (AutomationProperties.GetName(control) == name || control is ContentControl { Content: string text } && text == name));
                var home = (HomePage)window.Page!;
                Check(window.Section == MainSection.Home && Find<RadioButton>("Inicio").IsChecked == true, "The window opens in its first section");
                Check(Find<CheckBox>("Tangerpop").IsChecked == true && Find<CheckBox>("Marcar el texto chino de la pantalla").IsChecked == true &&
                    Find<CheckBox>("Consultar al detener el cursor").IsChecked == false, "The first section tells what is on");
                Check(VisualDescendants(root).OfType<RadioButton>().All(tab => tab.ActualWidth is > 85 and <= 100 &&
                    VisualDescendants(tab).OfType<TextBlock>().All(label => label.ActualWidth <= tab.ActualWidth && NaturalWidth(label) <= label.ActualWidth + 0.5)),
                    "The name of each section fits");
                bool Says(string text) => VisualDescendants(root).OfType<TextBlock>().Any(block => block.IsVisible && block.Text == text);
                Check(Find<Button>("朋友").ActualWidth > 380 && Find<Button>("Leer una imagen").ActualWidth > 180, "The actions of the first section use its whole width");
                Check(Find<CheckBox>("Tangerpop") is { ActualWidth: > 90, ActualHeight: > 90 }, "The button that pauses the application is the largest one");
                Check(Says("Palabras guardadas") && Says("Últimas palabras") &&
                    Find<Button>("朋友").TranslatePoint(new Point(), root).Y < Find<Button>("蝴蝶").TranslatePoint(new Point(), root).Y, "The saved words go first");
                Check(Says("Hoy: 4") && Says("Consultadas en total: 12") && Says("Guardadas: 3"), "The first section counts the new words");
                Render(args, $"principal-{theme}", root);
                Click(Find<CheckBox>("Consultar al detener el cursor"));
                Click(Find<CheckBox>("Marcar el texto chino de la pantalla"));
                Click(Find<Button>("Leer una imagen"));
                Click(Find<Button>("Ver todas"));
                Click(Find<Button>("朋友"));
                Click(Find<CheckBox>("Tangerpop"));
                Check(events.SequenceEqual(["cursor True", "marcas False", "imagen", "palabras", "朋友", "pausa True"]),
                    $"The first section has what is most used (found {string.Join(", ", events)})");
                home.ShowState(settings, isPaused: true);
                Pump();
                Check(!Find<CheckBox>("Consultar al detener el cursor").IsEnabled && Find<CheckBox>("Tangerpop").IsChecked == false,
                    "While it is paused, the rest of the options wait");
                Render(args, $"principal-{theme}-pausa", root);

                history.SetSaved("朋友", "朋友", false, null, DateTimeOffset.Now);
                home.RefreshWords();
                Pump();
                Check(Says("Guardadas: 2"), "The first section follows the changes of the words");
                history.SetSaved("朋友", "朋友", true, null, DateTimeOffset.Now);

                Motion.Simulated = true;
                home.ShowState(settings, isPaused: false);
                var power = Find<CheckBox>("Tangerpop");
                var on = (UIElement)power.Template.FindName("On", power);
                Check(on.HasAnimatedProperties && power.IsChecked == true, "Turning the application on is animated");
                Wait(800);
                Check(on.Opacity == 1 && ((UIElement)power.Template.FindName("Ring", power)).Opacity == 0, "The animation ends in the state of the application");
                home.ShowState(settings, isPaused: true);
                Wait(800);
                Check(on.Opacity == 0, "Pausing it also ends in its state");
                Motion.Simulated = false;
                home.ShowState(settings, isPaused: false);
                Check(on.Opacity == 1, "Nothing moves when Windows avoids the animations");

                string? address = null;
                window.PageRequested += page => address = page;
                Click(Find<Button>("Donar"));
                Check(address == AppInfo.DonationAddress, "Donating is in the bar of the window");
                Click(Find<Button>("Comentarios"));
                Check(address == AppInfo.FeedbackAddress, "The feedback is in the bar of the window");

                events.Clear();
                Find<RadioButton>("Guía").IsChecked = true;
                Pump();
                var guide = (GuidePage)window.Page!;
                var sentence = VisualDescendants(guide).OfType<TextBox>().Single();
                ScreenPoint At(double x, double y) => sentence.PointToScreen(new Point(x, y)) is var point ? new ScreenPoint((int)point.X, (int)point.Y) : default;
                Check(guide.IsOverSample(At(20, 15)) && !guide.IsOverSample(At(20, -60)), "Resting the cursor works on the sentence of the guide, and only there");
                Render(args, $"principal-{theme}-guia", root);
                Click(Find<CheckBox>("Consultar al detener el cursor"));
                Check(events.SequenceEqual(["guía True"]) && VisualDescendants(guide).OfType<TextBlock>().Any(block => block.Text.StartsWith("Pruébalo aquí: detén")),
                    "The guide tells how to try each way to look up");
                Click(Find<Button>("Abrir mis palabras"));
                Check(events[^1] == "guía palabras", "The guide opens the words");
                Click(Find<Button>("Ver el recorrido"));
                Check(events[^1] == "recorrido", "The guide offers the tour");

                window.Open(MainSection.Home);
                Find<RadioButton>("Guía").IsChecked = true;
                Click(Find<RadioButton>("Guía"));
                var titles = new List<string>();
                IInputElement? Hit(FrameworkElement element) => root.InputHitTest(element.TranslatePoint(new Point(element.ActualWidth / 2, element.ActualHeight / 2), root));
                for (var stop = 1; stop <= 7; stop++)
                {
                    Pump();
                    titles.Add(VisualDescendants(root).OfType<TextBlock>().Single(block => block.IsVisible && block.FontSize == 17 && block.FontWeight == FontWeights.SemiBold &&
                        VisualDescendants(root).OfType<Border>().Any(card => card.Width == 336 && card.IsAncestorOf(block))).Text);
                    Check(Says($"{stop} / 7"), $"The tour is in its place {stop}");
                    var note = VisualDescendants(root).OfType<Border>().Single(card => card.Width == 336);
                    var corner = note.TranslatePoint(new Point(), root);
                    Check(corner.X >= 0 && corner.Y >= 0 && corner.X + note.ActualWidth <= root.ActualWidth && corner.Y + note.ActualHeight <= root.ActualHeight,
                        $"Its text is inside of the window ({stop})");
                    if (stop == 1) Check(window.Section == MainSection.Home && Hit(Find<CheckBox>("Tangerpop")) is Border, "What it explains does not answer yet");
                    Render(args, $"recorrido-{theme}-{stop}", root);
                    if (stop < 7) Click(Find<Button>("Siguiente"));
                }

                Check(titles.Distinct().Count() == 7, $"Each place has its own text (found {string.Join(", ", titles)})");
                Check(window.Section == MainSection.Guide && VisualDescendants(root).OfType<TextBox>().Single() is var trial &&
                    Hit(trial) is DependencyObject reached && trial.IsAncestorOf(reached), "The last place is the sentence, which can be tried");
                Click(Find<Button>("Atrás"));
                Check(Says("6 / 7"), "The tour can go back");
                Click(Find<Button>("Siguiente"));
                Click(Find<Button>("Listo"));
                Pump();
                Check(!Says("7 / 7") && window.Section == MainSection.Guide, "The tour ends in the guide");
                window.Open(MainSection.Home);
                window.StartTour();
                Click(Find<Button>("Siguiente"));
                Click(Find<Button>("Saltar"));
                Check(!Says("2 / 7") && window.Section == MainSection.Home, "Leaving it early changes nothing");
                Motion.Simulated = true;
                window.StartTour();
                Click(Find<Button>("Siguiente"));
                Click(Find<Button>("Siguiente"));
                Wait(700);
                Check(Says("3 / 7") && VisualDescendants(root).OfType<Border>().Single(card => card.Width == 336).Opacity == 1, "Its animation ends in its place");
                window.Open(MainSection.Settings);
                Motion.Simulated = false;
                Pump();
                Check(!Says("3 / 7"), "Opening a section ends the tour");

                Find<RadioButton>("Palabras").IsChecked = true;
                Pump();
                Check(window.Page is WordsPage { VisibleWords.Count: 12 }, "The words are a section of the window");
                Render(args, $"principal-{theme}-palabras", root);
                window.Open(MainSection.Settings);
                Pump();
                Check(window.Page is SettingsPage && Find<RadioButton>("Configuración").IsChecked == true, "The settings are a section of the window");
                Render(args, $"principal-{theme}-configuracion", root);
                Descendants(root).OfType<RadioButton>().Single(tab => Equals(tab.Content, "Consulta")).IsChecked = true;
                Toggle((FrameworkElement)window.Page!, "Modo juego");
                window.Open(MainSection.Home);
                Check(saved is { GameMode: true }, "Going to another section keeps the last change of the settings");
                window.Open();
                Check(window.Section == MainSection.Home, "Opening the window again leaves it where it was");
                window.Close();
            }
        });
    }

    private static void Toggle(FrameworkElement root, string name)
    {
        var box = Descendants(root).OfType<CheckBox>().Single(box => AutomationProperties.GetName(box) == name);
        box.IsChecked = box.IsChecked != true;
        box.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    }

    /// <summary>Without a Chinese voice, the settings open the page of Windows that installs them and notice the new one.</summary>
    private static void TestMissingVoice(string[] args)
    {
        var path = Path.Combine(Path.GetTempPath(), "ChineseView-tests-" + Guid.NewGuid() + ".json");
        IReadOnlyList<string> voices = [];
        var page = new SettingsPage(new AppSettings(), new SettingsService(path), [], (_, _) => throw new NotSupportedException(),
            findVoices: () => Task.FromResult(voices));
        var window = Open(page, new AppSettings(), MainSection.Settings);
        FrameworkElement Root() => (FrameworkElement)window.Content;
        void OpenAudio() => Descendants(Root()).OfType<RadioButton>().Single(tab => Equals(tab.Content, "Audio")).IsChecked = true;
        Button? Find() => Descendants(Root()).OfType<Button>().SingleOrDefault(button => IsShown(button) && Equals(button.Content, "Añadir una voz en Windows"));
        OpenAudio();
        Pump();
        Render(args, "configuracion-sin-voz", Root());
        string? opened = null;
        page.PageRequested += address => opened = address;
        Find()!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(opened == "ms-settings:speech" && window.IsVisible, "A missing voice has a button that opens the page of Windows");
        void ComeBack() => typeof(Window).GetMethod("OnActivated", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [EventArgs.Empty]);
        ComeBack();
        Wait(50);
        Check(Find() is not null, "The button stays until there is a voice");
        voices = ["Voz nueva"];
        ComeBack();
        Wait(50);
        Check(Find() is null && Descendants(Root()).OfType<ComboBox>().Any(box => IsShown(box) && box.Items.Cast<object>().Any(item => $"{item}".Contains("Voz nueva"))),
            "The new voice appears when the user returns");
        window.Close();
        if (File.Exists(path)) File.Delete(path);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr word, IntPtr parameter);

    /// <summary>The messages of Windows are sent here, without touching the keyboard.</summary>
    private static void TestPopupKeys(HoverPopup popup, Action show, Func<bool> showsExamples)
    {
        var keys = (PopupKeyService)typeof(HoverPopup).GetField("_keys", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(popup)!;
        Check(keys.Taken.Count == 0, "The popup takes no keys where they are not allowed");
        var handle = new System.Windows.Interop.WindowInteropHelper(popup).Handle;
        void Press(PopupKey key)
        {
            SendMessage(handle, 0x0312, 0x5050 + (int)key, 0);
            Pump();
        }

        var (allowed, saved, isSaved) = (popup.KeysAllowed, new List<bool>(), popup.IsSaved);
        (popup.KeysAllowed, popup.SaveChanged, popup.IsSaved) = (() => true, (_, save) => { saved.Add(save); return null; }, _ => saved.LastOrDefault());
        try
        {
            show();
            if (keys.Taken.Count < 4)
            {
                // Another application may have them, or someone may be writing.
                Console.WriteLine($"SKIP: the keys of the popup (only {string.Join(", ", keys.Taken)})");
                return;
            }

            Press(PopupKey.Examples);
            Check(showsExamples(), "The 3 shows the examples");
            Press(PopupKey.Examples);
            Press(PopupKey.Save);
            Check(saved.SequenceEqual([true]), "The 2 saves the word");
            Press(PopupKey.Close);
            Check(!popup.IsVisible && keys.Taken.Count == 0, "Esc closes the popup and leaves the keys");
        }
        finally
        {
            keys.Release();
            (popup.KeysAllowed, popup.SaveChanged, popup.IsSaved) = (allowed, null, isSaved);
        }
    }

    private static void TestSearchWindow(IChineseDictionary dictionary, string[] args)
    {
        var search = new WordSearch(dictionary, WordDifficultyService.LoadFromAppDirectory());
        foreach (var theme in new[] { AppTheme.Dark, AppTheme.Light })
        {
            var page = new HomePage(new AppSettings { Theme = theme }, search.Find, hit => new WordCard(
                new SeenWord(hit.Entry.Simplified, hit.Entry.Traditional, 0, default, default, null, IsSaved: false),
                () => WordReadings.Merge([hit.Entry], [], true), hit.Difficulty, prefersTraditional: false));
            var chosen = new List<string>();
            page.WordChosen += (hit, _) => chosen.Add(hit.Entry.Simplified);
            var window = Open(page, new AppSettings { Theme = theme }, MainSection.Home);
            Pump();
            var root = (FrameworkElement)window.Content;
            Render(args, $"buscador-{theme}-vacio", root);
            var box = Descendants(root).OfType<TextBox>().Single();
            var list = Descendants(root).OfType<ListBox>().Single();
            bool Says(string text) => Descendants(root).OfType<TextBlock>().Any(block => IsShown(block) && block.Text.StartsWith(text));
            void Write(string text)
            {
                box.Text = text;
                Wait(700);
            }

            void Press(Key key, bool isPreview = true) => page.RaiseEvent(new KeyEventArgs(new TestKeyboard(key), PresentationSource.FromVisual(window)!, 0, key)
            {
                RoutedEvent = isPreview ? Keyboard.PreviewKeyDownEvent : Keyboard.KeyDownEvent
            });

            Check(Says("Escribe 朋友"), "The search tells what can be written");
            Write("women");
            Check(list.Items.Count > 1 && list.Items.Groups?.Count == 2 && !Says("Escribe"), $"The search shows its results (found {list.Items.Count})");
            Render(args, $"buscador-{theme}-pinyin", root);
            Press(Key.Enter);
            Press(Key.Down);
            Press(Key.Enter);
            Check(chosen is ["我们", var second] && second != "我们", "The arrows and Enter choose a word");
            Write("学");
            Render(args, $"buscador-{theme}-hanzi", root);
            Write("zzzz");
            Check(Says("Ninguna palabra coincide"), "The search says when there is nothing");
            Press(Key.Escape);
            Wait(500);
            Check(box.Text.Length == 0 && window.IsVisible && Says("Escribe 朋友"), "Esc cleans the search");
            Press(Key.Escape, isPreview: false);
            Check(!window.IsVisible, "Esc closes the window when there is nothing to clean");
        }
    }

    private static void TestShortcuts(string[] args)
    {
        var defaults = Shortcut.Defaults;
        Check(defaults.Values.All(shortcut => shortcut.IsAllowed && Shortcut.Parse($"{shortcut}") == shortcut) &&
            $"{defaults[HotKeyCommand.Analyze]}" == "Ctrl + Shift + D", "The original shortcuts can be written and read");
        Check(new[] { "Ctrl+C", "Shift + D", "D", "Alt + F4", "Ctrl + Shift", "Ctrl + Shift + Tab", "Ctrl + Shift + Fn", "", null }
            .All(text => Shortcut.Parse(text) is null), "The keys that other applications need are not accepted");
        Check(Shortcut.Parse("ctrl+alt+7") == new Shortcut(ModifierKeys.Control | ModifierKeys.Alt, Key.D7) &&
            Shortcut.Parse("Shift + F9") == new Shortcut(ModifierKeys.Shift, Key.F9), "Numbers and function keys are accepted");

        var path = Path.Combine(Path.GetTempPath(), "ChineseView-tests-" + Guid.NewGuid() + ".json");
        try
        {
            File.WriteAllText(path, """{ "shortcuts": { "Analyze": "Ctrl + Shift + O", "Otro": "Ctrl + Shift + K" }, "autoHideSeconds": 9 }""");
            var service = new SettingsService(path);
            Check(service.Load() is { AutoHideSeconds: 9 } repeated && repeated.GetShortcuts().SequenceEqual(defaults),
                "Two actions with the same keys go back to the original ones");
            File.WriteAllText(path, """{ "shortcuts": { "Analyze": "Ctrl + Alt + F2", "Exit": "nada" } }""");
            Check($"{service.Load().GetShortcuts()[HotKeyCommand.Analyze]}" == "Ctrl + Alt + F2" && service.Load().Shortcuts.Count == 1,
                "Only the valid shortcuts of the file are used");

            File.WriteAllText(path, """{ "shortcuts": { "Analyze": "Ctrl + Shift + E" } }""");
            var older = service.Load().GetShortcuts();
            Check($"{older[HotKeyCommand.Analyze]}" == "Ctrl + Shift + E" && $"{older[HotKeyCommand.Search]}" == "Ctrl + Shift + F",
                "The search takes other keys when the user already gave them to something else");

            var taken = Shortcut.Parse("Ctrl + Shift + F5");
            var page = new SettingsPage(new AppSettings(), service,
                unavailableShortcuts: [HotKeyCommand.SelectImage], isShortcutFree: shortcut => shortcut != taken);
            var window = Open(page, new AppSettings(), MainSection.Settings);
            var choosing = new List<bool>();
            AppSettings? saved = null;
            page.ChoosingShortcutChanged += choosing.Add;
            IReadOnlyDictionary<HotKeyCommand, Shortcut>? changed = null;
            page.ShortcutsChanged += shortcuts => changed = shortcuts;
            page.SettingsChanged += settings => saved = settings;
            var root = (FrameworkElement)window.Content;
            Descendants(root).OfType<RadioButton>().Single(tab => Equals(tab.Content, "Atajos")).IsChecked = true;
            Pump();
            Button Find(string action) => Descendants(root).OfType<Button>()
                .Single(button => AutomationProperties.GetName(button).StartsWith(action + ": "));
            bool Says(string text) => Descendants(root).OfType<TextBlock>().Any(block => IsShown(block) && block.Text.Contains(text));
            void Press(params Key[] keys)
            {
                var keyboard = new TestKeyboard(keys);
                page.RaiseEvent(new KeyEventArgs(keyboard, PresentationSource.FromVisual(window)!, 0, keys[^1])
                {
                    RoutedEvent = Keyboard.PreviewKeyDownEvent
                });
                Pump();
            }

            Check(Says("Ctrl + Shift + O · "), "A shortcut of another application is marked");
            var look = Find("Consultar o cerrar");
            Click(look);
            Check(Equals(look.Content, "Presiona las teclas… (Esc cancela)") && choosing.SequenceEqual([true]), "A shortcut waits for its new keys");
            Press(Key.LeftCtrl, Key.C);
            Check(Says("Usa dos de Ctrl") && IsChoosing(look), "Copying cannot be taken away from other applications");
            Render(args, "atajos-eligiendo", root);
            Press(Key.LeftCtrl, Key.LeftShift, Key.A);
            Check(Says("ya usa Ctrl + Shift + A") && IsChoosing(look), "Two actions cannot have the same keys");
            Press(Key.LeftCtrl, Key.LeftShift, Key.F5);
            Check(Says("Ctrl + Shift + F5 · ") && IsChoosing(look), "It says when another application has the keys");
            Press(Key.LeftCtrl, Key.LeftShift);
            Check(IsChoosing(look), "It waits while only Ctrl and Shift are pressed");
            Press(Key.LeftCtrl, Key.LeftShift, Key.K);
            Check(Equals(look.Content, "Ctrl + Shift + K") && choosing.SequenceEqual([true, false]) && Says("Guardado."), "The new keys are shown");
            Check($"{changed?[HotKeyCommand.Analyze]}" == "Ctrl + Shift + K" && saved is null, "They work at once");
            Click(Find("Leer una imagen"));
            Press(Key.Escape);
            Check(window.IsVisible && Equals(Find("Leer una imagen").Content, "Ctrl + Shift + O"), "Escape keeps the shortcut, and the window");
            Render(args, "atajos-cambiados", root);
            Click(Descendants(root).OfType<Button>().Single(button => Equals(button.Content, "Restaurar los atajos originales")));
            Check(Equals(look.Content, "Ctrl + Shift + D") && changed!.SequenceEqual(defaults), "The original shortcuts can be restored");
            Click(look);
            Press(Key.LeftCtrl, Key.LeftShift, Key.K);
            Toggle(root, "Teclas mientras el pop-up está abierto");
            window.Close();
            Check(saved?.PopupKeys == false, "The keys of the popup can be turned off");
            Check(saved is not null && $"{saved.GetShortcuts()[HotKeyCommand.Analyze]}" == "Ctrl + Shift + K" &&
                saved.GetShortcuts().SequenceEqual(service.Load().GetShortcuts()), "Saving keeps the new shortcut");
            UiText.UseShortcuts(saved!.GetShortcuts());
            Check(UiText.Get("start.shortcut").Contains("Ctrl + Shift + K"), "The texts mention the new keys");
        }
        finally
        {
            UiText.UseShortcuts(Shortcut.Defaults);
            if (File.Exists(path)) File.Delete(path);
        }

        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static bool IsChoosing(Button button) => Equals(button.Content, UiText.Get("settings.shortcuts.press"));
    }

    /// <summary>A keyboard with some keys down, so that the test does not touch the real one.</summary>
    private sealed class TestKeyboard(params Key[] down) : KeyboardDevice(InputManager.Current)
    {
        protected override KeyStates GetKeyStatesFromSystem(Key key) => down.Contains(key) ? KeyStates.Down : KeyStates.None;
    }

    private static void TestWords(WordMatcher matcher, string[] args) => WordsTests.InFolder(folder =>
    {
        var difficulties = WordDifficultyService.LoadFromAppDirectory();
        using var history = new WordHistory(Path.Combine(folder, "words.sqlite3"));
        var now = DateTimeOffset.Now;
        foreach (var (word, days, times, sentence) in new[]
                 {
                     ("学习", 0, 5, "我和朋友在图书馆学习中文，晚上才回家。"), ("朋友", 0, 1, "我和朋友在图书馆学习中文，晚上才回家。"),
                     ("环境", 1, 2, "我们都应该保护环境。"), ("都", 4, 3, "大家都来了。"), ("蝴蝶", 20, 1, null), ("乒乓球拍", 90, 1, "他买了一副乒乓球拍。")
                 })
        {
            var entry = matcher.LookupExact(word)!.Entry;
            for (var time = times - 1; time >= 0; time--)
                history.Record(entry.Simplified, entry.Traditional, sentence, now.AddDays(-days).AddMinutes(-2 * time - 1));
        }

        history.SetSaved("环境", "環境", true, null, now);
        var requests = new List<string>();
        var server = new WordsTests.Server(request =>
        {
            requests.Add(request);
            return request.Contains("deckNames") ? "{\"result\":[\"Default\",\"HSK\"],\"error\":null}" : "{\"result\":true,\"error\":null}";
        });
        var spoken = string.Empty;
        foreach (var theme in new[] { AppTheme.Dark, AppTheme.Light })
        {
            var settings = new AppSettings { Theme = theme };
            var saves = 0;
            var page = new WordsPage(history, settings, () => saves++, seen => new WordCard(
                seen, () => WordReadings.Merge(matcher.LookupExact(seen.Simplified)!.Entries, [], true),
                difficulties.Lookup(seen.Simplified, seen.Traditional), prefersTraditional: false),
                word => spoken = word, new AnkiConnect(server));
            var window = Open(page, settings, MainSection.Words);
            Pump();
            var root = (FrameworkElement)window.Content;
            string[] Words() => page.VisibleWords.Select(word => word.Word).ToArray();
            T Find<T>(string name) where T : DependencyObject => Descendants(root).OfType<T>()
                .Single(control => AutomationProperties.GetName(control) == name || control is ContentControl { Content: string text } && text == name);
            bool Shows(string text) => VisualDescendants(root).OfType<TextBlock>().Any(block => block.IsVisible &&
                (block.Text.Contains(text) || string.Concat(block.Inlines.OfType<System.Windows.Documents.Run>().Select(run => run.Text)).Contains(text)));
            Check(Words().SequenceEqual(["学习", "朋友", "环境", "都", "蝴蝶", "乒乓球拍"]), "The words are listed from the most recent");
            Check(Shows("5 consultas") && Shows("HSK 1") && Shows("Hoy") && Shows("Ayer") && Shows("xué xí") && Shows("图书馆学习中文"),
                "Each word shows how often it was looked up, its level, its pinyin and its sentence");
            Render(args, $"palabras-{theme}", root);
            var options = Find<Button>("Opciones del historial");
            options.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            var optionTexts = VisualDescendants((MenuItem)options.ContextMenu!.Items[0]!).OfType<TextBlock>().Where(block => block.Text.Length > 1).ToArray();
            Check(optionTexts.Length > 0 && optionTexts.All(block => !block.FontFamily.Source.Contains("Icons")) &&
                !options.FontFamily.Source.Contains("Icons"), "The menu of a button is written with letters, not with icons");
            // The menu slides into its place.
            Wait(400);
            Render(args, $"palabras-menu-{theme}", options.ContextMenu);
            options.ContextMenu.IsOpen = false;
            Find<ComboBox>("Orden").SelectedIndex = 1;
            Check(Words()[..2].SequenceEqual(["学习", "都"]), "They can be sorted by the number of lookups");
            Find<ComboBox>("Nivel").SelectedIndex = 1;
            Check(Words().Length is > 0 and < 6 && Words().Contains("学习"), "They can be filtered by level");
            Find<ComboBox>("Nivel").SelectedIndex = 0;
            Find<ComboBox>("Orden").SelectedIndex = 0;
            foreach (var (query, expected) in new[] { ("pengyou", "朋友"), ("環境", "环境"), ("butterfly", "蝴蝶") })
            {
                Find<TextBox>("Buscar").Text = query;
                Wait(500);
                Check(Words().SequenceEqual([expected]), $"Searching {query} finds {expected}");
            }

            Find<TextBox>("Buscar").Text = "zzz";
            Wait(500);
            Check(Words().Length == 0 && Shows("Ninguna palabra coincide."), "An empty search says so");
            Find<TextBox>("Buscar").Text = string.Empty;
            Wait(500);
            Find<RadioButton>("Guardadas").IsChecked = true;
            Pump();
            Check(Words().SequenceEqual(["环境"]) && Shows("1 palabra"), "The saved words have their own section");
            Render(args, $"palabras-guardadas-{theme}", root);
            var star = VisualDescendants(root).OfType<Button>().Single(button => Equals(button.Tag, "Save"));
            star.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, star));
            Pump();
            Check(!history.IsSaved("环境", "環境") && Words().Length == 1, "Removing a star can still be undone");
            star.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, star));
            Check(history.IsSaved("环境", "環境"), "The star saves it again");
            VisualDescendants(root).OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Escuchar").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(spoken == "环境", "A word of the list can be heard");

            TestDecks(args, theme, root, page, history);
            var deck = Find<ComboBox>("Mazo de Anki");
            Find<Button>("Enviar a Anki…").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            Check(deck.IsVisible && deck.Text == "Chino" && deck.Items.Contains("HSK") && Shows("Enviar a Anki: 1 palabra"), "Sending to Anki first asks for one of its decks");
            Render(args, $"palabras-enviar-{theme}", root);
            deck.Text = "Chino::Repaso";
            // Like a real click, so that the answer returns to this thread.
            window.Dispatcher.Invoke(() => Find<Button>("Enviar 1 a Anki").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            var limit = Environment.TickCount64 + 10000;
            while (!Shows("ya están en") && Environment.TickCount64 < limit) Wait(20);
            Check(Shows("ya están en «Chino::Repaso»") && requests.Any(request => request.Contains("importPackage")) &&
                settings.AnkiDeck == "Chino::Repaso" && saves > 0, "Sending to Anki says where the words went and remembers the deck");
            Check(!deck.IsVisible, "What was sent does not ask again");
            Render(args, $"palabras-anki-{theme}", root);
            Find<Button>("Exportar…").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            Check(Shows("Exportar para Anki: 1 palabra") && Shows("archivo .apkg"), "Exporting explains what the file is for");
            Render(args, $"palabras-exportar-{theme}", root);
            Find<Button>("Cancelar").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(!Shows("archivo .apkg"), "It can be cancelled");
            window.Close();

            // A computer without Anki.
            var alone = new WordsPage(history, new AppSettings { Theme = theme }, () => { }, seen => new WordCard(
                seen, () => WordReadings.Merge(matcher.LookupExact(seen.Simplified)!.Entries, [], true),
                difficulties.Lookup(seen.Simplified, seen.Traditional), prefersTraditional: false),
                null, new AnkiConnect(new WordsTests.Server(_ => "nothing")), _ => false, showSaved: true);
            window = Open(alone, settings, MainSection.Words);
            Pump();
            root = (FrameworkElement)window.Content;
            Check(alone.VisibleWords.Count == 1, "The page can start with the saved words");
            Find<Button>("Enviar a Anki…").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            Check(Find<TextBox>("Mazo de Anki").IsVisible && !Find<ComboBox>("Mazo de Anki").IsVisible, "Without the decks of Anki there is no empty list, only a name to write");
            Render(args, $"palabras-enviar-{theme}-sin-lista", root);
            window.Dispatcher.Invoke(() => Find<Button>("Enviar 1 a Anki").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            limit = Environment.TickCount64 + 10000;
            while (!Shows("No se encontró Anki") && Environment.TickCount64 < limit) Wait(20);
            Check(Shows("No se encontró Anki") && Shows("Exportar para Anki"), "Without Anki, it offers the file");
            window.Close();
        }

        // The picture of the English README.
        UiText.Use("en");
        try
        {
            var english = Open(new WordsPage(history, new AppSettings { Theme = AppTheme.Light }, () => { }, seen => new WordCard(
                seen, () => WordReadings.Merge(matcher.LookupExact(seen.Simplified)!.Entries, [], true),
                difficulties.Lookup(seen.Simplified, seen.Traditional), prefersTraditional: false), null, new AnkiConnect(server)), new AppSettings { Theme = AppTheme.Light }, MainSection.Words);
            Pump();
            Check(Descendants((FrameworkElement)english.Content).OfType<ContentControl>().Any(control => Equals(control.Content, "History")),
                "The list of words is shown in English");
            Render(args, "en-words", (FrameworkElement)english.Content);
            english.Close();
        }
        finally
        {
            UiText.Use("es");
        }

        using var empty = new WordHistory(Path.Combine(folder, "empty.sqlite3"));
        var firstPage = new WordsPage(empty, new AppSettings(), () => { }, _ => throw new NotSupportedException(), null, new AnkiConnect(server));
        var first = Open(firstPage, new AppSettings(), MainSection.Words);
        Pump();
        Check(firstPage.VisibleWords.Count == 0 && Descendants((FrameworkElement)first.Content).OfType<TextBlock>().Any(block => block.Text.StartsWith("Aquí aparecerán")),
            "An empty list explains itself");
        Render(args, "palabras-vacio", (FrameworkElement)first.Content);
        first.Close();

        // The star of the popup.
        var saved = false;
        var popup = new HoverPopup(new AppSettings()) { IsSaved = _ => saved, KeysAllowed = () => false };
        popup.SaveChanged = (entry, save) =>
        {
            saved = save && entry.Simplified == "朋友";
            return null;
        };
        var context = new TextContext("朋友", 0, 1);
        popup.ShowResult(new HoverResult(new ScreenPoint(-20000, -20000), "test", "Text", "", "朋友", "朋", true, context),
            matcher.Match(context, LexicalSelectionMode.ContainingCharacter));
        Button Star(string name) => Descendants((FrameworkElement)popup.Content).OfType<Button>().Single(button => AutomationProperties.GetName(button) == name);
        Star("Guardar palabra").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(saved && IsShown(Star("Quitar de guardadas")), "The star of the popup saves the word");
        Render(args, "popup-guardada", (FrameworkElement)popup.Content);
        popup.SaveChanged = (_, _) => "disk full";
        Star("Quitar de guardadas").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(Descendants((FrameworkElement)popup.Content).OfType<TextBlock>().Any(block => block.Text.Contains("disk full")), "The popup says why a word was not saved");
        popup.Close();
    });

    private static void TestDecks(string[] args, AppTheme theme, FrameworkElement root, WordsPage page, WordHistory history)
    {
        static void Click(FrameworkElement control) => control.RaiseEvent(new RoutedEventArgs(
            control is MenuItem ? MenuItem.ClickEvent : System.Windows.Controls.Primitives.ButtonBase.ClickEvent, control));
        static string GetText(MenuItem item) => item.Header is TextBlock block ? block.Text : (string)item.Header;
        T? Find<T>(string name) where T : FrameworkElement => VisualDescendants(root).OfType<T>().SingleOrDefault(control =>
            control.IsVisible && (AutomationProperties.GetName(control) == name || control is ContentControl { Content: string text } && text == name));
        void Write(string name)
        {
            Pump();
            var box = Find<TextBox>("Nombre del mazo")!;
            box.Text = name;
            box.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(box)!, 0, Key.Enter) { RoutedEvent = Keyboard.KeyDownEvent });
            Pump();
        }

        MenuItem[] OpenFolder()
        {
            var folder = Find<Button>("Mover a un mazo")!;
            Click(folder);
            Pump();
            return folder.ContextMenu!.Items.OfType<MenuItem>().ToArray();
        }

        Check(Find<RadioButton>("Todas") is null, "Without decks there is only a button to create one");
        Click(Find<Button>("+ Nuevo mazo")!);
        Write("Viajes_1");
        Check(history.ReadDecks().SequenceEqual(["Viajes_1"]) && Find<RadioButton>("Viajes_1") is { IsChecked: true } && page.VisibleWords.Count == 0,
            "A new deck is created by writing its name, and it is empty");
        Render(args, $"mazos-vacio-{theme}", root);
        Find<RadioButton>("Todas")!.IsChecked = true;
        Pump();
        var items = OpenFolder();
        Check(items.Select(GetText).SequenceEqual(["Viajes_1", "+ Nuevo mazo"]), $"The folder of a word offers the decks (found {string.Join(", ", items.Select(GetText))})");
        Click(items[1]);
        Write("Naturaleza");
        Check(history.Read().Single(word => word.IsSaved).Deck == "Naturaleza", "A word can go to a deck that is created for it");
        Render(args, $"mazos-{theme}", root);
        Click(Find<Button>("Enviar a Anki…")!);
        Pump();
        Check(VisualDescendants(root).OfType<TextBlock>().Any(block => block.IsVisible && block.Text.Contains("Chino › Naturaleza")), "It says where the deck will be in Anki");
        Click(Find<Button>("Cancelar")!);
        Pump();
        items = OpenFolder();
        Check(items.Select(GetText).SequenceEqual(["Naturaleza", "Viajes_1", "Sin mazo", "+ Nuevo mazo"]) && items[0].IsChecked, "The deck of the word is marked");
        Click(items[1]);
        Pump();
        Find<RadioButton>("Viajes_1")!.IsChecked = true;
        Pump();
        Check(page.VisibleWords.Count == 1, "Choosing a deck shows its words");
        Click((MenuItem)Find<RadioButton>("Viajes_1")!.ContextMenu!.Items[0]!);
        Write("Viajes");
        Check(Find<RadioButton>("Viajes") is { IsChecked: true } && page.VisibleWords is [{ Deck: "Viajes" }], "A deck can change its name");
        Find<RadioButton>("Naturaleza")!.IsChecked = true;
        Pump();
        Click((MenuItem)Find<RadioButton>("Naturaleza")!.ContextMenu!.Items[1]!);
        Pump();
        Check(history.ReadDecks().SequenceEqual(["Viajes"]) && Find<RadioButton>("Todas") is { IsChecked: true }, "An empty deck is deleted at once");
        history.RemoveDeck("Viajes");
        Wait(500);
    }

    private static void TestStartNotice(string[] args)
    {
        var opened = 0;
        foreach (var settings in new[] { new AppSettings(), new AppSettings { Theme = AppTheme.Light, EnableHoverLookup = true } })
        {
            var notice = new StartNotice(settings);
            notice.WordsRequested += () => opened++;
            notice.Show();
            Wait(400);
            var area = SystemParameters.WorkArea;
            Check(notice.Left > area.X + area.Width / 2 && notice.Top + notice.ActualHeight <= area.Bottom && !notice.IsActive,
                "The start notice appears by the clock without taking the keyboard");
            Render(args, $"aviso-inicio-{settings.Theme}", (FrameworkElement)notice.Content);
            Descendants((FrameworkElement)notice.Content).OfType<Button>().Single(button => Equals(button.Content, "Mis palabras"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(!notice.IsVisible, "Its buttons close it");
        }

        Check(opened == 2, "The start notice opens the words");
        var alone = new StartNotice(new AppSettings());
        alone.Show();
        Wait(9000);
        Check(!alone.IsVisible || alone.IsMouseOver, "The start notice leaves by itself");
        alone.Close();
    }

    private static void TestTrayMenu()
    {
        var events = new List<string>();
        var menu = new TrayMenu(new AppSettings { EnableLiveText = true }, isPaused: false);
        menu.OpenRequested += () => events.Add("abrir");
        menu.PauseChanged += paused => events.Add($"pausa {paused}");
        menu.LiveTextChanged += isOn => events.Add($"marcas {isOn}");
        menu.HoverChanged += isOn => events.Add($"cursor {isOn}");
        menu.SettingsRequested += () => events.Add("configuración");
        menu.ExitRequested += () => events.Add("salir");
        var items = menu.Items.OfType<MenuItem>().ToArray();
        Check(items.Select(item => item.Header).SequenceEqual(
                ["Abrir Tangerpop", "Pausar", "Marcar el texto chino de la pantalla", "Consultar al detener el cursor", "Configuración", "Salir"]),
            $"The menu next to the clock is short (found {string.Join(", ", items.Select(item => item.Header))})");
        Check(items.Select(item => item.IsChecked).SequenceEqual([false, false, true, false, false, false]) &&
            items.Select(item => item.StaysOpenOnClick).SequenceEqual([false, true, true, true, false, false]), "Its switches tell what is on, and stay in view");
        foreach (var item in items)
        {
            if (item.IsCheckable) item.IsChecked = !item.IsChecked;
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        }

        Check(events.SequenceEqual(["abrir", "pausa True", "marcas False", "cursor True", "configuración", "salir"]),
            $"Each one does what it says (found {string.Join(", ", events)})");
        Check(!items[2].IsEnabled && !items[3].IsEnabled && items[1].IsEnabled, "While it is paused, the other switches wait");
        Check(new TrayMenu(new AppSettings(), isPaused: true).Items.OfType<MenuItem>().Count(item => !item.IsEnabled) == 2, "It opens with the state of the moment");
    }

    /// <summary>The menu is visible for a moment.</summary>
    private static void TestTrayMenuOnScreen(string[] args)
    {
        foreach (var theme in new[] { AppTheme.Dark, AppTheme.Light })
        {
            var menu = new TrayMenu(new AppSettings { Theme = theme }, isPaused: false)
            {
                Placement = System.Windows.Controls.Primitives.PlacementMode.AbsolutePoint, HorizontalOffset = 200, VerticalOffset = 200
            };
            menu.IsOpen = true;
            Wait(400);
            Check(menu.IsOpen && menu.ActualWidth > 280, "The menu next to the clock opens");
            Check(menu.Items.OfType<MenuItem>().All(item => VisualDescendants(item).OfType<TextBlock>().All(text => NaturalWidth(text) <= text.ActualWidth + 0.5)),
                "Its texts are whole");
            Render(args, $"menu-reloj-{theme}", menu);
            menu.IsOpen = false;
            Wait(100);
        }
    }

    /// <summary>Keeps pictures of the welcome and of the tour while they move, named with their time in milliseconds.</summary>
    private static void Film(WordMatcher matcher, IChineseDictionary dictionary, string[] args)
    {
        var folder = args[Array.IndexOf(args, "--film") + 1];
        UiText.Use("en");
        Motion.Simulated = true;
        // Each picture takes longer than what a smooth video needs.
        const int slower = 3;
        Motion.Pace = slower;
        void Hold(int milliseconds) => Wait(milliseconds * slower);
        try
        {
            var settings = new AppSettings { Theme = AppTheme.Light };
            DictionaryTests.WithServer((dictionaries, _) =>
            {
                var setup = new SetupWindow(settings, dictionaries, () => Task.FromResult(true))
                {
                    WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowActivated = false
                };
                var root = (FrameworkElement)setup.Content;
                var stop = Record("bienvenida", setup, root);
                setup.Show();
                Hold(7600);
                foreach (var name in new[] { "한국어", "Español", "English" })
                {
                    VisualDescendants(root).OfType<RadioButton>().Single(card => AutomationProperties.GetName(card) == name).IsChecked = true;
                    Hold(1300);
                }

                for (var step = 0; step < 3; step++)
                {
                    // Without downloading what it suggests.
                    var buttons = VisualDescendants(root).OfType<Button>().Where(button => button.IsVisible).ToArray();
                    (buttons.FirstOrDefault(button => Equals(button.Content, "Continue without downloading")) ?? buttons.Single(button => button.IsDefault))
                        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Hold(1700);
                }

                stop();
                setup.Close();
            });

            var difficulties = WordDifficultyService.LoadFromAppDirectory();
            WordCard CreateCard(SeenWord word) => new(word, () => WordReadings.Merge(matcher.LookupExact(word.Simplified)!.Entries, [], true),
                difficulties.Lookup(word.Simplified, word.Traditional), prefersTraditional: false);
            WordsTests.InFolder(words =>
            {
                using var history = new WordHistory(Path.Combine(words, "words.sqlite3"));
                foreach (var word in new[] { "蝴蝶", "朋友", "环境", "图书馆" })
                    history.Record(word, dictionary.Find(word)[0].Traditional, null, DateTimeOffset.Now);
                foreach (var word in new[] { "朋友", "图书馆" }) history.SetSaved(word, dictionary.Find(word)[0].Traditional, true, null, DateTimeOffset.Now);
                var window = new MainWindow(settings, section => section switch
                {
                    MainSection.Words => new WordsPage(history, settings, () => { }, CreateCard),
                    MainSection.Guide => new GuidePage(settings),
                    _ => new HomePage(settings, _ => [], _ => throw new NotSupportedException(), history.Read, CreateCard)
                })
                {
                    WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowActivated = false
                };
                var root = (FrameworkElement)window.Content;
                var stop = Record("recorrido", window, root);
                window.Open();
                Hold(900);
                window.StartTour();
                for (var step = 0; step < 7; step++)
                {
                    Hold(1700);
                    VisualDescendants(root).OfType<Button>().Single(button => button.IsVisible && button.IsDefault).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }

                Hold(700);
                stop();
                window.Close();
            });
        }
        finally
        {
            Motion.Simulated = false;
            Motion.Pace = 1;
            UiText.Use("es");
        }

        Action Record(string name, Window window, FrameworkElement root)
        {
            var place = Path.Combine(folder, name);
            Directory.CreateDirectory(place);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var last = -1L;
            // After the animations and the layout of each frame.
            EventHandler take = (_, _) =>
            {
                if (root.ActualWidth < 1) return;
                var time = clock.ElapsedMilliseconds / slower;
                if (time < last + 15) return;
                last = time;
                const double scale = 1.5;
                // Videos need even sizes.
                var bitmap = new RenderTargetBitmap((int)(root.ActualWidth * scale) / 2 * 2, (int)(root.ActualHeight * scale) / 2 * 2, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
                var background = new DrawingVisual();
                using (var drawing = background.RenderOpen())
                    drawing.DrawRectangle(window.Background, null, new Rect(root.RenderSize));
                bitmap.Render(background);
                bitmap.Render(root);
                var encoder = new JpegBitmapEncoder { QualityLevel = 92 };
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var output = File.Create(Path.Combine(place, $"{time:D6}.jpg"));
                encoder.Save(output);
            };
            CompositionTarget.Rendering += take;
            return () => CompositionTarget.Rendering -= take;
        }
    }

    private static IEnumerable<DependencyObject> VisualDescendants(DependencyObject element)
    {
        yield return element;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(element); index++)
            foreach (var descendant in VisualDescendants(VisualTreeHelper.GetChild(element, index))) yield return descendant;
    }

    /// <summary>Chooses an open application in the list. Another process shows the window to choose.</summary>
    private static void TestExcludedApplications(FrameworkElement root)
    {
        using var stage = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            Environment.ProcessPath!, "--stage") { UseShellExecute = false, RedirectStandardInput = true })!;
        try
        {
            var name = stage.ProcessName;
            void WaitUntil(Func<bool> ready)
            {
                var limit = Environment.TickCount64 + 15000;
                while (!ready() && Environment.TickCount64 < limit) Wait(20);
            }
            WaitUntil(() => ScreenApplications.FindOpen().Any(application => application.Name == name));

            var open = Descendants(root).OfType<ComboBox>()
                .Single(c => AutomationProperties.GetName(c) == "Aplicaciones excluidas");
            string[] Excluded() => Descendants(root).OfType<Button>().Select(AutomationProperties.GetName)
                .Where(label => label.StartsWith("Quitar ")).ToArray();
            bool IsReset() => open.Items.Count == 1 && open.SelectedIndex == 0 && $"{open.SelectedItem}" == "Añadir una abierta…";
            object? Find() => open.Items.Cast<object>().SingleOrDefault(item => $"{item}".StartsWith($"{name}  ·  "));
            // The messages never say which applications are open.
            Check(IsReset() && Excluded().SequenceEqual(["Quitar juego", "Quitar chrome"]), "The list of open applications starts closed");

            open.IsDropDownOpen = true;
            WaitUntil(() => Find() is not null);
            Check(Find() is not null, "Opening the list fills it with the open applications");
            open.IsDropDownOpen = false;
            WaitUntil(IsReset);
            Check(IsReset() && Excluded().Length == 2, "Closing the list without choosing adds nothing");

            open.IsDropDownOpen = true;
            WaitUntil(() => Find() is not null);
            open.SelectedItem = Find();
            open.IsDropDownOpen = false;
            WaitUntil(IsReset);
            Check(IsReset() && Excluded().SequenceEqual(["Quitar juego", "Quitar chrome", $"Quitar {name}"]),
                "Choosing an open application excludes it and resets the list");

            open.IsDropDownOpen = true;
            WaitUntil(() => open.Items.Count > 1 || !open.IsDropDownOpen);
            Check(Find() is null, "An excluded application is not offered again");
            open.IsDropDownOpen = false;
            WaitUntil(IsReset);
        }
        finally
        {
            stage.StandardInput.Close();
            if (!stage.WaitForExit(3000)) stage.Kill();
        }
    }

    private static void TestHighlight()
    {
        var popup = new HoverPopup(new AppSettings()) { KeysAllowed = () => false };
        var far = new ScreenPoint(-20000, -20000);
        var context = new TextContext("朋友", 0, 2);
        var bounds = new[]
        {
            new CharacterBounds(0, 1, new OcrBounds(-20010, -20010, 20, 20)),
            new CharacterBounds(1, 1, new OcrBounds(-19990, -20010, 20, 20))
        };
        popup.ShowResult(new HoverResult(far, "test", "Text", "", "朋友", "朋", true, context, CharacterBounds: bounds), null);
        var mark = Application.Current.Windows.OfType<Window>().Single(w => w.GetType().Name == "WordHighlight" && w.IsVisible);
        Check(mark is not null, "The identified word is marked on the screen");
        popup.HideForCapture();
        Check(!mark!.IsVisible, "The mark disappears with the popup, before any screen capture");
        popup.Close();
    }

    private static bool IsShown(UIElement element)
    {
        for (DependencyObject? current = element; current is not null; current = LogicalTreeHelper.GetParent(current))
            if (current is UIElement { Visibility: not Visibility.Visible } and not Window) return false;
        return true;
    }

    private static void Pump() => System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(
        static () => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

    private static void Render(string[] args, string name, FrameworkElement root)
    {
        var index = Array.IndexOf(args, "--render");
        if (index < 0 || index + 1 >= args.Length) return;
        Pump();
        root.UpdateLayout();
        const double scale = 1.5;
        var width = root.ActualWidth + root.Margin.Left + root.Margin.Right;
        var height = root.ActualHeight + root.Margin.Top + root.Margin.Bottom;
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(width * scale), (int)Math.Ceiling(height * scale),
            96 * scale, 96 * scale, PixelFormats.Pbgra32);
        var background = new DrawingVisual();
        using (var drawing = background.RenderOpen())
            drawing.DrawRectangle(Window.GetWindow(root)?.Background is SolidColorBrush { Color.A: 255 } brush
                ? brush : Brushes.SlateGray, null, new Rect(0, 0, width, height));
        bitmap.Render(background);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(args[index + 1]);
        using var output = File.Create(Path.Combine(args[index + 1], name + ".png"));
        encoder.Save(output);
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject element)
    {
        yield return element;
        foreach (var child in LogicalTreeHelper.GetChildren(element).OfType<DependencyObject>())
            foreach (var descendant in Descendants(child)) yield return descendant;
    }

    private static void TestOverlay()
    {
        var recognition = new OcrRecognitionResult("女朋友", [new OcrTextRegion("女朋友", .99f,
            new OcrBounds(10, 10, 150, 50), 0,
            [new(10, 10), new(160, 10), new(160, 60), new(10, 60)])], 300, 100);
        var image = BitmapSource.Create(300, 100, 96, 96, PixelFormats.Bgra32, null, new byte[300 * 100 * 4], 300 * 4);
        image.Freeze();
        var overlay = new OcrSelectionOverlay(new OcrVisualMap(new CaptureBounds(0, 0, 300, 100), recognition, image), new AppSettings());
        var buttons = Descendants((DependencyObject)overlay.Content).OfType<Button>().ToArray();
        var lookup = buttons.Single(b => Equals(b.Content, "Consultar selección"));
        Check(!lookup.IsEnabled, "An empty image selection cannot be queried");
        typeof(OcrSelectionOverlay).GetMethod("BeginSelection", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(overlay, [new ScreenPoint(20, 30)]);
        typeof(OcrSelectionOverlay).GetMethod("ExtendSelection", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(overlay, [new ScreenPoint(140, 30)]);
        typeof(OcrSelectionOverlay).GetMethod("UpdateSelectionFeedback", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(overlay, [true]);
        Check(overlay.SelectedText == "女朋友" && lookup.IsEnabled, "Dragging on the image enables exact lookup");
        string? text = null;
        ScreenPoint? origin = null;
        overlay.SelectionLookupRequested += (selected, point) => { text = selected; origin = point; };
        lookup.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(text == "女朋友" && origin == new ScreenPoint(20, 30), "Image lookup delivers the selected text and source position");
        Set(overlay, "_moved", true);
        Check(!overlay.CanAutoLookup, "Automatic lookup leaves an existing drag selection alone");
        Set(overlay, "_moved", false);
        Set(overlay, "_dragging", true);
        Check(!overlay.CanAutoLookup, "Automatic lookup is suspended during a drag");
        overlay.Close();
    }

    private static void TestStrokeOrder(string[] args)
    {
        var window = new StrokeOrderWindow("朋友", StrokeOrderService.LoadFromAppDirectory())
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000
        };
        window.Show();
        var root = (FrameworkElement)window.Content;
        bool Ready() => Descendants(root).OfType<Button>().Any(b => Equals(b.Content, "Reproducir") && b.IsEnabled);
        var limit = Environment.TickCount64 + 15000;
        while (!Ready() && Environment.TickCount64 < limit) { Pump(); Thread.Sleep(20); }
        Check(Ready(), "Stroke order is loaded for the selected character");
        Render(args, "trazos", root);
        window.Close();
    }

    /// <summary>Every window with the colors of a contrast theme, without changing the one of Windows.</summary>
    private static void TestContrastThemes(
        WordMatcher matcher, IChineseDictionary dictionary, ExampleSentenceService examples, string[] args)
    {
        static Color Parse(string color) => (Color)ColorConverter.ConvertFromString(color)!;
        // Aquatic and Desert, from Windows 11.
        foreach (var (name, page, text, link, highlight, highlightText, face, faceText, gray) in new[]
                 {
                     ("oscuro", "#202020", "#FFFFFF", "#75E9FC", "#8EE3F0", "#263B50", "#202020", "#FFFFFF", "#A6A6A6"),
                     ("claro", "#FFFAEF", "#3D3D3D", "#1C5E75", "#903909", "#FFF5E3", "#FFFAEF", "#202020", "#676767")
                 })
        {
            // The standard controls ask the application for the colors of Windows.
            var resources = Application.Current.Resources;
            foreach (var (colorKey, brushKey, value) in new[]
                     {
                         (SystemColors.WindowColorKey, SystemColors.WindowBrushKey, page), (SystemColors.WindowTextColorKey, SystemColors.WindowTextBrushKey, text),
                         (SystemColors.HotTrackColorKey, SystemColors.HotTrackBrushKey, link), (SystemColors.HighlightColorKey, SystemColors.HighlightBrushKey, highlight),
                         (SystemColors.HighlightTextColorKey, SystemColors.HighlightTextBrushKey, highlightText), (SystemColors.ControlColorKey, SystemColors.ControlBrushKey, face),
                         (SystemColors.ControlTextColorKey, SystemColors.ControlTextBrushKey, faceText), (SystemColors.GrayTextColorKey, SystemColors.GrayTextBrushKey, gray)
                     })
            {
                resources[colorKey] = Parse(value);
                resources[brushKey] = new SolidColorBrush(Parse(value));
            }

            try
            {
                ContrastTheme.Simulated = new ContrastColors(Parse(page), Parse(text), Parse(link));
                var readable = new[] { page, text, link, highlight, highlightText, face, faceText, gray }.Select(Parse).ToHashSet();
                T Place<T>(T window) where T : Window
                {
                    (window.WindowStartupLocation, window.Left, window.Top, window.ShowActivated) = (WindowStartupLocation.Manual, -20000, -20000, false);
                    if (!window.IsVisible) window.Show();
                    // WPF only takes these controls when Windows has a contrast theme. Inside of
                    // another dictionary, it does not replace them with the ones of the usual theme.
                    var controls = new ResourceDictionary();
                    controls.MergedDictionaries.Add(new ResourceDictionary
                    {
                        Source = new Uri("pack://application:,,,/PresentationFramework.Fluent;component/Themes/Fluent.HC.xaml")
                    });
                    window.Resources.MergedDictionaries.Add(controls);
                    Pump();
                    return window;
                }

                void Look(string part, FrameworkElement root)
                {
                    Pump();
                    var strange = VisualDescendants(root).OfType<TextBlock>().Where(block => block.IsVisible && block.Text.Length > 0)
                        .Where(block => block.Foreground is not SolidColorBrush brush || !readable.Contains(brush.Color) ||
                            block.Inlines.Any(run => run.Foreground is SolidColorBrush own && !readable.Contains(own.Color)))
                        .Select(block => $"{block.Text} ({block.Foreground})").Distinct().ToArray();
                    Check(strange.Length == 0, $"The contrast theme colors every text of {part} ({name}): {string.Join(", ", strange)}");
                    Render(args, $"contraste-{name}-{part}", root);
                }

                var settings = new AppSettings
                {
                    AccentColor = "#8B5CF6", DifficultyColors = DifficultyColorMode.Tone, PopupOpacity = 0.8, PinyinAboveHanzi = true
                };
                var popup = new HoverPopup(settings)
                {
                    AlternativesProvider = matcher.FindAlternatives, CanPronounce = () => true, KeysAllowed = () => false, ExamplesProvider = word => examples.Find(word, "es")
                };
                var sentence = new TextContext("我和朋友学习", 2, 1);
                popup.ShowResult(new HoverResult(new ScreenPoint(-20000, -20000), "test", "Text", "", "我和朋友学习", "朋", true, sentence),
                    matcher.Match(sentence, LexicalSelectionMode.StartingAtCharacter), new WordDifficulty(1, 700));
                var border = (Border)popup.Content;
                Check(border.Background is SolidColorBrush fill && fill.Color == Parse(page), $"The popup is solid and has the color of the contrast theme ({name})");
                Look("popup", border);
                popup.Close();

                var path = Path.Combine(Path.GetTempPath(), "ChineseView-tests-" + Guid.NewGuid() + ".json");
                try
                {
                    var window = Place(Open(new SettingsPage(settings, new SettingsService(path), ["Voz de prueba"],
                        (_, _) => throw new NotSupportedException(), [HotKeyCommand.SelectImage]), settings, MainSection.Settings));
                    foreach (var tab in Descendants((FrameworkElement)window.Content).OfType<RadioButton>().Where(tab => tab.GroupName == "Page").ToArray())
                    {
                        tab.IsChecked = true;
                        Look($"configuracion-{tab.Content}", (FrameworkElement)window.Content);
                    }

                    bool Offers(string label) => Descendants((FrameworkElement)window.Content).OfType<ComboBox>()
                        .Any(box => AutomationProperties.GetName(box) == label);
                    Check(!Offers("Tema"), "Colors that would do nothing are not offered");
                    // Turned off while the window is open.
                    var contrast = ContrastTheme.Simulated;
                    ContrastTheme.Simulated = null;
                    window.RefreshTheme();
                    Pump();
                    Check(Offers("Tema") && window.Foreground is SolidColorBrush own && own.Color != contrast!.Value.Text &&
                        window.Resources.Values.OfType<SolidColorBrush>().Any(), "An open window goes back to the colors of the application");
                    ContrastTheme.Simulated = contrast;
                    window.RefreshTheme();
                    Pump();
                    Check(!Offers("Tema") && window.Foreground is SolidColorBrush again && again.Color == contrast!.Value.Text &&
                        !window.Resources.Values.OfType<SolidColorBrush>().Any(), "An open window takes the contrast theme at once");
                    window.Close();
                }
                finally { if (File.Exists(path)) File.Delete(path); }

                var difficulties = WordDifficultyService.LoadFromAppDirectory();
                WordCard CreateCard(SeenWord word) => new(word, () => WordReadings.Merge(dictionary.Find(word.Simplified), [], true),
                    difficulties.Lookup(word.Simplified, word.Traditional), prefersTraditional: false);
                WordsTests.InFolder(folder =>
                {
                    using var history = new WordHistory(Path.Combine(folder, "words.sqlite3"));
                    foreach (var word in new[] { "学习", "朋友", "环境" })
                        history.Record(word, dictionary.Find(word)[0].Traditional, "我们都应该保护环境。", DateTimeOffset.Now);
                    history.SetSaved("环境", "環境", true, null, DateTimeOffset.Now);
                    var window = Place(Open(new WordsPage(history, settings, () => { }, CreateCard, _ => { }), settings, MainSection.Words));
                    Descendants((FrameworkElement)window.Content).OfType<ListBox>().First().SelectedIndex = 0;
                    Look("palabras", (FrameworkElement)window.Content);
                    window.Close();
                });

                var recent = new[] { "学习", "朋友" }.Select(word =>
                    new SeenWord(word, dictionary.Find(word)[0].Traditional, 1, DateTimeOffset.Now, DateTimeOffset.Now, null, IsSaved: word == "朋友")).ToArray();
                var search = Place(Open(new HomePage(settings, new WordSearch(dictionary, difficulties).Find, hit => CreateCard(
                    new SeenWord(hit.Entry.Simplified, hit.Entry.Traditional, 0, default, default, null, IsSaved: false)), () => recent, CreateCard),
                    settings, MainSection.Home));
                Look("principal", (FrameworkElement)search.Content);
                Descendants((FrameworkElement)search.Content).OfType<TextBox>().Single().Text = "pengyou";
                Wait(1200);
                Look("buscador", (FrameworkElement)search.Content);
                search.Close();

                var guide = Place(Open(new GuidePage(settings), settings, MainSection.Guide));
                Look("guia", (FrameworkElement)guide.Content);
                guide.Close();

                DictionaryTests.WithServer((dictionaries, _) =>
                {
                    var setup = Place(new SetupWindow(settings, dictionaries));
                    for (var step = 1; step <= 4; step++)
                    {
                        Look($"inicio-{step}", (FrameworkElement)setup.Content);
                        if (step < 4) Descendants((FrameworkElement)setup.Content).OfType<Button>().Single(button => button.IsDefault)
                            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }

                    setup.Close();
                });

                var notice = new StartNotice(settings);
                notice.Show();
                Wait(400);
                Look("aviso", (FrameworkElement)notice.Content);
                notice.Close();

                var strokes = new StrokeOrderWindow("朋友", StrokeOrderService.LoadFromAppDirectory(), settings)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000
                };
                strokes.Show();
                Wait(2500);
                Look("trazos", (FrameworkElement)strokes.Content);
                strokes.Close();
            }
            finally
            {
                ContrastTheme.Simulated = null;
                resources.Clear();
            }
        }
    }

    /// <summary>Chooses English in the settings and looks at every window again.</summary>
    private static void TestLanguageChange(WordMatcher matcher, ExampleSentenceService examples, string[] args)
    {
        var far = new ScreenPoint(-20000, -20000);
        var context = new TextContext("女朋友", 1, 1);
        var match = matcher.Match(context, LexicalSelectionMode.ContainingCharacter)!;
        var popup = new HoverPopup(new AppSettings())
        {
            CanPronounce = () => true, AlternativesProvider = matcher.FindAlternatives, KeysAllowed = () => false,
            ExamplesProvider = word => examples.Find(word, UiText.Code)
        };
        popup.ShowResult(new HoverResult(far, "test", "Text", "", "女朋友", "朋", true, context), match);
        using var tray = new TrayIconService();
        Check(tray.Tip.EndsWith("diccionario chino"), "The icon next to the clock starts in the current language");

        var path = Path.Combine(Path.GetTempPath(), "ChineseView-tests-" + Guid.NewGuid() + ".json");
        try
        {
            MainWindow OpenSettings(AppSettings settings)
            {
                var page = new SettingsPage(settings, new SettingsService(path), ["Test voice"], (_, _) => throw new NotSupportedException());
                var window = Open(page, settings, MainSection.Settings);
                page.SettingsChanged += saved =>
                {
                    UiText.Use(saved.Language);
                    window.UseSettings(saved);
                    tray.ApplyLanguage();
                    popup.ApplySettings(saved);
                };
                return window;
            }

            var changed = OpenSettings(new AppSettings());
            var spanish = (FrameworkElement)changed.Content;
            var languages = Descendants(spanish).OfType<ComboBox>().Single(c => AutomationProperties.GetName(c) == "Idioma");
            Check(languages.Items.Cast<object>().Select(item => $"{item}").SequenceEqual(["El de Windows", "English", "Español", "Tiếng Việt", "ไทย", "한국어"]),
                "The settings list the languages by their own name");
            languages.SelectedIndex = 1;
            Wait(300);
            Check(new SettingsService(path).Load().Language == "en" && UiText.Code == "en", "Choosing a language saves it");
            Check(Descendants((FrameworkElement)changed.Content).OfType<RadioButton>().Count(tab => tab.Content is "Appearance" or "Home") == 2 && changed.IsVisible,
                "The settings change their language at once");
            changed.Close();
            Check(tray.Tip.EndsWith("Chinese dictionary"), "The icon next to the clock changes at once");

            var root = (FrameworkElement)popup.Content;
            foreach (var name in new[] { "Examples", "More", "Other actions…" })
                Descendants(root).OfType<Button>().Single(b => AutomationProperties.GetName(b) == name || Equals(b.Content, name))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Render(args, "en-popup", root);
            Check(Descendants(root).OfType<Button>().Any(b => Equals(b.Content, "Copy entry")), "The open popup changes at once");

            var window = OpenSettings(new AppSettings { Language = "en", EnableHoverLookup = true, ExcludedApplications = ["game"] });
            var english = (FrameworkElement)window.Content;
            foreach (var page in Descendants(english).OfType<RadioButton>().Where(tab => tab.GroupName == "Page"))
            {
                page.IsChecked = true;
                Render(args, $"en-settings-{page.Content}", english);
            }

            window.Close();
        }
        finally
        {
            UiText.Use("es");
            popup.Close();
            if (File.Exists(path)) File.Delete(path);
        }
    }

    /// <summary>The first run, the list in the settings and a word with a downloaded dictionary.</summary>
    private static void TestDictionaryWindows(
        WordMatcher matcher, OptionalDictionaries dictionaries, DictionaryPackage german, string[] args)
    {
        void WaitUntil(Func<bool> ready)
        {
            var limit = Environment.TickCount64 + 15000;
            while (!ready() && Environment.TickCount64 < limit) Wait(20);
        }

        T Place<T>(T window) where T : Window
        {
            (window.WindowStartupLocation, window.Left, window.Top, window.ShowActivated) =
                (WindowStartupLocation.Manual, -20000, -20000, false);
            window.Show();
            Pump();
            return window;
        }

        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var path = Path.Combine(Path.GetTempPath(), "ChineseView-tests-" + Guid.NewGuid() + ".json");
        try
        {
            var settings = new AppSettings();
            var hasVoice = false;
            var spoken = 0;
            string? page = null;
            var setup = Place(new SetupWindow(settings, dictionaries, () => Task.FromResult(hasVoice), _ => spoken++));
            setup.PageRequested += address => page = address;
            var changes = 0;
            setup.SettingsChanged += () => changes++;
            FrameworkElement Root() => (FrameworkElement)setup.Content;
            CheckBox Box(string name) => Descendants(Root()).OfType<CheckBox>().Single(box => AutomationProperties.GetName(box) == name);
            RadioButton Card(string name) => Descendants(Root()).OfType<RadioButton>().Single(card => AutomationProperties.GetName(card) == name);
            Button? Find(string text) => Descendants(Root()).OfType<Button>().SingleOrDefault(button => button.IsVisible && $"{button.Content}".StartsWith(text));
            bool Shows(string text) => Descendants(Root()).OfType<TextBlock>().Any(block => block.Text.StartsWith(text));
            void Go(string text)
            {
                Click(Find(text)!);
                Pump();
            }

            Check(Shows("Hola") && Card("Español").IsChecked == true && Find("Atrás") is null, "The welcome starts in the current language");
            foreach (var (code, name, next, back) in new[]
                     {
                         ("th", "ไทย", "ดำเนินการต่อ", "ย้อนกลับ"), ("ko", "한국어", "계속", "뒤로"),
                         ("en", "English", "Continue", "Back"), ("vi", "Tiếng Việt", "Tiếp tục", "Quay lại")
                     })
            {
                var before = changes;
                Card(name).IsChecked = true;
                Pump();
                Check(settings.Language == code && UiText.Code == code && changes == before + 1, $"The welcome changes to {code} at once");
                Render(args, $"inicio-{code}-1", Root());
                Go(next);
                Render(args, $"inicio-{code}-2", Root());
                Go(next);
                Render(args, $"inicio-{code}-3", Root());
                if (code == "vi")
                {
                    Check(Box("Tiếng Việt").IsChecked == true, "Choosing a language with a dictionary suggests it");
                    Go("Tiếp tục mà không tải");
                }
                else Go(next);
                Render(args, $"inicio-{code}-4", Root());
                for (var step = 0; step < 3; step++) Go(back);
            }

            Check(dictionaries.Catalog.All(package => !dictionaries.IsInstalled(package)), "Going on without downloading downloads nothing");
            Card("Español").IsChecked = true;
            Pump();
            Go("Continuar");
            Check(Card("Simplificada").IsChecked == true, "Simplified Chinese is suggested");
            Card("Tradicional").IsChecked = true;
            Check(settings is { HanziDisplay: HanziDisplayMode.TraditionalFirst, PrefersTraditional: true, ShowsBothScripts: true }, "The kind of Chinese decides which form goes first");
            Check(Card("Un solo color").IsChecked == true && settings.DifficultyColors == DifficultyColorMode.None, "The tones have one color at first");
            Card("Uno por tono").IsChecked = true;
            Check(settings.DifficultyColors == DifficultyColorMode.Tone, "The welcome offers a color for each tone");
            Render(args, "inicio-es-2", Root());
            Go("Continuar");
            Box("Tiếng Việt").IsChecked = true;
            Box("Deutsch").IsChecked = true;
            Pump();
            Check(Find("Descargar") is not null && Find("Continuar sin descargar") is not null, "It says how much it downloads and can go on without it");
            Go("Descargar");
            Check(Shows("Cómo se usa") && Descendants(Root()).OfType<TextBox>().Single().Text.Contains("圖書館"), "The guide has a sentence to try, in the chosen script");
            WaitUntil(() => Shows("Diccionarios listos"));
            Check(Shows("Diccionarios listos") && dictionaries.Catalog.All(dictionaries.IsInstalled), "Several dictionaries are installed while the guide is read");
            Render(args, "inicio-es-4", Root());
            Box("Consultar al detener el cursor").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Check(!settings.AutoPronounce && Find("Añadir una voz en Windows") is null,
                "Hearing the words is a choice");
            void ToggleVoice()
            {
                var voice = Box("Pronunciar al consultar");
                voice.IsChecked = voice.IsChecked != true;
                voice.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Wait(50);
            }

            ToggleVoice();
            Check(settings.AutoPronounce && spoken == 0 && Find("Añadir una voz en Windows") is not null, "Without a voice, it tells how to install one");
            Render(args, "inicio-es-4-sin-voz", Root());
            Click(Find("Añadir una voz en Windows")!);
            Check(page == AppInfo.VoicesAddress, "The welcome opens the page of the voices");
            hasVoice = true;
            ToggleVoice();
            ToggleVoice();
            Check(settings.AutoPronounce && spoken == 1 && Find("Añadir una voz en Windows") is null, "With a voice, it can be heard at once");
            Check(!setup.IsFinished, "The welcome has not ended before its last button");
            Click(Find("Empezar")!);
            Check(!setup.IsVisible && setup.IsFinished, "The last step closes the welcome");

            Motion.Simulated = true;
            setup = Place(new SetupWindow(settings, dictionaries));
            Wait(2400);
            Check(VisualDescendants(Root()).OfType<RadioButton>().All(card => card.Opacity == 1) && VisualDescendants(Root()).OfType<TextBlock>().Any(block => block is { FontSize: 56, Opacity: 1 }),
                "The welcome is whole when it stops moving");
            var rows = VisualDescendants(Root()).OfType<RadioButton>().Select(card => (Place: card.TranslatePoint(new Point(), Root()), Width: card.ActualWidth))
                .GroupBy(card => Math.Round(card.Place.Y)).ToArray();
            Check(rows.All(row => Math.Abs(row.Min(card => card.Place.X) + row.Max(card => card.Place.X + card.Width) - Root().ActualWidth) < 2),
                "The languages are in the middle");
            Card("ไทย").IsChecked = true;
            Card("한국어").IsChecked = true;
            Wait(900);
            Check(VisualDescendants(Root()).OfType<TextBlock>().Single(block => block.FontSize == 56).Text == "안녕하세요", "The last chosen language wins, also in the middle of a change");
            Card("Español").IsChecked = true;
            Go("Continuar");
            Go("Continuar");
            Go("Atrás");
            Wait(700);
            Check(VisualDescendants(Root()).OfType<TextBlock>().Any(block => block.Text == "¿Qué chino estás aprendiendo?") &&
                VisualDescendants(Root()).OfType<TextBlock>().All(block => block.Text != "¿En qué idioma quieres las definiciones?"), "Only the last page is left after going fast");
            Motion.Simulated = false;
            setup.Close();
            Check(!setup.IsFinished, "Closing it before is not the end");

            var popup = new HoverPopup(new AppSettings()) { ReadingsProvider = entries => dictionaries.Read(entries, true, "de"), KeysAllowed = () => false };
            var context = new TextContext("朋友", 0, 1);
            popup.ShowResult(new HoverResult(new ScreenPoint(-20000, -20000), "test", "Text", "", "朋友", "朋", true, context),
                matcher.Match(context, LexicalSelectionMode.ContainingCharacter));
            var texts = Descendants((FrameworkElement)popup.Content).OfType<TextBlock>().Select(block => block.Text).ToArray();
            Check(new[] { "Deutsch", "Freund (S)", "Tiếng Việt", "English", "friend" }.All(texts.Contains), "The popup names each language when there are several");
            Check(texts.Any(text => text.StartsWith("Clasificador: 个")), "The measure words are still shown");
            Render(args, "popup-idiomas", (FrameworkElement)popup.Content);
            popup.ReadingsProvider = entries => WordReadings.Merge(entries, [], true);
            popup.ApplySettings(new AppSettings());
            texts = Descendants((FrameworkElement)popup.Content).OfType<TextBlock>().Select(block => block.Text).ToArray();
            Check(texts.Contains("friend") && !texts.Contains("English"), "With one language there are no names");
            popup.ApplySettings(new AppSettings { HanziDisplay = HanziDisplayMode.TraditionalFirst, PinyinAboveHanzi = false });
            var library = new TextContext("图书馆", 0, 1);
            popup.ShowResult(new HoverResult(new ScreenPoint(-20000, -20000), "test", "Text", "", "图书馆", "图", true, library),
                matcher.Match(library, LexicalSelectionMode.ContainingCharacter));
            texts = Descendants((FrameworkElement)popup.Content).OfType<TextBlock>().Select(block => block.Text).ToArray();
            Check(texts[0] == "圖書館" && texts[1] == "图书馆", "Students of traditional Chinese see it first");
            popup.Close();

            var settingsPage = new SettingsPage(new AppSettings(), new SettingsService(path), dictionaries: dictionaries);
            var window = Open(settingsPage, new AppSettings(), MainSection.Settings);
            var root = (FrameworkElement)window.Content;
            Button Action() => Descendants(root).OfType<Button>().Single(button => AutomationProperties.GetName(button).EndsWith(": Deutsch"));
            Check(Equals(Action().Content, "Eliminar"), "The settings offer to delete an installed dictionary");
            Click(Action());
            Check(!dictionaries.IsInstalled(german) && Equals(Action().Content, "Descargar"), "The settings delete it at once");
            Descendants(root).OfType<RadioButton>().Single(tab => Equals(tab.Content, "Definiciones")).IsChecked = true;
            Render(args, "configuracion-diccionarios", root);
            Click(Action());
            WaitUntil(() => dictionaries.IsInstalled(german));
            Pump();
            Check(Equals(Action().Content, "Eliminar"), "The settings download it again");
            string? opened = null;
            settingsPage.PageRequested += address => opened = address;
            Click(Descendants(root).OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Enviar comentarios"));
            Check(opened == AppInfo.FeedbackAddress && window.IsVisible, "The feedback opens its form in the browser");
            Click(Descendants(root).OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Apoyar el proyecto"));
            Check(opened == AppInfo.DonationAddress && window.IsVisible, "Donating opens its page in the browser");
            var notices = false;
            settingsPage.NoticesRequested += () => notices = true;
            Click(Descendants(root).OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Acerca de Tangerpop"));
            Check(notices && File.ReadAllText(AppInfo.NoticesPath).Contains("CFDICT"), "The licenses and credits come with the application");
            Check(Descendants(root).OfType<TextBlock>().Any(block => block.Text.Contains(AppInfo.Version) && block.Text.Contains(AppInfo.Copyright)),
                "The settings tell the version and the copyright");
            var guide = false;
            settingsPage.GuideRequested += () => guide = true;
            Click(Descendants(root).OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Guía de bienvenida"));
            Check(guide, "The settings can open the welcome again");
            window.Close();
        }
        finally
        {
            UiText.Use("es");
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private static void TestFullScreen()
    {
        bool Fills(Window window)
        {
            // WPF refuses to show a maximized window without activating it.
            window.ShowActivated = window.WindowState == WindowState.Maximized;
            window.Show();
            Wait(300);
            var result = ScreenApplications.IsFullScreen(new System.Windows.Interop.WindowInteropHelper(window).Handle);
            window.Close();
            return result;
        }

        Check(Fills(new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, WindowState = WindowState.Maximized
        }), "A borderless window over the whole monitor is full screen");
        Check(!Fills(new Window { WindowState = WindowState.Maximized }), "A maximized window with a title is not full screen");
        Check(!Fills(new Window { Width = 400, Height = 300 }), "A normal window is not full screen");
    }

    /// <summary>Reads real text on the visible screen, with UI Automation and with OCR. It shows a window for a moment.</summary>
    private static void TestOnScreen(WordMatcher matcher, string[] args)
    {
        TestFullScreen();
        const string sentence = "他在图书馆学习汉语。";
        var text = new TextBox
        {
            Text = sentence, FontFamily = new FontFamily("Microsoft YaHei UI"), FontSize = 22, IsReadOnly = true,
            BorderThickness = new Thickness(0), Margin = new Thickness(40), VerticalAlignment = VerticalAlignment.Top
        };
        var window = new Window
        {
            Width = 640, Height = 420, Title = "ChineseView · prueba", Content = text, Topmost = true,
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        window.Show();
        window.Activate();
        Wait(400);
        var popup = new HoverPopup(new AppSettings()) { KeysAllowed = () => false };
        using var ocr = new OcrFallbackService(new ScreenCaptureService(), new WindowsOcrRecognitionService(),
            new PaddleOcrRecognitionService(), new OcrTextContextBuilder());
        try
        {
            var start = sentence.IndexOf('图');
            Point Corner(int index, bool end) => text.PointToScreen(end
                ? text.GetRectFromCharacterIndex(index, true).BottomRight
                : text.GetRectFromCharacterIndex(index).TopLeft);
            var (topLeft, bottomRight) = (Corner(start, false), Corner(start + 2, true));
            var cursor = new ScreenPoint((int)(topLeft.X + bottomRight.X) / 2, (int)(topLeft.Y + bottomRight.Y) / 2);
            foreach (var (name, read) in new (string, Func<HoverResult?>)[]
                     {
                         ("texto", () => new TextExtractionService().ExtractAt(cursor)),
                         ("imagen", () => ocr.TryExtractAsync(cursor, OcrQualityMode.Balanced).GetAwaiter().GetResult())
                     })
            {
                var task = Task.Run(read);
                while (!task.IsCompleted) { Pump(); Thread.Sleep(10); }
                var result = task.GetAwaiter().GetResult();
                Check(result?.TextContext is not null, $"The visible text is read ({name})");
                var match = matcher.Match(result!.TextContext!, LexicalSelectionMode.ContainingCharacter)!;
                Check(match.Entry.Simplified == "图书馆", $"The word under the cursor is identified ({name}: {match.Text})");
                var box = CharacterBounds.GetSpan(result.CharacterBounds, match.Start, match.Length);
                Check(box is not null, $"The word has a place on the screen ({name})");
                var tolerance = (bottomRight.X - topLeft.X) / 6;
                Check(Math.Abs(box!.X - topLeft.X) < tolerance && Math.Abs(box.Right - bottomRight.X) < tolerance,
                    $"The mark covers the word ({name}: {box}, expected {topLeft} to {bottomRight})");
                popup.ShowResult(result, match, null);
                Wait(300);
                Capture(args, "pantalla-" + name, window);
                popup.HideForCapture();
                Wait(150);
            }
        }
        finally
        {
            popup.Close();
            window.Close();
        }
    }

    /// <summary>The sentence of the guide, read like the one of any other application. Its window is visible for a moment.</summary>
    private static void TestSample(WordMatcher matcher)
    {
        var page = new GuidePage(new AppSettings());
        var window = Open(page, new AppSettings(), MainSection.Guide);
        try
        {
            (window.Left, window.Top, window.Topmost) = (60, 60, true);
            Wait(400);
            var sentence = VisualDescendants(page).OfType<TextBox>().Single();
            var character = sentence.GetRectFromCharacterIndex(2);
            var place = sentence.PointToScreen(new Point(character.X + 10, character.Y + character.Height / 2));
            var point = new ScreenPoint((int)place.X, (int)place.Y);
            Check(page.IsOverSample(point), "The sentence of the guide knows where it is");
            var task = Task.Run(() => new TextExtractionService().ExtractAt(point));
            while (!task.IsCompleted) { Pump(); Thread.Sleep(10); }
            var context = task.Result.TextContext;
            Check(context is not null && matcher.Match(context, LexicalSelectionMode.ContainingCharacter)?.Text == "朋友",
                $"Resting the cursor on the sentence finds its word (read {context})");
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>
    /// Watches the real screen for a while, with a window of its own in front, and
    /// measures the cost. Another process shows the window: this one never reads itself.
    /// </summary>
    private static void TestLiveText(string[] args)
    {
        using var stage = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            Environment.ProcessPath!, "--stage") { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true })!;
        var clicks = 0;
        stage.OutputDataReceived += (_, line) => { if (line.Data == "click") Interlocked.Increment(ref clicks); };
        stage.BeginOutputReadLine();
        var overlay = new LiveTextOverlay();
        overlay.ApplySettings(new AppSettings());
        try
        {
            using var engine = new PaddleOcrRecognitionService();
            var area = SystemParameters.WorkArea;
            var reading = true;
            string[] excluded = [];
            using var reader = new LiveTextReader(engine, () => reading, () => new ScreenPoint(200, 200),
                point => ScreenApplications.IsAnyAt(point, excluded));
            var updates = 0;
            reader.Changed += _ => Interlocked.Increment(ref updates);
            reader.Changed += _ => overlay.Dispatcher.BeginInvoke(() => overlay.Update(reader.Current));
            var process = System.Diagnostics.Process.GetCurrentProcess();
            bool Shows(string text) => reader.Current?.Recognition.Text.Contains(text) == true;
            void WaitFor(string text)
            {
                var limit = Environment.TickCount64 + 20000;
                while (!Shows(text) && Environment.TickCount64 < limit) Wait(50);
            }
            void Measure(string name, int milliseconds)
            {
                process.Refresh();
                var (cpu, captures, count, pixels, shown) = (process.TotalProcessorTime, reader.CaptureCount, reader.ReadingCount, reader.PixelsRead, Volatile.Read(ref updates));
                var clock = System.Diagnostics.Stopwatch.StartNew();
                Wait(milliseconds);
                process.Refresh();
                var used = (process.TotalProcessorTime - cpu).TotalMilliseconds;
                Console.WriteLine($"LIVE {name}: {used / clock.ElapsedMilliseconds / Environment.ProcessorCount:P2} of the processor " +
                    $"({used:0} ms in {clock.ElapsedMilliseconds} ms, {Environment.ProcessorCount} threads), " +
                    $"{reader.CaptureCount - captures} looks, {reader.ReadingCount - count} readings, {Volatile.Read(ref updates) - shown} updates, {(reader.PixelsRead - pixels) / 1e6:0.0} MP, " +
                    $"memory {process.WorkingSet64 / 1048576} MB, private {process.PrivateMemorySize64 / 1048576} MB");
            }

            Wait(2500);
            Measure("before starting", 3000);
            var start = Environment.TickCount64;
            reader.Start();
            WaitFor("图书馆");
            Check(Shows("他在图书馆学习汉语"), "Still text of the screen is read by itself");
            Console.WriteLine($"LIVE first text after {Environment.TickCount64 - start} ms; screen {reader.Current!.ScreenBounds}");
            Wait(500);
            Check(overlay.IsExcludedFromCapture && overlay.IsVisible, "The marks are visible, but not for captures");
            var taskbars = ScreenApplications.FindTaskbars(reader.Current!.ScreenBounds);
            Check(!reader.Current.Recognition.Regions.Any(region => taskbars.Any(taskbar =>
                region.Bounds.Y + region.Bounds.Height / 2 > taskbar.Y && region.Bounds.X < taskbar.Right &&
                region.Bounds.Right > taskbar.X && region.Bounds.Y < taskbar.Bottom)), $"The taskbar is not read ({taskbars.Count} on this monitor)");
            Render(args, "vivo-marcas", (FrameworkElement)overlay.Content);
            Capture(args, "vivo-pantalla", new Rect(area.X, area.Y, 700, 420));
            Measure("still screen", 10000);
            stage.StandardInput.WriteLine("scroll");
            Measure("scrolling a line back and forth", 6000);
            stage.StandardInput.WriteLine("still");
            WaitFor("图书馆");
            Check(Shows("图书馆"), "Text is marked again after scrolling");

            // Whatever else moves on the screen only adds pixels, so the smallest of a few attempts counts.
            var screen = reader.Current!.ScreenBounds;
            var smallest = long.MaxValue;
            for (var attempt = 1; attempt <= 5 && smallest >= (long)screen.Width * screen.Height; attempt++)
            {
                if (attempt > 1)
                {
                    stage.StandardInput.WriteLine("restore");
                    WaitFor("今天天气很好");
                    Wait(1000);
                }

                var before = reader.PixelsRead;
                stage.StandardInput.WriteLine("change");
                WaitFor("北京");
                Check(Shows("明天我们去北京旅游") && Shows("他在图书馆学习汉语"), "Only a changed line is replaced");
                smallest = Math.Min(smallest, reader.PixelsRead - before);
                Console.WriteLine($"LIVE small change read {(reader.PixelsRead - before) / 1e6:0.00} MP of {screen.Width * screen.Height / 1e6:0.00}");
            }

            Check(smallest < (long)screen.Width * screen.Height, "A small change does not read the whole screen again");

            stage.StandardInput.WriteLine("animate");
            Wait(1500);
            Check(Shows("他在图书馆学习汉语"), "Something moving elsewhere does not disturb the text");
            Measure("with an animation", 6000);
            stage.StandardInput.WriteLine("still");
            Wait(1000);

            if (args.Contains("--input")) TestLiveSelection(stage.Id, overlay, reader, () => Volatile.Read(ref clicks));

            excluded = [stage.ProcessName.ToUpperInvariant()];
            Wait(900);
            Check(!Shows("图书馆"), "An excluded application has no marks");
            var count = reader.ReadingCount;
            stage.StandardInput.WriteLine("scroll");
            Wait(4000);
            stage.StandardInput.WriteLine("still");
            Check(!Shows("图书馆"), "Changes in an excluded application stay unmarked");
            Console.WriteLine($"LIVE excluded application scrolling: {reader.ReadingCount - count} readings on the whole screen");
            excluded = [];
            stage.StandardInput.WriteLine("scroll");
            Wait(1500);
            stage.StandardInput.WriteLine("still");
            WaitFor("图书馆");
            Check(Shows("图书馆"), "The marks return when it is no longer excluded");
            Check(ScreenApplications.FindOpen().All(application => application.Name.Length > 0 && application.Title.Length > 0),
                "Open applications can be listed");

            var popup = new HoverPopup(new AppSettings()) { KeysAllowed = () => false };
            var line = reader.Current!.Recognition.Regions.First(r => r.Text.Contains("图书馆")).Bounds;
            var point = new ScreenPoint(screen.X + (int)line.X + 20, screen.Y + (int)line.Y + 10);
            var hit = NativeMethodsForTests.WindowProcessAt(point.X, point.Y);
            Check(hit == stage.Id, "Clicks reach the application below the marks");
            popup.ShowStatus("朋友 no se debe leer", "这是我们自己的窗口", point);
            Wait(1800);
            Check(!Shows("自己的窗口") && Shows("图书馆"), "The popup is never read, nor does it erase what it covers");
            popup.Close();
            Wait(500);

            reading = false;
            Wait(900);
            Check(reader.Current is null && !overlay.IsVisible, "Pausing removes the marks");
            Measure("paused", 3000);
        }
        finally
        {
            overlay.Close();
            stage.StandardInput.Close();
            if (!stage.WaitForExit(3000)) stage.Kill();
        }
    }

    /// <summary>Uses the real mouse and the Ctrl key for about two seconds, always over the test window.</summary>
    private static void TestLiveSelection(int stageId, LiveTextOverlay overlay, LiveTextReader reader, Func<int> clicks)
    {
        var screen = reader.Current!.ScreenBounds;
        var line = reader.Current.Recognition.Regions.First(r => r.Text.Contains("图书馆")).Bounds;
        var y = (int)(screen.Y + line.Y + line.Height / 2);
        var (left, right) = ((int)(screen.X + line.X + 4), (int)(screen.X + line.Right - 4));
        Check(NativeMethodsForTests.WindowProcessAt(left, y) == stageId && NativeMethodsForTests.WindowProcessAt(right, y) == stageId,
            "The mouse is only used over the test window");
        string? selected = null;
        overlay.TextSelected += (text, _) => selected = text;
        var original = NativeMethodsForTests.GetCursor();
        try
        {
            NativeMethodsForTests.MoveCursor(left, y);
            Wait(200);
            NativeMethodsForTests.Button(true);
            NativeMethodsForTests.Button(false);
            Wait(300);
            Check(clicks() == 1 && overlay.SelectedText.Length == 0, $"A normal click goes to the application (received {clicks()})");

            NativeMethodsForTests.Control(true);
            Wait(250);
            var under = NativeMethodsForTests.WindowProcessAt(left, y);
            var accepts = typeof(LiveTextOverlay).GetField("_acceptsMouse", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(overlay);
            Check(under == Environment.ProcessId, "Holding Ctrl over the text gives the mouse to the marks " +
                $"(marks ready: {accepts}, test window on top: {under == stageId})");
            NativeMethodsForTests.Button(true);
            Wait(50);
            for (var x = left; x < right; x += 15)
            {
                NativeMethodsForTests.MoveCursor(x, y);
                Wait(15);
            }
            NativeMethodsForTests.Button(false);
            Wait(200);
            Check(selected?.Contains("在图书馆学习汉语") == true, $"Ctrl and dragging select the text (selected {selected})");
            Check(clicks() == 1, "Dragging to select does not reach the application");

            Wait(100);
            NativeMethodsForTests.Button(true);
            NativeMethodsForTests.Button(false);
            Wait(400);
            Check(clicks() == 2, $"Ctrl and a click without dragging still reach the application (received {clicks()})");
            NativeMethodsForTests.Control(false);
            Wait(200);
            Check(overlay.SelectedText.Length == 0, "Clicking ends the selection");
        }
        finally
        {
            NativeMethodsForTests.Button(false);
            NativeMethodsForTests.Control(false);
            NativeMethodsForTests.MoveCursor(original.X, original.Y);
        }
    }

    /// <summary>The window that the live text test reads.</summary>
    private static int ShowStage()
    {
        TextBlock Line(string text) => new()
        {
            Text = text, FontSize = 24, FontFamily = new FontFamily("Microsoft YaHei UI"), Margin = new Thickness(30, 24, 30, 0)
        };
        var changing = Line("今天天气很好");
        var ball = new Border
        {
            Width = 40, Height = 40, Background = Brushes.Coral, HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(30, 60, 0, 0)
        };
        var panel = new StackPanel { Children = { Line("他在图书馆学习汉语。"), Line("Only English in this line"), changing, ball } };
        var window = new Window
        {
            Title = "ChineseView · prueba", Content = panel, Left = 0, Top = 0, Width = 700, Height = 420,
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Topmost = true, ShowActivated = false,
            Background = Brushes.White
        };
        window.PreviewMouseLeftButtonDown += (_, _) => Console.WriteLine("click");
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        timer.Tick += (_, _) => ball.Margin = new Thickness(30 + Environment.TickCount64 / 4 % 500, 60, 0, 0);
        var scroll = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
        scroll.Tick += (_, _) => panel.Margin = new Thickness(0, panel.Margin.Top == 0 ? 40 : 0, 0, 0);
        var application = new Application();
        Task.Run(() =>
        {
            while (Console.In.ReadLine() is { } command)
            {
                window.Dispatcher.Invoke(() =>
                {
                    if (command == "change") changing.Text = "明天我们去北京旅游";
                    if (command == "restore") changing.Text = "今天天气很好";
                    if (command == "animate") timer.Start();
                    if (command == "scroll") scroll.Start();
                    if (command != "still") return;
                    timer.Stop();
                    scroll.Stop();
                    panel.Margin = new Thickness(0);
                });
            }

            application.Dispatcher.Invoke(application.Shutdown);
        });
        return application.Run(window);
    }

    private static void Capture(string[] args, string name, Rect area)
    {
        var index = Array.IndexOf(args, "--render");
        if (index < 0 || index + 1 >= args.Length) return;
        using var bitmap = new System.Drawing.Bitmap((int)area.Width, (int)area.Height);
        using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
            graphics.CopyFromScreen((int)area.X, (int)area.Y, 0, 0, bitmap.Size);
        Directory.CreateDirectory(args[index + 1]);
        bitmap.Save(Path.Combine(args[index + 1], name + ".png"));
    }

    private static void Wait(int milliseconds)
    {
        var limit = Environment.TickCount64 + milliseconds;
        while (Environment.TickCount64 < limit) { Pump(); Thread.Sleep(10); }
    }

    private static void Capture(string[] args, string name, Window window)
    {
        var index = Array.IndexOf(args, "--render");
        if (index < 0 || index + 1 >= args.Length) return;
        var content = (FrameworkElement)window.Content;
        var topLeft = content.PointToScreen(new Point(0, 0));
        var scale = VisualTreeHelper.GetDpi(window).DpiScaleX;
        using var bitmap = new System.Drawing.Bitmap((int)(content.ActualWidth * scale), (int)(260 * scale));
        using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
            graphics.CopyFromScreen((int)topLeft.X, (int)topLeft.Y, 0, 0, bitmap.Size);
        Directory.CreateDirectory(args[index + 1]);
        bitmap.Save(Path.Combine(args[index + 1], name + ".png"));
    }

    private static void Set(object target, string field, object? value) =>
        target.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);

    private static void TestRecognition()
    {
        using var bitmap = new System.Drawing.Bitmap(1100, 180);
        using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
        using (var font = new System.Drawing.Font("Microsoft YaHei", 48, System.Drawing.GraphicsUnit.Pixel))
        {
            graphics.Clear(System.Drawing.Color.White);
            graphics.DrawString("女朋友 研究生命的起源", font, System.Drawing.Brushes.Black, 20, 45);
        }
        using var recognizer = new PaddleOcrRecognitionService();
        recognizer.PrepareAsync(default).GetAwaiter().GetResult();
        Check(recognizer.IsLoaded && recognizer.IsAvailable, "The model can be loaded before the first reading");
        var result = recognizer.RecognizeAsync(bitmap).GetAwaiter().GetResult();
        Check(result.HasText && result.Text.Contains("女朋友"), "Local OCR recognizes the synthetic image");
        var positions = result.Regions[0].CharacterBoundaries;
        Check(positions is not null && positions.Zip(positions.Skip(1)).All(pair => pair.First < pair.Second),
            "The engine says where each character is");
        var again = recognizer.RecognizeScreenAsync(bitmap, default).GetAwaiter().GetResult();
        Check(again.Text.Contains("女朋友"), "Reading by lines finds the same text");
        using (var rows = new System.Drawing.Bitmap(900, 1000))
        {
            using (var graphics = System.Drawing.Graphics.FromImage(rows))
            using (var font = new System.Drawing.Font("Microsoft YaHei", 32, System.Drawing.GraphicsUnit.Pixel))
            {
                graphics.Clear(System.Drawing.Color.White);
                for (var row = 0; row < 10; row++)
                    graphics.DrawString($"第{"一二三四五六七八九十"[row]}行汉语", font, System.Drawing.Brushes.Black, 20, 20 + row * 95);
            }

            var order = new System.Collections.Concurrent.ConcurrentQueue<OcrTextRegion>();
            var complete = recognizer.RecognizeScreenAsync(rows, default, new OcrPoint(100, 780), order.Enqueue).GetAwaiter().GetResult();
            Check(order.Count == complete.Regions.Count && complete.Regions.Count >= 10, "Every line is announced when it is read");
            Check(order.Take(3).All(line => Math.Abs(line.Bounds.Y + line.Bounds.Height / 2 - 780) < 250),
                "The lines next to the cursor are read first");
        }

        // As in a page in English with a few Chinese words.
        using (var page = new System.Drawing.Bitmap(1200, 700))
        {
            using (var graphics = System.Drawing.Graphics.FromImage(page))
            using (var font = new System.Drawing.Font("Segoe UI", 14, System.Drawing.GraphicsUnit.Pixel))
            using (var chinese = new System.Drawing.Font("Microsoft YaHei", 13, System.Drawing.GraphicsUnit.Pixel))
            {
                graphics.Clear(System.Drawing.Color.White);
                for (var row = 0; row < 16; row++)
                    graphics.DrawString("The settings of this window open from the menu", font, System.Drawing.Brushes.Black, 20, 20 + row * 40);
                graphics.DrawString("今天天气很好", chinese, System.Drawing.Brushes.Black, 700, 100);
                graphics.DrawString("The word 朋友 means friend", chinese, System.Drawing.Brushes.Black, 700, 420);
            }

            var regions = recognizer.RecognizeScreenAsync(page, default).GetAwaiter().GetResult().Regions;
            var weather = regions.FirstOrDefault(line => line.Text.Contains("今天天气很好"));
            Check(weather is not null && regions.Any(line => line.Text.Contains("朋友")),
                $"Small Chinese text is found among many lines in English (read {string.Join(" | ", regions.Select(line => line.Text).Distinct())})");
            Check(weather is { Bounds: { X: > 690 and < 710, Y: > 90 and < 110, Height: < 30 } },
                $"And it is where it was drawn ({weather?.Bounds})");
        }

        var model = new OcrSelectionModel(result, new CaptureBounds(0, 0, bitmap.Width, bitmap.Height));
        Check(model.Regions.Any(r => r.Text.Contains("女朋友")), "Recognized image text is directly selectable");

        using var column = new System.Drawing.Bitmap(300, 400);
        using (var graphics = System.Drawing.Graphics.FromImage(column))
        using (var font = new System.Drawing.Font("SimSun", 36, System.Drawing.GraphicsUnit.Pixel))
        {
            graphics.Clear(System.Drawing.Color.White);
            for (var row = 0; row < 5; row++)
                graphics.DrawString("床前明月光"[row].ToString(), font, System.Drawing.Brushes.Black, 120, 60 + row * 46);
        }
        using (var brief = new PaddleOcrRecognitionService(TimeSpan.FromMilliseconds(300)))
        {
            Check(!brief.IsLoaded && brief.RecognizeAsync(bitmap).GetAwaiter().GetResult().HasText && brief.IsLoaded, "The model loads with the first reading");
            Thread.Sleep(1500);
            Check(!brief.IsLoaded, "The model leaves the memory when it is not used");
            Check(brief.RecognizeScreenAsync(bitmap, default).GetAwaiter().GetResult().Text.Contains("女朋友") && brief.IsLoaded, "And it comes back by itself");
        }

        var vertical = recognizer.RecognizeAsync(column).GetAwaiter().GetResult();
        Check(vertical.Text.Contains("床前明月光"), $"Local OCR reads a vertical column (read {vertical.Text})");
    }
}
