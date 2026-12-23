using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using ChineseView.Language;
using ChineseView.Models;
using ChineseView.Platform;
using ChineseView.Utilities;

namespace ChineseView.Services;

public sealed class TextExtractionService
{
    private const int ContextCharactersPerSide = 48;
    private const int MaximumVisualContextUnits = 128;
    private const int MaximumTreeDepth = 20;
    private const double CursorTolerancePixels = 3;
    private const int MaximumAttempts = 3;
    // What browsers and documents say where there is an image.
    private const char EmbeddedObject = '\uFFFC';

    public HoverResult ExtractAt(ScreenPoint position)
    {
        HoverResult? bestResult = null;
        Exception? lastException = null;

        for (var attempt = 0; attempt < MaximumAttempts; attempt++)
        {
            try
            {
                var result = ExtractOnce(position);
                bestResult = ChooseBetterResult(bestResult, result);

                if (result.Character is not null)
                {
                    return result;
                }
            }
            catch (Exception exception) when (IsAutomationFailure(exception))
            {
                lastException = exception;
            }

            if (attempt < MaximumAttempts - 1)
            {
                Thread.Sleep(35 * (attempt + 1));
            }
        }

        if (bestResult is not null)
        {
            return bestResult;
        }

        throw new InvalidOperationException(
            UiText.Get("error.text.element"),
            lastException);
    }

    private static HoverResult ExtractOnce(ScreenPoint position)
    {
        var point = new Point(position.X, position.Y);
        HoverResult? bestResult = null;
        var hitElement = TryGetElementFromPoint(point);

        if (hitElement is not null)
        {
            bestResult = ExtractFromElement(hitElement, point, position);

            if (HasSurroundingContext(bestResult))
            {
                return bestResult;
            }
        }

        foreach (var nativeElement in GetNativeFallbackElements(position))
        {
            var fallbackResult = ExtractFromElement(nativeElement, point, position);
            bestResult = ChooseBetterResult(bestResult, fallbackResult);

            if (HasSurroundingContext(fallbackResult))
            {
                return fallbackResult;
            }
        }

        return bestResult ?? new HoverResult(
            position,
            "desconocida",
            "desconocido",
            string.Empty,
            null,
            null,
            false,
            null);
    }

    private static HoverResult ExtractFromElement(
        AutomationElement hitElement,
        Point point,
        ScreenPoint position)
    {
        var textElement = FindTextProvider(
            hitElement, point, out var textContext, out var character, out var bounds, out var sentence) ?? hitElement;
        string? context = textContext?.Text;

        var application = GetApplicationName(textElement);
        var elementType = ReadSafely(
            () => textElement.Current.LocalizedControlType,
            "desconocido");
        var elementName = ReadSafely(() => textElement.Current.Name, string.Empty);

        if (string.IsNullOrWhiteSpace(context))
        {
            context = ReadValueFallback(hitElement);
        }

        if (string.IsNullOrWhiteSpace(context))
        {
            context = ReadSafely(() => hitElement.Current.Name, string.Empty);
        }

        context = Normalize(context);
        character = FirstRune(Normalize(character));

        return new HoverResult(
            position,
            application,
            elementType,
            elementName,
            context,
            character,
            ChineseDetector.ContainsHan(character),
            textContext,
            CharacterBounds: bounds,
            Sentence: sentence);
    }

    private static AutomationElement? TryGetElementFromPoint(Point point)
    {
        try
        {
            return AutomationElement.FromPoint(point);
        }
        catch (Exception exception) when (IsAutomationFailure(exception))
        {
            return null;
        }
    }

    private static IReadOnlyList<AutomationElement> GetNativeFallbackElements(
        ScreenPoint position)
    {
        var elements = new List<AutomationElement>();
        var handles = new HashSet<IntPtr>();
        var nativePoint = new NativeMethods.NativePoint(position.X, position.Y);
        var windowAtPoint = NativeMethods.WindowFromPoint(nativePoint);

        AddElementFromHandle(windowAtPoint, handles, elements);

        if (windowAtPoint != IntPtr.Zero)
        {
            var rootWindow = NativeMethods.GetAncestor(windowAtPoint, NativeMethods.RootWindow);
            AddElementFromHandle(rootWindow, handles, elements);
        }

        return elements;
    }

