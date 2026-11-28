using GvRv.Core.Services;
using Xunit;

namespace GvRv.Tests;

public sealed class ArchiveIndexerTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "gv-rv-tests-" + Guid.NewGuid().ToString("N"));

    public ArchiveIndexerTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public async Task IndexAsync_SortsByCameraAndTime_ClampsEndTime_AndSkipsEmptyOrInvalid()
    {
        CreateDummyAvi("Cam02", "2026_11_28", "10_00_00.avi", 1024);
        CreateDummyAvi("Cam01", "2026_11_28", "10_02_00.avi", 2048);
        CreateDummyAvi("Cam01", "2026_11_28", "10_00_00.avi", 2048);
        CreateDummyAvi("Cam01", "2026_11_28", "empty.avi", 0);
        CreateDummyAvi("Cam01", "2026_11_28", "unparseable.avi", 512);
        CreateDummyAvi("Cam01", "2026_11_28", "readme.txt", 100);

        var indexer = new ArchiveIndexer(TimeSpan.FromMinutes(3));
        var result = await indexer.IndexAsync(_tempRoot);

        Assert.Equal(3, result.Segments.Count);
        Assert.Equal(2, result.SkippedFiles.Count);

        Assert.Equal(1, result.Segments[0].CameraId);
        Assert.Equal(new DateTime(2026, 11, 28, 10, 0, 0, DateTimeKind.Local), result.Segments[0].StartTime);
        // Clamped to next segment start (2 minutes instead of default 3 minutes)
        Assert.Equal(new DateTime(2026, 11, 28, 10, 2, 0, DateTimeKind.Local), result.Segments[0].EndTime);

        Assert.Equal(1, result.Segments[1].CameraId);
        Assert.Equal(new DateTime(2026, 11, 28, 10, 5, 0, DateTimeKind.Local), result.Segments[1].EndTime);

        Assert.Equal(2, result.Segments[2].CameraId);
    }

    [Fact]
    public async Task IndexAsync_HandlesManySegmentsAcrossEightCameras()
    {
        var baseTime = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Local);
        for (var cam = 1; cam <= 8; cam++)
        {
            var camDir = $"Cam{cam:D2}";
            for (var i = 0; i < 150; i++)
            {
                var dt = baseTime.AddMinutes(i * 3);
                CreateDummyAvi(camDir, dt.ToString("yyyy_MM_dd"), dt.ToString("HH_mm_ss") + ".avi", 512);
            }
        }

        var indexer = new ArchiveIndexer();
        var result = await indexer.IndexAsync(_tempRoot);

        Assert.Equal(1200, result.Segments.Count);
        Assert.Empty(result.SkippedFiles);
    }

    private void CreateDummyAvi(string camDir, string dateDir, string fileName, int sizeBytes)
    {
        var dir = Path.Combine(_tempRoot, camDir, dateDir);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, fileName);
        File.WriteAllBytes(path, sizeBytes > 0 ? new byte[sizeBytes] : Array.Empty<byte>());
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }
}
