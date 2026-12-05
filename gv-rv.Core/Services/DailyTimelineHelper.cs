using GvRv.Core.Models;

namespace GvRv.Core.Services;

/// <summary>
/// Pure math and hit-testing helpers for the interactive 24-hour daily timeline ruler and cursor legend.
/// </summary>
public static class DailyTimelineHelper
{
    public const double FullDaySeconds = 86400.0;
    public const double MinViewSpanSeconds = 60.0;
    private const double MinMajorLabelSpacingPx = 68.0;
    private const double MinSegmentVisualWidthPx = 2.5;

    private static readonly int[] MajorTickStepsSeconds =
    [
        5, 10, 15, 30,
        60, 120, 300, 600, 900, 1800,
        3600, 7200, 10800, 14400, 21600, 28800, 43200
    ];

    public sealed record TimelineTick(double X, double SecondsOfDay, bool IsMajor, string? Label);

    public sealed record ProjectedSegment(
        ArchiveSegment Segment,
        DateTime EffectiveEndTime,
        double StartSec,
        double EndSec,
        double StartX,
        double EndX);

    public sealed record TimelineHoverInfo(
        double X,
        DateTime HoverTime,
        DateTime SeekTime,
        bool IsOnGreenSegment,
        ArchiveSegment? HitSegment,
        DateTime? HitSegmentEndTime);

    public static (double StartSec, double EndSec) ZoomAroundRatio(
        double currentStartSec,
        double currentEndSec,
        double cursorRatio,
        double zoomFactor)
    {
        var span = Math.Clamp(currentEndSec - currentStartSec, MinViewSpanSeconds, FullDaySeconds);
        var clampedRatio = Math.Clamp(cursorRatio, 0.0, 1.0);
        var clampedFactor = zoomFactor <= 0 ? 1.0 : zoomFactor;

        var anchorSec = currentStartSec + clampedRatio * span;
        var newSpan = Math.Clamp(span / clampedFactor, MinViewSpanSeconds, FullDaySeconds);
        var newStart = Math.Clamp(anchorSec - clampedRatio * newSpan, 0.0, FullDaySeconds - newSpan);
        return (newStart, newStart + newSpan);
    }

    public static (double StartSec, double EndSec) PanByDeltaRatio(
        double currentStartSec,
        double currentEndSec,
        double deltaPixels,
        double pixelWidth)
    {
        if (pixelWidth <= 0)
        {
            return (currentStartSec, currentEndSec);
        }

        var span = Math.Clamp(currentEndSec - currentStartSec, MinViewSpanSeconds, FullDaySeconds);
        var deltaSec = -(deltaPixels / pixelWidth) * span;
        var newStart = Math.Clamp(currentStartSec + deltaSec, 0.0, FullDaySeconds - span);
        return (newStart, newStart + span);
    }

    public static int SelectMajorTickStepSeconds(double viewSpanSeconds, double pixelWidth)
    {
        if (viewSpanSeconds <= 0 || pixelWidth <= 0)
        {
            return 7200;
        }

        var pxPerSec = pixelWidth / viewSpanSeconds;
        foreach (var step in MajorTickStepsSeconds)
        {
            if (step * pxPerSec >= MinMajorLabelSpacingPx)
            {
                return step;
            }
        }

        return MajorTickStepsSeconds[^1];
    }

    public static int SelectMinorTickStepSeconds(int majorStepSeconds) => majorStepSeconds switch
    {
        >= 43200 => 7200,
        28800 => 7200,
        21600 => 3600,
        14400 => 3600,
        10800 => 1800,
        7200 => 1800,
        3600 => 900,
        1800 => 300,
        900 => 300,
        600 => 120,
        300 => 60,
        120 => 30,
        60 => 15,
        30 => 5,
        15 => 5,
        10 => 2,
        _ => 1
    };

    public static IReadOnlyList<TimelineTick> BuildTicks(
        double viewStartSec,
        double viewEndSec,
        double pixelWidth)
    {
        var span = viewEndSec - viewStartSec;
        if (span <= 0 || pixelWidth <= 0)
        {
            return Array.Empty<TimelineTick>();
        }

        var majorStep = SelectMajorTickStepSeconds(span, pixelWidth);
        var minorStep = SelectMinorTickStepSeconds(majorStep);
        var pxPerSec = pixelWidth / span;
        var drawMinor = minorStep * pxPerSec >= 8.0;
        var step = drawMinor ? minorStep : majorStep;
        var showSeconds = majorStep < 60;

        var firstSec = (long)Math.Ceiling(viewStartSec / step) * step;
        var lastSec = (long)Math.Floor(viewEndSec / step) * step;

        var ticks = new List<TimelineTick>((int)Math.Max(4, (lastSec - firstSec) / step + 2));
        for (var sec = firstSec; sec <= lastSec; sec += step)
        {
            if (sec < 0 || sec > (long)FullDaySeconds)
            {
                continue;
            }

            var x = ((sec - viewStartSec) / span) * pixelWidth;
            var isMajor = sec % majorStep == 0;
            string? label = null;
            if (isMajor)
            {
                label = FormatTickLabel(sec, showSeconds);
            }

            ticks.Add(new TimelineTick(x, sec, isMajor, label));
        }

        return ticks;
    }

