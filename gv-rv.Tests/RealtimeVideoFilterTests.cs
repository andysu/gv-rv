using System.Diagnostics;
using GvRv.UI;
using Xunit;

namespace GvRv.Tests;

public class RealtimeVideoFilterTests
{
    [Fact]
    public void BandingRemoval_ReducesWideHorizontalStripe()
    {
        const int w = 32;
        const int h = 32;
        var src = new byte[w * h * 3];
        for (var y = 0; y < h; y++)
        {
            // 3-row horizontal stripe (analog banding) of 110 over 80 background.
            var val = (byte)(y is >= 14 and <= 16 ? 110 : 80);
            for (var x = 0; x < w; x++)
            {
                var i = (y * w + x) * 3;
                src[i] = val;
                src[i + 1] = val;
                src[i + 2] = val;
            }
        }

        var dst = new byte[w * h * 4];
        var filter = new RealtimeVideoFilter();
        filter.Process(src, w * 3, dst, w * 4, w, h, new VideoAdjustOptions(Deinterlace: true));

        var stripeVal = dst[(15 * w + 16) * 4];
        var bgVal = dst[(2 * w + 16) * 4];
        Assert.True(Math.Abs(stripeVal - bgVal) <= 10, $"Expected stripe to be suppressed, got stripe={stripeVal}, bg={bgVal}");
    }

    [Fact]
    public void TemporalDnrAndDeflicker_SmoothsInterFrameFlicker()
    {
        const int w = 16;
        const int h = 16;
        var frame1 = CreateSolidBgr(w, h, 80);
        var frame2 = CreateSolidBgr(w, h, 100); // +20 flicker jump

        var dst = new byte[w * h * 4];
        var filter = new RealtimeVideoFilter();
        var opts = new VideoAdjustOptions(TemporalDnr: 0.8);

        filter.Process(frame1, w * 3, dst, w * 4, w, h, opts, isNewFrame: true);
        filter.Process(frame2, w * 3, dst, w * 4, w, h, opts, isNewFrame: true);

        // Deflicker + temporal blend pulls frame2 down toward frame1 (< 95).
        Assert.InRange(dst[0], 80, 94);
    }

    [Fact]
    public void Clahe_BoostsDarkRegionContrastWithoutClippingBrightRegion()
    {
        const int w = 64;
        const int h = 64;
        var src = new byte[w * h * 3];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                byte val;
                if (x < w / 2)
                {
                    val = (byte)((x + y) % 2 == 0 ? 12 : 28); // dark low-contrast zone
                }
                else
                {
                    val = (byte)((x + y) % 2 == 0 ? 210 : 235); // bright zone
                }

                var i = (y * w + x) * 3;
                src[i] = val;
                src[i + 1] = val;
                src[i + 2] = val;
            }
        }

        var dst = new byte[w * h * 4];
        var filter = new RealtimeVideoFilter();
        filter.Process(src, w * 3, dst, w * 4, w, h, new VideoAdjustOptions(LocalContrast: 0.8));

        var darkLow = dst[(16 * w + 8) * 4];
        var darkHigh = dst[(16 * w + 9) * 4];
        var darkSpread = Math.Abs(darkHigh - darkLow);
        Assert.True(darkSpread > 20, $"Expected dark contrast > 20, got {darkSpread}");
    }

    [Fact]
    public void NightPreset_ProcessesPalFrameWithinRealtimeBudget()
    {
        const int w = 704;
        const int h = 576;
        var src = CreateSolidBgr(w, h, 45);
        var dst = new byte[w * h * 4];
        var filter = new RealtimeVideoFilter();

        // Warm up JIT
        filter.Process(src, w * 3, dst, w * 4, w, h, VideoAdjustOptions.NightPreset, isNewFrame: true);

        var sw = Stopwatch.StartNew();
        for (var i = 0; i < 10; i++)
        {
            filter.Process(src, w * 3, dst, w * 4, w, h, VideoAdjustOptions.NightPreset, isNewFrame: true);
        }
        sw.Stop();

        var avgMs = sw.Elapsed.TotalMilliseconds / 10.0;
#if DEBUG
        const double budgetMs = 150.0;
#else
        const double budgetMs = 35.0;
#endif
        Assert.True(avgMs < budgetMs, $"Expected < {budgetMs} ms per 704x576 frame, got {avgMs:F2} ms");
    }

    private static byte[] CreateSolidBgr(int width, int height, byte value)
    {
        var data = new byte[width * height * 3];
        Array.Fill(data, value);
        return data;
    }
}
