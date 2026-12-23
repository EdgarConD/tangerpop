using System.Globalization;
using System.Text;
using ChineseView.Models;
using ChineseView.Utilities;

namespace ChineseView.Services;

/// <summary>
/// Immutable, screen-coordinate selection map for one OCR snapshot. Horizontal text
/// is read row by row, left to right; an entirely vertical page is read in columns
/// from right to left. Mixed layouts use top-to-bottom groups. This is not a document
/// layout parser: adjacent newspaper columns may share a row. The OCR quadrilateral
/// is preserved so rotated text can be hit-tested and highlighted without using its
/// much larger axis-aligned bounding box.
/// </summary>
public sealed class OcrSelectionModel
{
    private const int HitGridCellSize = 96;
    private readonly RegionData[] _regions;
    private readonly IReadOnlyDictionary<long, RegionData[]> _hitGrid;
    private readonly CaptureBounds _screenBounds;

    public OcrSelectionModel(OcrRecognitionResult recognition, CaptureBounds screenBounds)
    {
        ArgumentNullException.ThrowIfNull(recognition);
        _screenBounds = screenBounds;
        if (recognition.IsCanceled || recognition.ImageWidth <= 0 || recognition.ImageHeight <= 0 ||
            screenBounds.Width <= 0 || screenBounds.Height <= 0)
        {
            _regions = [];
            _hitGrid = new Dictionary<long, RegionData[]>();
            Regions = Array.Empty<OcrSelectionRegion>();
            Highlights = Array.Empty<OcrSelectionHighlight>();
            return;
        }

        var candidates = recognition.Regions
            .Select((region, index) => CreateCandidate(region, index, recognition, screenBounds))
            .OfType<Candidate>()
            .ToArray();
        var lines = ArrangeLines(candidates);
        var regions = new List<RegionData>();
        for (var lineIndex = 0; lineIndex < lines.Count; lineIndex++)
        {
            var line = lines[lineIndex];
            var ordered = line.Candidates
                .OrderBy(candidate => line.Anchor.IsVertical ? candidate.ImageBounds.Y : candidate.ImageBounds.X)
                .ThenBy(candidate => candidate.OriginalIndex);
            foreach (var candidate in ordered)
            {
                var region = new OcrSelectionRegion(
                    regions.Count, candidate.Text, candidate.ScreenBounds, candidate.IsVertical)
                {
                    ScreenPolygon = Array.AsReadOnly(candidate.ScreenPolygon),
                    CharacterBoundaries = recognition.Regions[candidate.OriginalIndex].CharacterBoundaries
                };
                var characters = GetTextSpans(candidate.Text);
                regions.Add(new RegionData(
                    region,
                    lineIndex,
                    characters,
                    GetHighlightSpans(candidate.Text, characters),
                    PolygonArea(candidate.ScreenPolygon)));
            }
        }

        _regions = regions.ToArray();
        _hitGrid = BuildHitGrid(_regions);
        // RegionIndex is a stable, contiguous index into this immutable snapshot.
        Regions = Array.AsReadOnly(_regions.Select(region => region.Region).ToArray());
        Highlights = Array.AsReadOnly(_regions
            .SelectMany(region => region.HighlightSpans.Select(span => CreateHighlight(region, span)))
            .ToArray());
    }

    public IReadOnlyList<OcrSelectionRegion> Regions { get; }
    public IReadOnlyList<OcrSelectionHighlight> Highlights { get; }

    public IReadOnlyList<OcrPoint> GetTextSpanPolygon(
        int regionIndex,
        int textStart,
        int textLength)
    {
        if (regionIndex < 0 || regionIndex >= _regions.Length ||
            textStart < 0 || textLength <= 0)
            return Array.Empty<OcrPoint>();
        var region = _regions[regionIndex];
        // Subtraction avoids overflowing textStart + textLength for malformed
        // callers while accepting a span that ends exactly at Text.Length.
        if (textStart >= region.Region.Text.Length ||
            textLength > region.Region.Text.Length - textStart)
        {
            return Array.Empty<OcrPoint>();
        }
        var textEnd = textStart + textLength;
        var first = Array.FindIndex(region.Characters,
            character => character.Start + character.Length > textStart);
        var last = Array.FindLastIndex(region.Characters,
            character => character.Start < textEnd);
        return first >= 0 && last >= first
            ? Array.AsReadOnly(GetSpanPolygon(region, first, last))
            : Array.Empty<OcrPoint>();
    }

