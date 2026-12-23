using System.IO;
using System.Text;
using ChineseView.Models;

namespace ChineseView.Dictionary;

public static class CedictParser
{
    public static IEnumerable<DictionaryEntry> ParseFile(string sourcePath)
    {
        using var reader = new StreamReader(
            sourcePath,
            Encoding.UTF8,
            detectEncodingFromByteOrderMarks: true);

        while (reader.ReadLine() is { } line)
        {
            if (TryParse(line, out var entry))
            {
                yield return entry;
            }
        }
    }

    public static bool TryParse(string line, out DictionaryEntry entry)
    {
        entry = null!;

        if (string.IsNullOrWhiteSpace(line) || line[0] == '#')
        {
            return false;
        }

        var firstSpace = line.IndexOf(' ');
        var pinyinStart = line.IndexOf('[', firstSpace + 1);
        var pinyinEnd = line.IndexOf(']', pinyinStart + 1);

        if (firstSpace <= 0 || pinyinStart <= firstSpace || pinyinEnd <= pinyinStart)
        {
            return false;
        }

        var traditional = line[..firstSpace].Trim();
        var simplified = line[(firstSpace + 1)..pinyinStart].Trim();
        var pinyin = line[(pinyinStart + 1)..pinyinEnd].Trim();
        var definitionsText = line[(pinyinEnd + 1)..].Trim();

        if (traditional.Length == 0 ||
            simplified.Length == 0 ||
            pinyin.Length == 0 ||
            definitionsText.Length < 2 ||
            definitionsText[0] != '/' ||
            definitionsText[^1] != '/')
        {
            return false;
        }

        var definitions = definitionsText.Split(
            '/',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (definitions.Length == 0)
        {
            return false;
        }

        entry = new DictionaryEntry(
            simplified,
            traditional,
            pinyin,
            definitions);
        return true;
    }
}
