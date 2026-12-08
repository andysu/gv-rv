using GvRv.Avalonia.ViewModels;
using GvRv.Core.Models;
using GvRv.Core.Services;
using static GvRv.Core.Services.DailyTimelineHelper;

namespace GvRv.Avalonia;

/// <summary>Visible part of the daily timeline and what a click on it means (as in the WPF gv-rv).</summary>
public sealed class TimelineView
{
    private const double ZoomStep = 1.6;

    public double StartSec { get; private set; }

    public double EndSec { get; private set; } = FullDaySeconds;

    public bool IsZoomed => StartSec > 0.5 || EndSec < FullDaySeconds - 0.5;

    public void Reset() => (StartSec, EndSec) = (0, FullDaySeconds);

    /// <summary>The wheel zooms around the point under the cursor.</summary>
    public void Zoom(double cursorRatio, bool zoomIn) =>
        (StartSec, EndSec) = ZoomAroundRatio(StartSec, EndSec, cursorRatio, zoomIn ? ZoomStep : 1 / ZoomStep);

    /// <summary>Dragging moves the view from the position it had when the drag started.</summary>
    public void PanFrom(double startSec, double endSec, double deltaPixels, double pixelWidth) =>
        (StartSec, EndSec) = PanByDeltaRatio(startSec, endSec, deltaPixels, pixelWidth);

    /// <summary>Neighbouring recordings closer than half a pixel are drawn as one bar.</summary>
    public static IReadOnlyList<(double StartX, double EndX)> MergeSpans(IReadOnlyList<ProjectedSegment> projected)
    {
        var result = new List<(double StartX, double EndX)>();
        foreach (var segment in projected.OrderBy(p => p.StartX))
        {
            if (result.Count > 0 && segment.StartX <= result[^1].EndX + 0.5)
            {
                if (segment.EndX > result[^1].EndX)
                {
                    result[^1] = (result[^1].StartX, segment.EndX);
                }
            }
            else
            {
                result.Add((segment.StartX, segment.EndX));
            }
        }

        return result;
    }

    /// <summary>A click at the very end of a recording opens it 200 ms before the end, so there is a frame to show.</summary>
    public static DateTime SeekTime(TimelineHoverInfo hit)
    {
        if (hit is { IsOnGreenSegment: true, HitSegment: { } segment } && hit.SeekTime >= segment.EndTime)
        {
            return segment.EndTime > segment.StartTime.AddMilliseconds(200)
                ? segment.EndTime.AddMilliseconds(-200)
                : segment.StartTime;
        }

        return hit.SeekTime;
    }

    /// <summary>Whether <paramref name="time"/> falls into one of the motion intervals.</summary>
    public static bool IsInMotion(IReadOnlyList<MotionInterval> intervals, DateTime time) =>
        intervals.Any(i => time >= i.StartTime && time <= i.EndTime);

    /// <summary>Second line of the cursor legend: the recording under the cursor, or that there is none.</summary>
    public static string LegendDetail(TimelineHoverInfo hit, Func<string, string> text, bool inMotion = false)
    {
        if (hit is not { IsOnGreenSegment: true, HitSegment: { } segment })
        {
            return text("TimelineLegendNoVideo");
        }

        var motion = inMotion ? $" · {text("MotionDetectedSuffix")}" : string.Empty;

        // Whole seconds rounded as in the recordings tree, so both show the same duration.
        var end = hit.HitSegmentEndTime ?? segment.EndTime;
        var duration = TimeSpan.FromSeconds(Math.Round(Math.Max(0, (end - segment.StartTime).TotalSeconds)));
        var shownEnd = segment.StartTime + duration;
        return $"{text("TimelineLegendHasVideo")}: {segment.StartTime:HH:mm:ss} – {shownEnd:HH:mm:ss} ({SegmentText.FormatDuration(duration)}){motion}";
    }
}
