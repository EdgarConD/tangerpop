namespace ChineseView.Models;

public enum WordFrequencyBand
{
    VeryCommon,
    Common,
    LessCommon,
    Rare
}

public sealed record WordDifficulty(int? HskLevel, int? FrequencyRank)
{
    public bool HasData => HskLevel is not null || FrequencyRank is not null;

    public WordFrequencyBand? FrequencyBand => FrequencyRank switch
    {
        null => null,
        <= 1_000 => WordFrequencyBand.VeryCommon,
        <= 5_000 => WordFrequencyBand.Common,
        <= 15_000 => WordFrequencyBand.LessCommon,
        _ => WordFrequencyBand.Rare
    };

    public string? HskLabel => HskLevel switch
    {
        null => null,
        >= 7 => "HSK 7-9",
        var level => $"HSK {level}"
    };
}
