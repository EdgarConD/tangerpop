using System.Text;
using ChineseView.Language;
using ChineseView.Models;
using ChineseView.Utilities;

namespace ChineseView.Services;

public sealed class OcrTextContextBuilder
{
    private const float MinimumRegionConfidence = 0.35f;
    private const float MinimumContainedConfidence = 0.45f;
    private const float MinimumNearbyConfidence = 0.58f;
    private const double MinimumNearbyDistance = 36d;
    private const double NearbyLineHeightMultiplier = 1.6d;
    private const double SameLineOverlapRatio = 0.35d;
    private const int MaximumSentenceLines = 4;
    private const int MinimumParagraphCharacters = 8;
    // Signs and labels that are close to each other are different texts.
    private const float MaximumSentenceGap = 1f;
    private const float MaximumSentenceHeightRatio = 1.35f;
    private const double MaximumSentenceTilt = 5d;
    private const float MinimumTilt = 0.15f;

    public HoverResult? BuildHoverResult(
        OcrRecognitionResult recognition,
        CaptureRegion capture,
        string application = "OCR")
    {
        ArgumentNullException.ThrowIfNull(capture);
        return BuildHoverResult(
            recognition,
            capture.ScreenBounds,
            capture.CursorPosition,
            application);
    }

    public HoverResult? BuildHoverResult(
        OcrRecognitionResult recognition,
        CaptureBounds screenBounds,
        ScreenPoint cursorPosition,
        string application = "OCR")
    {
        var selection = BuildContext(
            recognition,
            screenBounds,
            cursorPosition);
        if (selection is null)
        {
            return null;
        }

        return new HoverResult(
            cursorPosition,
            application,
            "texto OCR",
            "Texto reconocido visualmente",
            selection.TextContext.Text,
            selection.Character,
            ChineseDetector.ContainsHan(selection.Character),
            selection.TextContext,
            TextAcquisitionSource.Ocr,
            selection.Confidence,
            selection.CharacterBounds,
            selection.Sentence);
    }

    public OcrContextSelection? BuildContext(
        OcrRecognitionResult recognition,
        CaptureBounds screenBounds,
        ScreenPoint cursorPosition)
    {
        ArgumentNullException.ThrowIfNull(recognition);

        if (recognition.IsCanceled ||
            recognition.ImageWidth <= 0 || recognition.ImageHeight <= 0 ||
            recognition.Regions.Count == 0 ||
            screenBounds.Width <= 0 || screenBounds.Height <= 0 ||
            !screenBounds.Contains(cursorPosition))
        {
            return null;
        }

        var cursor = new OcrPoint(
            (cursorPosition.X - screenBounds.X) * recognition.ImageWidth /
                (float)screenBounds.Width,
            (cursorPosition.Y - screenBounds.Y) * recognition.ImageHeight /
                (float)screenBounds.Height);
        var regions = recognition.Regions
            .Select((region, index) => CreateRegionCandidate(region, index))
            .Where(candidate => candidate is not null)
            .Select(candidate => candidate!)
            .ToArray();
        if (regions.Length == 0)
        {
            return null;
        }

        var target = regions
            .Select(candidate => new
            {
                Candidate = candidate,
                Distance = DistanceToBounds(cursor, candidate.Region.Bounds),
                Contains = candidate.Region.Bounds.Contains(cursor.X, cursor.Y),
                ContentPriority = GetContentPriority(candidate, cursor)
            })
            .OrderBy(candidate => candidate.Contains ? 0 : 1)
            .ThenBy(candidate => candidate.Contains ? candidate.ContentPriority : 0)
            .ThenBy(candidate => candidate.Distance)
            .ThenByDescending(candidate => candidate.Candidate.Region.Confidence)
            .ThenBy(candidate => BoundsArea(candidate.Candidate.Region.Bounds))
            .First();
        var coordinateScale = Math.Max(
            recognition.ImageWidth / (double)screenBounds.Width,
            recognition.ImageHeight / (double)screenBounds.Height);
        var allowedDistance = Math.Max(
            MinimumNearbyDistance * coordinateScale,
            target.Candidate.Region.Bounds.Height * NearbyLineHeightMultiplier);
        if (!target.Contains && target.Distance > allowedDistance)
        {
            return null;
        }

        var minimumTargetConfidence = target.Contains
            ? MinimumContainedConfidence
            : MinimumNearbyConfidence;
        if (target.Candidate.Region.Confidence < minimumTargetConfidence)
        {
            return null;
        }

        var vertical = IsVertical(target.Candidate.Region);
        var lineRegions = SelectLineRegions(
            regions,
            target.Candidate,
            vertical);
        var line = ComposeLine(lineRegions, target.Candidate, vertical);
        if (line.Text.Length == 0 || line.TargetStart < 0)
        {
            return null;
        }

        var targetCharacter = FindCharacterAtCursor(
            target.Candidate,
            cursor,
            vertical);
        var characterStart = line.TargetStart + targetCharacter.Start;
        if (characterStart < 0 ||
            characterStart + targetCharacter.Length > line.Text.Length)
        {
            return null;
        }

        var textContext = new TextContext(
            line.Text,
            characterStart,
            targetCharacter.Length);
        return new OcrContextSelection(
            textContext,
            targetCharacter.Text,
            Math.Clamp(target.Candidate.Region.Confidence, 0f, 1f),
            target.Candidate.Region.Bounds,
            target.Distance,
            target.Contains,
            GetCharacterBounds(line, vertical, recognition, screenBounds),
            FindSentence(regions, SelectColumn(lineRegions, target.Candidate, vertical), target.Candidate, targetCharacter, vertical));
    }

