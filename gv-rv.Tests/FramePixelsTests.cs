using GvRv.UI;
using Xunit;

namespace GvRv.Tests;

public class FramePixelsTests
{
    [Fact]
    public void DefaultOptions_IsIdentity_AndMatchesPlainConversion()
    {
        Assert.True(VideoAdjustOptions.Default.IsIdentity);

        byte[] src = [10, 20, 30, 100, 150, 200];
        var plain = new byte[8];
        var adjusted = new byte[8];

        FramePixels.Bgr24ToBgra(src, 6, plain, 8, 2, 1);
        FramePixels.Bgr24ToBgra(src, 6, adjusted, 8, 2, 1, VideoAdjustOptions.Default);

        Assert.Equal(plain, adjusted);
    }

    [Fact]
    public void BrightnessAndContrast_AdjustAndClampChannels()
    {
        byte[] src = [100, 150, 240];
        var dst = new byte[4];

        FramePixels.Bgr24ToBgra(src, 3, dst, 4, 1, 1, new VideoAdjustOptions(Brightness: 0.2, Contrast: 1.5, Smoothness: 0.0));

        // 240 -> ((240/255 - 0.5) * 1.5 + 0.5 + 0.2) * 255 -> clamped to 255
        Assert.Equal(255, dst[2]);
        Assert.True(dst[0] > 100);
        Assert.True(dst[1] > 150);
        Assert.Equal(0xFF, dst[3]);
    }

    [Fact]
    public void Smoothness_AppliesFiveTapFilterMatchingShader()
    {
        // 3x3 image with a single bright center pixel (200, 200, 200) and black neighbors.
        var src = new byte[3 * 3 * 3];
        var centerOffset = (1 * 3 + 1) * 3;
        src[centerOffset] = 200;
        src[centerOffset + 1] = 200;
        src[centerOffset + 2] = 200;

        var dst = new byte[3 * 3 * 4];
        FramePixels.Bgr24ToBgra(src, 9, dst, 12, 3, 3, new VideoAdjustOptions(Brightness: 0.0, Contrast: 1.0, Smoothness: 1.0));

        // Center pixel becomes 200 * 0.40 = 80; orthogonal neighbors become 200 * 0.15 = 30.
        var dstCenter = (1 * 3 + 1) * 4;
        Assert.Equal(80, dst[dstCenter]);
        Assert.Equal(30, dst[1 * 4]); // top neighbor (x=1, y=0)
        Assert.Equal(30, dst[(1 * 3 + 0) * 4]); // left neighbor (x=0, y=1)
    }

    [Fact]
    public void DisabledFilter_IgnoresAllAdjustments()
    {
        byte[] src = [20, 40, 60, 120, 140, 160];
        var plain = new byte[8];
        var disabled = new byte[8];

        FramePixels.Bgr24ToBgra(src, 6, plain, 8, 2, 1);
        FramePixels.Bgr24ToBgra(src, 6, disabled, 8, 2, 1, new VideoAdjustOptions(
            Brightness: 0.4,
            Contrast: 1.8,
            Smoothness: 0.9,
            Enabled: false,
            Deinterlace: true,
            Sharpness: 1.0,
            Shadows: 1.0));

        Assert.Equal(plain, disabled);
    }

    [Fact]
    public void Deinterlace_RemovesHorizontalCombingStripe()
    {
        // 3x3 image with horizontal stripe in middle row: top=40, mid=200, bottom=40.
        var src = new byte[3 * 3 * 3];
        for (var y = 0; y < 3; y++)
        {
            var val = (byte)(y == 1 ? 200 : 40);
            for (var x = 0; x < 3; x++)
            {
                var i = (y * 3 + x) * 3;
                src[i] = val;
                src[i + 1] = val;
                src[i + 2] = val;
            }
        }

        var dst = new byte[3 * 3 * 4];
        FramePixels.Bgr24ToBgra(src, 9, dst, 12, 3, 3, new VideoAdjustOptions(Deinterlace: true));

        Assert.Equal(40, dst[(1 * 3 + 1) * 4]);
    }

    [Fact]
    public void ContourSharpness_EnhancesEdgesButIgnoresSmallNoise()
    {
        // Small noise (difference 2 -> |lap|=8 <= 12) must remain unchanged.
        byte[] noiseSrc =
        [
            100, 100, 100, 100, 100, 100, 100, 100, 100,
            100, 100, 100, 102, 102, 102, 100, 100, 100,
            100, 100, 100, 100, 100, 100, 100, 100, 100
        ];
        var noiseDst = new byte[3 * 3 * 4];
        FramePixels.Bgr24ToBgra(noiseSrc, 9, noiseDst, 12, 3, 3, new VideoAdjustOptions(Sharpness: 1.0));
        Assert.Equal(102, noiseDst[(1 * 3 + 1) * 4]);

        // Strong contour (center 160 over 80 background) is boosted.
        byte[] edgeSrc =
        [
            80, 80, 80, 80, 80, 80, 80, 80, 80,
            80, 80, 80, 160, 160, 160, 80, 80, 80,
            80, 80, 80, 80, 80, 80, 80, 80, 80
        ];
        var edgeDst = new byte[3 * 3 * 4];
        FramePixels.Bgr24ToBgra(edgeSrc, 9, edgeDst, 12, 3, 3, new VideoAdjustOptions(Sharpness: 1.0));
        Assert.True(edgeDst[(1 * 3 + 1) * 4] > 160);
    }

    [Fact]
    public void ShadowLift_BrightensDarkPixelsMoreThanHighlights()
    {
        byte[] src = [30, 30, 30, 220, 220, 220];
        var dst = new byte[8];

        FramePixels.Bgr24ToBgra(src, 6, dst, 8, 2, 1, new VideoAdjustOptions(Shadows: 0.8));

        var darkGain = dst[0] - 30;
        var lightGain = dst[4] - 220;
        Assert.True(darkGain > 30);
        Assert.True(darkGain > lightGain * 2);
    }
}
