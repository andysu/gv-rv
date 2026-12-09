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

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public void Normalize_SmallH264FrameWithoutMask_IsNotUnmasked(int startCodeLength)
    {
        // Item 77: small predicted frames of a dark picture come with a plain start code; unmasking them broke
        // decoding until the next key frame.
        var plain = Nal(0x41, 250)[(4 - startCodeLength)..];
        byte[] wrapped = [.. GeoVisionFrameNormalizer.H264ArchiveMarker, .. plain, .. ArchiveTrailer];

        Assert.Equal(plain, GeoVisionFrameNormalizer.Normalize(wrapped));
        Assert.Equal(plain, GeoVisionFrameNormalizer.NormalizeInPlace((byte[])wrapped.Clone()).ToArray());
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

    // H.264 trailers as they follow the slice in real frames (GeoVision data, no picture):
    // live (12 bytes), archive P frame (24 bytes) and archive key frame (56 bytes).
    private static readonly byte[] LiveTrailer = Convert.FromHexString("00000001670C09003F4E4800");

    private static readonly byte[] ArchiveTrailer = Convert.FromHexString(
        "00000001C11F200D" + "204E0000214E0000224E0000234E0000");

    private static readonly byte[] ArchiveKeyTrailer = Convert.FromHexString(
        "00000001499B200D" + "0500000014000000010000002800000010270000112700001227000013270000" +
        "204E0000214E0000224E0000234E0000");

    // One NAL unit: 4-byte start code, header, payload without zero bytes (so no start codes inside).
    private static byte[] Nal(byte header, int length)
    {
        var nal = new byte[length];
        nal[3] = 0x01;
        nal[4] = header;
        for (var i = 5; i < length; i++)
        {
            nal[i] = (byte)(0x10 + (i % 0x60));
        }

        return nal;
    }

    // As the server sends them: a slice shorter than the masked length comes without the mask (item 77).
    private static byte[] Wrap(ReadOnlySpan<byte> marker, byte[] plain, byte[] trailer)
    {
        byte[] body = [.. plain, .. trailer];
        var masked = plain.Length < GeoVisionFrameNormalizer.H264MaskedLength ? 0 : GeoVisionFrameNormalizer.H264MaskedLength;
        for (var i = 0; i < masked; i++)
        {
            body[i] ^= GeoVisionFrameNormalizer.MaskKey;
        }

        return [.. marker, .. body];
    }

    public static TheoryData<int, string> H264Cases => new()
    {
        { 500, "live" }, { 384, "live" }, { 383, "live" }, { 100, "live" },
        { 500, "archive" }, { 384, "archive" }, { 383, "archive" }, { 100, "archive" },
        { 500, "archive-key" }, { 300, "archive-key" },
    };

    [Theory]
    [MemberData(nameof(H264Cases))]
    public void Normalize_H264_RemovesMarkerMaskAndTrailer(int length, string kind)
    {
        var (marker, trailer, variant) = kind switch
        {
            "live" => (GeoVisionFrameNormalizer.H264LiveMarker.ToArray(), LiveTrailer, GeoVisionFrameVariant.H264Live),
            "archive" => (GeoVisionFrameNormalizer.H264ArchiveMarker.ToArray(), ArchiveTrailer, GeoVisionFrameVariant.H264Archive),
            _ => (GeoVisionFrameNormalizer.H264ArchiveMarker.ToArray(), ArchiveKeyTrailer, GeoVisionFrameVariant.H264Archive),
        };
        var plain = Nal(0x41, length);
        var wrapped = Wrap(marker, plain, trailer);

        Assert.Equal(variant, GeoVisionFrameNormalizer.Detect(wrapped));
        Assert.Equal(plain, GeoVisionFrameNormalizer.Normalize(wrapped));
        Assert.Equal(plain, GeoVisionFrameNormalizer.NormalizeInPlace((byte[])wrapped.Clone()).ToArray());
        Assert.True(GeoVisionFrameNormalizer.MaxNormalizedLength(wrapped) >= plain.Length);
    }

    [Fact]
    public void Normalize_H264KeyFrame_KeepsParameterSetsBeforeTheSlice()
    {
        // SEI, SPS and PPS come before the IDR slice; only what follows the slice is cut.
        byte[] plain = [.. Nal(0x06, 400), .. Nal(0x67, 20), .. Nal(0x68, 8), .. Nal(0x65, 600)];
        var wrapped = Wrap(GeoVisionFrameNormalizer.H264ArchiveMarker, plain, ArchiveKeyTrailer);
        Assert.Equal(plain, GeoVisionFrameNormalizer.Normalize(wrapped));
        Assert.Equal(VideoFrameKind.Intra, VideoKeyFrameDetector.Classify(wrapped, "GAVC"));
    }

    [Fact]
    public void Normalize_H264WithoutTrailer_KeepsTheEnd()
    {
        var plain = Nal(0x41, 500);
        Assert.Equal(plain, GeoVisionFrameNormalizer.Normalize(Wrap(GeoVisionFrameNormalizer.H264LiveMarker, plain, [])));
        Assert.Equal(plain, GeoVisionFrameNormalizer.Normalize(Wrap(GeoVisionFrameNormalizer.H264ArchiveMarker, plain, [])));
    }

    [Fact]
    public void Normalize_H264WithoutSlice_KeepsEverything()
    {
        byte[] plain = [.. Nal(0x67, 20), .. Nal(0x68, 8)];
        Assert.Equal(plain, GeoVisionFrameNormalizer.Normalize(Wrap(GeoVisionFrameNormalizer.H264ArchiveMarker, plain, [])));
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
        Assert.Equal(GeoVisionFrameVariant.H264Archive, GeoVisionFrameNormalizer.Detect(Convert.FromHexString("AFB0B1B2B3A7A7A7A6")));
        Assert.Equal(GeoVisionFrameVariant.None, GeoVisionFrameNormalizer.Detect(PlainKeyFrameHead));
        Assert.Equal(GeoVisionFrameVariant.None, GeoVisionFrameNormalizer.Detect(GeoVisionFrameNormalizer.H264LiveMarker[..4]));
        Assert.Equal(GeoVisionFrameVariant.None, GeoVisionFrameNormalizer.Detect(GeoVisionFrameNormalizer.H264ArchiveMarker[..4]));
    }

    [Fact]
    public void Detector_ClassifiesH264Frames_WhateverTheFourCc()
    {
        Assert.Equal(VideoFrameKind.Intra, VideoKeyFrameDetector.Classify(Wrap(GeoVisionFrameNormalizer.H264LiveMarker, Nal(0x65, 500), LiveTrailer), "GAVC"));
        Assert.Equal(VideoFrameKind.Predicted, VideoKeyFrameDetector.Classify(Wrap(GeoVisionFrameNormalizer.H264LiveMarker, Nal(0x41, 500), LiveTrailer), "GAVC"));
        Assert.Equal(VideoFrameKind.Predicted, VideoKeyFrameDetector.Classify(Wrap(GeoVisionFrameNormalizer.H264ArchiveMarker, Nal(0x41, 500), ArchiveTrailer), "GMP4"));
        Assert.Equal(VideoFrameKind.Intra, VideoKeyFrameDetector.Classify(Wrap(GeoVisionFrameNormalizer.H264ArchiveMarker, Nal(0x65, 500), ArchiveKeyTrailer), null));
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
    /// Live capture saved by <c>gv-rv.Probe live5550</c> (<c>GVRV_SAMPLE_LIVE_AVI</c>) and archive H.264 saved by
    /// <c>gv-rv.Probe get5552</c> (<c>GVRV_SAMPLE_H264_AVI</c>), from the environment or <c>.env</c>.
    /// Without the setting the test has nothing to check and passes.
    /// </summary>
    [Theory]
    [InlineData("GVRV_SAMPLE_LIVE_AVI", GeoVisionFrameVariant.H264Live)]
    [InlineData("GVRV_SAMPLE_H264_AVI", GeoVisionFrameVariant.H264Archive)]
    public void SampleH264Avi_AllFramesNormalizeToOneSlice(string key, GeoVisionFrameVariant variant)
    {
        var path = SamplePath(key);
        if (path is null)
        {
            return;
        }

        var frames = ReadVideoFrames(File.ReadAllBytes(path));
        Assert.NotEmpty(frames);

        var kinds = new List<VideoFrameKind>();
        foreach (var frame in frames)
        {
            Assert.Equal(variant, GeoVisionFrameNormalizer.Detect(frame));
            var plain = GeoVisionFrameNormalizer.Normalize(frame);
            Assert.True(plain.AsSpan().StartsWith(new byte[] { 0x00, 0x00, 0x00, 0x01 }), "normalized frame starts with a start code");
            Assert.True(plain.Length < frame.Length - GeoVisionFrameNormalizer.MarkerLength, "the trailer is cut");
            Assert.Equal(1, CountSlices(plain));
            kinds.Add(VideoKeyFrameDetector.Classify(frame, "GAVC"));
        }

        Assert.Contains(VideoFrameKind.Intra, kinds);
        Assert.DoesNotContain(VideoFrameKind.Unknown, kinds);
    }

    // A slice is a start code followed by NAL type 1 or 5.
    private static int CountSlices(byte[] stream)
    {
        var count = 0;
        for (var i = 0; i + 3 < stream.Length; i++)
        {
            if (stream[i] == 0 && stream[i + 1] == 0 && stream[i + 2] == 1 && (stream[i + 3] & 0x1F) is 1 or 5)
            {
                count++;
            }
        }

        return count;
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

    internal static string? SamplePath(string key)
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