    /// <summary>
    /// Returns only a character whose box contains the point; never snaps to a nearby
    /// region or character. Edges are half-open so shared boundaries are unambiguous.
    /// </summary>
    public OcrSelectionHit? HitTest(ScreenPoint position)
    {
        if (position.X < (double)_screenBounds.X || position.Y < (double)_screenBounds.Y ||
            position.X >= (double)_screenBounds.X + _screenBounds.Width ||
            position.Y >= (double)_screenBounds.Y + _screenBounds.Height)
            return null;

        RegionData? target = null;
        var targetCharacterIndex = -1;
        var bestContentPriority = int.MaxValue;
        var smallestArea = double.PositiveInfinity;
        if (!_hitGrid.TryGetValue(GetGridKeyForScreenPoint(position.X, position.Y), out var hitCandidates))
            return null;

        foreach (var candidate in hitCandidates)
        {
            var bounds = candidate.Region.ScreenBounds;
            if (!Contains(bounds, position) ||
                !TryGetLongitudinalRatio(candidate.ScreenQuad, position, out var ratio)) continue;
            var characterIndex = OcrCharacterLayout.FindIndex(candidate.Boundaries, ratio);
            var candidateCharacter = candidate.Characters[characterIndex];
            if (!candidateCharacter.IsUsable) continue;

            // OCR can produce overlapping boxes for hanzi, pinyin and UI
            // decoration. Prefer actual Han text, then ordinary words, then
            // punctuation; area only breaks ties inside the same content type.
            var contentPriority = candidateCharacter.ContentPriority;
            var area = candidate.PolygonArea;
            if (contentPriority < bestContentPriority ||
                (contentPriority == bestContentPriority && area < smallestArea))
            {
                target = candidate;
                targetCharacterIndex = characterIndex;
                bestContentPriority = contentPriority;
                smallestArea = area;
            }
        }

        if (target is null) return null;
        var character = target.Characters[targetCharacterIndex];
        var value = target.Region.Text.Substring(character.Start, character.Length);

        var characterPolygon = GetSpanPolygon(
            target, targetCharacterIndex, targetCharacterIndex);
        return new OcrSelectionHit(
            target.Region.RegionIndex, character.Start, character.Length,
            GetPolygonBounds(characterPolygon))
        {
            CharacterPolygon = Array.AsReadOnly(characterPolygon)
        };
    }

    public string GetSelectedText(OcrSelectionHit start, OcrSelectionHit end)
    {
        var slices = GetSelection(start, end);
        var text = new StringBuilder();
        RegionData? previous = null;
        foreach (var slice in slices)
        {
            if (previous is not null)
            {
                text.Append(previous.LineIndex == slice.Region.LineIndex
                    ? ChooseSeparator(previous.Region, slice.Region.Region)
                    : Environment.NewLine);
            }

            var first = slice.Region.Characters[slice.First];
            var last = slice.Region.Characters[slice.Last];
            text.Append(slice.Region.Region.Text, first.Start, last.Start + last.Length - first.Start);
            previous = slice.Region;
        }
        return text.ToString();
    }

    public IReadOnlyList<IReadOnlyList<OcrPoint>> GetSelectionHighlightPolygons(
        OcrSelectionHit start, OcrSelectionHit end)
    {
        var polygons = new List<IReadOnlyList<OcrPoint>>();
        foreach (var slice in GetSelection(start, end))
        {
            foreach (var highlight in slice.Region.HighlightSpans)
            {
                var first = Math.Max(slice.First, highlight.First);
                var last = Math.Min(slice.Last, highlight.Last);
                if (first <= last) polygons.Add(GetSpanPolygon(slice.Region, first, last));
            }
        }
        return polygons;
    }

    private IReadOnlyList<SelectionSlice> GetSelection(OcrSelectionHit start, OcrSelectionHit end)
    {
        if (!TryResolve(start, out var startCharacter) || !TryResolve(end, out var endCharacter))
            return Array.Empty<SelectionSlice>();
        if (start.RegionIndex > end.RegionIndex ||
            (start.RegionIndex == end.RegionIndex && startCharacter > endCharacter))
        {
            (start, end) = (end, start);
            (startCharacter, endCharacter) = (endCharacter, startCharacter);
        }

        var slices = new List<SelectionSlice>();
        for (var index = start.RegionIndex; index <= end.RegionIndex; index++)
        {
            var region = _regions[index];
            slices.Add(new SelectionSlice(region,
                index == start.RegionIndex ? startCharacter : 0,
                index == end.RegionIndex ? endCharacter : region.Characters.Length - 1));
        }
        return slices;
    }

