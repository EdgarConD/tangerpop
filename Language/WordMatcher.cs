using System.Globalization;
using System.Text;
using ChineseView.Dictionary;
using ChineseView.Models;
using ChineseView.Settings;
using ChineseView.Utilities;

namespace ChineseView.Language;

public sealed class WordMatcher
{
    private const int MaximumAnnotationGapLength = 24;
    private const int MaximumEnglishPhraseWords = 4;
    private const int MaximumReverseLookupCandidates = 12;
    private const int MaximumPhraseCandidates = 6;
    private const int MaximumComponentCandidates = 5;
    private readonly IChineseDictionary _dictionary;
    private readonly WordDifficultyService? _difficultyService;
    private readonly WordSegmenter _segmenter;

    public WordMatcher(
        IChineseDictionary dictionary,
        WordDifficultyService? difficultyService = null)
    {
        _dictionary = dictionary;
        _difficultyService = difficultyService;
        _segmenter = new WordSegmenter(dictionary, difficultyService);
    }

    public WordMatch? LookupExact(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var query = text.Trim();
        var entries = _dictionary.Find(query);
        if (entries.Count == 0)
        {
            return null;
        }

        return new WordMatch(
            query,
            0,
            query.Length,
            entries,
            Components: CreateComponents(
                entries[0].Simplified,
                entries[0].Traditional));
    }

    public IReadOnlyList<WordMatch> FindAlternatives(TextContext context)
    {
        if (!ChineseDetector.ContainsHan(context.Character)) return [];
        var candidates = FindContainingMatches(context.Text, context.CharacterStart).ToList();
        var projection = CreateHanProjection(context);
        if (projection is not null)
        {
            candidates.AddRange(FindContainingMatches(projection.Text, projection.TargetStart)
                .Select(match => MapToOriginalContext(match, projection)));
        }
        return candidates
            .DistinctBy(match => (match.Text, match.Start, match.Length))
            .OrderByDescending(match => match.Text.EnumerateRunes().Count())
            .ThenBy(match => match.Start)
            .ToArray();
    }

    private IEnumerable<WordMatch> FindContainingMatches(string text, int characterStart)
    {
        var runes = GetRuneSpans(text);
        var target = FindTargetRune(runes, characterStart);
        if (target < 0) yield break;
        var maximum = Math.Min(_dictionary.MaximumWordLength, runes.Count);
        for (var length = maximum; length >= 1; length--)
        {
            for (var first = Math.Max(0, target - length + 1);
                 first <= Math.Min(target, runes.Count - length); first++)
            {
                var last = runes[first + length - 1];
                var start = runes[first].Start;
                var size = last.Start + last.Length - start;
                var candidate = text.Substring(start, size);
                var entries = _dictionary.Find(candidate);
                if (entries.Count > 0)
                    yield return new WordMatch(candidate, start, size, entries,
                        Components: CreateComponents(entries[0].Simplified, entries[0].Traditional));
            }
        }
    }

    public WordMatch? Match(
        TextContext? context,
        LexicalSelectionMode selectionMode = LexicalSelectionMode.ContainingCharacter)
    {
        if (context is null || context.CharacterLength == 0)
        {
            return null;
        }

        var contextRunes = GetRuneSpans(context.Text);
        var targetRune = FindTargetRune(contextRunes, context.CharacterStart);
        if (targetRune < 0)
        {
            return null;
        }

        if (!ChineseDetector.IsHan(contextRunes[targetRune].Value))
        {
            return MatchEnglish(context, contextRunes);
        }

        var directMatch = MatchText(context.Text, context.CharacterStart, selectionMode);
        var projection = CreateHanProjection(context);

        if (projection is null)
        {
            return directMatch;
        }

        var projectedMatch = MatchText(
            projection.Text,
            projection.TargetStart,
            selectionMode);

        if (projectedMatch is null)
        {
            return directMatch;
        }

        projectedMatch = MapToOriginalContext(projectedMatch, projection);

        if (directMatch is null)
        {
            return projectedMatch;
        }

        return projectedMatch.Text.EnumerateRunes().Count() >
               directMatch.Text.EnumerateRunes().Count()
            ? projectedMatch
            : directMatch;
    }

