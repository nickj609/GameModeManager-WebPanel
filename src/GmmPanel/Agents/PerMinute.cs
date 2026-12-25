namespace GmmPanel.Agents;

// So many of something each minute: Take says whether this one still fits
public sealed class PerMinute(int limit)
{
    private readonly object _lock = new();
    private long _minute;
    private int _taken;
    internal TimeProvider Time { get; set; } = TimeProvider.System;

    public bool Take() => Take(out _);

    // first: the first one too many this minute, for one line in the log rather than thousands
    public bool Take(out bool first)
    {
        long minute = Time.GetUtcNow().ToUnixTimeSeconds() / 60;
        lock (_lock)
        {
            if (minute != _minute)
                (_minute, _taken) = (minute, 0);
            first = _taken == limit;
            if (_taken <= limit)
                _taken++;
            return _taken <= limit;
        }
    }
}