    private bool TryResolve(OcrSelectionHit? hit, out int characterIndex)
    {
        characterIndex = -1;
        if (hit is null || hit.RegionIndex < 0 || hit.RegionIndex >= _regions.Length) return false;
        var characters = _regions[hit.RegionIndex].Characters;
        for (var index = 0; index < characters.Length; index++)
        {
            if (characters[index].Start == hit.CharacterStart &&
                characters[index].Length == hit.CharacterLength)
            {
                characterIndex = index;
                return true;
            }
        }
        return false;
    }

    private static OcrSelectionHighlight CreateHighlight(RegionData region, HighlightSpan span)
    {
        var first = region.Characters[span.First];
        var last = region.Characters[span.Last];
        var length = last.Start + last.Length - first.Start;
        var polygon = GetSpanPolygon(region, span.First, span.Last);
        return new OcrSelectionHighlight(
            region.Region.RegionIndex,
            region.Region.Text.Substring(first.Start, length),
            first.Start,
            length,
            GetPolygonBounds(polygon))
        {
            ScreenPolygon = Array.AsReadOnly(polygon)
        };
    }

    private static HighlightSpan[] GetHighlightSpans(string text, TextSpan[] characters)
    {
        var result = new List<HighlightSpan>();
        var index = 0;
        while (index < characters.Length)
        {
            var kind = ClassifyHighlight(text, characters[index]);
            if (kind == HighlightKind.Space)
            {
                index++;
                continue;
            }

            var first = index++;
            if (kind == HighlightKind.Word)
            {
                while (index < characters.Length)
                {
                    var next = ClassifyHighlight(text, characters[index]);
                    if (next == HighlightKind.Word)
                    {
                        index++;
                        continue;
                    }
                    if (next == HighlightKind.Connector && index + 1 < characters.Length &&
                        ClassifyHighlight(text, characters[index + 1]) == HighlightKind.Word)
                    {
                        index += 2;
                        continue;
                    }
                    break;
                }
            }
            else
            {
                while (index < characters.Length &&
                       ClassifyHighlight(text, characters[index]) == kind) index++;
            }
            result.Add(new HighlightSpan(first, index - 1));
        }
        return result.ToArray();
    }

    private static HighlightKind ClassifyHighlight(string text, TextSpan span)
    {
        var first = Rune.GetRuneAt(text, span.Start);
        if (Rune.IsWhiteSpace(first)) return HighlightKind.Space;
        if (ChineseDetector.IsHan(first)) return HighlightKind.Han;
        if (IsWordRune(first)) return HighlightKind.Word;
        if (first.Value is '\'' or 0x2019 or '-' or 0x2010 or 0x2011)
            return HighlightKind.Connector;
        return Rune.GetUnicodeCategory(first) is
            UnicodeCategory.ConnectorPunctuation or UnicodeCategory.DashPunctuation or
            UnicodeCategory.OpenPunctuation or UnicodeCategory.ClosePunctuation or
            UnicodeCategory.InitialQuotePunctuation or UnicodeCategory.FinalQuotePunctuation or
            UnicodeCategory.OtherPunctuation
                ? HighlightKind.Punctuation : HighlightKind.Symbol;
    }

    private static bool IsWordRune(Rune rune) => Rune.GetUnicodeCategory(rune) is
        UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or
        UnicodeCategory.TitlecaseLetter or UnicodeCategory.ModifierLetter or
        UnicodeCategory.OtherLetter or UnicodeCategory.NonSpacingMark or
        UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark or
        UnicodeCategory.DecimalDigitNumber or UnicodeCategory.LetterNumber or
        UnicodeCategory.OtherNumber;

    private static OcrPoint[] GetSpanPolygon(RegionData region, int first, int last)
    {
        var start = region.Boundaries[first];
        var end = region.Boundaries[last + 1];
        var quad = region.ScreenQuad;
        // Canonical order is start-near, end-near, end-far, start-far.
        return
        [
            Lerp(quad[0], quad[1], start),
            Lerp(quad[0], quad[1], end),
            Lerp(quad[3], quad[2], end),
            Lerp(quad[3], quad[2], start)
        ];
    }