    private static void AddElementFromHandle(
        IntPtr windowHandle,
        ISet<IntPtr> handles,
        ICollection<AutomationElement> elements)
    {
        if (windowHandle == IntPtr.Zero || !handles.Add(windowHandle))
        {
            return;
        }

        NativeMethods.GetWindowThreadProcessId(windowHandle, out var processId);

        if (processId == (uint)Environment.ProcessId)
        {
            return;
        }

        try
        {
            elements.Add(AutomationElement.FromHandle(windowHandle));
        }
        catch (Exception exception) when (IsAutomationFailure(exception))
        {
            // The native window may disappear between hit-testing and UI Automation.
        }
    }

    private static HoverResult ChooseBetterResult(
        HoverResult? current,
        HoverResult candidate)
    {
        if (current is null)
        {
            return candidate;
        }

        return GetResultScore(candidate) > GetResultScore(current)
            ? candidate
            : current;
    }

    private static int GetResultScore(HoverResult result)
    {
        var score = 0;

        if (result.Character is not null)
        {
            score += 100;
        }

        if (!string.IsNullOrWhiteSpace(result.Context))
        {
            score += 20;
        }

        if (result.TextContext is not null)
        {
            score += Math.Min(result.TextContext.Text.Length, 40);
        }

        if (!IsSystemSurface(result.Application))
        {
            score += 10;
        }

        if (!string.IsNullOrWhiteSpace(result.ElementName))
        {
            score += 2;
        }

        return score;
    }

    private static bool HasSurroundingContext(HoverResult result)
    {
        return result.Character is not null &&
               result.TextContext is not null &&
               result.TextContext.Text.Length > result.TextContext.CharacterLength;
    }

    private static bool IsSystemSurface(string application)
    {
        return application.Equals("csrss", StringComparison.OrdinalIgnoreCase)
            || application.Equals("dwm", StringComparison.OrdinalIgnoreCase)
            || application.Equals("winlogon", StringComparison.OrdinalIgnoreCase)
            || application.Equals("desconocida", StringComparison.OrdinalIgnoreCase);
    }

    private static AutomationElement? FindTextProvider(
        AutomationElement hitElement,
        Point point,
        out TextContext? textContext,
        out string? character,
        out IReadOnlyList<CharacterBounds>? bounds,
        out string? sentence)
    {
        textContext = null;
        character = null;
        bounds = null;
        sentence = null;

        var deepestElement = FindDeepestElementAtPoint(hitElement, point);
        var current = deepestElement;
        AutomationElement? bestElement = null;
        TextContext? bestContext = null;
        string? bestCharacter = null;
        IReadOnlyList<CharacterBounds>? bestBounds = null;
        string? bestSentence = null;

        for (var depth = 0; current is not null && depth < MaximumTreeDepth; depth++)
        {
            if (TryReadTextAtPoint(
                    current,
                    point,
                    out var candidateContext,
                    out var candidateCharacter,
                    out var candidateBounds,
                    out var candidateSentence) &&
                candidateContext is not null &&
                IsBetterTextContext(candidateContext, bestContext))
            {
                bestElement = current;
                bestContext = candidateContext;
                bestCharacter = candidateCharacter;
                bestBounds = candidateBounds;
                bestSentence = candidateSentence;
            }

            current = GetParent(current);
        }

        textContext = bestContext;
        character = bestCharacter;
        bounds = bestBounds;
        sentence = bestSentence;
        return bestElement;
    }

    private static bool IsBetterTextContext(
        TextContext candidate,
        TextContext? current)
    {
        if (current is null)
        {
            return true;
        }

        var candidateSurroundingLength = candidate.Text.Length - candidate.CharacterLength;
        var currentSurroundingLength = current.Text.Length - current.CharacterLength;

        return candidateSurroundingLength > currentSurroundingLength;
    }

    private static AutomationElement FindDeepestElementAtPoint(
        AutomationElement startingElement,
        Point point)
    {
        var current = startingElement;

        for (var depth = 0; depth < MaximumTreeDepth; depth++)
        {
            var child = FindSmallestChildAtPoint(current, point);

            if (child is null)
            {
                break;
            }

            current = child;
        }

        return current;
    }

