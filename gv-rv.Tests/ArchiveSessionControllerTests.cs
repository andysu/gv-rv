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
}