    /// <summary>
    /// A wide gap in a line separates two columns, and another size or direction, two
    /// signs of a picture. They are different texts.
    /// </summary>
    private static IReadOnlyList<RegionCandidate> SelectColumn(
        IReadOnlyList<RegionCandidate> line,
        RegionCandidate target,
        bool vertical)
    {
        bool AreTogether(RegionCandidate previous, RegionCandidate next)
        {
            var (first, second) = (previous.Region.Bounds, next.Region.Bounds);
            return IsVertical(previous.Region) == vertical && IsVertical(next.Region) == vertical &&
                LookAlike(previous.Region, next.Region, vertical) &&
                (vertical
                    ? second.Y - first.Bottom <= Math.Max(first.Width, second.Width) * MaximumSentenceGap
                    : second.X - first.Right <= Math.Max(first.Height, second.Height) * MaximumSentenceGap);
        }

        var first = 0;
        while (!ReferenceEquals(line[first], target)) first++;
        var last = first;
        while (first > 0 && AreTogether(line[first - 1], line[first])) first--;
        while (last + 1 < line.Count && AreTogether(line[last], line[last + 1])) last++;
        return line.Skip(first).Take(last - first + 1).ToArray();
    }

    /// <summary>
    /// Adds the lines above and below while the sentence has not ended. They only
    /// belong to it if they look like the same paragraph.
    /// </summary>
    private static string? FindSentence(
        IReadOnlyList<RegionCandidate> regions,
        IReadOnlyList<RegionCandidate> line,
        RegionCandidate targetRegion,
        CharacterSpan character,
        bool vertical)
    {
        var composed = ComposeLine(line, targetRegion, vertical);
        var text = composed.Text;
        var characterStart = composed.TargetStart + character.Start;
        if (vertical) return SentenceFinder.Find(text, characterStart, character.Length);
        var target = GetLineBounds(line);
        var used = new HashSet<RegionCandidate>(line);
        for (var (count, current) = (0, target); count < MaximumSentenceLines; count++)
        {
            if (FindNextLine(regions, used, current, targetRegion.Region.AngleDegrees, above: true) is not { } previous ||
                SentenceFinder.EndsSentence(previous.Text)) break;
            var joined = SentenceFinder.Join(previous.Text, text);
            characterStart += joined.Length - text.Length;
            text = joined;
            current = previous.Region.Bounds;
        }

        for (var (count, current) = (0, target); count < MaximumSentenceLines; count++)
        {
            if (SentenceFinder.EndsSentence(text) ||
                FindNextLine(regions, used, current, targetRegion.Region.AngleDegrees, above: false) is not { } next) break;
            text = SentenceFinder.Join(text, next.Text);
            current = next.Region.Bounds;
        }

        return SentenceFinder.Find(text, characterStart, character.Length);
    }

