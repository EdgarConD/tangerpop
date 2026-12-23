namespace ChineseView.Models;

public enum TextAcquisitionSource
{
    UiAutomation,
    Ocr
}

/// <param name="Sentence">The whole sentence, also when it goes on in other lines.</param>
public sealed record HoverResult(
    ScreenPoint Position,
    string Application,
    string ElementType,
    string ElementName,
    string? Context,
    string? Character,
    bool IsHanCharacter,
    TextContext? TextContext,
    TextAcquisitionSource Source = TextAcquisitionSource.UiAutomation,
    double? RecognitionConfidence = null,
    IReadOnlyList<CharacterBounds>? CharacterBounds = null,
    string? Sentence = null);