    private static Candidate? CreateCandidate(
        OcrTextRegion region, int index, OcrRecognitionResult recognition, CaptureBounds screenBounds)
    {
        if (region is null || !float.IsFinite(region.Confidence) || region.Confidence < 0.45f ||
            !float.IsFinite(region.AngleDegrees)) return null;
        var text = NormalizeText(region.Text);
        if (text.Length == 0 || string.Equals(text, "[OBJ]", StringComparison.OrdinalIgnoreCase) ||
            text.EnumerateRunes().Any(rune => rune.Value is 0xFFFC or 0xFFFD) ||
            !text.EnumerateRunes().Any(TextCharacterValidator.IsUsable)) return null;

        var bounds = region.Bounds;
        if (bounds is null || !float.IsFinite(bounds.X) || !float.IsFinite(bounds.Y) ||
            !float.IsFinite(bounds.Width) || !float.IsFinite(bounds.Height) ||
            !float.IsFinite(bounds.Right) || !float.IsFinite(bounds.Bottom) ||
            bounds.Width <= 0 || bounds.Height <= 0) return null;
        // OCR boxes can stray a fraction of a pixel beyond the bitmap at its edges.
        var left = Math.Max(0f, bounds.X);
        var top = Math.Max(0f, bounds.Y);
        var right = Math.Min(recognition.ImageWidth, bounds.Right);
        var bottom = Math.Min(recognition.ImageHeight, bounds.Bottom);
        if (right <= left || bottom <= top) return null;
        var clipped = new OcrBounds(left, top, right - left, bottom - top);
        var scaleX = screenBounds.Width / (double)recognition.ImageWidth;
        var scaleY = screenBounds.Height / (double)recognition.ImageHeight;
        var angle = ((region.AngleDegrees % 360f) + 360f) % 360f;
        var vertical = angle is >= 55f and <= 125f or >= 235f and <= 305f ||
            (text.EnumerateRunes().Count() > 1 && bounds.Height > bounds.Width * 1.8f);
        var imagePolygon = CreateImagePolygon(region.Polygon, clipped, recognition.ImageWidth,
            recognition.ImageHeight);
        var screenPolygon = imagePolygon.Select(point => new OcrPoint(
                (float)(screenBounds.X + point.X * scaleX),
                (float)(screenBounds.Y + point.Y * scaleY)))
            .ToArray();
        var screenQuad = CanonicalizeQuad(screenPolygon, vertical);
        if (screenQuad is null) return null;
        var screen = GetPolygonBounds(screenQuad);
        if (screen.Width <= 0 || screen.Height <= 0) return null;
        return new Candidate(index, text, clipped, screen, screenQuad, vertical);
    }

    private static OcrPoint[] CreateImagePolygon(
        IReadOnlyList<OcrPoint>? polygon, OcrBounds fallback, int imageWidth, int imageHeight)
    {
        if (polygon is { Count: >= 4 })
        {
            var valid = polygon.Take(4)
                .Where(point => point is not null && float.IsFinite(point.X) && float.IsFinite(point.Y))
                .Select(point => new OcrPoint(
                    Math.Clamp(point.X, 0f, imageWidth),
                    Math.Clamp(point.Y, 0f, imageHeight)))
                .ToArray();
            if (valid.Length == 4 && PolygonArea(valid) > 0.01d) return valid;
        }

        return
        [
            new OcrPoint(fallback.X, fallback.Y),
            new OcrPoint(fallback.Right, fallback.Y),
            new OcrPoint(fallback.Right, fallback.Bottom),
            new OcrPoint(fallback.X, fallback.Bottom)
        ];
    }

