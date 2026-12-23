using ChineseView.Models;

namespace ChineseView.Services;

/// <summary>One request per settled pointer position; timestamps are monotonic.</summary>
public sealed class HoverLookupTracker
{
    private ScreenPoint? _anchor;
    private long _settledAt;
    private bool _requested;

    public static bool HasMoved(ScreenPoint first, ScreenPoint second) =>
        Math.Abs((long)first.X - second.X) > 4 || Math.Abs((long)first.Y - second.Y) > 4;

    public void Suppress(ScreenPoint position, long now)
    {
        _anchor = position;
        _settledAt = now;
        _requested = true;
    }

    public bool Observe(ScreenPoint position, long now, int delayMilliseconds)
    {
        if (_anchor is null || HasMoved(_anchor.Value, position))
        {
            _anchor = position;
            _settledAt = now;
            _requested = false;
            return false;
        }
        if (_requested || now - _settledAt < delayMilliseconds) return false;
        _requested = true;
        return true;
    }
}
