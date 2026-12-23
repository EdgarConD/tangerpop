namespace ChineseView.Models;

public sealed record OcrContextSelection(
    TextContext TextContext,
    string Character,
    double Confidence,
    OcrBounds TargetBounds,
    double CursorDistance,
    bool CursorWasInsideTarget,
    IReadOnlyList<CharacterBounds> CharacterBounds,
    string? Sentence);