    private static AutomationElement? FindSmallestChildAtPoint(
        AutomationElement parent,
        Point point)
    {
        try
        {
            var walker = TreeWalker.RawViewWalker;
            var child = walker.GetFirstChild(parent);
            AutomationElement? bestMatch = null;
            var smallestArea = double.PositiveInfinity;

            while (child is not null)
            {
                var rectangle = ReadSafely(
                    () => child.Current.BoundingRectangle,
                    Rect.Empty);

                if (!rectangle.IsEmpty && rectangle.Contains(point))
                {
                    var area = rectangle.Width * rectangle.Height;

                    if (area < smallestArea)
                    {
                        bestMatch = child;
                        smallestArea = area;
                    }
                }

                child = walker.GetNextSibling(child);
            }

            return bestMatch;
        }
        catch (Exception exception) when (IsAutomationFailure(exception))
        {
            return null;
        }
    }

    private static AutomationElement? GetParent(AutomationElement element)
    {
        try
        {
            return TreeWalker.RawViewWalker.GetParent(element);
        }
        catch (Exception exception) when (IsAutomationFailure(exception))
        {
            return null;
        }
    }

    private static bool TryReadTextAtPoint(
        AutomationElement element,
        Point point,
        out TextContext? textContext,
        out string? character,
        out IReadOnlyList<CharacterBounds>? bounds,
        out string? sentence)
    {
        textContext = null;
        character = null;
        bounds = null;
        sentence = null;

        try
        {
            if (!element.TryGetCurrentPattern(TextPattern.Pattern, out var patternObject) ||
                patternObject is not TextPattern textPattern)
            {
                return false;
            }

            var cursorRange = textPattern.RangeFromPoint(point);

            if (!TryGetCharacterRange(cursorRange, point, out var characterRange, out character) ||
                string.IsNullOrEmpty(character))
            {
                return false;
            }

            textContext = ReadContext(characterRange, character, point, out bounds);
            if (ChineseDetector.ContainsHan(character)) sentence = ReadSentence(characterRange, character);

            return !string.IsNullOrWhiteSpace(character);
        }
        catch (Exception exception) when (IsAutomationFailure(exception))
        {
            return false;
        }
    }

    /// <summary>The context above ends with its visual line. A sentence can go on in the next ones.</summary>
    private static string? ReadSentence(TextPatternRange characterRange, string character)
    {
        try
        {
            var before = characterRange.Clone();
            before.MoveEndpointByRange(
                TextPatternRangeEndpoint.End, characterRange, TextPatternRangeEndpoint.Start);
            var after = before.Clone();
            before.MoveEndpointByUnit(
                TextPatternRangeEndpoint.Start, TextUnit.Character, -SentenceFinder.CharactersPerSide);
            after.MoveEndpointByUnit(
                TextPatternRangeEndpoint.End, TextUnit.Character, SentenceFinder.CharactersPerSide);
            var prefix = before.GetText(-1) ?? string.Empty;
            var text = prefix + after.GetText(-1);
            return MatchesAt(text, character, prefix.Length)
                ? SentenceFinder.Find(text, prefix.Length, character.Length)
                : null;
        }
        catch (Exception exception) when (IsAutomationFailure(exception))
        {
            return null;
        }
    }

    private static TextContext ReadContext(
        TextPatternRange characterRange,
        string character,
        Point point,
        out IReadOnlyList<CharacterBounds>? bounds)
    {
        var contextRange = characterRange.Clone();
        contextRange.MoveEndpointByUnit(
            TextPatternRangeEndpoint.Start,
            TextUnit.Character,
            -ContextCharactersPerSide);
        contextRange.MoveEndpointByUnit(
            TextPatternRangeEndpoint.End,
            TextUnit.Character,
            ContextCharactersPerSide);

        var visualLineContext = TryReadVisualLineContext(
            contextRange,
            characterRange,
            character,
            point,
            out bounds);

        if (visualLineContext is not null &&
            visualLineContext.Text.Length > visualLineContext.CharacterLength)
        {
            return visualLineContext;
        }

        // These offsets are not tied to a visual line, so there is nothing to highlight.
        bounds = null;
        var prefixRange = contextRange.Clone();
        prefixRange.MoveEndpointByRange(
            TextPatternRangeEndpoint.End,
            characterRange,
            TextPatternRangeEndpoint.Start);

        var contextText = NormalizePreservingOffsets(contextRange.GetText(-1));
        var prefixText = NormalizePreservingOffsets(prefixRange.GetText(-1));
        var characterStart = Math.Min(prefixText.Length, contextText.Length);

        if (!MatchesAt(contextText, character, characterStart))
        {
            characterStart = FindCharacterNear(contextText, character, characterStart);
        }

        if (characterStart < 0)
        {
            return new TextContext(character, 0, character.Length);
        }

        return new TextContext(
            contextText,
            characterStart,
            Math.Min(character.Length, contextText.Length - characterStart));
    }