    /// <summary>
    /// Orders a four-point OCR polygon along its actual text axis. Choosing the
    /// axis after conversion to screen pixels is important when X and Y use
    /// different scaling (and on mixed-DPI monitor layouts).
    /// </summary>
    internal static OcrPoint[]? CanonicalizeQuad(IReadOnlyList<OcrPoint> points, bool vertical)
    {
        if (points.Count != 4 || points.Any(point =>
                point is null || !float.IsFinite(point.X) || !float.IsFinite(point.Y))) return null;
        var centerX = points.Average(point => (double)point.X);
        var centerY = points.Average(point => (double)point.Y);
        var cyclic = points.OrderBy(point => Math.Atan2(point.Y - centerY, point.X - centerX)).ToArray();
        if (PolygonArea(cyclic) <= 0.01d) return null;

        var preferredX = vertical ? 0d : 1d;
        var preferredY = vertical ? 1d : 0d;
        var axisX = 0d;
        var axisY = 0d;
        var bestScore = double.NegativeInfinity;
        var longestEdge = Enumerable.Range(0, cyclic.Length)
            .Select(index =>
            {
                var next = cyclic[(index + 1) % cyclic.Length];
                var dx = (double)next.X - cyclic[index].X;
                var dy = (double)next.Y - cyclic[index].Y;
                return Math.Sqrt(dx * dx + dy * dy);
            })
            .DefaultIfEmpty(1d)
            .Max();
        for (var index = 0; index < cyclic.Length; index++)
        {
            var next = cyclic[(index + 1) % cyclic.Length];
            var dx = (double)next.X - cyclic[index].X;
            var dy = (double)next.Y - cyclic[index].Y;
            var length = Math.Sqrt(dx * dx + dy * dy);
            if (length <= 0.001d) continue;
            dx /= length;
            dy /= length;
            var alignment = Math.Abs(dx * preferredX + dy * preferredY);
            // Orientation remains the main signal. Edge length breaks the
            // ambiguous 45-degree case, where the short side and the text axis
            // can have almost identical alignment with the preferred axis.
            var score = alignment * 2d + length / Math.Max(0.001d, longestEdge);
            if (score <= bestScore) continue;
            bestScore = score;
            axisX = dx;
            axisY = dy;
        }
        if (bestScore < 0d) return null;
        if (axisX * preferredX + axisY * preferredY < 0d)
        {
            axisX = -axisX;
            axisY = -axisY;
        }

        var byAdvance = cyclic.OrderBy(point => point.X * axisX + point.Y * axisY).ToArray();
        var crossX = -axisY;
        var crossY = axisX;
        var start = byAdvance.Take(2)
            .OrderBy(point => point.X * crossX + point.Y * crossY).ToArray();
        var end = byAdvance.Skip(2)
            .OrderBy(point => point.X * crossX + point.Y * crossY).ToArray();
        var result = new[] { start[0], end[0], end[1], start[1] };
        return PolygonArea(result) > 0.01d ? result : null;
    }

    private static bool TryGetLongitudinalRatio(
        IReadOnlyList<OcrPoint> quad, ScreenPoint position, out double ratio)
    {
        ratio = 0d;
        if (quad.Count != 4 || !ContainsConvexPolygon(quad, position)) return false;
        var startX = (quad[0].X + quad[3].X) / 2d;
        var startY = (quad[0].Y + quad[3].Y) / 2d;
        var endX = (quad[1].X + quad[2].X) / 2d;
        var endY = (quad[1].Y + quad[2].Y) / 2d;
        var dx = endX - startX;
        var dy = endY - startY;
        var lengthSquared = dx * dx + dy * dy;
        if (lengthSquared <= 0.0001d) return false;
        ratio = ((position.X - startX) * dx + (position.Y - startY) * dy) / lengthSquared;
        // Keep the terminal edge exclusive so adjacent character/region cells
        // cannot both claim the same physical point.
        if (ratio >= 1d - 1e-9d) return false;
        ratio = Math.Clamp(ratio, 0d, Math.BitDecrement(1d));
        return true;
    }

    private static bool ContainsConvexPolygon(IReadOnlyList<OcrPoint> polygon, ScreenPoint point)
    {
        var positive = false;
        var negative = false;
        for (var index = 0; index < polygon.Count; index++)
        {
            var a = polygon[index];
            var b = polygon[(index + 1) % polygon.Count];
            var cross = (b.X - a.X) * (point.Y - a.Y) - (b.Y - a.Y) * (point.X - a.X);
            positive |= cross > 0.001d;
            negative |= cross < -0.001d;
            if (positive && negative) return false;
        }
        return true;
    }

