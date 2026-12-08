using System.Buffers.Binary;
using System.Text;
using GvRv.Core.Services;
using Xunit;

namespace GvRv.Tests;

public class GeoVisionFrameNormalizerTests
{
    // First bytes of a key frame from a real GMP4 archive file (704x576): marker, 16 masked bytes (VO + VOL start),
    // then the plain end of the VOL header and the VOP start code. Headers only, no picture data.
    private static readonly byte[] MarkedKeyFrameHead = Convert.FromHexString(
        "5F60616263" + "A7A7A6A7A7A7A687A7632F27A8F6C7E3" + "81498F000001B61E");

    private static readonly byte[] PlainKeyFrameHead = Convert.FromHexString(
        "0000010000000120" + "00C488800F516044" + "81498F000001B61E");

    // First bytes of a P frame from the same file: the VOP start code itself is masked.
    private static readonly byte[] MarkedPredictedFrameHead = Convert.FromHexString(
        "5F60616263" + "A7A7A611CF9F86ADD8C889C80B32EB48" + "AA386476");

    private static readonly byte[] PlainPredictedFrameHead = Convert.FromHexString(
        "000001B66838210A7F6F2E6FAC954CEF" + "AA386476");

    [Fact]
    public void Normalize_KeyFrame_RestoresVoVolAndKeepsPlainTail()
    {
        Assert.True(GeoVisionFrameNormalizer.HasMarker(MarkedKeyFrameHead));
        Assert.Equal(PlainKeyFrameHead, GeoVisionFrameNormalizer.Normalize(MarkedKeyFrameHead));
    }

    [Fact]
    public void Normalize_PredictedFrame_RestoresVopStartCode()
    {
        Assert.Equal(PlainPredictedFrameHead, GeoVisionFrameNormalizer.Normalize(MarkedPredictedFrameHead));
    }

    [Fact]
    public void Normalize_FrameWithoutMarker_IsUnchanged()
    {
        Assert.False(GeoVisionFrameNormalizer.HasMarker(PlainKeyFrameHead));
        Assert.Equal(PlainKeyFrameHead, GeoVisionFrameNormalizer.Normalize(PlainKeyFrameHead));
        Assert.Empty(GeoVisionFrameNormalizer.Normalize(ReadOnlySpan<byte>.Empty));
    }

    [Fact]
    public void Normalize_ShortMarkedFrames_MaskOnlyAvailableBytes()
    {
        Assert.Empty(GeoVisionFrameNormalizer.Normalize(MarkedKeyFrameHead.AsSpan(0, 5)));
        Assert.Equal(new byte[] { 0x00, 0x00, 0x01 }, GeoVisionFrameNormalizer.Normalize(MarkedKeyFrameHead.AsSpan(0, 8)));
        Assert.False(GeoVisionFrameNormalizer.HasMarker(MarkedKeyFrameHead.AsSpan(0, 4)));
    }

    [Fact]
    public void NormalizeInPlace_MatchesCopy()
    {
        var buffer = (byte[])MarkedPredictedFrameHead.Clone();
        var result = GeoVisionFrameNormalizer.NormalizeInPlace(buffer);
        Assert.Equal(PlainPredictedFrameHead, result.ToArray());

        var plain = (byte[])PlainKeyFrameHead.Clone();
        Assert.Equal(PlainKeyFrameHead, GeoVisionFrameNormalizer.NormalizeInPlace(plain).ToArray());
    }

    [Fact]
    public void Normalize_SmallDestination_Throws()
    {
        var destination = new byte[10];
        Assert.Throws<ArgumentException>(() => GeoVisionFrameNormalizer.Normalize(MarkedKeyFrameHead, destination));
    }

    [Fact]
    public void Detector_ClassifiesMarkedFrames()
    {
        Assert.Equal(VideoFrameKind.Intra, VideoKeyFrameDetector.Classify(MarkedKeyFrameHead, "GMP4"));
        Assert.Equal(VideoFrameKind.Predicted, VideoKeyFrameDetector.Classify(MarkedPredictedFrameHead, "GMP4"));
        Assert.True(VideoKeyFrameDetector.IsKeyFrame(MarkedKeyFrameHead, "GMP4"));
        Assert.False(VideoKeyFrameDetector.IsKeyFrame(MarkedPredictedFrameHead, "GMP4"));
    }

    // Live GAVC frame: marker 14..18, 384 bytes XOR 0xA7, then plain H.264, then a 12-byte trailer.
    private static readonly byte[] LiveTrailer = Convert.FromHexString("00000001670C09003F4E4800");