    private static TextContext? TryReadVisualLineContext(
        TextPatternRange contextRange,
        TextPatternRange characterRange,
        string character,
        Point point,
        out IReadOnlyList<CharacterBounds>? bounds)
    {
        bounds = null;
        var targetRectangle = FindTargetRectangle(characterRange, point);

        if (targetRectangle.IsEmpty)
        {
            return null;
        }

        var cursorRange = contextRange.Clone();
        cursorRange.MoveEndpointByRange(
            TextPatternRangeEndpoint.End,
            cursorRange,
            TextPatternRangeEndpoint.Start);

        var text = new StringBuilder();
        var units = new List<CharacterBounds>();
        var characterStart = -1;

        for (var unitIndex = 0;
             unitIndex < MaximumVisualContextUnits &&
             cursorRange.CompareEndpoints(
                 TextPatternRangeEndpoint.Start,
                 contextRange,
                 TextPatternRangeEndpoint.End) < 0;
             unitIndex++)
        {
            var unitRange = cursorRange.Clone();
            var movedEndpoint = unitRange.MoveEndpointByUnit(
                TextPatternRangeEndpoint.End,
                TextUnit.Character,
                1);

            if (movedEndpoint == 0)
            {
                break;
            }

            if (unitRange.CompareEndpoints(
                    TextPatternRangeEndpoint.End,
                    contextRange,
                    TextPatternRangeEndpoint.End) > 0)
            {
                unitRange.MoveEndpointByRange(
                    TextPatternRangeEndpoint.End,
                    contextRange,
                    TextPatternRangeEndpoint.End);
            }

            var isTargetCharacter = unitRange.CompareEndpoints(
                TextPatternRangeEndpoint.Start,
                characterRange,
                TextPatternRangeEndpoint.Start) == 0;

            var rectangle = isTargetCharacter
                ? targetRectangle
                : FindRectangleOnLine(unitRange, targetRectangle);
            if (!rectangle.IsEmpty)
            {
                var unitText = NormalizePreservingOffsets(unitRange.GetText(-1));
                // Where a line wraps, browsers give the first character two positions: the end
                // of the line above and its own. The range can start at any of them.
                if (isTargetCharacter ||
                    characterStart < 0 && rectangle.Contains(point) && unitText == character)
                {
                    characterStart = text.Length;
                }

                units.Add(new CharacterBounds(text.Length, unitText.Length, new OcrBounds(
                    (float)rectangle.X, (float)rectangle.Y,
                    (float)rectangle.Width, (float)rectangle.Height)));
                text.Append(unitText);
            }

            // Moving an empty range by one character selects it in some applications,
            // so the next unit starts exactly where this one ends.
            cursorRange.MoveEndpointByRange(
                TextPatternRangeEndpoint.Start, unitRange, TextPatternRangeEndpoint.End);
            cursorRange.MoveEndpointByRange(
                TextPatternRangeEndpoint.End, unitRange, TextPatternRangeEndpoint.End);
        }

        var visualText = text.ToString();

        if (!MatchesAt(visualText, character, characterStart))
        {
            return null;
        }

        bounds = units;
        return new TextContext(
            visualText,
            characterStart,
            Math.Min(character.Length, visualText.Length - characterStart));
    }

    private static Rect FindTargetRectangle(
        TextPatternRange characterRange,
        Point point)
    {
        var rectangles = characterRange.GetBoundingRectangles();

        foreach (var rectangle in rectangles)
        {
            if (!rectangle.IsEmpty && rectangle.Contains(point))
            {
                return rectangle;
            }
        }

        return rectangles
            .Where(rectangle => !rectangle.IsEmpty)
            .OrderByDescending(rectangle => rectangle.Width * rectangle.Height)
            .DefaultIfEmpty(Rect.Empty)
            .First();
    }

    private static Rect FindRectangleOnLine(
        TextPatternRange range,
        Rect targetRectangle)
    {
        foreach (var rectangle in range.GetBoundingRectangles())
        {
            if (rectangle.IsEmpty)
            {
                continue;
            }

            var overlap = Math.Min(rectangle.Bottom, targetRectangle.Bottom) -
                          Math.Max(rectangle.Top, targetRectangle.Top);
            var minimumHeight = Math.Min(rectangle.Height, targetRectangle.Height);

            if (overlap >= Math.Max(1d, minimumHeight * 0.35d))
            {
                return rectangle;
            }
        }

        return Rect.Empty;
    }