    public static string FormatTickLabel(long secondsOfDay, bool includeSeconds)
    {
        if (secondsOfDay >= (long)FullDaySeconds)
        {
            return includeSeconds ? "24:00:00" : "24:00";
        }

        var ts = TimeSpan.FromSeconds(Math.Max(0, secondsOfDay));
        return includeSeconds
            ? ts.ToString(@"hh\:mm\:ss")
            : ts.ToString(@"hh\:mm");
    }

    public static IReadOnlyList<ProjectedSegment> ProjectSegments(
        IReadOnlyList<ArchiveSegment> daySegments,
        DateOnly date,
        double viewStartSec,
        double viewEndSec,
        double pixelWidth,
        Func<ArchiveSegment, TimeSpan?>? durationOverride = null)
    {
        var span = viewEndSec - viewStartSec;
        if (daySegments.Count == 0 || span <= 0 || pixelWidth <= 0)
        {
            return Array.Empty<ProjectedSegment>();
        }

        var dayStart = date.ToDateTime(TimeOnly.MinValue);
        var projected = new List<ProjectedSegment>(daySegments.Count);

        foreach (var seg in daySegments)
        {
            var effectiveDuration = durationOverride?.Invoke(seg);
            var duration = effectiveDuration.HasValue && effectiveDuration.Value > TimeSpan.Zero
                ? effectiveDuration.Value
                : seg.Duration;
            if (duration <= TimeSpan.Zero)
            {
                duration = TimeSpan.FromSeconds(1);
            }

            var effectiveEnd = seg.StartTime + duration;
            var startSec = Math.Max(0.0, (seg.StartTime - dayStart).TotalSeconds);
            var endSec = Math.Min(FullDaySeconds, (effectiveEnd - dayStart).TotalSeconds);
            if (endSec <= startSec)
            {
                endSec = Math.Min(FullDaySeconds, startSec + 1.0);
            }

            if (endSec < viewStartSec || startSec > viewEndSec)
            {
                continue;
            }

            var clampedStart = Math.Max(viewStartSec, startSec);
            var clampedEnd = Math.Min(viewEndSec, endSec);
            var x1 = ((clampedStart - viewStartSec) / span) * pixelWidth;
            var rawX2 = ((clampedEnd - viewStartSec) / span) * pixelWidth;
            var x2 = Math.Min(pixelWidth, Math.Max(x1 + MinSegmentVisualWidthPx, rawX2));
            if (x2 < x1 + MinSegmentVisualWidthPx && pixelWidth >= MinSegmentVisualWidthPx)
            {
                x1 = Math.Max(0.0, x2 - MinSegmentVisualWidthPx);
            }

            projected.Add(new ProjectedSegment(seg, effectiveEnd, startSec, endSec, x1, x2));
        }

        return projected;
    }

    public static TimelineHoverInfo HitTest(
        IReadOnlyList<ProjectedSegment> projectedSegments,
        DateOnly date,
        double viewStartSec,
        double viewEndSec,
        double mouseX,
        double pixelWidth,
        double visualTolerancePx = 2.0)
    {
        var span = Math.Max(1.0, viewEndSec - viewStartSec);
        var clampedX = pixelWidth > 0 ? Math.Clamp(mouseX, 0.0, pixelWidth) : 0.0;
        var ratio = pixelWidth > 0 ? clampedX / pixelWidth : 0.0;
        var hoverSec = Math.Clamp(viewStartSec + ratio * span, 0.0, FullDaySeconds - 0.001);

        var dayStart = date.ToDateTime(TimeOnly.MinValue);
        var hoverTime = dayStart.AddSeconds(hoverSec);

        // 1. Exact timestamp containment takes top priority.
        ProjectedSegment? exactHit = null;
        foreach (var proj in projectedSegments)
        {
            if (hoverSec >= proj.StartSec && hoverSec <= proj.EndSec)
            {
                exactHit = proj;
                break;
            }
        }

        if (exactHit is not null)
        {
            return new TimelineHoverInfo(
                clampedX,
                hoverTime,
                hoverTime,
                IsOnGreenSegment: true,
                exactHit.Segment,
                exactHit.EffectiveEndTime);
        }

        // 2. Fall back to visual green bar bounds so narrow (e.g. 2.5px) segments are reliably clickable.
        ProjectedSegment? visualHit = null;
        var bestDistance = double.MaxValue;
        foreach (var proj in projectedSegments)
        {
            if (clampedX >= proj.StartX - visualTolerancePx && clampedX <= proj.EndX + visualTolerancePx)
            {
                var mid = (proj.StartX + proj.EndX) * 0.5;
                var dist = Math.Abs(clampedX - mid);
                if (dist < bestDistance)
                {
                    bestDistance = dist;
                    visualHit = proj;
                }
            }
        }

        if (visualHit is not null)
        {
            var clampedSeekSec = Math.Clamp(
                hoverSec,
                visualHit.StartSec,
                Math.Max(visualHit.StartSec, visualHit.EndSec - 0.1));
            var seekTime = dayStart.AddSeconds(clampedSeekSec);
            return new TimelineHoverInfo(
                clampedX,
                hoverTime,
                seekTime,
                IsOnGreenSegment: true,
                visualHit.Segment,
                visualHit.EffectiveEndTime);
        }

        return new TimelineHoverInfo(
            clampedX,
            hoverTime,
            hoverTime,
            IsOnGreenSegment: false,
            HitSegment: null,
            HitSegmentEndTime: null);
    }