    private WordMatch? MatchEnglish(
        TextContext context,
        IReadOnlyList<RuneSpan> runes)
    {
        var tokens = GetLatinTokens(context.Text, runes);
        var targetToken = -1;
        for (var index = 0; index < tokens.Count; index++)
        {
            var token = tokens[index];
            if (context.CharacterStart >= token.Start &&
                context.CharacterStart < token.Start + token.Length)
            {
                targetToken = index;
                break;
            }
        }

        if (targetToken < 0)
        {
            return null;
        }

        var maximumWords = Math.Min(MaximumEnglishPhraseWords, tokens.Count);
        for (var wordCount = maximumWords; wordCount >= 1; wordCount--)
        {
            var firstStart = Math.Max(0, targetToken - wordCount + 1);
            var lastStart = Math.Min(targetToken, tokens.Count - wordCount);

            for (var start = firstStart; start <= lastStart; start++)
            {
                var end = start + wordCount - 1;
                if (!HasOnlyWhitespaceBetween(context.Text, tokens, start, end))
                {
                    continue;
                }

                var query = string.Join(
                    ' ',
                    tokens.Skip(start)
                        .Take(wordCount)
                        .Select(token => context.Text.Substring(token.Start, token.Length)));
                var candidates = _dictionary.FindByEnglishDefinition(query);
                if (candidates.Count == 0)
                {
                    continue;
                }

                var sections = new List<ReverseLookupSection>();
                var primaryCandidates = RankEnglishCandidates(
                    candidates,
                    query,
                    wordCount > 1
                        ? MaximumPhraseCandidates
                        : MaximumReverseLookupCandidates);
                sections.Add(new ReverseLookupSection(query, primaryCandidates));

                if (wordCount > 1)
                {
                    for (var componentIndex = start; componentIndex <= end; componentIndex++)
                    {
                        var token = tokens[componentIndex];
                        var component = context.Text.Substring(token.Start, token.Length);
                        var componentEntries = _dictionary.FindByEnglishDefinition(component);
                        if (componentEntries.Count > 0)
                        {
                            sections.Add(new ReverseLookupSection(
                                component,
                                RankEnglishCandidates(
                                    componentEntries,
                                    component,
                                    MaximumComponentCandidates)));
                        }
                    }
                }

                var utf16Start = tokens[start].Start;
                var lastToken = tokens[end];
                var utf16End = lastToken.Start + lastToken.Length;
                return new WordMatch(
                    context.Text.Substring(utf16Start, utf16End - utf16Start),
                    utf16Start,
                    utf16End - utf16Start,
                    primaryCandidates[0].Entries,
                    WordMatchKind.EnglishDefinition,
                    sections,
                    CreateComponents(
                        primaryCandidates[0].Simplified,
                        primaryCandidates[0].Traditional));
            }
        }

        return null;
    }

    private IReadOnlyList<ReverseLookupCandidate> RankEnglishCandidates(
        IReadOnlyList<DictionaryEntry> candidates,
        string query,
        int maximumCandidates)
    {
        var normalizedQuery = NormalizeEnglish(query);
        var ranked = candidates
            .Select((entry, index) => new { Entry = entry, Index = index })
            .GroupBy(
                candidate => (candidate.Entry.Simplified, candidate.Entry.Traditional))
            .Select(group =>
            {
                var first = group.First();
                var difficulty = _difficultyService?.Lookup(
                    first.Entry.Simplified,
                    first.Entry.Traditional);
                return new
                {
                    first.Entry,
                    first.Index,
                    DefinitionScore = group
                        .SelectMany(candidate => candidate.Entry.Definitions)
                        .Select(definition => ScoreEnglishDefinition(
                            definition,
                            normalizedQuery))
                        .DefaultIfEmpty(int.MaxValue)
                        .Min(),
                    FrequencyRank = difficulty?.FrequencyRank ?? int.MaxValue
                };
            })
            .ToArray();
        var primary = ranked
            .OrderBy(candidate => candidate.DefinitionScore)
            .ThenBy(candidate => candidate.FrequencyRank)
            .ThenBy(candidate => candidate.Index)
            .First();

        return new[] { primary }
            .Concat(ranked
                .Where(candidate =>
                    !string.Equals(
                        candidate.Entry.Simplified,
                        primary.Entry.Simplified,
                        StringComparison.Ordinal) ||
                    !string.Equals(
                        candidate.Entry.Traditional,
                        primary.Entry.Traditional,
                        StringComparison.Ordinal))
                .OrderBy(candidate => candidate.FrequencyRank)
                .ThenBy(candidate => candidate.DefinitionScore)
                .ThenBy(candidate => candidate.Index))
            .Take(maximumCandidates)
            .Select(candidate =>
            {
                var entries = _dictionary.Find(candidate.Entry.Simplified);
                return new ReverseLookupCandidate(
                    candidate.Entry.Simplified,
                    candidate.Entry.Traditional,
                    entries.Count > 0 ? entries : [candidate.Entry]);
            })
            .ToArray();
    }