    private static byte[] PlainH264(byte nalHeader, int length)
    {
        var plain = new byte[length];
        plain[3] = 0x01;
        plain[4] = nalHeader;
        for (var i = 5; i < length; i++)
        {
            plain[i] = (byte)(0x10 + (i % 0x60)); // no zero bytes, so no start codes inside the payload
        }

        return plain;
    }

    private static byte[] WrapLive(byte[] plain, bool withTrailer = true)
    {
        var body = (byte[])plain.Clone();
        for (var i = 0; i < Math.Min(GeoVisionFrameNormalizer.H264MaskedLength, body.Length); i++)
        {
            body[i] ^= GeoVisionFrameNormalizer.MaskKey;
        }

        return [.. GeoVisionFrameNormalizer.H264Marker, .. body, .. (withTrailer ? LiveTrailer : [])];
    }

    [Theory]
    [InlineData(500)]
    [InlineData(384)]
    [InlineData(100)]
    public void Normalize_LiveH264_RemovesMarkerMaskAndTrailer(int length)
    {
        var plain = PlainH264(0x41, length);
        var wrapped = WrapLive(plain);
        Assert.Equal(GeoVisionFrameVariant.H264, GeoVisionFrameNormalizer.Detect(wrapped));
        Assert.Equal(plain.Length, GeoVisionFrameNormalizer.NormalizedLength(wrapped));
        Assert.Equal(plain, GeoVisionFrameNormalizer.Normalize(wrapped));
        Assert.Equal(plain, GeoVisionFrameNormalizer.NormalizeInPlace((byte[])wrapped.Clone()).ToArray());
    }

    [Fact]
    public void Normalize_LiveH264_WithoutTrailer_KeepsTheEnd()
    {
        var plain = PlainH264(0x41, 500);
        Assert.Equal(plain, GeoVisionFrameNormalizer.Normalize(WrapLive(plain, withTrailer: false)));
    }

    [Fact]
    public void Normalize_LiveKeyFrameHead_RestoresSeiStartCode()
    {
        // First bytes of a real live key frame: marker, then 00 00 00 01 06 (SEI) under the mask.
        var head = Convert.FromHexString("1415161718A7A7A7A6A1A2");
        Assert.Equal(Convert.FromHexString("000000010605"), GeoVisionFrameNormalizer.Normalize(head));
    }

    [Fact]
    public void Detect_DistinguishesVariants()
    {
        Assert.Equal(GeoVisionFrameVariant.Mpeg4, GeoVisionFrameNormalizer.Detect(MarkedKeyFrameHead));
        Assert.Equal(GeoVisionFrameVariant.None, GeoVisionFrameNormalizer.Detect(PlainKeyFrameHead));
        Assert.Equal(GeoVisionFrameVariant.None, GeoVisionFrameNormalizer.Detect(GeoVisionFrameNormalizer.H264Marker[..4]));
    }

    [Fact]
    public void Detector_ClassifiesLiveH264Frames_WhateverTheFourCc()
    {
        Assert.Equal(VideoFrameKind.Intra, VideoKeyFrameDetector.Classify(WrapLive(PlainH264(0x65, 500)), "GAVC"));
        Assert.Equal(VideoFrameKind.Predicted, VideoKeyFrameDetector.Classify(WrapLive(PlainH264(0x41, 500)), "GAVC"));
        Assert.Equal(VideoFrameKind.Intra, VideoKeyFrameDetector.Classify(WrapLive(PlainH264(0x65, 500)), "GMP4"));
        Assert.True(VideoKeyFrameDetector.IsH264FourCc("GAVC"));
    }

