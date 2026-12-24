using ChineseView.Dictionary;
using ChineseView.Language;
using ChineseView.Settings;
using ChineseView.Vocabulary;

/// <summary>What the search finds, and which words are marked on the screen.</summary>
internal static class SearchTests
{
    public static void TestSearch(Action<bool, string> check, IChineseDictionary memory, IChineseDictionary database)
    {
        var difficulties = WordDifficultyService.LoadFromAppDirectory();
        var search = new WordSearch(database, difficulties);
        IReadOnlyList<WordSearchHit> Find(string text) => search.Find(text).FirstOrDefault()?.Hits ?? [];
        string First(string text) => Find(text).FirstOrDefault()?.Entry.Simplified ?? "nothing";
        foreach (var (text, expected) in new[]
                 {
                     ("朋友", "朋友"), ("圖書館", "图书馆"), (" pengyou ", "朋友"), ("peng you", "朋友"), ("péngyou", "朋友"), ("peng2 you5", "朋友"),
                     ("Beijing", "北京"), ("xi'an", "西安"), ("nü'er", "女儿"), ("nv3", "女"), ("lu:4se4", "绿色"), ("zher", "这儿"),
                     ("women", "我们"), ("friend", "朋友"), ("apple", "苹果"), ("to sleep", "睡"), ("Good morning!", "早")
                 })
            check(First(text) == expected, $"\"{text}\" finds {expected} (found {First(text)})");
        check(Find("chi1fan4").Any(hit => hit.Entry.Simplified == "吃饭") && Find("chi2fan4").Count == 0, "The tones that are written have to match");
        check(Find("shi4").All(hit => PinyinFormatter.GetSyllables(hit.Entry.PinyinNumeric)[0].Tone == 4), "Also in long lists");
        check(Find("eat").Take(3).Any(hit => hit.Entry.Simplified == "吃"), "The words that mean exactly that go first");
        check(Find("daxue")[0].Entry.PinyinNumeric == "da4 xue2", "A common word goes before a name that is written the same");
        check(search.Find("women").Select(section => section.Kind).SequenceEqual([WordSearchKind.Pinyin, WordSearchKind.Meaning]) &&
            search.Find("bank").Select(section => section.Kind).SequenceEqual([WordSearchKind.Meaning, WordSearchKind.Pinyin]),
            "What can be pinyin and English is looked for in both");
        check(Find("我和朋友在图书馆学习。").Select(hit => hit.Entry.Simplified).SequenceEqual(["我", "和", "朋友", "在", "图书馆", "学习"]),
            "A sentence gives its words");
        check(Find("女朋友").All(hit => hit.Entry.Definitions.Count > 0) && Find("pengyou").All(hit => hit.Entry.Definitions.Count > 0),
            "Every word comes with its definitions");
        check(new[] { "", "  ", "\"", "%", "zzzz", "'", "😀" }.All(text => search.Find(text).Count == 0), "Nothing is found where there is nothing");
        check(Find("a").Count <= 40 && Find("人").Count <= 40, "The lists have a limit");
        var small = new WordSearch(memory, difficulties);
        check(new[] { "pengyou", "nv3", "图书", "xi'an" }.All(text =>
            small.Find(text)[0].Hits.Select(hit => hit.Entry.Simplified).SequenceEqual(Find(text).Select(hit => hit.Entry.Simplified))),
            "The dictionary in memory finds the same");
    }

    public static void TestMarks(Action<bool, string> check)
    {
        var marks = new WordMarks(WordDifficultyService.LoadFromAppDirectory(), text => text.Replace('環', '环').Replace('護', '护').Replace('們', '们'));
        string Mark(LiveTextMarks which, int level, string line, params string[] saved)
        {
            marks.Use(new AppSettings { Marks = which, HskLevel = level },
                saved.Select(word => new SeenWord(word, word, 1, default, default, null, IsSaved: true)));
            return string.Join(" ", marks.Find(line).Select(mark => line.Substring(mark.Start, mark.Length)));
        }

        check(new AppSettings().Marks == LiveTextMarks.All && Mark(LiveTextMarks.All, 1, "我们，OK 朋友") == "我们 朋友", "All the Chinese text is marked by default");
        check(Mark(LiveTextMarks.Saved, 1, "我们保护环境", "环境") == "环境" && Mark(LiveTextMarks.Saved, 1, "我们保护环境") == "",
            "Only the saved words can be marked");
        check(Mark(LiveTextMarks.SavedOrAboveLevel, 3, "这个朋友保护环境") is var hard && hard.StartsWith("保护") && !hard.Contains("这个") && !hard.Contains("朋友"),
            $"Also the ones above a level (marked {hard})");
        check(Mark(LiveTextMarks.SavedOrAboveLevel, 6, "这个朋友保护环境", "朋友") == "朋友", "A saved word is marked although it is easy");
        check(Mark(LiveTextMarks.Saved, 1, "我們保護環境", "环境") == "環境", "Traditional text is marked too");
        check(new AppSettings { HskLevel = 9 }.Normalize().HskLevel == 6 && new AppSettings { Marks = LiveTextMarks.Saved, HskLevel = 4 }.Clone() is { Marks: LiveTextMarks.Saved, HskLevel: 4 },
            "The marks are kept in the settings");
    }

    public static void TestPinyinAbove(Action<bool, string> check)
    {
        string? Align(string word, string pinyin) => PinyinFormatter.Align(word, pinyin) is { } syllables
            ? string.Join("|", syllables.Select(syllable => syllable?.Marked)) : null;
        check(Align("朋友", "peng2 you5") == "péng|you" && Align("女儿", "nu:3 er2") == "nǚ|ér", "Each character has its syllable");
        check(Align("一不做，二不休", "yi1 bu4 zuo4 , er4 bu4 xiu1") == "yī|bù|zuò||èr|bù|xiū", "Signs have none");
        check(Align("这儿", "zhe4 r5") == "zhè|r", "The r of the north has its own");
        check(Align("朋友", "peng2") is null, "When they do not match, the pinyin goes apart");
    }
}