    private static bool LookAlike(OcrTextRegion first, OcrTextRegion second, bool vertical)
    {
        var (size, other) = vertical
            ? (first.Bounds.Width, second.Bounds.Width)
            : (first.Bounds.Height, second.Bounds.Height);
        return Math.Max(size, other) <= Math.Min(size, other) * MaximumSentenceHeightRatio &&
            AngleDifference(first.AngleDegrees, second.AngleDegrees) <= MaximumSentenceTilt;
    }

    private static RegionCandidate? FindNextLine(
        IReadOnlyList<RegionCandidate> regions,
        HashSet<RegionCandidate> used,
        OcrBounds current,
        float angle,
        bool above)
    {
        RegionCandidate? nearest = null;
        foreach (var candidate in regions)
        {
            var bounds = candidate.Region.Bounds;
            var (first, second) = above ? (bounds, current) : (current, bounds);
            var height = Math.Min(first.Height, second.Height);
            var gap = second.Y - first.Bottom;
            if (used.Contains(candidate) || IsVertical(candidate.Region) ||
                first.Width < height * MinimumParagraphCharacters ||
                Math.Max(first.Height, second.Height) > height * MaximumSentenceHeightRatio ||
                AngleDifference(candidate.Region.AngleDegrees, angle) > MaximumSentenceTilt ||
                gap < -height * 0.4f || gap > height * 1.2f ||
                // The text fills each line before going on in the next one.
                first.Right < second.Right - height * 2.5f ||
                Math.Abs(first.X - second.X) > height * 3f) continue;
            if (nearest is null || Math.Abs(bounds.Y - current.Y) < Math.Abs(nearest.Region.Bounds.Y - current.Y))
                nearest = candidate;
        }

        if (nearest is not null) used.Add(nearest);
        return nearest;
    }

    private static OcrBounds GetLineBounds(IReadOnlyList<RegionCandidate> line)
    {
        var left = line.Min(part => part.Region.Bounds.X);
        var top = line.Min(part => part.Region.Bounds.Y);
        return new OcrBounds(
            left, top,
            line.Max(part => part.Region.Bounds.Right) - left,
            line.Max(part => part.Region.Bounds.Bottom) - top);
    }

    private static CharacterBounds[] GetCharacterBounds(
        ComposedLine line,
        bool vertical,
        OcrRecognitionResult recognition,
        CaptureBounds screenBounds)
    {
        var scaleX = screenBounds.Width / (float)recognition.ImageWidth;
        var scaleY = screenBounds.Height / (float)recognition.ImageHeight;
        return line.Regions.SelectMany(part =>
        {
            var bounds = part.Region.Region.Bounds;
            var tilted = GetTiltedQuad(part.Region.Region, vertical);
            var runes = GetRuneSpans(part.Region.Text);
            var boundaries = OcrCharacterLayout.GetBoundaries(
                runes.Select(rune => rune.Value), vertical, part.Region.Region.CharacterBoundaries);
            return runes.Select((rune, index) =>
            {
                var start = (float)boundaries[index];
                var size = (float)boundaries[index + 1] - start;
                var box = tilted is not null
                    ? GetTiltedBounds(tilted, start, start + size)
                    : vertical
                    ? new OcrBounds(bounds.X, bounds.Y + start * bounds.Height, bounds.Width, size * bounds.Height)
                    : new OcrBounds(bounds.X + start * bounds.Width, bounds.Y, size * bounds.Width, bounds.Height);
                return new CharacterBounds(
                    part.Start + rune.Start,
                    rune.Length,
                    new OcrBounds(
                        screenBounds.X + box.X * scaleX,
                        screenBounds.Y + box.Y * scaleY,
                        box.Width * scaleX,
                        box.Height * scaleY));
            });
        }).ToArray();
    }

