using GvRv.Core.Models;
using GvRv.Core.Services;
using Xunit;

namespace GvRv.Tests;

public class MotionDetectorTests
{
    [Fact]
    public void DownsampleAndComputeMotionScore_IgnoresOsdMarginsAndDetectsRealChange()
    {
        const int w = 64;
        const int h = 48;
        const int stride = w * 3;
        var frameA = new byte[stride * h];
        var frameB = new byte[stride * h];

        // Change only top OSD band (rows 0..3) -> must be ignored by default ignoreTopRows=2 on 24-row grid
        for (var y = 0; y < 4; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var px = y * stride + x * 3;
                frameB[px] = 255;
                frameB[px + 1] = 255;
                frameB[px + 2] = 255;
            }
        }

        var gridA = MotionDetector.DownsampleBgr24ToLumaGrid(frameA, w, h, stride);
        var gridBOsdOnly = MotionDetector.DownsampleBgr24ToLumaGrid(frameB, w, h, stride);
        Assert.Equal(0.0, MotionDetector.ComputeMotionScore(gridA, gridBOsdOnly));

        // Now change a 16x16 region in the middle of the frame
        for (var y = 16; y < 32; y++)
        {
            for (var x = 20; x < 36; x++)
            {
                var px = y * stride + x * 3;
                frameB[px] = 200;
                frameB[px + 1] = 200;
                frameB[px + 2] = 200;
            }
        }

        var gridBMotion = MotionDetector.DownsampleBgr24ToLumaGrid(frameB, w, h, stride);
        var score = MotionDetector.ComputeMotionScore(gridA, gridBMotion);
        Assert.True(score > 0.05 && score < 0.5, $"Unexpected motion score: {score}");
    }

    [Fact]
    public void ExtractIntervals_MergesNearbyMotionAndFiltersIrFlash()
    {
        var t0 = new DateTime(2026, 12, 4, 8, 0, 0);
        var tEnd = t0.AddSeconds(30);
        var samples = new List<(DateTime, double)>
        {
            (t0.AddSeconds(1), 0.005), // noise
            (t0.AddSeconds(3), 0.08),  // motion 1
            (t0.AddSeconds(5), 0.12),  // merged into motion 1
            (t0.AddSeconds(12), 0.96), // full-frame IR flash -> filtered out
            (t0.AddSeconds(20), 0.15), // motion 2
        };

        var intervals = MotionDetector.ExtractIntervals(samples, t0, tEnd);

        Assert.Equal(2, intervals.Count);
        Assert.Equal(t0.AddSeconds(3), intervals[0].StartTime);
        Assert.Equal(t0.AddSeconds(6.5), intervals[0].EndTime);
        Assert.Equal(0.12, intervals[0].PeakScore, 3);
        Assert.Equal(t0.AddSeconds(20), intervals[1].StartTime);
    }
}