    /// <summary>
    /// Real archive file from <c>GVRV_SAMPLE_AVI</c> (environment or <c>.env</c> in the repository root). The file is
    /// not part of the repository; without the setting the test has nothing to check and passes.
    /// </summary>
    [Fact]
    public void SampleAvi_AllFramesNormalizeToPlainMpeg4()
    {
        var path = SamplePath("GVRV_SAMPLE_AVI");
        if (path is null)
        {
            return;
        }

        var frames = ReadVideoFrames(File.ReadAllBytes(path));
        Assert.NotEmpty(frames);

        var kinds = new List<VideoFrameKind>();
        foreach (var frame in frames)
        {
            Assert.True(GeoVisionFrameNormalizer.HasMarker(frame), "every GMP4 frame carries the marker");
            var plain = GeoVisionFrameNormalizer.Normalize(frame);
            Assert.True(plain.AsSpan().StartsWith(new byte[] { 0x00, 0x00, 0x01 }), "normalized frame starts with a start code");
            kinds.Add(VideoKeyFrameDetector.Classify(frame, "GMP4"));
        }

        Assert.Equal(VideoFrameKind.Intra, kinds[0]);
        Assert.DoesNotContain(VideoFrameKind.Unknown, kinds);
        Assert.All(
            frames.Where((_, i) => kinds[i] == VideoFrameKind.Intra),
            f => Assert.True(Contains(GeoVisionFrameNormalizer.Normalize(f), [0x00, 0x00, 0x01, 0x20]), "key frame has a VOL header"));
    }

    /// <summary>
    /// Live capture saved by <c>gv-rv.Probe live5550</c>, from <c>GVRV_SAMPLE_LIVE_AVI</c> (environment or <c>.env</c>).
    /// Without the setting the test has nothing to check and passes.
    /// </summary>
    [Fact]
    public void SampleLiveAvi_AllFramesNormalizeToPlainH264()
    {
        var path = SamplePath("GVRV_SAMPLE_LIVE_AVI");
        if (path is null)
        {
            return;
        }

        var frames = ReadVideoFrames(File.ReadAllBytes(path));
        Assert.NotEmpty(frames);

        var kinds = new List<VideoFrameKind>();
        foreach (var frame in frames)
        {
            Assert.Equal(GeoVisionFrameVariant.H264, GeoVisionFrameNormalizer.Detect(frame));
            var plain = GeoVisionFrameNormalizer.Normalize(frame);
            Assert.Equal(frame.Length - GeoVisionFrameNormalizer.MarkerLength - GeoVisionFrameNormalizer.H264TrailerLength, plain.Length);
            Assert.True(plain.AsSpan().StartsWith(new byte[] { 0x00, 0x00, 0x00, 0x01 }), "normalized frame starts with a start code");
            kinds.Add(VideoKeyFrameDetector.Classify(frame, "GAVC"));
        }

        Assert.Contains(VideoFrameKind.Intra, kinds);
        Assert.DoesNotContain(VideoFrameKind.Unknown, kinds);
    }

    private static bool Contains(byte[] data, byte[] pattern) => data.AsSpan().IndexOf(pattern) >= 0;

    /// <summary>Payloads of stream 0 video chunks (<c>00dc</c>/<c>00db</c>) inside <c>movi</c>.</summary>
    private static List<byte[]> ReadVideoFrames(byte[] avi)
    {
        var frames = new List<byte[]>();
        var movi = avi.AsSpan().IndexOf("movi"u8);
        Assert.True(movi > 0, "movi list found");
        var moviSize = BinaryPrimitives.ReadInt32LittleEndian(avi.AsSpan(movi - 4, 4));
        var end = Math.Min(avi.Length, movi + moviSize);
        var pos = movi + 4;
        while (pos + 8 <= end)
        {
            var id = Encoding.ASCII.GetString(avi, pos, 4);
            var size = BinaryPrimitives.ReadInt32LittleEndian(avi.AsSpan(pos + 4, 4));
            if (id == "LIST")
            {
                pos += 12;
                continue;
            }

            if (size < 0 || pos + 8 + size > avi.Length)
            {
                break;
            }

            if (id is "00dc" or "00db" && size > 0)
            {
                frames.Add(avi.AsSpan(pos + 8, size).ToArray());
            }

            pos += 8 + size + (size & 1);
        }

        return frames;
    }

    private static string? SamplePath(string key)
    {
        var value = Environment.GetEnvironmentVariable(key);
        if (string.IsNullOrWhiteSpace(value))
        {
            value = ReadDotEnv(key);
        }

        return !string.IsNullOrWhiteSpace(value) && File.Exists(value) ? value : null;
    }

    private static string? ReadDotEnv(string key)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var file = Path.Combine(dir.FullName, ".env");
            if (!File.Exists(file))
            {
                continue;
            }

            foreach (var raw in File.ReadAllLines(file))
            {
                var line = raw.Trim();
                var eq = line.IndexOf('=');
                if (line.StartsWith('#') || eq <= 0 || line[..eq].Trim() != key)
                {
                    continue;
                }

                return line[(eq + 1)..].Trim().Trim('"');
            }

            return null;
        }

        return null;
    }
}
