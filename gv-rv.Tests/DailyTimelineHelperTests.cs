using GvRv.Core.Models;
using GvRv.Core.Services;
using Xunit;

namespace GvRv.Tests;

public sealed class DailyTimelineHelperTests
{
    [Fact]
    public void BuildTicks_AdaptsStepAndPrecisionDynamicallyToWidthAndZoom()
    {
        var wideFullDay = DailyTimelineHelper.BuildTicks(0, DailyTimelineHelper.FullDaySeconds, 1200);
        var narrowFullDay = DailyTimelineHelper.BuildTicks(0, DailyTimelineHelper.FullDaySeconds, 480);

        var wideMajor = wideFullDay.Where(static t => t.IsMajor).ToList();
        var narrowMajor = narrowFullDay.Where(static t => t.IsMajor).ToList();

        Assert.True(wideMajor.Count > narrowMajor.Count);
        Assert.Contains(wideMajor, static t => t.Label == "00:00");
        Assert.Contains(wideMajor, static t => t.Label == "12:00");
        Assert.Contains(wideMajor, static t => t.Label == "24:00");

        // Zoomed into a 5-minute window: labels automatically include seconds (HH:mm:ss).
        var zoomed = DailyTimelineHelper.BuildTicks(10 * 3600, 10 * 3600 + 300, 1000);
        var zoomedMajor = zoomed.Where(static t => t.IsMajor).ToList();
        Assert.True(zoomedMajor.Count >= 4);
        Assert.All(zoomedMajor, static tick => Assert.Matches(@"^\d{2}:\d{2}:\d{2}$", tick.Label!));
    }

    [Fact]
    public void ZoomAroundRatio_PreservesCursorTimestampAndRespectsDayBounds()
    {
        var (start1, end1) = DailyTimelineHelper.ZoomAroundRatio(0, DailyTimelineHelper.FullDaySeconds, 0.5, 4.0);
        var mid1 = (start1 + end1) * 0.5;
        Assert.Equal(43200.0, mid1, precision: 3);
        Assert.Equal(21600.0, end1 - start1, precision: 3);

        var (startMin, endMin) = DailyTimelineHelper.ZoomAroundRatio(start1, end1, 0.5, 10000.0);
        Assert.Equal(DailyTimelineHelper.MinViewSpanSeconds, endMin - startMin, precision: 3);

        var (startMax, endMax) = DailyTimelineHelper.ZoomAroundRatio(startMin, endMin, 0.25, 0.0001);
        Assert.Equal(0.0, startMax, precision: 3);
        Assert.Equal(DailyTimelineHelper.FullDaySeconds, endMax, precision: 3);
    }

    [Fact]
    public void ProjectAndHitTest_DetectsExactAndVisualGreenSegmentsAccurately()
    {
        var date = new DateOnly(2026, 11, 29);
        var start = new DateTime(2026, 11, 29, 12, 0, 0);
        var seg = new ArchiveSegment(
            CameraId: 1,
            StartTime: start,
            EndTime: start.AddMinutes(3),
            FilePath: @"C:\rec\cam01\clip.avi",
            FileSizeBytes: 12345);

        // Actual inspected duration is 6 seconds instead of 3-minute default.
        var projected = DailyTimelineHelper.ProjectSegments(
            [seg],
            date,
            0,
            DailyTimelineHelper.FullDaySeconds,
            1200,
            _ => TimeSpan.FromSeconds(6));

        var item = Assert.Single(projected);
        Assert.Equal(start.AddSeconds(6), item.EffectiveEndTime);
        Assert.True(item.EndX - item.StartX >= 2.49);

        // Click slightly toward the right edge of the minimum-width green bar -> still hits green & snaps seekTime inside [StartTime, EffectiveEndTime].
        var visualClickX = item.EndX - 0.1;
        var greenHit = DailyTimelineHelper.HitTest(projected, date, 0, DailyTimelineHelper.FullDaySeconds, visualClickX, 1200);
        Assert.True(greenHit.IsOnGreenSegment);
        Assert.Same(seg, greenHit.HitSegment);
        Assert.InRange(greenHit.SeekTime, seg.StartTime, item.EffectiveEndTime);

        // Click well away from the green bar -> outside green segment.
        var emptyHit = DailyTimelineHelper.HitTest(projected, date, 0, DailyTimelineHelper.FullDaySeconds, 100.0, 1200);
        Assert.False(emptyHit.IsOnGreenSegment);
        Assert.Null(emptyHit.HitSegment);
    }

    [Fact]
    public void ProjectMotionIntervalsAndFindNextMotionStart_ProjectsAndWraps()
    {
        var date = new DateOnly(2026, 12, 4);
        var m1 = new MotionInterval(new DateTime(2026, 12, 4, 2, 0, 0), new DateTime(2026, 12, 4, 2, 0, 5), 0.12);
        var m2 = new MotionInterval(new DateTime(2026, 12, 4, 14, 0, 0), new DateTime(2026, 12, 4, 14, 0, 8), 0.25);

        var spans = DailyTimelineHelper.ProjectMotionIntervals([m1, m2], date, 0, DailyTimelineHelper.FullDaySeconds, 1200);
        Assert.Equal(2, spans.Count);
        Assert.True(spans[0].EndX - spans[0].StartX >= 2.99);

        Assert.Equal(m2.StartTime, DailyTimelineHelper.FindNextMotionStart([m1, m2], new DateTime(2026, 12, 4, 2, 0, 1)));
        Assert.Equal(m1.StartTime, DailyTimelineHelper.FindNextMotionStart([m1, m2], new DateTime(2026, 12, 4, 15, 0, 0)));
    }

    [Fact]
    public void FilterSegmentsInView_ReturnsOnlySegmentsIntersectingViewWindow()
    {
        var date = new DateOnly(2026, 12, 4);
        var s1 = new ArchiveSegment(1, new DateTime(2026, 12, 4, 1, 0, 0), new DateTime(2026, 12, 4, 1, 3, 0), "a.avi", 100);
        var s2 = new ArchiveSegment(1, new DateTime(2026, 12, 4, 8, 30, 0), new DateTime(2026, 12, 4, 8, 33, 0), "b.avi", 100);
        var s3 = new ArchiveSegment(1, new DateTime(2026, 12, 4, 14, 0, 0), new DateTime(2026, 12, 4, 14, 3, 0), "c.avi", 100);

        // Window 08:00..09:00 -> only s2
        var filtered = DailyTimelineHelper.FilterSegmentsInView([s1, s2, s3], date, 8 * 3600, 9 * 3600);
        var match = Assert.Single(filtered);
        Assert.Same(s2, match);
    }
}
