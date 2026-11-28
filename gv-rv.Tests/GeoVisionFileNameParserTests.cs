using GvRv.Core.Services;
using Xunit;

namespace GvRv.Tests;

public class GeoVisionFileNameParserTests
{
    [Theory]
    [InlineData(@"D:\Archive\Cam01\2026_11_28\14_22_40.avi", 1, 2026, 11, 28, 14, 22, 40)]
    [InlineData(@"D:\Archive\Cam8\20261128\Event_14_22_40.avi", 8, 2026, 11, 28, 14, 22, 40)]
    [InlineData(@"D:\Archive\Cam03\Event20261128142240001.avi", 3, 2026, 11, 28, 14, 22, 40)]
    [InlineData(@"D:\Archive\Cam05_20261128_142240.avi", 5, 2026, 11, 28, 14, 22, 40)]
    [InlineData(@"D:\Archive\2026-11-28\CH02\2026-11-28_14-22-40.avi", 2, 2026, 11, 28, 14, 22, 40)]
    [InlineData(@"D:\Archive\Cam04\Event20261128\142240.avi", 4, 2026, 11, 28, 14, 22, 40)]
    public void TryParse_ValidGeoVisionPaths_ExtractsCameraAndTimestamp(
        string path,
        int expectedCamera,
        int year, int month, int day,
        int hour, int minute, int second)
    {
        var normalizedPath = path.Replace('\\', Path.DirectorySeparatorChar);

        var ok = GeoVisionFileNameParser.TryParse(normalizedPath, out var info);

        Assert.True(ok);
        Assert.NotNull(info);
        Assert.Equal(expectedCamera, info!.CameraId);
        Assert.Equal(new DateTime(year, month, day, hour, minute, second, DateTimeKind.Local), info.StartTime);
    }

    [Theory]
    [InlineData(@"D:\Archive\Cam01\2026_11_28\14_22_40.mp4")]
    [InlineData(@"D:\Archive\2026_11_28\14_22_40.avi")]
    [InlineData(@"D:\Archive\Cam01\invalid_name.avi")]
    [InlineData(@"D:\Archive\Cam01\2026_13_45\25_61_99.avi")]
    [InlineData("")]
    public void TryParse_InvalidOrUnsupportedPaths_ReturnsFalse(string path)
    {
        var normalizedPath = path.Replace('\\', Path.DirectorySeparatorChar);

        var ok = GeoVisionFileNameParser.TryParse(normalizedPath, out var info);

        Assert.False(ok);
        Assert.Null(info);
    }
}
