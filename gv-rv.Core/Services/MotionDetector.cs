using GvRv.Core.Models;

namespace GvRv.Core.Services;

/// <summary>
/// Pure luma-grid motion detector that ignores OSD margins and filters full-frame IR/exposure flashes.
/// </summary>
public static class MotionDetector
{
    public static byte[] DownsampleBgr24ToLumaGrid(
        ReadOnlySpan<byte> bgr24,
        int width,
        int height,
        int stride,
        int gridCols = 32,
        int gridRows = 24)
    {
        if (width <= 0 || height <= 0 || stride < width * 3 || gridCols <= 0 || gridRows <= 0)
        {
            return Array.Empty<byte>();
        }

        var absHeight = Math.Abs(height);
        if (bgr24.Length < stride * absHeight)
        {
            return Array.Empty<byte>();
        }

        var grid = new byte[gridCols * gridRows];
        for (var gy = 0; gy < gridRows; gy++)
        {
            var y0 = gy * absHeight / gridRows;
            var y1 = Math.Max(y0 + 1, (gy + 1) * absHeight / gridRows);
            for (var gx = 0; gx < gridCols; gx++)
            {
                var x0 = gx * width / gridCols;
                var x1 = Math.Max(x0 + 1, (gx + 1) * width / gridCols);

                long sum = 0;
                var count = 0;
                var yStep = Math.Max(1, (y1 - y0) / 4);
                var xStep = Math.Max(1, (x1 - x0) / 4);
                for (var y = y0; y < y1; y += yStep)
                {
                    var rowOffset = y * stride;
                    for (var x = x0; x < x1; x += xStep)
                    {
                        var px = rowOffset + x * 3;
                        var b = bgr24[px];
                        var g = bgr24[px + 1];
                        var r = bgr24[px + 2];
                        sum += (77 * r + 150 * g + 29 * b) >> 8;
                        count++;
                    }
                }

                grid[gy * gridCols + gx] = count > 0 ? (byte)(sum / count) : (byte)0;
            }
        }

        return grid;
    }

    public static double ComputeMotionScore(
        ReadOnlySpan<byte> previousGrid,
        ReadOnlySpan<byte> currentGrid,
        int gridCols = 32,
        int gridRows = 24,
        int blockDeltaThreshold = 14,
        int ignoreTopRows = 2,
        int ignoreBottomRows = 2)
    {
        var expectedLen = gridCols * gridRows;
        if (expectedLen <= 0 || previousGrid.Length < expectedLen || currentGrid.Length < expectedLen)
        {
            return 0.0;
        }

        var startRow = Math.Clamp(ignoreTopRows, 0, gridRows);
        var endRow = Math.Clamp(gridRows - ignoreBottomRows, startRow, gridRows);
        if (endRow <= startRow)
        {
            return 0.0;
        }

        var activeBlocks = 0;
        var totalBlocks = (endRow - startRow) * gridCols;
        for (var gy = startRow; gy < endRow; gy++)
        {
            var rowOffset = gy * gridCols;
            for (var gx = 0; gx < gridCols; gx++)
            {
                var idx = rowOffset + gx;
                var diff = Math.Abs(currentGrid[idx] - previousGrid[idx]);
                if (diff >= blockDeltaThreshold)
                {
                    activeBlocks++;
                }
            }
        }

        return totalBlocks > 0 ? (double)activeBlocks / totalBlocks : 0.0;
    }

    public static IReadOnlyList<MotionInterval> ExtractIntervals(
        IReadOnlyList<(DateTime Timestamp, double Score)> samples,
        DateTime segmentStart,
        DateTime segmentEnd,
        double minActiveRatio = 0.025,
        double maxActiveRatio = 0.85,
        double mergeGapSeconds = 3.0)
    {
        if (samples.Count == 0 || segmentEnd <= segmentStart)
        {
            return Array.Empty<MotionInterval>();
        }

        var intervals = new List<MotionInterval>();
        DateTime? activeStart = null;
        DateTime activeEnd = default;
        var peakScore = 0.0;

        foreach (var (timestamp, score) in samples)
        {
            var isMotion = score >= minActiveRatio && score <= maxActiveRatio;
            if (!isMotion)
            {
                continue;
            }

            var clamped = timestamp < segmentStart
                ? segmentStart
                : (timestamp > segmentEnd ? segmentEnd : timestamp);

            if (activeStart is null)
            {
                activeStart = clamped;
                activeEnd = clamped;
                peakScore = score;
            }
            else if ((clamped - activeEnd).TotalSeconds <= mergeGapSeconds)
            {
                activeEnd = clamped;
                if (score > peakScore)
                {
                    peakScore = score;
                }
            }
            else
            {
                intervals.Add(BuildClampedInterval(activeStart.Value, activeEnd, peakScore, segmentStart, segmentEnd));
                activeStart = clamped;
                activeEnd = clamped;
                peakScore = score;
            }
        }

        if (activeStart is not null)
        {
            intervals.Add(BuildClampedInterval(activeStart.Value, activeEnd, peakScore, segmentStart, segmentEnd));
        }

        return intervals;
    }

    private static MotionInterval BuildClampedInterval(
        DateTime start,
        DateTime end,
        double peakScore,
        DateTime segmentStart,
        DateTime segmentEnd)
    {
        var paddedEnd = end.AddSeconds(1.5);
        if (paddedEnd > segmentEnd)
        {
            paddedEnd = segmentEnd;
        }

        if (paddedEnd <= start)
        {
            paddedEnd = start.AddSeconds(1) <= segmentEnd ? start.AddSeconds(1) : segmentEnd;
        }

        return new MotionInterval(start < segmentStart ? segmentStart : start, paddedEnd, peakScore);
    }
}
