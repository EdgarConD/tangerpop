namespace ChineseView.Dictionary;

public sealed record DictionaryInitializationResult(
    string DatabasePath,
    int EntryCount,
    int MaximumWordLength,
    bool WasCreated);
