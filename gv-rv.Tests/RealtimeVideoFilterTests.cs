using System.Diagnostics;
using GvRv.Imaging;
using Xunit;

namespace GvRv.Tests;

public class RealtimeVideoFilterTests
{
    [Fact]
    public void Deinterlace_RebuildsCombedLinesFromTheKeptField()
    {
        const int w = 32;
        const int h = 32;
        // Line-to-line stripes: even lines 40, odd lines 200.
        var src = CreateBgr(w, h, (x, y, c) => y % 2 == 0 ? 40 : 200);

        var dst = Process(new RealtimeVideoFilter(), src, w, h, new VideoAdjustOptions(Deinterlace: true));

        Assert.Equal(40, Pixel(dst, w, 16, 10, 0));
        Assert.Equal(40, Pixel(dst, w, 16, 11, 0));
        Assert.Equal(40, Pixel(dst, w, 3, 21, 2));
    }

    [Fact]
    public void Deinterlace_KeepsRealHorizontalStripe()
    {
        const int w = 32;
        const int h = 32;
        // A 3-line stripe is picture content, not combing: it must stay where it is.
        var src = CreateBgr(w, h, (x, y, c) => y is >= 14 and <= 16 ? 110 : 80);

        var dst = Process(new RealtimeVideoFilter(), src, w, h, new VideoAdjustOptions(Deinterlace: true));

        Assert.Equal(110, Pixel(dst, w, 16, 15, 1));
        Assert.Equal(80, Pixel(dst, w, 16, 13, 1));
        Assert.Equal(80, Pixel(dst, w, 16, 17, 1));
    }

    [Theory]
    [InlineData(37, 9)]
    [InlineData(16, 4)]
    [InlineData(1, 1)]
    [InlineData(5, 2)]
    public void Deinterlace_LeavesPictureWithoutCombingUnchanged(int w, int h)
    {
        // Smooth colour gradients, odd widths: the plane split and merge must keep every pixel.
        var src = CreateBgr(w, h, (x, y, c) => 20 + 3 * x + 5 * y + 40 * c);
        var plain = new byte[w * h * 4];
        FramePixels.Bgr24ToBgra(src, w * 3, plain, w * 4, w, h);

        var dst = Process(new RealtimeVideoFilter(), src, w, h, new VideoAdjustOptions(Deinterlace: true));

        Assert.Equal(plain, dst);
    }

    [Fact]
    public void TemporalDnr_ReducesFlickerOfStillNoisyPicture()
    {
        const int w = 64;
        const int h = 48;
        var random = new Random(81);
        var filter = new RealtimeVideoFilter();
        var options = new VideoAdjustOptions(TemporalDnr: 0.9);
        byte[]? previousSource = null;
        byte[]? previousOutput = null;
        double sourceChange = 0, outputChange = 0;
        for (var frame = 0; frame < 30; frame++)
        {
            var src = CreateBgr(w, h, (x, y, c) => 100 + random.Next(-12, 13));
            var dst = Process(filter, src, w, h, options);
            if (frame >= 10)
            {
                sourceChange += MeanAbsDiffBgr(src, previousSource!);
                outputChange += MeanAbsDiffBgra(dst, previousOutput!);
            }

            previousSource = src;
            previousOutput = dst;
        }

        Assert.True(outputChange < 0.4 * sourceChange, $"Output change {outputChange:F1} vs source {sourceChange:F1}");
    }

    [Fact]
    public void TemporalDnr_LeavesNoTrailBehindMovingObject()
    {
        const int w = 64;
        const int h = 32;
        var random = new Random(7);
        var filter = new RealtimeVideoFilter();
        var options = new VideoAdjustOptions(TemporalDnr: 1.0);
        byte[] dst = [];
        const int frames = 12;
        for (var frame = 0; frame < frames; frame++)
        {
            var left = 4 + frame * 4;
            var src = CreateBgr(w, h, (x, y, c) =>
                x >= left && x < left + 8 && y is >= 12 and < 20 ? 200 : 60 + random.Next(-3, 4));
            dst = Process(filter, src, w, h, options);
        }

        // The square was at x = 40…47 one frame ago; now it is at 44…51.
        var behind = Pixel(dst, w, 41, 16, 1);
        Assert.InRange(behind, 50, 72);
        Assert.InRange(Pixel(dst, w, 48, 16, 1), 190, 210);
    }

