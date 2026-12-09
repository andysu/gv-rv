namespace GvRv.Core.Services;

/// <summary>
/// The motion frame of a tile: on while the server reports motion for the camera and for a short time after it,
/// so the frame does not blink when motion stops and starts again within a moment.
/// </summary>
public sealed class MotionHold(TimeSpan hold)
{
    public static readonly TimeSpan DefaultHold = TimeSpan.FromSeconds(2);

    private bool _motion;
    private DateTime? _endedAt;

    public MotionHold()
        : this(DefaultHold)
    {
    }

    /// <summary>Takes the motion state reported now; returns whether the frame is on.</summary>
    public bool Update(bool motion, DateTime now)
    {
        if (motion)
        {
            _motion = true;
            _endedAt = null;
        }
        else if (_motion)
        {
            _motion = false;
            _endedAt = now;
        }

        return IsOn(now);
    }

    public bool IsOn(DateTime now) => _motion || (_endedAt is { } ended && now - ended < hold);

    /// <summary>When the frame goes off if nothing changes (null: it stays as it is).</summary>
    public DateTime? OffAt => !_motion && _endedAt is { } ended ? ended + hold : null;

    public void Reset()
    {
        _motion = false;
        _endedAt = null;
    }
}
