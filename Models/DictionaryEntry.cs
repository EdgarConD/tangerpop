namespace ChineseView.Models;

public sealed record DictionaryEntry(
    string Simplified,
    string Traditional,
    string PinyinNumeric,
    IReadOnlyList<string> Definitions);
