using GvRv.Core.Services;
using Xunit;

namespace GvRv.Tests;

public class VideoKeyFrameDetectorTests
{
    // VOS (B0) + VO (B5) + VOL (00 00 01 20) headers, then a VOP start code with the given first payload byte.
    private static byte[] Mpeg4Frame(byte vopFirstByte, bool withHeaders = true)
    {
        var headers = withHeaders
            ? new byte[] { 0x00, 0x00, 0x01, 0xB0, 0xF5, 0x00, 0x00, 0x01, 0xB5, 0x09, 0x00, 0x00, 0x01, 0x20, 0x08, 0xC8 }
            : Array.Empty<byte>();
        var vop = new byte[] { 0x00, 0x00, 0x01, 0xB6, vopFirstByte, 0x12, 0x34, 0x56 };
        return headers.Concat(vop).ToArray();
    }

    [Theory]
    [InlineData(0x10, VideoFrameKind.Intra)]
    [InlineData(0x50, VideoFrameKind.Predicted)]
    [InlineData(0x90, VideoFrameKind.Bidirectional)]
    [InlineData(0xD0, VideoFrameKind.Sprite)]
    public void Mpeg4_VopCodingType_IsClassified(byte vopFirstByte, VideoFrameKind expected)
    {
        Assert.Equal(expected, VideoKeyFrameDetector.Classify(Mpeg4Frame(vopFirstByte), "GMP4"));
        Assert.Equal(expected, VideoKeyFrameDetector.Classify(Mpeg4Frame(vopFirstByte, withHeaders: false), "GMP4"));
    }

    [Fact]
    public void Mpeg4_IntraVop_IsKeyFrame_PredictedIsNot()
    {
        Assert.True(VideoKeyFrameDetector.IsKeyFrame(Mpeg4Frame(0x00), "GMP4"));
        Assert.False(VideoKeyFrameDetector.IsKeyFrame(Mpeg4Frame(0x40, withHeaders: false), "GMP4"));
    }

    [Fact]
    public void H264_IdrAfterSpsPps_IsKeyFrame()
    {
        var frame = new byte[]
        {
            0x00, 0x00, 0x00, 0x01, 0x67, 0x42, 0x00, 0x1E, // SPS
            0x00, 0x00, 0x00, 0x01, 0x68, 0xCE, 0x3C, 0x80, // PPS
            0x00, 0x00, 0x01, 0x65, 0x88, 0x84, 0x00, 0x33  // IDR slice
        };

        Assert.Equal(VideoFrameKind.Intra, VideoKeyFrameDetector.Classify(frame, "G264"));
        Assert.Equal(VideoFrameKind.Intra, VideoKeyFrameDetector.Classify(frame)); // auto-detect fallback
    }

    [Fact]
    public void H264_NonIdrSlice_IsPredicted()
    {
        var frame = new byte[] { 0x00, 0x00, 0x00, 0x01, 0x41, 0x9A, 0x02, 0x04, 0x10 };
        Assert.Equal(VideoFrameKind.Predicted, VideoKeyFrameDetector.Classify(frame, "H264"));
        Assert.False(VideoKeyFrameDetector.IsKeyFrame(frame, "H264"));
    }

    [Fact]
    public void NoStartCode_IsUnknown()
    {
        var frame = new byte[] { 0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88 };
        Assert.Equal(VideoFrameKind.Unknown, VideoKeyFrameDetector.Classify(frame, "GMP4"));
        Assert.Equal(VideoFrameKind.Unknown, VideoKeyFrameDetector.Classify(ReadOnlySpan<byte>.Empty));
    }
}