    private static OcrBounds GetPolygonBounds(IReadOnlyList<OcrPoint> polygon)
    {
        var left = polygon.Min(point => point.X);
        var top = polygon.Min(point => point.Y);
        var right = polygon.Max(point => point.X);
        var bottom = polygon.Max(point => point.Y);
        return new OcrBounds(left, top, right - left, bottom - top);
    }

    private static double PolygonArea(IReadOnlyList<OcrPoint> polygon)
    {
        var twiceArea = 0d;
        for (var index = 0; index < polygon.Count; index++)
        {
            var current = polygon[index];
            var next = polygon[(index + 1) % polygon.Count];
            twiceArea += current.X * (double)next.Y - next.X * (double)current.Y;
        }
        return Math.Abs(twiceArea) / 2d;
    }

    private static OcrPoint Lerp(OcrPoint start, OcrPoint end, double amount) => new(
        (float)(start.X + (end.X - start.X) * amount),
        (float)(start.Y + (end.Y - start.Y) * amount));

    private static List<ReadingLine> ArrangeLines(IReadOnlyList<Candidate> candidates)
    {
        var lines = new List<ReadingLine>();
        foreach (var candidate in candidates
                     .OrderBy(candidate => candidate.IsVertical ? 1 : 0)
                     .ThenBy(candidate => candidate.IsVertical ? -candidate.ImageBounds.X : candidate.ImageBounds.Y)
                     .ThenBy(candidate => candidate.IsVertical ? candidate.ImageBounds.Y : candidate.ImageBounds.X)
                     .ThenBy(candidate => candidate.OriginalIndex))
        {
            var line = lines.FirstOrDefault(line => SameLine(line.Anchor, candidate));
            if (line is null)
            {
                line = new ReadingLine(candidate);
                lines.Add(line);
            }
            line.Candidates.Add(candidate);
        }
        var allVertical = candidates.Count > 0 && candidates.All(candidate => candidate.IsVertical);
        return allVertical
            ? lines.OrderByDescending(line => line.Anchor.ImageBounds.X)
                .ThenBy(line => line.Anchor.ImageBounds.Y).ToList()
            : lines.OrderBy(line => line.Candidates.Min(candidate => candidate.ImageBounds.Y))
                .ThenBy(line => line.Candidates.Min(candidate => candidate.ImageBounds.X)).ToList();
    }

