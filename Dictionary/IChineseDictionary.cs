using ChineseView.Models;

namespace ChineseView.Dictionary;

public interface IChineseDictionary
{
    int MaximumWordLength { get; }

    IReadOnlyList<DictionaryEntry> Find(string word);

    IReadOnlyList<DictionaryEntry> FindByEnglishDefinition(string text);
}
