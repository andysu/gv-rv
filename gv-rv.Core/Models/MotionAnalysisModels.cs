namespace GvRv.Core.Models;

public sealed record MotionInterval(
    DateTime StartTime,
    DateTime EndTime,
    double PeakScore);

public sealed record SegmentMotionResult(
    string FilePath,
    int CameraId,
    DateTime SegmentStartTime,
    DateTime SegmentEndTime,
    IReadOnlyList<MotionInterval> Intervals,
    int SampledFrames)
{
    public bool HasMotion => Intervals.Count > 0;
}

public sealed record MotionDetectionOptions(
    int GridCols = 32,
    int GridRows = 24,
    int IgnoreTopRows = 2,
    int IgnoreBottomRows = 2,
    int BlockDeltaThreshold = 14,
    double MinActiveBlockRatio = 0.025,
    double MaxActiveBlockRatio = 0.85,
    double SampleStepSeconds = 1.0,
    double MergeGapSeconds = 3.0);