    private static bool SameLine(Candidate first, Candidate second)
    {
        if (first.IsVertical != second.IsVertical) return false;
        var vertical = first.IsVertical;
        var a = first.ImageBounds;
        var b = second.ImageBounds;
        var overlap = vertical ? Math.Min(a.Right, b.Right) - Math.Max(a.X, b.X)
            : Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Y, b.Y);
        var thickness = vertical ? Math.Min(a.Width, b.Width) : Math.Min(a.Height, b.Height);
        return overlap >= Math.Max(1d, thickness * 0.35d);
    }

    private static string ChooseSeparator(OcrSelectionRegion previous, OcrSelectionRegion current)
    {
        var last = previous.Text.EnumerateRunes().Last();
        var first = current.Text.EnumerateRunes().First();
        if (IsClosingPunctuation(first) || IsOpeningPunctuation(last)) return string.Empty;
        var a = previous.ScreenBounds;
        var b = current.ScreenBounds;
        var gap = previous.IsVertical ? b.Y - a.Bottom : b.X - a.Right;
        if (ChineseDetector.IsHan(last) && ChineseDetector.IsHan(first))
        {
            var thickness = previous.IsVertical ? Math.Min(a.Width, b.Width) : Math.Min(a.Height, b.Height);
            return gap > Math.Max(8d, thickness * 1.15d) ? " " : string.Empty;
        }
        var advanceA = (previous.IsVertical ? a.Height : a.Width) / GetTextSpans(previous.Text).Length;
        var advanceB = (current.IsVertical ? b.Height : b.Width) / GetTextSpans(current.Text).Length;
        return gap > Math.Max(1d, Math.Min(advanceA, advanceB)) * 0.12d ? " " : string.Empty;
    }

    private static bool IsOpeningPunctuation(Rune rune) =>
        rune.Value is '(' or '[' or '{' or 0x3008 or 0x300A or 0x300C or 0x300E or 0x3010 or 0x2018 or 0x201C;

    private static bool IsClosingPunctuation(Rune rune) =>
        rune.Value is ',' or '.' or ':' or ';' or '!' or '?' or ')' or ']' or '}' or 0x3001 or 0x3002 or
            0x3009 or 0x300B or 0x300D or 0x300F or 0x3011 or 0xFF01 or 0xFF0C or 0xFF0E or 0xFF1A or
            0xFF1B or 0xFF1F or 0x2019 or 0x201D;

    private static bool Contains(OcrBounds bounds, ScreenPoint position) =>
        position.X >= bounds.X && position.X < bounds.Right &&
        position.Y >= bounds.Y && position.Y < bounds.Bottom;

    private static IReadOnlyDictionary<long, RegionData[]> BuildHitGrid(
        IEnumerable<RegionData> regions)
    {
        var cells = new Dictionary<long, List<RegionData>>();
        foreach (var region in regions)
        {
            var bounds = region.Region.ScreenBounds;
            var firstX = GetGridCoordinate(bounds.X);
            var firstY = GetGridCoordinate(bounds.Y);
            var lastX = (int)Math.Ceiling(bounds.Right / HitGridCellSize) - 1;
            var lastY = (int)Math.Ceiling(bounds.Bottom / HitGridCellSize) - 1;
            for (var x = firstX; x <= lastX; x++)
            {
                for (var y = firstY; y <= lastY; y++)
                {
                    var key = GetGridKey(x, y);
                    if (!cells.TryGetValue(key, out var cell))
                    {
                        cell = [];
                        cells.Add(key, cell);
                    }

                    cell.Add(region);
                }
            }
        }

        return cells.ToDictionary(
            pair => pair.Key,
            pair => pair.Value.ToArray());
    }

    private static long GetGridKeyForScreenPoint(int screenX, int screenY) => GetGridKey(
        GetGridCoordinate(screenX),
        GetGridCoordinate(screenY));

    private static long GetGridKey(int cellX, int cellY) =>
        ((long)cellX << 32) | (uint)cellY;

    private static int GetGridCoordinate(double coordinate) =>
        (int)Math.Floor(coordinate / HitGridCellSize);

    private static TextSpan[] GetTextSpans(string text)
    {
        // Extended text elements keep surrogate pairs, NFD accents and joined emoji
        // indivisible; copying a selection must never cut through one of them.
        var starts = StringInfo.ParseCombiningCharacters(text);
        return starts.Select((start, index) =>
        {
            var length = (index + 1 < starts.Length ? starts[index + 1] : text.Length) - start;
            var firstRune = Rune.GetRuneAt(text, start);
            var contentPriority = ChineseDetector.IsHan(firstRune)
                ? 0
                : Rune.IsLetterOrDigit(firstRune)
                    ? 1
                    : 2;
            return new TextSpan(
                start,
                length,
                TextCharacterValidator.IsUsable(firstRune),
                contentPriority);
        }).ToArray();
    }

    private static string NormalizeText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var result = new StringBuilder(text.Length);
        var space = false;
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune))
            {
                space = result.Length > 0;
                continue;
            }
            if (space) result.Append(' ');
            space = false;
            result.Append(rune.ToString());
        }
        return result.ToString();
    }

    private sealed record Candidate(
        int OriginalIndex,
        string Text,
        OcrBounds ImageBounds,
        OcrBounds ScreenBounds,
        OcrPoint[] ScreenPolygon,
        bool IsVertical);
    private sealed class ReadingLine(Candidate anchor)
    {
        public Candidate Anchor { get; } = anchor;
        public List<Candidate> Candidates { get; } = [];
    }
    private sealed record RegionData(
        OcrSelectionRegion Region,
        int LineIndex,
        TextSpan[] Characters,
        HighlightSpan[] HighlightSpans,
        double PolygonArea)
    {
        public OcrPoint[] ScreenQuad { get; } = Region.ScreenPolygon.ToArray();
        public double[] Boundaries { get; } = OcrCharacterLayout.GetBoundaries(
            Characters.Select(character => Rune.GetRuneAt(Region.Text, character.Start)),
            Region.IsVertical,
            Region.CharacterBoundaries);
    }
    private readonly record struct TextSpan(
        int Start,
        int Length,
        bool IsUsable,
        int ContentPriority);
    private readonly record struct HighlightSpan(int First, int Last);
    private enum HighlightKind { Space, Han, Word, Connector, Punctuation, Symbol }
    private sealed record SelectionSlice(RegionData Region, int First, int Last);
}
