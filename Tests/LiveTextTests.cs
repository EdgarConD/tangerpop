using System.Runtime.InteropServices;
using ChineseView.Models;
using ChineseView.Services;

internal static class LiveTextTests
{
    private const int Width = 640;
    private const int Height = 320;
    private const int Stride = Width * 4;

    /// <summary>Checks which parts of a simulated screen are read again, without any real capture.</summary>
    public static void TestChanges(Action<bool, string> check)
    {
        var page = new LiveTextPage(Width, Height);
        var changes = page.Changes;
        var frame = new byte[Stride * Height];
        Array.Fill(frame, (byte)255);
        void Draw(int x, int y, int width, int height, byte seed)
        {
            for (var row = y; row < y + height; row++)
                for (var index = x * 4; index < (x + width) * 4; index++)
                    frame[row * Stride + index] = (byte)(seed + index * 7 + row * 13);
        }

        static OcrTextRegion Line(string text, float x, float y, float width, float height, float confidence = 0.99f) =>
            new(text, confidence, new OcrBounds(x, y, width, height), 0,
                [new(x, y), new(x + width, y), new(x + width, y + height), new(x, y + height)]);
        static OcrRecognitionResult Reading(CaptureBounds area, params OcrTextRegion[] lines) =>
            new(string.Join('\n', lines.Select(line => line.Text)), lines, area.Width, area.Height);
        string[] Texts() => page.GetChineseText().Regions.Select(line => line.Text).ToArray();

        Draw(40, 40, 200, 24, 1);
        Draw(400, 250, 100, 24, 2);
        check(changes.Update(frame, Stride, [], 0), "The first frame is new");
        check(changes.TakeSettled(300, 600).Count == 0, "Nothing is read while the screen may still be moving");
        check(!changes.Update(frame, Stride, [], 400), "An identical frame has no changes");
        var areas = changes.TakeSettled(600, 600);
        check(areas.Count == 2 && areas.All(area => area.Width < 320), "Only the parts with content are read, separately");
        check(changes.TakeSettled(900, 600).Count == 0, "A still screen is read once");

        var first = page.IncludeWholeLines(areas[0]);
        page.Replace(first, Reading(first, Line("朋友", 40 - first.X, 40 - first.Y, 200, 24)), changes.CopyCovered());
        page.Add(first, Line("朋友", 41 - first.X, 40 - first.Y, 199, 24), changes.CopyCovered());
        page.Add(first, Line("学习", 40 - first.X, 62 - first.Y, 200, 24), changes.CopyCovered());
        check(Texts().SequenceEqual(["朋友", "学习"]), "The first lines of a reading replace only themselves");
        page.Replace(first, Reading(first, Line("朋友", 40 - first.X, 40 - first.Y, 200, 24)), changes.CopyCovered());
        check(Texts().SequenceEqual(["朋友"]), "The end of the reading replaces its first lines");
        var second = page.IncludeWholeLines(areas[1]);
        page.Replace(second, Reading(second, Line("汉语", 400 - second.X, 250 - second.Y, 100, 24)), changes.CopyCovered());
        check(Texts().SequenceEqual(["朋友", "汉语"]), "Readings of separate areas are joined");
        check(page.GetChineseText().Regions[1].Bounds is { X: 400, Y: 250 }, "Lines keep their place on the monitor");

        check(page.GetChineseText(bounds => bounds.X < 300).Regions.Single().Text == "汉语" && Texts().Length == 2,
            "Lines over an excluded application are hidden, not forgotten");

        // A change where there is no text leaves the text alone, as does one over another line.
        Draw(560, 10, 30, 30, 3);
        changes.Update(frame, Stride, [], 1000);
        check(!page.DropChangedLines() && Texts().Length == 2, "A change away from the text does not erase it");
        Draw(450, 250, 20, 24, 9);
        changes.Update(frame, Stride, [], 1100);
        check(page.DropChangedLines() && Texts().SequenceEqual(["朋友"]), "A changed line disappears at once, the rest stays");
        page.Replace(second, Reading(second, Line("旧的字", 0, 0, 100, 24)), changes.CopyCovered());
        check(Texts().SequenceEqual(["朋友"]), "A reading that arrives after the screen changed is discarded");
        check(changes.TakeSettled(1300, 600).Count == 0, "A part that has just changed waits");
        check(changes.TakeSettled(1700, 600).Count == 2, "Changed parts are read once they settle");

        // A clock changes every second, next to a page that changes once.
        var blinking = new ScreenChangeTracker(Width, Height);
        var blink = new byte[Stride * Height];
        var readings = 0;
        for (var time = 0; time < 20_000; time += 10)
        {
            if (time % 1000 == 0) blink.AsSpan(100 * Stride + 400, 8).Fill((byte)(time / 1000 % 2 * 255));
            if (time == 12_000) blink.AsSpan(200 * Stride + 1600, 400).Fill(90);
            if (time % 250 != 0) continue;
            blinking.Update(blink, Stride, [], time);
            var settled = blinking.TakeSettled(time, 400);
            readings += settled.Count(area => area.Y < 150);
            if (time == 12_000) check(blinking.HasNewContent, "New content is noticed next to something that keeps changing");
            if (time == 12_500) check(settled.Any(area => area.Y > 150), "And it is read without delay");
        }

        check(readings <= 2, $"What keeps changing is not read again and again ({readings} times)");
        blinking.Update(blink, Stride, [], 40_000);
        blink.AsSpan(100 * Stride + 400, 8).Fill(50);
        blinking.Update(blink, Stride, [], 41_000);
        check(blinking.HasNewContent && blinking.TakeSettled(41_400, 400).Count == 1, "Once it stops, it is read as the rest");

        // One of our own windows opens over the first line and then closes.
        var before = (byte[])frame.Clone();
        CaptureBounds popup = new(30, 30, 100, 60);
        Draw(popup.X, popup.Y, popup.Width, popup.Height, 77);
        check(!changes.Update(frame, Stride, [popup], 2000) && !page.DropChangedLines(), "Our own windows are not changes");
        page.Replace(first, Reading(first, Line("窗口", 40 - first.X, 40 - first.Y, 50, 24)), changes.CopyCovered());
        check(Texts().SequenceEqual(["朋友"]), "Our own windows are never read, and what they cover is kept");
        check(!changes.Update(before, Stride, [], 2100), "What was below is still known after they close");

        // Half of a known line changes: the whole line is read again.
        var partial = page.IncludeWholeLines(new CaptureBounds(200, 40, 32, 24));
        check(partial.X <= 40 && partial.Right >= 240, "A line is never read in halves");

        page.Replace(first, Reading(first,
            Line("口", 40 - first.X, 40 - first.Y, 24, 24, 0.8f),
            Line("好的", 80 - first.X, 40 - first.Y, 40, 24, 0.5f),
            Line("English", 130 - first.X, 40 - first.Y, 60, 24)), changes.CopyCovered());
        check(new[] { 0, 20_000, 120_000, 3_600_000 }.Select(time => LiveTextReader.GetInterval(time)).SequenceEqual([250, 500, 1000, 3000]),
            "A screen that stays still is looked at less and less");
        check(Texts().Length == 0, "Icons, doubtful readings and text without Hanzi are not marked");
    }
}

internal static class NativeMethodsForTests
{
    public static int WindowProcessAt(int x, int y)
    {
        _ = GetWindowThreadProcessId(WindowFromPoint(new Point { X = x, Y = y }), out var process);
        return (int)process;
    }

    public static Point GetCursor()
    {
        GetCursorPos(out var point);
        return point;
    }

    public static void MoveCursor(int x, int y) => SetCursorPos(x, y);

    public static void Button(bool down) => mouse_event(down ? 2u : 4u, 0, 0, 0, UIntPtr.Zero);

    public static void Control(bool down) => keybd_event(0x11, 0, down ? 0u : 2u, UIntPtr.Zero);

    [StructLayout(LayoutKind.Sequential)]
    public struct Point
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint flags, int x, int y, int data, UIntPtr extra);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(Point point);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
}