    /// <summary>
    /// The corners of a line that is not straight: both at its start and both at its end,
    /// in the order start, end, end, start. A straight line only needs its bounds.
    /// </summary>
    private static OcrPoint[]? GetTiltedQuad(OcrTextRegion region, bool vertical)
    {
        if (OcrSelectionModel.CanonicalizeQuad(region.Polygon, vertical) is not { } quad) return null;
        var drift = vertical ? Math.Abs(quad[1].X - quad[0].X) : Math.Abs(quad[1].Y - quad[0].Y);
        var thickness = vertical ? region.Bounds.Width : region.Bounds.Height;
        return drift > thickness * MinimumTilt ? quad : null;
    }

    private static OcrBounds GetTiltedBounds(OcrPoint[] quad, float start, float end)
    {
        static OcrPoint Between(OcrPoint first, OcrPoint second, float ratio) => new(
            first.X + (second.X - first.X) * ratio, first.Y + (second.Y - first.Y) * ratio);
        OcrPoint[] corners =
        [
            Between(quad[0], quad[1], start), Between(quad[0], quad[1], end),
            Between(quad[3], quad[2], start), Between(quad[3], quad[2], end)
        ];
        var left = corners.Min(point => point.X);
        var top = corners.Min(point => point.Y);
        return new OcrBounds(left, top, corners.Max(point => point.X) - left, corners.Max(point => point.Y) - top);
    }

    /// <summary>How far along the line a point is, from 0 to 1.</summary>
    private static float GetRatio(OcrTextRegion region, OcrPoint point, bool vertical)
    {
        var bounds = region.Bounds;
        if (GetTiltedQuad(region, vertical) is not { } quad)
        {
            return vertical
                ? (point.Y - bounds.Y) / Math.Max(1f, bounds.Height)
                : (point.X - bounds.X) / Math.Max(1f, bounds.Width);
        }

        var (startX, startY) = ((quad[0].X + quad[3].X) / 2f, (quad[0].Y + quad[3].Y) / 2f);
        var (alongX, alongY) = ((quad[1].X + quad[2].X) / 2f - startX, (quad[1].Y + quad[2].Y) / 2f - startY);
        return ((point.X - startX) * alongX + (point.Y - startY) * alongY) /
               Math.Max(1f, alongX * alongX + alongY * alongY);
    }

    private static RegionCandidate? CreateRegionCandidate(
        OcrTextRegion region,
        int originalIndex)
    {
        var text = NormalizeText(region.Text);
        return text.Length == 0 ||
               region.Confidence < MinimumRegionConfidence ||
               region.Bounds.Width <= 0 ||
               region.Bounds.Height <= 0
            ? null
            : new RegionCandidate(region, text, originalIndex);
    }

