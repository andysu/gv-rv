using System.Buffers.Binary;
using System.Text;
using GvRv.Core.Services;
using GvRv.Media.FFmpeg;
using Xunit;

namespace GvRv.Tests;

public class FfmpegFrameDecoderTests
{
    [Theory]
    [InlineData("GMP4", "mpeg4")]
    [InlineData("xvid", "mpeg4")]
    [InlineData("GAVC", "h264")]
    [InlineData("G264", "h264")]
    [InlineData("H264", "h264")]
    public void DecoderNamesFor_KnownFourCc(string fourCc, string first)
    {
        Assert.Equal(first, FfmpegFrameDecoder.DecoderNamesFor(fourCc)[0]);
    }

    [Fact]
    public void DecoderNamesFor_H264FallsBackToOpenH264()
    {
        Assert.Equal(["h264", "libopenh264"], FfmpegFrameDecoder.DecoderNamesFor("GAVC"));
    }

    [Fact]
    public void TryCreate_ShortHeader_ReturnsNull()
    {
        Assert.Null(FfmpegFrameDecoder.TryCreate(new byte[20], out var error));
        Assert.NotNull(error);
    }

    [Theory]
    [InlineData(0, 576, "GMP4")]
    [InlineData(704, 0, "GMP4")]
    [InlineData(704, 576, "MJPG")]
    public void TryCreate_InvalidSizeOrCodec_ReturnsNull(int width, int height, string fourCc)
    {
        Assert.Null(FfmpegFrameDecoder.TryCreate(Header(width, height, fourCc), out var error));
        Assert.NotNull(error);
    }

    /// <summary>
    /// Decodes every frame of the sample files (<c>GVRV_SAMPLE_AVI</c>, <c>GVRV_SAMPLE_LIVE_AVI</c>,
    /// <c>GVRV_SAMPLE_H264_AVI</c> from the environment or <c>.env</c>). Without the file or without the FFmpeg
    /// libraries the test has nothing to check and passes.
    /// </summary>
    [Theory]
    [InlineData("GVRV_SAMPLE_AVI")]
    [InlineData("GVRV_SAMPLE_LIVE_AVI")]
    [InlineData("GVRV_SAMPLE_H264_AVI")]
    public void Sample_AllFramesDecode(string key)
    {
        var path = GeoVisionFrameNormalizerTests.SamplePath(key);
        if (path is null || !FfmpegLibraries.TryInitialize(out _))
        {
            return;
        }

        var video = AviVideoReader.Read(path);
        Assert.NotEmpty(video.Frames);
        using var decoder = FfmpegFrameDecoder.TryCreate(video.BitmapInfoHeader, out var error);
        Assert.True(decoder is not null, error);

        var output = new byte[decoder.OutputSize];
        var decoded = 0;
        foreach (var frame in video.Frames)
        {
            decoded += decoder.TryDecode(frame, output) ? 1 : 0;
        }

        Assert.Equal(video.Frames.Count, decoded);
        Assert.True(output.AsSpan().IndexOfAnyExcept(output[0]) >= 0, "the last frame is not a single colour");
    }

    private static byte[] Header(int width, int height, string fourCc)
    {
        var header = new byte[40];
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(0), 40);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), width);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), height);
        Encoding.ASCII.GetBytes(fourCc).CopyTo(header, 16);
        return header;
    }
}