    private static bool MatchesAt(string text, string character, int index)
    {
        return index >= 0 &&
               index + character.Length <= text.Length &&
               text.AsSpan(index, character.Length).SequenceEqual(character.AsSpan());
    }

    private static int FindCharacterNear(
        string text,
        string character,
        int preferredIndex)
    {
        var searchStart = Math.Max(0, preferredIndex - 2);
        var searchEnd = Math.Min(text.Length, preferredIndex + character.Length + 2);
        var searchLength = Math.Max(0, searchEnd - searchStart);

        return searchLength == 0
            ? -1
            : text.IndexOf(
                character,
                searchStart,
                searchLength,
                StringComparison.Ordinal);
    }

    private static bool TryGetCharacterRange(
        TextPatternRange cursorRange,
        Point point,
        out TextPatternRange characterRange,
        out string? character)
    {
        if (TryCreateCharacterCandidate(
                cursorRange,
                TextPatternRangeEndpoint.End,
                1,
                point,
                out characterRange,
                out character))
        {
            return true;
        }

        return TryCreateCharacterCandidate(
            cursorRange,
            TextPatternRangeEndpoint.Start,
            -1,
            point,
            out characterRange,
            out character);
    }

    private static bool TryCreateCharacterCandidate(
        TextPatternRange cursorRange,
        TextPatternRangeEndpoint endpoint,
        int characterCount,
        Point point,
        out TextPatternRange candidateRange,
        out string? character)
    {
        candidateRange = cursorRange.Clone();
        candidateRange.MoveEndpointByUnit(endpoint, TextUnit.Character, characterCount);
        character = FirstRune(Normalize(candidateRange.GetText(2)));

        if (string.IsNullOrEmpty(character))
        {
            return false;
        }

        return IsPointInsideRange(candidateRange, point);
    }

    private static bool IsPointInsideRange(TextPatternRange range, Point point)
    {
        var rectangles = range.GetBoundingRectangles();

        foreach (var rangeRectangle in rectangles)
        {
            var rectangle = rangeRectangle;

            if (rectangle.IsEmpty)
            {
                continue;
            }

            rectangle.Inflate(CursorTolerancePixels, CursorTolerancePixels);

            if (rectangle.Contains(point))
            {
                return true;
            }
        }

        return false;
    }

    private static string? ReadValueFallback(AutomationElement element)
    {
        try
        {
            if (!element.TryGetCurrentPattern(ValuePattern.Pattern, out var valueObject) ||
                valueObject is not ValuePattern valuePattern)
            {
                return null;
            }

            var value = ReadSafely(() => valuePattern.Current.Value, string.Empty);
            return value.Length <= 80 ? value : value[..80];
        }
        catch (Exception exception) when (IsAutomationFailure(exception))
        {
            return null;
        }
    }

    private static string GetApplicationName(AutomationElement element)
    {
        var processId = ReadSafely(() => element.Current.ProcessId, 0);

        if (processId <= 0)
        {
            return "desconocida";
        }

        try
        {
            using var process = Process.GetProcessById(processId);
            return process.ProcessName;
        }
        catch
        {
            return $"PID {processId}";
        }
    }

    private static T ReadSafely<T>(Func<T> read, T fallback)
    {
        try
        {
            return read();
        }
        catch (Exception exception) when (IsAutomationFailure(exception))
        {
            return fallback;
        }
    }

    private static bool IsAutomationFailure(Exception exception)
    {
        return exception is ElementNotAvailableException
            or InvalidOperationException
            or UnauthorizedAccessException
            or COMException;
    }

    private static string? FirstRune(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        foreach (var rune in text.EnumerateRunes())
        {
            return TextCharacterValidator.IsUsable(rune)
                ? rune.ToString()
                : null;
        }

        return null;
    }

    private static string? Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        return text
            .Replace('\r', ' ')
            .Replace('\n', ' ')
            .Replace(EmbeddedObject, ' ')
            .Trim();
    }

    private static string NormalizePreservingOffsets(string? text)
    {
        return (text ?? string.Empty)
            .Replace('\r', ' ')
            .Replace('\n', ' ')
            .Replace(EmbeddedObject, ' ');
    }
}