    private static IReadOnlyList<RegionCandidate> SelectLineRegions(
        IReadOnlyList<RegionCandidate> regions,
        RegionCandidate target,
        bool vertical)
    {
        var sameLine = regions
            .Where(candidate =>
                ReferenceEquals(candidate, target) ||
                IsOnSameLine(candidate.Region, target.Region, vertical))
            .OrderBy(candidate => vertical
                ? candidate.Region.Bounds.Y
                : candidate.Region.Bounds.X)
            .ThenBy(candidate => vertical
                ? candidate.Region.Bounds.X
                : candidate.Region.Bounds.Y)
            .ToList();

        // Some engines expose both a complete line and nested word boxes. Keeping
        // both would duplicate the recognized text, so prefer the target and then
        // the most confident box when two boxes substantially overlap.
        for (var index = sameLine.Count - 1; index >= 0; index--)
        {
            var candidate = sameLine[index];
            for (var otherIndex = 0; otherIndex < index; otherIndex++)
            {
                var other = sameLine[otherIndex];
                if (OverlapCoverage(
                        candidate.Region.Bounds,
                        other.Region.Bounds) < 0.72d)
                {
                    continue;
                }

                var removeCandidate = !ReferenceEquals(candidate, target) &&
                    (ReferenceEquals(other, target) ||
                     other.Region.Confidence >= candidate.Region.Confidence);
                if (removeCandidate)
                {
                    sameLine.RemoveAt(index);
                }
                else if (!ReferenceEquals(other, target))
                {
                    sameLine.RemoveAt(otherIndex);
                    index--;
                }

                break;
            }
        }

        var targetIndex = sameLine.FindIndex(candidate =>
            ReferenceEquals(candidate, target));
        if (targetIndex < 0)
        {
            return [target];
        }

        var first = targetIndex;
        var last = targetIndex;
        while (first > 0 && AreContiguous(
                   sameLine[first - 1],
                   sameLine[first],
                   vertical))
        {
            first--;
        }

        while (last + 1 < sameLine.Count && AreContiguous(
                   sameLine[last],
                   sameLine[last + 1],
                   vertical))
        {
            last++;
        }

        return sameLine.GetRange(first, last - first + 1);
    }

    private static bool AreContiguous(
        RegionCandidate previous,
        RegionCandidate current,
        bool vertical)
    {
        var previousBounds = previous.Region.Bounds;
        var currentBounds = current.Region.Bounds;
        var gap = vertical
            ? currentBounds.Y - previousBounds.Bottom
            : currentBounds.X - previousBounds.Right;
        var thickness = vertical
            ? Math.Max(previousBounds.Width, currentBounds.Width)
            : Math.Max(previousBounds.Height, currentBounds.Height);
        return gap <= Math.Max(48d, thickness * 3.2d);
    }

    private static ComposedLine ComposeLine(
        IReadOnlyList<RegionCandidate> regions,
        RegionCandidate target,
        bool vertical)
    {
        var text = new StringBuilder();
        var parts = new List<LinePart>();
        var targetStart = -1;
        RegionCandidate? previous = null;

        foreach (var region in regions)
        {
            if (previous is not null)
            {
                text.Append(ChooseSeparator(previous, region, vertical));
            }

            if (ReferenceEquals(region, target))
            {
                targetStart = text.Length;
            }

            parts.Add(new LinePart(region, text.Length));
            text.Append(region.Text);
            previous = region;
        }

        return new ComposedLine(text.ToString(), targetStart, parts);
    }

    private static string ChooseSeparator(
        RegionCandidate previous,
        RegionCandidate current,
        bool vertical)
    {
        var previousBounds = previous.Region.Bounds;
        var currentBounds = current.Region.Bounds;
        var gap = vertical
            ? currentBounds.Y - previousBounds.Bottom
            : currentBounds.X - previousBounds.Right;
        var previousLast = LastRune(previous.Text);
        var currentFirst = FirstRune(current.Text);

        if (previousLast is null || currentFirst is null ||
            IsClosingPunctuation(currentFirst.Value) ||
            IsOpeningPunctuation(previousLast.Value))
        {
            return string.Empty;
        }

        var bothHan = ChineseDetector.IsHan(previousLast.Value) &&
                      ChineseDetector.IsHan(currentFirst.Value);
        var referenceSize = vertical
            ? Math.Min(previousBounds.Height, currentBounds.Height)
            : Math.Min(previousBounds.Height, currentBounds.Height);
        if (bothHan)
        {
            return gap > Math.Max(8d, referenceSize * 1.15d) ? " " : string.Empty;
        }

        var previousRuneCount = Math.Max(1, previous.Text.EnumerateRunes().Count());
        var currentRuneCount = Math.Max(1, current.Text.EnumerateRunes().Count());
        var previousAdvance = (vertical ? previousBounds.Height : previousBounds.Width) /
                              previousRuneCount;
        var currentAdvance = (vertical ? currentBounds.Height : currentBounds.Width) /
                             currentRuneCount;
        var typicalAdvance = Math.Max(1d, Math.Min(previousAdvance, currentAdvance));
        return gap > typicalAdvance * 0.12d ? " " : string.Empty;
    }

