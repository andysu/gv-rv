using GvRv.Core.Models;
using GvRv.Core.Services;
using Xunit;

namespace GvRv.Tests;

public class TimelineServiceTests
{
    private static ArchiveSegment Seg(int cam, DateTime start, int minutes, string? path = null)
    {
        return new ArchiveSegment(
            cam,
            start,
            start.AddMinutes(minutes),
            path ?? $@"D:\Archive\Cam{cam:D2}\{start:yyyy_MM_dd}\{start:HH_mm_ss}.avi",
            1024);
    }

    [Fact]
    public void FindPositionAt_ResolvesExactSegmentAndOffset_AndHandlesBoundaries()
    {
        var t0 = new DateTime(2026, 11, 28, 14, 20, 0);
        var s1 = Seg(1, t0, 3);
        var s2 = Seg(1, t0.AddMinutes(3), 3); // seamless boundary at 14:23:00
        var service = new TimelineService(new[] { s2, s1 });

        var mid = service.FindPositionAt(1, t0.AddMinutes(1).AddSeconds(40));
        Assert.NotNull(mid);
        Assert.Equal(s1, mid!.Segment);
        Assert.Equal(TimeSpan.FromSeconds(100), mid.Offset);

        // Exact boundary belongs to the second segment with zero offset
        var boundary = service.FindPositionAt(1, t0.AddMinutes(3));
        Assert.NotNull(boundary);
        Assert.Equal(s2, boundary!.Segment);
        Assert.Equal(TimeSpan.Zero, boundary.Offset);

        // Exact end of last segment is outside [Start, End)
        Assert.Null(service.FindPositionAt(1, t0.AddMinutes(6)));
        Assert.Null(service.FindPositionAt(2, t0));
    }

    [Fact]
    public void FindNearestOrNextPosition_JumpsOverGap_AndReturnsNullAfterLastSegment()
    {
        var t0 = new DateTime(2026, 11, 28, 10, 0, 0);
        var s1 = Seg(1, t0, 3);
        var s2 = Seg(1, t0.AddMinutes(10), 3); // 7-minute gap
        var service = new TimelineService(new[] { s1, s2 });

        var inGap = service.FindNearestOrNextPosition(1, t0.AddMinutes(5));
        Assert.NotNull(inGap);
        Assert.Equal(s2, inGap!.Segment);
        Assert.Equal(TimeSpan.Zero, inGap.Offset);

        Assert.Null(service.FindNearestOrNextPosition(1, t0.AddMinutes(15)));
    }

    [Fact]
    public void GetNextAndPreviousSegment_NavigateChronologicallyPerCamera()
    {
        var t0 = new DateTime(2026, 11, 28, 12, 0, 0);
        var s1 = Seg(1, t0, 3);
        var s2 = Seg(1, t0.AddMinutes(3), 3);
        var otherCam = Seg(2, t0.AddMinutes(1), 3);
        var service = new TimelineService(new[] { s1, otherCam, s2 });

        Assert.Equal(s2, service.GetNextSegment(s1));
        Assert.Null(service.GetNextSegment(s2));
        Assert.Equal(s1, service.GetPreviousSegment(s2));
        Assert.Null(service.GetPreviousSegment(s1));
    }

    [Fact]
    public void GetSegmentsForDay_AndAvailableDates_HandleMidnightCrossing()
    {
        var lateNight = new DateTime(2026, 11, 28, 23, 58, 0);
        var crossMidnight = Seg(1, lateNight, 3); // 23:58 -> 00:01 next day
        var service = new TimelineService(new[] { crossMidnight });

        var dates = service.GetAvailableDates(1);
        Assert.Equal(new[] { new DateOnly(2026, 11, 28), new DateOnly(2026, 11, 29) }, dates);

        Assert.Single(service.GetSegmentsForDay(1, new DateOnly(2026, 11, 28)));
        Assert.Single(service.GetSegmentsForDay(1, new DateOnly(2026, 11, 29)));
        Assert.Empty(service.GetSegmentsForDay(1, new DateOnly(2026, 11, 30)));
    }

    [Fact]
    public void GetSegmentsForDay_MultiDayArchive_ReturnsExactDaySlice()
    {
        var list = new List<ArchiveSegment>();
        var startDay = new DateTime(2026, 11, 1, 0, 0, 0);
        for (var day = 0; day < 30; day++)
        {
            var dayBase = startDay.AddDays(day);
            for (var h = 0; h < 24; h += 6)
            {
                list.Add(Seg(1, dayBase.AddHours(h), 3));
            }
        }
        // Overlapping boundary segment right before day 15
        list.Add(Seg(1, startDay.AddDays(14).AddHours(23).AddMinutes(59), 5));

        var service = new TimelineService(list);
        var target = service.GetSegmentsForDay(1, new DateOnly(2026, 11, 16));

        Assert.Equal(5, target.Count);
        Assert.Equal(new DateTime(2026, 11, 15, 23, 59, 0), target[0].StartTime);
        Assert.Empty(service.GetSegmentsForDay(1, new DateOnly(2026, 10, 31)));
        Assert.Empty(service.GetSegmentsForDay(1, new DateOnly(2026, 12, 5)));
    }
}
