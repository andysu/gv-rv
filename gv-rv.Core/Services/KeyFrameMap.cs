namespace GvRv.Core.Services;

/// <summary>
/// Key frame positions of one remote segment. The server does not report key frames, so positions come from
/// the bitstream of frames already read plus the key frame interval, which is constant within a file
/// (docs/remote-viewlog-protocol.md, §3.7). Predictions count the interval from the nearest known key frame,
/// so a GOP that is not aligned to frame 0 is still predicted correctly. Frame 0 is always a key frame.
/// Not thread-safe.
/// </summary>
public sealed class KeyFrameMap
{
    private readonly SortedSet<uint> _keys = new() { 0 };
    private readonly uint _fallbackScanFrames;

    /// <param name="frameCount">Number of frames in the segment.</param>
    /// <param name="intervalHint">Key frame interval known in advance (e.g. from the previous segment of the camera).</param>
    /// <param name="fallbackScanFrames">
    /// Without a known interval, the largest distance back to the last known key frame that is still read from that
    /// key frame; for a longer distance reading starts this many frames before the target (more than one key frame
    /// interval), and the reader keeps frames from the last key frame it meets before the target.
    /// </param>
    public KeyFrameMap(uint frameCount, int? intervalHint = null, int fallbackScanFrames = 300)
    {
        if (frameCount == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(frameCount));
        }

        FrameCount = frameCount;
        Interval = intervalHint is > 0 ? intervalHint : null;
        _fallbackScanFrames = (uint)Math.Max(0, fallbackScanFrames);
    }

    public uint FrameCount { get; }

    /// <summary>Key frame interval in frames: learned in this segment or taken from the hint; null when unknown.</summary>
    public int? Interval { get; private set; }

    /// <summary>True when <see cref="Interval"/> was measured in this segment (not just a hint).</summary>
    public bool IsIntervalConfirmed { get; private set; }

    public IReadOnlyCollection<uint> KnownKeys => _keys;

    public bool IsKnownKey(uint index) => _keys.Contains(index);

    public void AddKey(uint index)
    {
        if (index < FrameCount)
        {
            _keys.Add(index);
        }
    }

    /// <summary>Records the interval between two key frames read with every frame between them.</summary>
    public void LearnInterval(uint previousKey, uint key)
    {
        if (key <= previousKey)
        {
            return;
        }

        Interval = (int)(key - previousKey);
        IsIntervalConfirmed = true;
    }

    /// <summary>Forgets the interval after a predicted key frame turned out not to be one.</summary>
    public void InvalidateInterval()
    {
        Interval = null;
        IsIntervalConfirmed = false;
    }

    /// <summary>
    /// Frame to start reading from for playback at <paramref name="target"/>: the key frame at or before it when known
    /// or predictable, otherwise a frame <c>fallbackScanFrames</c> before the target.
    /// </summary>
    public uint FindKeyAtOrBefore(uint target)
    {
        target = Math.Min(target, FrameCount - 1);
        var anchor = _keys.GetViewBetween(0, target).Max;
        if (Interval is int interval)
        {
            return anchor + (target - anchor) / (uint)interval * (uint)interval;
        }

        return target - anchor <= _fallbackScanFrames ? anchor : target - _fallbackScanFrames;
    }

    /// <summary>The next known or predicted key frame after <paramref name="index"/>; null when there is none.</summary>
    public uint? FindKeyAfter(uint index)
    {
        if (index >= FrameCount - 1)
        {
            return null;
        }

        uint? best = null;
        var later = _keys.GetViewBetween(index + 1, FrameCount - 1);
        if (later.Count > 0)
        {
            best = later.Min;
        }

        if (Interval is int interval)
        {
            var anchor = _keys.GetViewBetween(0, index).Max;
            var predicted = anchor + ((ulong)(index - anchor) / (uint)interval + 1) * (uint)interval;
            if (predicted < FrameCount && (best is null || predicted < best.Value))
            {
                best = (uint)predicted;
            }
        }

        return best;
    }
}
