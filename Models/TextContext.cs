namespace ChineseView.Models;

public sealed record TextContext
{
    public TextContext(string text, int characterStart, int characterLength)
    {
        ArgumentNullException.ThrowIfNull(text);

        if (characterStart < 0 || characterStart > text.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(characterStart));
        }

        if (characterLength < 0 || characterStart + characterLength > text.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(characterLength));
        }

        Text = text;
        CharacterStart = characterStart;
        CharacterLength = characterLength;
    }

    public string Text { get; }

    public int CharacterStart { get; }

    public int CharacterLength { get; }

    public string Character => CharacterLength == 0
        ? string.Empty
        : Text.Substring(CharacterStart, CharacterLength);
}