    [Fact]
    public void TemporalDnr_DoesNotBlendSuddenChangeOfLight()
    {
        const int w = 32;
        const int h = 32;
        var filter = new RealtimeVideoFilter();
        var options = new VideoAdjustOptions(TemporalDnr: 1.0);
        for (var frame = 0; frame < 5; frame++)
        {
            Process(filter, CreateBgr(w, h, (x, y, c) => 80), w, h, options);
        }

        var dst = Process(filter, CreateBgr(w, h, (x, y, c) => 140), w, h, options);

        Assert.Equal(140, Pixel(dst, w, 16, 16, 0));
    }

    [Fact]
    public void Redraw_OfTheSameFrame_GivesTheSameResult()
    {
        const int w = 48;
        const int h = 32;
        var random = new Random(3);
        var filter = new RealtimeVideoFilter();
        var options = VideoAdjustOptions.NightPreset;
        byte[] first = [];
        byte[] src = [];
        for (var frame = 0; frame < 4; frame++)
        {
            src = CreateBgr(w, h, (x, y, c) => 50 + x + random.Next(0, 9));
            first = Process(filter, src, w, h, options);
        }

        var again = Process(filter, src, w, h, options, isNewFrame: false);

        Assert.Equal(first, again);
    }

    [Fact]
    public void Clahe_RaisesContrastOfDarkRegion()
    {
        const int w = 64;
        const int h = 64;
        var src = CreateBgr(w, h, (x, y, c) => x < w / 2
            ? ((x + y) % 2 == 0 ? 12 : 28)
            : ((x + y) % 2 == 0 ? 210 : 235));

        var dst = Process(new RealtimeVideoFilter(), src, w, h, new VideoAdjustOptions(LocalContrast: 0.8));

        var darkSpread = Math.Abs(Pixel(dst, w, 9, 16, 0) - Pixel(dst, w, 8, 16, 0));
        Assert.True(darkSpread > 16, $"Expected the dark contrast (16) to grow, got {darkSpread}");
        Assert.True(Pixel(dst, w, 48, 16, 0) < 255);
    }

    [Fact]
    public void Clahe_KeepsColourOfGreyPixelsGrey()
    {
        const int w = 32;
        const int h = 32;
        var src = CreateBgr(w, h, (x, y, c) => 30 + x + y);

        var dst = Process(new RealtimeVideoFilter(), src, w, h, new VideoAdjustOptions(LocalContrast: 1.0));

        for (var i = 0; i < dst.Length; i += 4)
        {
            Assert.Equal(dst[i], dst[i + 1]);
            Assert.Equal(dst[i], dst[i + 2]);
        }
    }

    [Fact]
    public void Sharpen_EnhancesEdgeButIgnoresSmallNoise()
    {
        const int w = 16;
        const int h = 16;
        var noise = CreateBgr(w, h, (x, y, c) => x == 8 && y == 8 ? 102 : 100);
        var noiseDst = Process(new RealtimeVideoFilter(), noise, w, h, new VideoAdjustOptions(Sharpness: 1.0));
        Assert.Equal(102, Pixel(noiseDst, w, 8, 8, 0));
        Assert.Equal(100, Pixel(noiseDst, w, 9, 8, 0));

        var edge = CreateBgr(w, h, (x, y, c) => x < 8 ? 80 : 160);
        var edgeDst = Process(new RealtimeVideoFilter(), edge, w, h, new VideoAdjustOptions(Sharpness: 1.0));
        Assert.InRange(Pixel(edgeDst, w, 8, 8, 0), 161, 180);
        Assert.InRange(Pixel(edgeDst, w, 7, 8, 0), 60, 79);
        Assert.Equal(160, Pixel(edgeDst, w, 13, 8, 0));
        Assert.Equal(80, Pixel(edgeDst, w, 2, 8, 0));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(3, 3)]
    [InlineData(33, 7)]
    [InlineData(320, 240)]
    public void NightPreset_HandlesAnyFrameSize(int w, int h)
    {
        var random = new Random(w * 31 + h);
        var filter = new RealtimeVideoFilter();
        byte[] dst = [];
        for (var frame = 0; frame < 3; frame++)
        {
            dst = Process(filter, CreateBgr(w, h, (x, y, c) => random.Next(0, 256)), w, h, VideoAdjustOptions.NightPreset);
        }

        for (var i = 3; i < dst.Length; i += 4)
        {
            Assert.Equal(255, dst[i]);
        }
    }

