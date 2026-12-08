using GvRv.Core.Services;

namespace GvRv.Avalonia;

/// <summary>
/// Whether a local recording is intact and how long it is. A damaged file (cut off while recording, no index)
/// still plays from the frames it has, so its length is read from those frames.
/// </summary>
public static class SegmentInspection
{
    public readonly record struct Result(bool IsDamaged, TimeSpan? Duration);

    public static Result Inspect(string path)
    {
        var inspection = AviRepairService.InspectAvi(path);
        if (inspection.IsHealthy)
        {
            return new Result(false, inspection.Duration);
        }

        try
        {
            return new Result(true, Length(AviFrameIndex.Read(path)));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new Result(true, null);
        }
    }

    /// <summary>Time of the last frame plus one frame step; null without frames.</summary>
    public static TimeSpan? Length(AviFrameIndex index)
    {
        if (index.Frames.Count == 0)
        {
            return null;
        }

        var step = index.Fps > 0 ? TimeSpan.FromSeconds(1 / index.Fps) : TimeSpan.Zero;
        if (index.FrameTimes is { Count: > 0 } times)
        {
            return times[^1] + step;
        }

        return index.Fps > 0 ? TimeSpan.FromSeconds(index.Frames.Count / index.Fps) : null;
    }
}