    public static IReadOnlyList<(double StartX, double EndX)> ProjectMotionIntervals(
        IReadOnlyList<MotionInterval> intervals,
        DateOnly date,
        double viewStartSec,
        double viewEndSec,
        double pixelWidth)
    {
        var span = viewEndSec - viewStartSec;
        if (intervals.Count == 0 || span <= 0 || pixelWidth <= 0)
        {
            return Array.Empty<(double, double)>();
        }

        var dayStart = date.ToDateTime(TimeOnly.MinValue);
        var projected = new List<(double, double)>(intervals.Count);

        foreach (var interval in intervals)
        {
            var startSec = Math.Max(0.0, (interval.StartTime - dayStart).TotalSeconds);
            var endSec = Math.Min(FullDaySeconds, (interval.EndTime - dayStart).TotalSeconds);
            if (endSec <= startSec)
            {
                endSec = Math.Min(FullDaySeconds, startSec + 1.0);
            }

            if (endSec < viewStartSec || startSec > viewEndSec)
            {
                continue;
            }

            var clampedStart = Math.Max(viewStartSec, startSec);
            var clampedEnd = Math.Min(viewEndSec, endSec);
            var x1 = ((clampedStart - viewStartSec) / span) * pixelWidth;
            var rawX2 = ((clampedEnd - viewStartSec) / span) * pixelWidth;
            var x2 = Math.Min(pixelWidth, Math.Max(x1 + 3.0, rawX2));
            if (x2 < x1 + 3.0 && pixelWidth >= 3.0)
            {
                x1 = Math.Max(0.0, x2 - 3.0);
            }

            projected.Add((x1, x2));
        }

        return projected;
    }

    public static DateTime? FindNextMotionStart(
        IReadOnlyList<MotionInterval> intervals,
        DateTime afterTime)
    {
        if (intervals.Count == 0)
        {
            return null;
        }

        DateTime? earliest = null;
        DateTime? next = null;

        foreach (var interval in intervals)
        {
            if (earliest is null || interval.StartTime < earliest.Value)
            {
                earliest = interval.StartTime;
            }

            if (interval.StartTime > afterTime.AddMilliseconds(500) &&
                (next is null || interval.StartTime < next.Value))
            {
                next = interval.StartTime;
            }
        }

        return next ?? earliest;
    }

    public static IReadOnlyList<ArchiveSegment> FilterSegmentsInView(
        IReadOnlyList<ArchiveSegment> daySegments,
        DateOnly date,
        double viewStartSec,
        double viewEndSec,
        Func<ArchiveSegment, TimeSpan?>? durationOverride = null)
    {
        if (daySegments.Count == 0 || viewEndSec <= viewStartSec)
        {
            return Array.Empty<ArchiveSegment>();
        }

        var dayStart = date.ToDateTime(TimeOnly.MinValue);
        var filtered = new List<ArchiveSegment>(daySegments.Count);

        foreach (var seg in daySegments)
        {
            var effectiveDuration = durationOverride?.Invoke(seg);
            var duration = effectiveDuration.HasValue && effectiveDuration.Value > TimeSpan.Zero
                ? effectiveDuration.Value
                : seg.Duration;
            if (duration <= TimeSpan.Zero)
            {
                duration = TimeSpan.FromSeconds(1);
            }

            var startSec = Math.Max(0.0, (seg.StartTime - dayStart).TotalSeconds);
            var endSec = Math.Min(FullDaySeconds, (seg.StartTime + duration - dayStart).TotalSeconds);
            if (endSec <= startSec)
            {
                endSec = Math.Min(FullDaySeconds, startSec + 1.0);
            }

            if (endSec >= viewStartSec && startSec <= viewEndSec)
            {
                filtered.Add(seg);
            }
        }

        return filtered;
    }
}
