using System.Diagnostics;
using Avalonia;
using GvRv.Imaging;
using GvRv.UI;
using Xunit;

namespace GvRv.Tests;

public class MotionObjectDetectorTests
{
    private const int W = 704;
    private const int H = 576;

    // Textured still scene with frame-to-frame noise of ±5 levels; optional dark square of 48×96 px at (left, top).
    private static byte[] Scene(Random random, int left = -1, int top = -1, int light = 0, int width = W, int height = H)
    {
        var frame = new byte[width * height * 3];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var inside = left >= 0 && x >= left && x < left + 48 && y >= top && y < top + 96;
                var value = inside ? 30 : 90 + (x / 8 + y / 8) % 5 * 12;
                value = Math.Clamp(value + light + random.Next(-5, 6), 0, 255);
                var i = (y * width + x) * 3;
                frame[i] = frame[i + 1] = frame[i + 2] = (byte)value;
            }
        }

        return frame;
    }

    private static IReadOnlyList<MotionBox> Run(MotionObjectDetector detector, byte[] frame, int width = W, int height = H) =>
        detector.Process(frame, width * 3, width, height);

    [Fact]
    public void MovingObject_GetsABoxAroundIt()
    {
        var random = new Random(1);
        var detector = new MotionObjectDetector();
        for (var i = 0; i < 12; i++)
        {
            Run(detector, Scene(random));
        }

        IReadOnlyList<MotionBox> boxes = [];
        var left = 100;
        for (var i = 0; i < 8; i++, left += 12)
        {
            boxes = Run(detector, Scene(random, left, 200));
        }

        left -= 12;
        var box = Assert.Single(boxes);
        // The box covers the object (block grid of 8 px, so up to 8 px larger on each side).
        Assert.InRange(box.X, left - 16, left);
        Assert.InRange(box.Y, 200 - 16, 200);
        Assert.InRange(box.X + box.Width, left + 48, left + 48 + 24);
        Assert.InRange(box.Y + box.Height, 200 + 96, 200 + 96 + 16);
    }

    [Fact]
    public void StillNoisyPicture_GivesNoBoxes()
    {
        var random = new Random(2);
        var detector = new MotionObjectDetector();
        for (var i = 0; i < 60; i++)
        {
            Assert.Empty(Run(detector, Scene(random)));
        }
    }

    [Fact]
    public void ChangeOfLightOverTheWholePicture_GivesNoBoxes()
    {
        var random = new Random(3);
        var detector = new MotionObjectDetector();
        for (var i = 0; i < 12; i++)
        {
            Run(detector, Scene(random));
        }

        for (var i = 0; i < 10; i++)
        {
            Assert.Empty(Run(detector, Scene(random, light: 40)));
        }
    }

    [Fact]
    public void ChangingTextAtTheTopAndBottom_IsIgnored()
    {
        var random = new Random(4);
        var detector = new MotionObjectDetector();
        for (var i = 0; i < 20; i++)
        {
            var frame = Scene(random);
            // OSD clock: a bright patch at the top and the bottom that changes every frame.
            foreach (var y0 in new[] { 8, H - 40 })
            {
                for (var y = y0; y < y0 + 30; y++)
                {
                    for (var x = 300; x < 460; x++)
                    {
                        var v = (byte)(((x / 6 + i) % 2) * 230);
                        var p = (y * W + x) * 3;
                        frame[p] = frame[p + 1] = frame[p + 2] = v;
                    }
                }
            }

            Assert.Empty(Run(detector, frame));
        }
    }

    [Fact]
    public void ObjectThatStops_StaysUntilItBecomesBackground_AndResetForgetsIt()
    {
        var random = new Random(6);
        var detector = new MotionObjectDetector();
        for (var i = 0; i < 12; i++)
        {
            Run(detector, Scene(random));
        }

        for (var i = 0; i < 8; i++)
        {
            Run(detector, Scene(random, 300, 200));
        }

        Assert.Single(detector.Boxes);
        detector.Reset();
        Assert.Empty(detector.Boxes);
        Assert.Empty(Run(detector, Scene(random, 300, 200)));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(3, 3)]
    [InlineData(33, 7)]
    [InlineData(401, 301)]
    [InlineData(320, 240)]
    public void AnyFrameSize_IsProcessed(int width, int height)
    {
        var random = new Random(7);
        var detector = new MotionObjectDetector();
        for (var i = 0; i < 20; i++)
        {
            var boxes = Run(detector, Scene(random, i * 3 % Math.Max(1, width), 0, width: width, height: height), width, height);
            Assert.All(boxes, b =>
            {
                Assert.InRange(b.X, 0, width - 1);
                Assert.InRange(b.X + b.Width, 1, width);
                Assert.InRange(b.Y + b.Height, 1, height);
            });
        }
    }

    [Fact]
    public void PalFrame_IsProcessedWithinRealtimeBudget()
    {
        var random = new Random(8);
        var frames = Enumerable.Range(0, 4).Select(i => Scene(random, 100 + 10 * i, 200)).ToArray();
        var detector = new MotionObjectDetector();
        for (var i = 0; i < 20; i++)
        {
            Run(detector, frames[i % 4]);
        }

        var sw = Stopwatch.StartNew();
        for (var i = 0; i < 20; i++)
        {
            Run(detector, frames[i % 4]);
        }

        sw.Stop();
        var avgMs = sw.Elapsed.TotalMilliseconds / 20.0;
#if DEBUG
        const double budgetMs = 60.0;
#else
        // About 1.5 ms on the development machine; the margin is for slower test machines.
        const double budgetMs = 8.0;
#endif
        Assert.True(avgMs < budgetMs, $"{avgMs:F2} ms per frame");
    }

    [Fact]
    public async Task Worker_ReturnsBoxesWithTheFrame_EvenWithFiltersOff()
    {
        var options = new VideoAdjustOptions(Enabled: false, MotionObjects: true);
        Assert.True(VideoFilterWorker.IsNeeded(options));

        var random = new Random(9);
        var signal = new SemaphoreSlim(0);
        var worker = new VideoFilterWorker(() => signal.Release());
        IReadOnlyList<MotionBox> boxes = [];
        var left = 100;
        for (var i = 0; i < 20; i++)
        {
            var frame = i < 12 ? Scene(random) : Scene(random, left += 12, 200);
            worker.Submit(frame, W * 3, W, H, options);
            await signal.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(worker.TryTakeResult(out var pixels, out _, out _, out boxes));
            Assert.Equal(frame[0], pixels.Span[0]); // filters off: the picture is unchanged
        }

        Assert.Single(boxes);

        worker.Submit(Scene(random, left, 200), W * 3, W, H, options with { MotionObjects = false });
        await signal.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(worker.TryTakeResult(out _, out _, out _, out boxes));
        Assert.Empty(boxes);
    }

    [Fact]
    public void Overlay_MapsBoxesToTheUniformlyScaledPicture()
    {
        // A 704×576 frame in a 1408×1000 tile: scale 1.736, picture centred horizontally.
        var rect = Assert.Single(MotionBoxOverlay.Layout([new MotionBox(0, 0, 704, 576)], 704, 576, new Size(1408, 1000)));
        Assert.Equal(1000, rect.Height, 3);
        Assert.Equal((1408 - rect.Width) / 2, rect.X, 3);
        Assert.Equal(0, rect.Y, 3);

        var half = Assert.Single(MotionBoxOverlay.Layout([new MotionBox(352, 288, 10, 10)], 704, 576, new Size(352, 288)));
        Assert.Equal(new Rect(176, 144, 5, 5), half);
        Assert.Empty(MotionBoxOverlay.Layout([new MotionBox(0, 0, 1, 1)], 0, 0, new Size(10, 10)));
    }
}