    private static CharacterSpan FindCharacterAtCursor(
        RegionCandidate candidate,
        OcrPoint cursor,
        bool vertical)
    {
        var runes = GetRuneSpans(candidate.Text);
        if (runes.Count == 0)
        {
            return new CharacterSpan(string.Empty, 0, 0);
        }

        var index = OcrCharacterLayout.FindIndex(
            OcrCharacterLayout.GetBoundaries(runes.Select(item => item.Value), vertical, candidate.Region.CharacterBoundaries),
            Math.Clamp(GetRatio(candidate.Region, cursor, vertical), 0f, 0.999999f));
        if (Rune.IsWhiteSpace(runes[index].Value))
        {
            index = FindNearestNonWhitespaceRune(runes, index);
        }

        var rune = runes[index];
        return new CharacterSpan(rune.Value.ToString(), rune.Start, rune.Length);
    }

    private static int GetContentPriority(
        RegionCandidate candidate,
        OcrPoint cursor)
    {
        var character = FindCharacterAtCursor(
            candidate,
            cursor,
            IsVertical(candidate.Region));
        if (!TextCharacterValidator.IsUsable(character.Text)) return 3;
        if (ChineseDetector.ContainsHan(character.Text)) return 0;
        return character.Text.EnumerateRunes().Any(Rune.IsLetterOrDigit) ? 1 : 2;
    }

    private static int FindNearestNonWhitespaceRune(
        IReadOnlyList<RuneSpan> runes,
        int preferredIndex)
    {
        for (var distance = 1; distance < runes.Count; distance++)
        {
            var left = preferredIndex - distance;
            if (left >= 0 && !Rune.IsWhiteSpace(runes[left].Value))
            {
                return left;
            }

            var right = preferredIndex + distance;
            if (right < runes.Count && !Rune.IsWhiteSpace(runes[right].Value))
            {
                return right;
            }
        }

        return preferredIndex;
    }

    private static List<RuneSpan> GetRuneSpans(string text)
    {
        var result = new List<RuneSpan>();
        var utf16Index = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            result.Add(new RuneSpan(
                rune,
                utf16Index,
                rune.Utf16SequenceLength));
            utf16Index += rune.Utf16SequenceLength;
        }

