namespace ChineseView.Models;

public enum WordMatchKind
{
    Chinese,
    EnglishDefinition
}

public sealed record ReverseLookupCandidate(
    string Simplified,
    string Traditional,
    IReadOnlyList<DictionaryEntry> Entries)
{
    public DictionaryEntry Entry => Entries[0];
}

public sealed record ReverseLookupSection(
    string SourceText,
    IReadOnlyList<ReverseLookupCandidate> Candidates);

public sealed record WordComponent(
    string Simplified,
    string Traditional,
    IReadOnlyList<DictionaryEntry> Entries)
{
    public DictionaryEntry? Entry => Entries.FirstOrDefault();
}

public sealed record StrokeOrderRequest(
    string Word,
    int SelectedCharacterIndex);

public sealed record WordMatch(
    string Text,
    int Start,
    int Length,
    IReadOnlyList<DictionaryEntry> Entries,
    WordMatchKind Kind = WordMatchKind.Chinese,
    IReadOnlyList<ReverseLookupSection>? ReverseLookupSections = null,
    IReadOnlyList<WordComponent>? Components = null)
{
    public DictionaryEntry Entry => Entries[0];
}