    [Fact]
    public void NightPreset_ProcessesPalFrameWithinRealtimeBudget()
    {
        const int w = 704;
        const int h = 576;
        var random = new Random(5);
        var frames = Enumerable.Range(0, 4).Select(_ => CreateBgr(w, h, (x, y, c) => 40 + (x + y) % 60 + random.Next(0, 20))).ToArray();
        var dst = new byte[w * h * 4];
        var filter = new RealtimeVideoFilter();
        for (var i = 0; i < 20; i++)
        {
            filter.Process(frames[i % 4], w * 3, dst, w * 4, w, h, VideoAdjustOptions.NightPreset);
        }

        var sw = Stopwatch.StartNew();
        for (var i = 0; i < 20; i++)
        {
            filter.Process(frames[i % 4], w * 3, dst, w * 4, w, h, VideoAdjustOptions.NightPreset);
        }

        sw.Stop();
        var avgMs = sw.Elapsed.TotalMilliseconds / 20.0;
#if DEBUG
        const double budgetMs = 150.0;
#else
        // About 4.5 ms on the development machine; the margin is for slower test machines.
        const double budgetMs = 20.0;
#endif
        Assert.True(avgMs < budgetMs, $"Expected < {budgetMs} ms per 704x576 frame, got {avgMs:F2} ms");
    }

    [Fact]
    public async Task Worker_GivesTheSameResultAsTheFilterAndCopiesTheFrame()
    {
        const int w = 40;
        const int h = 30;
        var src = CreateBgr(w, h, (x, y, c) => 30 + 2 * x + 3 * y + 20 * c + (y % 2) * 60);
        var expected = Process(new RealtimeVideoFilter(), src, w, h, VideoAdjustOptions.NightPreset);

        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new VideoFilterWorker(() => ready.TrySetResult());
        worker.Submit(src, w * 3, w, h, VideoAdjustOptions.NightPreset);
        Array.Clear(src); // the worker has its own copy
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(worker.TryTakeResult(out var pixels, out var width, out var height));
        Assert.Equal((w, h), (width, height));
        Assert.Equal(expected, pixels.ToArray());
        Assert.False(worker.TryTakeResult(out _, out _, out _));
    }

    [Fact]
    public async Task Worker_Reset_DropsFinishedFrame()
    {
        const int w = 16;
        const int h = 16;
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new VideoFilterWorker(() => ready.TrySetResult());
        worker.Submit(CreateBgr(w, h, (x, y, c) => 90), w * 3, w, h, new VideoAdjustOptions(TemporalDnr: 0.5));
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(10));

        worker.Reset();

        Assert.False(worker.TryTakeResult(out _, out _, out _));
    }

    [Fact]
    public void Worker_IsNeededOnlyForHeavyFilters()
    {
        Assert.False(VideoFilterWorker.IsNeeded(VideoAdjustOptions.Default));
        Assert.False(VideoFilterWorker.IsNeeded(new VideoAdjustOptions(Brightness: 0.2, Shadows: 0.5, Smoothness: 0.3)));
        Assert.False(VideoFilterWorker.IsNeeded(VideoAdjustOptions.NightPreset with { Enabled = false }));
        Assert.True(VideoFilterWorker.IsNeeded(VideoAdjustOptions.NightPreset));
        Assert.True(VideoFilterWorker.IsNeeded(new VideoAdjustOptions(Sharpness: 0.1)));
    }

    private static byte[] Process(RealtimeVideoFilter filter, byte[] src, int w, int h, VideoAdjustOptions options, bool isNewFrame = true)
    {
        var dst = new byte[w * h * 4];
        filter.Process(src, w * 3, dst, w * 4, w, h, options, isNewFrame);
        return dst;
    }

    private static byte Pixel(byte[] bgra, int w, int x, int y, int channel) => bgra[(y * w + x) * 4 + channel];

    private static byte[] CreateBgr(int width, int height, Func<int, int, int, int> value)
    {
        var data = new byte[width * height * 3];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                for (var c = 0; c < 3; c++)
                {
                    data[(y * width + x) * 3 + c] = (byte)Math.Clamp(value(x, y, c), 0, 255);
                }
            }
        }

        return data;
    }

    private static double MeanAbsDiffBgr(byte[] a, byte[] b)
    {
        double sum = 0;
        for (var i = 0; i < a.Length; i++)
        {
            sum += Math.Abs(a[i] - b[i]);
        }

        return sum / a.Length;
    }

    private static double MeanAbsDiffBgra(byte[] a, byte[] b)
    {
        double sum = 0;
        var count = 0;
        for (var i = 0; i < a.Length; i++)
        {
            if (i % 4 != 3)
            {
                sum += Math.Abs(a[i] - b[i]);
                count++;
            }
        }

        return sum / count;
    }
}