        return result;
    }

    private static bool IsOnSameLine(
        OcrTextRegion candidate,
        OcrTextRegion target,
        bool vertical)
    {
        if (AngleDifference(candidate.AngleDegrees, target.AngleDegrees) > 32d)
        {
            return false;
        }

        var candidateBounds = candidate.Bounds;
        var targetBounds = target.Bounds;
        var overlap = vertical
            ? Math.Min(candidateBounds.Right, targetBounds.Right) -
              Math.Max(candidateBounds.X, targetBounds.X)
            : Math.Min(candidateBounds.Bottom, targetBounds.Bottom) -
              Math.Max(candidateBounds.Y, targetBounds.Y);
        var minimumThickness = vertical
            ? Math.Min(candidateBounds.Width, targetBounds.Width)
            : Math.Min(candidateBounds.Height, targetBounds.Height);
        if (overlap >= Math.Max(1d, minimumThickness * SameLineOverlapRatio))
        {
            return true;
        }

        var candidateCenter = vertical
            ? candidateBounds.X + candidateBounds.Width / 2f
            : candidateBounds.Y + candidateBounds.Height / 2f;
        var targetCenter = vertical
            ? targetBounds.X + targetBounds.Width / 2f
            : targetBounds.Y + targetBounds.Height / 2f;
        var maximumThickness = vertical
            ? Math.Max(candidateBounds.Width, targetBounds.Width)
            : Math.Max(candidateBounds.Height, targetBounds.Height);
        return Math.Abs(candidateCenter - targetCenter) <= maximumThickness * 0.48d;
    }

    private static bool IsVertical(OcrTextRegion region)
    {
        var angle = NormalizeAngle(region.AngleDegrees);
        if (angle is >= 55d and <= 125d or >= 235d and <= 305d)
        {
            return true;
        }

        return region.Text.EnumerateRunes().Count() > 1 &&
               region.Bounds.Height > region.Bounds.Width * 1.8f;
    }

    private static double DistanceToBounds(OcrPoint point, OcrBounds bounds)
    {
        var horizontal = Math.Max(
            Math.Max(bounds.X - point.X, 0f),
            point.X - bounds.Right);
        var vertical = Math.Max(
            Math.Max(bounds.Y - point.Y, 0f),
            point.Y - bounds.Bottom);
        return Math.Sqrt(horizontal * horizontal + vertical * vertical);
    }

    private static double OverlapCoverage(OcrBounds first, OcrBounds second)
    {
        var width = Math.Max(
            0f,
            Math.Min(first.Right, second.Right) - Math.Max(first.X, second.X));
        var height = Math.Max(
            0f,
            Math.Min(first.Bottom, second.Bottom) - Math.Max(first.Y, second.Y));
        var smallerArea = Math.Min(BoundsArea(first), BoundsArea(second));
        return smallerArea <= 0d ? 0d : width * height / smallerArea;
    }

    private static double BoundsArea(OcrBounds bounds)
    {
        return Math.Max(0f, bounds.Width) * Math.Max(0f, bounds.Height);
    }

    private static double AngleDifference(float first, float second)
    {
        var difference = Math.Abs(NormalizeAngle(first) - NormalizeAngle(second));
        return Math.Min(difference, 360d - difference);
    }

    private static double NormalizeAngle(float angle)
    {
        return (angle % 360f + 360f) % 360f;
    }

    private static string NormalizeText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var result = new StringBuilder(text.Length);
        var pendingSpace = false;
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune))
            {
                pendingSpace = result.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                result.Append(' ');
                pendingSpace = false;
            }

            result.Append(rune.ToString());
        }

        return result.ToString();
    }

    private static Rune? FirstRune(string text)
    {
        foreach (var rune in text.EnumerateRunes())
        {
            return rune;
        }

        return null;
    }

    private static Rune? LastRune(string text)
    {
        Rune? result = null;
        foreach (var rune in text.EnumerateRunes())
        {
            result = rune;
        }

        return result;
    }

    private static bool IsOpeningPunctuation(Rune rune)
    {
        return rune.Value is '(' or '[' or '{' or 0x3008 or 0x300A or
            0x300C or 0x300E or 0x3010 or 0x2018 or 0x201C;
    }

    private static bool IsClosingPunctuation(Rune rune)
    {
        return rune.Value is ',' or '.' or ':' or ';' or '!' or '?' or ')' or
            ']' or '}' or 0x3001 or 0x3002 or 0x3009 or 0x300B or 0x300D or
            0x300F or 0x3011 or 0xFF01 or 0xFF0C or 0xFF0E or 0xFF1A or
            0xFF1B or 0xFF1F or 0x2019 or 0x201D;
    }

    private sealed record RegionCandidate(
        OcrTextRegion Region,
        string Text,
        int OriginalIndex);

    private readonly record struct ComposedLine(
        string Text,
        int TargetStart,
        IReadOnlyList<LinePart> Regions);

    private readonly record struct LinePart(RegionCandidate Region, int Start);

    private readonly record struct CharacterSpan(
        string Text,
        int Start,
        int Length);

    private readonly record struct RuneSpan(Rune Value, int Start, int Length);
}
