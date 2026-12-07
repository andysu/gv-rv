namespace GvRv.Core.Services;

/// <summary>
/// Media clock driven by caller-supplied timestamps (<see cref="TimeProvider.GetTimestamp"/>):
/// media time advances at <see cref="Speed"/> while running and holds still while stopped. Not thread-safe.
/// </summary>
public sealed class PlaybackClock
{
    private readonly double _frequency;
    private TimeSpan _anchorTime;
    private long _anchorTimestamp;

    public PlaybackClock(long timestampFrequency)
    {
        if (timestampFrequency <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(timestampFrequency));
        }

        _frequency = timestampFrequency;
    }

    public double Speed { get; private set; } = 1.0;

    public bool IsRunning { get; private set; }

    public TimeSpan GetTime(long timestamp)
    {
        if (!IsRunning)
        {
            return _anchorTime;
        }

        var elapsedTicks = (timestamp - _anchorTimestamp) / _frequency * Speed * TimeSpan.TicksPerSecond;
        return _anchorTime + TimeSpan.FromTicks((long)Math.Round(elapsedTicks));
    }

    public void Start(long timestamp)
    {
        if (IsRunning)
        {
            return;
        }

        _anchorTimestamp = timestamp;
        IsRunning = true;
    }

    public void Stop(long timestamp)
    {
        if (!IsRunning)
        {
            return;
        }

        _anchorTime = GetTime(timestamp);
        IsRunning = false;
    }

    public void SetSpeed(double speed, long timestamp)
    {
        if (!double.IsFinite(speed) || speed <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(speed));
        }

        _anchorTime = GetTime(timestamp);
        _anchorTimestamp = timestamp;
        Speed = speed;
    }

    /// <summary>Moves the clock to <paramref name="time"/> without changing whether it runs.</summary>
    public void Set(TimeSpan time, long timestamp)
    {
        _anchorTime = time;
        _anchorTimestamp = timestamp;
    }
}
