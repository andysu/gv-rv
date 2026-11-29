using GvRv.Core.Models;
using GvRv.Core.Services;
using Xunit;

namespace GvRv.Tests;

public class ArchiveSessionControllerTests
{
    [Fact]
    public void LoadIndex_AndLayoutSwitching_UpdatesVisibleCamerasAndResolvesPositions()
    {
        var t0 = new DateTime(2026, 11, 28, 14, 0, 0);
        var segments = new[]
        {
            new ArchiveSegment(1, t0, t0.AddMinutes(3), @"D:\Cam01\14_00_00.avi", 1000),
            new ArchiveSegment(1, t0.AddMinutes(3), t0.AddMinutes(6), @"D:\Cam01\14_03_00.avi", 1000),
            new ArchiveSegment(2, t0, t0.AddMinutes(3), @"D:\Cam02\14_00_00.avi", 1000),
            new ArchiveSegment(3, t0, t0.AddMinutes(3), @"D:\Cam03\14_00_00.avi", 1000),
            new ArchiveSegment(4, t0, t0.AddMinutes(3), @"D:\Cam04\14_00_00.avi", 1000),
            new ArchiveSegment(5, t0, t0.AddMinutes(3), @"D:\Cam05\14_00_00.avi", 1000)
        };

        var controller = new ArchiveSessionController();
        controller.LoadIndex(new ArchiveIndexResult(segments, Array.Empty<string>(), TimeSpan.FromMilliseconds(10)));

        Assert.Equal(1, controller.PrimaryCameraId);
        Assert.Equal(new DateOnly(2026, 11, 28), controller.SelectedDate);

        controller.SetLayoutMode(GridLayoutMode.Single);
        controller.SelectPrimaryCamera(3);
        Assert.Equal(new[] { 3 }, controller.GetVisibleCameraIds());

        controller.SetLayoutMode(GridLayoutMode.Quad);
        Assert.Equal(new[] { 3, 1, 2, 4 }, controller.GetVisibleCameraIds());

        var positions = controller.ResolvePositionsAt(t0.AddMinutes(1));
        Assert.Equal(4, positions.Count);
        Assert.Equal(TimeSpan.FromMinutes(1), positions[1]!.Offset);

        var next = controller.GetNextSegment(segments[0]);
        Assert.Equal(segments[1], next);
    }

    [Fact]
    public void SetSpeedRatio_RejectsNonPositiveValues()
    {
        var controller = new ArchiveSessionController();
        controller.SetSpeedRatio(4.0);
        Assert.Equal(4.0, controller.SpeedRatio);

        Assert.Throws<ArgumentOutOfRangeException>(() => controller.SetSpeedRatio(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => controller.SetSpeedRatio(-2));
    }

    [Fact]
    public void PrimaryCameraDatesAndSameDaySequence_WorkCorrectly()
    {
        var day1 = new DateOnly(2026, 11, 28);
        var day2 = new DateOnly(2026, 11, 29);
        var d1t1 = day1.ToDateTime(new TimeOnly(10, 0, 0));
        var d1t2 = day1.ToDateTime(new TimeOnly(10, 3, 0));
        var d2t1 = day2.ToDateTime(new TimeOnly(9, 0, 0));

        var segments = new[]
        {
            new ArchiveSegment(1, d1t1, d1t1.AddMinutes(3), @"D:\Cam01\10_00_00.avi", 1000),
            new ArchiveSegment(1, d1t2, d1t2.AddMinutes(3), @"D:\Cam01\10_03_00.avi", 1000),
            new ArchiveSegment(1, d2t1, d2t1.AddMinutes(3), @"D:\Cam01\09_00_00.avi", 1000),
            new ArchiveSegment(2, d2t1, d2t1.AddMinutes(3), @"D:\Cam02\09_00_00.avi", 1000)
        };

        var controller = new ArchiveSessionController();
        controller.LoadIndex(new ArchiveIndexResult(segments, Array.Empty<string>(), TimeSpan.FromMilliseconds(5)));

        controller.SelectPrimaryCamera(2);
        Assert.Equal(new[] { day2 }, controller.GetAvailableDatesForPrimaryCamera());

        controller.SelectPrimaryCamera(1);
        Assert.Equal(new[] { day1, day2 }, controller.GetAvailableDatesForPrimaryCamera());

        var day1Segments = controller.GetSegmentsForPrimaryCameraOnDate(day1);
        Assert.Equal(2, day1Segments.Count);
        Assert.Equal(segments[1], controller.GetNextSegmentInDay(segments[0], day1));
        Assert.Null(controller.GetNextSegmentInDay(segments[1], day1));
    }
}