    private static int ScoreEnglishDefinition(string definition, string query)
    {
        var normalized = NormalizeEnglish(definition);
        if (normalized == query)
        {
            return 0;
        }

        if (normalized == $"to {query}")
        {
            return 1;
        }

        return normalized.Contains(query, StringComparison.Ordinal) ? 2 : 3;
    }

    private static string NormalizeEnglish(string value)
    {
        return string.Join(
            ' ',
            value.Trim()
                .ToLowerInvariant()
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private IReadOnlyList<WordComponent>? CreateComponents(
        string simplified,
        string traditional)
    {
        var simplifiedRunes = simplified.EnumerateRunes().ToArray();
        var traditionalRunes = traditional.EnumerateRunes().ToArray();
        var maximumLength = Math.Max(simplifiedRunes.Length, traditionalRunes.Length);
        if (maximumLength <= 1)
        {
            return null;
        }

        var components = new List<WordComponent>();
        for (var index = 0; index < maximumLength; index++)
        {
            var simplifiedRune = index < simplifiedRunes.Length
                ? simplifiedRunes[index]
                : traditionalRunes[index];
            var traditionalRune = index < traditionalRunes.Length
                ? traditionalRunes[index]
                : simplifiedRune;
            if (!ChineseDetector.IsHan(simplifiedRune) &&
                !ChineseDetector.IsHan(traditionalRune))
            {
                continue;
            }

            var simplifiedCharacter = simplifiedRune.ToString();
            var traditionalCharacter = traditionalRune.ToString();
            var entries = _dictionary.Find(simplifiedCharacter);
            if (entries.Count == 0 &&
                !string.Equals(
                    simplifiedCharacter,
                    traditionalCharacter,
                    StringComparison.Ordinal))
            {
                entries = _dictionary.Find(traditionalCharacter);
            }

            components.Add(new WordComponent(
                simplifiedCharacter,
                traditionalCharacter,
                entries));
        }

        return components.Count > 1 ? components : null;
    }

    private WordMatch? MatchText(
        string text,
        int characterStart,
        LexicalSelectionMode selectionMode)
    {
        var runes = GetRuneSpans(text);
        var targetRune = FindTargetRune(runes, characterStart);

        if (targetRune < 0)
        {
            return null;
        }

        // Every mode stays inside the word that the sentence most probably has
        // here, so a match never joins characters of two neighbouring words.
        var (wordStart, wordEnd) = selectionMode == LexicalSelectionMode.CharacterOnly
            ? (targetRune, targetRune + 1)
            : _segmenter.FindWord(runes.Select(rune => rune.Value).ToArray(), targetRune);
        if (selectionMode == LexicalSelectionMode.StartingAtCharacter)
        {
            wordStart = targetRune;
        }

        for (var length = wordEnd - wordStart; length >= 1; length--)
        {
            var firstStart = selectionMode == LexicalSelectionMode.StartingAtCharacter
                ? targetRune
                : Math.Max(wordStart, targetRune - length + 1);
            var lastStart = selectionMode == LexicalSelectionMode.StartingAtCharacter
                ? targetRune
                : Math.Min(targetRune, wordEnd - length);

            for (var start = firstStart; start <= lastStart; start++)
            {
                var end = start + length - 1;
                var utf16Start = runes[start].Start;
                var utf16End = runes[end].Start + runes[end].Length;
                var candidate = text.Substring(utf16Start, utf16End - utf16Start);
                var entries = _dictionary.Find(candidate);

                if (entries.Count > 0)
                {
                    return new WordMatch(
                        candidate,
                        utf16Start,
                        utf16End - utf16Start,
                        entries,
                        Components: CreateComponents(
                            entries[0].Simplified,
                            entries[0].Traditional));
                }
            }
        }

        return null;
    }

    private static HanProjection? CreateHanProjection(TextContext context)
    {
        var hanRunes = new List<OriginalRune>();
        var originalIndex = 0;
        var targetHanIndex = -1;

        foreach (var rune in context.Text.EnumerateRunes())
        {
            var length = rune.Utf16SequenceLength;

            if (ChineseDetector.IsHan(rune))
            {
                if (context.CharacterStart >= originalIndex &&
                    context.CharacterStart < originalIndex + length)
                {
                    targetHanIndex = hanRunes.Count;
                }

                hanRunes.Add(new OriginalRune(rune, originalIndex, length));
            }

            originalIndex += length;
        }

        if (targetHanIndex < 0)
        {
            return null;
        }

        var first = targetHanIndex;
        var last = targetHanIndex;
        var removedAnnotation = false;

        while (first > 0 &&
               IsIgnorableAnnotation(
                   context.Text,
                   hanRunes[first - 1],
                   hanRunes[first],
                   out var removedOnLeft))
        {
            removedAnnotation |= removedOnLeft;
            first--;
        }

        while (last + 1 < hanRunes.Count &&
               IsIgnorableAnnotation(
                   context.Text,
                   hanRunes[last],
                   hanRunes[last + 1],
                   out var removedOnRight))
        {
            removedAnnotation |= removedOnRight;
            last++;
        }

        if (!removedAnnotation || first == last)
        {
            return null;
        }

        var projectedText = new StringBuilder();
        var projectedRunes = new List<ProjectionRune>();
        var targetStart = -1;
        var targetLength = 0;

        for (var index = first; index <= last; index++)
        {
            var originalRune = hanRunes[index];
            var projectedStart = projectedText.Length;
            projectedText.Append(originalRune.Value.ToString());
            projectedRunes.Add(new ProjectionRune(
                projectedStart,
                originalRune.Length,
                originalRune.Start,
                originalRune.Length));

            if (index == targetHanIndex)
            {
                targetStart = projectedStart;
                targetLength = originalRune.Length;
            }
        }

        return new HanProjection(
            projectedText.ToString(),
            targetStart,
            targetLength,
            projectedRunes);
    }

    private static bool IsIgnorableAnnotation(
        string text,
        OriginalRune left,
        OriginalRune right,
        out bool removedAnnotation)
    {
        var gapStart = left.Start + left.Length;
        var gapLength = right.Start - gapStart;
        removedAnnotation = gapLength > 0;

        if (gapLength == 0)
        {
            return true;
        }

        if (gapLength > MaximumAnnotationGapLength)
        {
            return false;
        }

        foreach (var rune in text.AsSpan(gapStart, gapLength).EnumerateRunes())
        {
            if (!IsPinyinAnnotationRune(rune))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsPinyinAnnotationRune(Rune rune)
    {
        if (Rune.IsWhiteSpace(rune))
        {
            return true;
        }

        var value = rune.Value;

        if (value is >= '0' and <= '5' ||
            value is ':' or '\'' or 0x2019 or 0x00B7)
        {
            return true;
        }

        var category = Rune.GetUnicodeCategory(rune);
        if (value is >= 0x0300 and <= 0x036F &&
            category == UnicodeCategory.NonSpacingMark)
        {
            return true;
        }

        return value <= 0x024F &&
               (category is UnicodeCategory.UppercaseLetter
                   or UnicodeCategory.LowercaseLetter
                   or UnicodeCategory.TitlecaseLetter
                   or UnicodeCategory.ModifierLetter
                   or UnicodeCategory.NonSpacingMark);
    }

    private static WordMatch MapToOriginalContext(
        WordMatch match,
        HanProjection projection)
    {
        var projectedEnd = match.Start + match.Length;
        var matchingRunes = projection.Runes
            .Where(rune => rune.ProjectedStart >= match.Start &&
                           rune.ProjectedStart < projectedEnd)
            .ToArray();

        if (matchingRunes.Length == 0)
        {
            return match;
        }

        var originalStart = matchingRunes[0].OriginalStart;
        var lastRune = matchingRunes[^1];
        var originalEnd = lastRune.OriginalStart + lastRune.OriginalLength;
        return match with
        {
            Start = originalStart,
            Length = originalEnd - originalStart
        };
    }

    private static List<RuneSpan> GetRuneSpans(string text)
    {
        var spans = new List<RuneSpan>();
        var utf16Index = 0;

        foreach (var rune in text.EnumerateRunes())
        {
            spans.Add(new RuneSpan(rune, utf16Index, rune.Utf16SequenceLength));
            utf16Index += rune.Utf16SequenceLength;
        }

        return spans;
    }

    private static int FindTargetRune(IReadOnlyList<RuneSpan> runes, int characterStart)
    {
        for (var index = 0; index < runes.Count; index++)
        {
            var rune = runes[index];

            if (characterStart >= rune.Start && characterStart < rune.Start + rune.Length)
            {
                return index;
            }
        }

        return -1;
    }

    private static List<TokenSpan> GetLatinTokens(
        string text,
        IReadOnlyList<RuneSpan> runes)
    {
        var tokens = new List<TokenSpan>();
        var index = 0;

        while (index < runes.Count)
        {
            if (!IsLatinWordRune(runes[index].Value))
            {
                index++;
                continue;
            }

            var startIndex = index;
            index++;
            while (index < runes.Count)
            {
                if (IsLatinWordRune(runes[index].Value))
                {
                    index++;
                    continue;
                }

                if (IsWordConnector(runes[index].Value) &&
                    index + 1 < runes.Count &&
                    IsLatinWordRune(runes[index + 1].Value))
                {
                    index += 2;
                    continue;
                }

                break;
            }

            var start = runes[startIndex].Start;
            var last = runes[index - 1];
            tokens.Add(new TokenSpan(start, last.Start + last.Length - start));
        }

        return tokens;
    }

    private static bool HasOnlyWhitespaceBetween(
        string text,
        IReadOnlyList<TokenSpan> tokens,
        int first,
        int last)
    {
        for (var index = first; index < last; index++)
        {
            var gapStart = tokens[index].Start + tokens[index].Length;
            var gapLength = tokens[index + 1].Start - gapStart;
            if (gapLength <= 0)
            {
                return false;
            }

            foreach (var rune in text.AsSpan(gapStart, gapLength).EnumerateRunes())
            {
                if (!Rune.IsWhiteSpace(rune))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool IsLatinWordRune(Rune rune)
    {
        if (rune.Value > 0x024F)
        {
            return false;
        }

        return Rune.GetUnicodeCategory(rune) is
            UnicodeCategory.UppercaseLetter or
            UnicodeCategory.LowercaseLetter or
            UnicodeCategory.TitlecaseLetter or
            UnicodeCategory.ModifierLetter or
            UnicodeCategory.NonSpacingMark;
    }

    private static bool IsWordConnector(Rune rune)
    {
        return rune.Value is '\'' or 0x2019 or '-';
    }

    private readonly record struct RuneSpan(Rune Value, int Start, int Length);

    private readonly record struct TokenSpan(int Start, int Length);

    private readonly record struct OriginalRune(Rune Value, int Start, int Length);

    private readonly record struct ProjectionRune(
        int ProjectedStart,
        int ProjectedLength,
        int OriginalStart,
        int OriginalLength);

    private sealed record HanProjection(
        string Text,
        int TargetStart,
        int TargetLength,
        IReadOnlyList<ProjectionRune> Runes);
}
