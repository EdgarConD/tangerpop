using ChineseView.Models;

namespace ChineseView.Dictionary;

public interface IChineseDictionary
{
    int MaximumWordLength { get; }

    IReadOnlyList<DictionaryEntry> Find(string word);

    IReadOnlyList<DictionaryEntry> FindByEnglishDefinition(string text);

    /// <summary>The words that begin with some letters, without tones nor spaces and with v for ü. They may have no definitions.</summary>
    IReadOnlyList<DictionaryEntry> FindByPinyin(string letters);

    /// <summary>The words with some characters inside. They may have no definitions.</summary>
    IReadOnlyList<DictionaryEntry> FindContaining(string characters);
}
