using System.Buffers.Binary;
using System.Text;
using GvRv.Core.Services;
using Xunit;

namespace GvRv.Tests;

public class AviFrameIndexTests
{
    [Fact]
    public void Read_DeeplyNestedListsInADamagedFileAreRejectedWithoutRunningOutOfStack()
    {
        // 200 000 lists, each one inside the previous: a damaged file, not a recording.
        const int depth = 200_000;
        var data = new byte[12 + depth * 12];
        "RIFF"u8.CopyTo(data);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), (uint)(data.Length - 8));
        "AVI "u8.CopyTo(data.AsSpan(8));
        for (var i = 0; i < depth; i++)
        {
            var at = 12 + i * 12;
            "LIST"u8.CopyTo(data.AsSpan(at));
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at + 4), (uint)(data.Length - at - 8));
            "hdrl"u8.CopyTo(data.AsSpan(at + 8));
        }

        Assert.Throws<InvalidDataException>(() => AviFrameIndex.Read(new MemoryStream(data)));
    }

    [Fact]
    public void Read_FindsVideoFramesFormatRateAndFrameTimes()
    {
        var avi = BuildAvi(
            frames: [[1, 2, 3], [4, 5], [6]],
            texts: ["Event#1-12:15:16(2026/12/4)", "#1-12:15:16.640", "#1-12:15:16.760"]);

        var index = AviFrameIndex.Read(new MemoryStream(avi));

        Assert.Equal(25.0, index.Fps);
        Assert.Equal("GMP4", index.FourCc);
        Assert.Equal([3, 2, 1], index.Frames.Select(f => f.Size));
        Assert.Equal(new byte[] { 4, 5 }, avi.AsSpan((int)index.Frames[1].Offset, 2).ToArray());
        // Frame 0 has whole seconds only: placed one typical step (120 ms) before frame 1.
        Assert.Equal([TimeSpan.Zero, TimeSpan.FromMilliseconds(120), TimeSpan.FromMilliseconds(240)], index.FrameTimes!);
    }

    [Fact]
    public void Read_KeepsFramesOfAFileCutOffWhileRecording()
    {
        var avi = BuildAvi(frames: [[1, 2, 3, 4], [5, 6, 7, 8], [9, 10, 11, 12]], texts: []);
        var cut = avi.AsSpan(0, avi.Length - 6).ToArray(); // the last chunk is incomplete

        var index = AviFrameIndex.Read(new MemoryStream(cut));

        Assert.Equal(2, index.Frames.Count);
        Assert.Null(index.FrameTimes);
    }

    [Fact]
    public void ParseFrameTimes_HandlesMidnightAndRejectsIncompleteTexts()
    {
        var times = AviFrameIndex.ParseFrameTimes(["#1-23:59:59.900", "#1-00:00:00.020", "#1-00:00:00.100"], 3);
        Assert.Equal([TimeSpan.Zero, TimeSpan.FromMilliseconds(120), TimeSpan.FromMilliseconds(200)], times!);

        Assert.Null(AviFrameIndex.ParseFrameTimes(["#1-10:00:00.000", "#1-10:00:00.040"], 3));
        Assert.Null(AviFrameIndex.ParseFrameTimes(["#1-10:00:00.000", "no time", "#1-10:00:00.080"], 3));
        Assert.Null(AviFrameIndex.ParseFrameTimes(["#1-10:00:00.100", "#1-10:00:00.040"], 2));
    }

    [Fact]
    public async Task LocalSource_DeliversRequestedFramesWithTheirData()
    {
        var path = Path.Combine(Path.GetTempPath(), $"gvrv-test-{Guid.NewGuid():N}.avi");
        await File.WriteAllBytesAsync(path, BuildAvi(frames: [[1], [2, 2], [3, 3, 3]], texts: []));
        try
        {
            await using var source = new LocalAviFrameSource(path);
            var info = await source.OpenAsync(CancellationToken.None);
            var received = new List<RemoteSegmentFrame>();

            var count = await source.ReadFramesAsync([2u, 0u, 7u], (frame, _) =>
            {
                received.Add(frame);
                return ValueTask.CompletedTask;
            }, CancellationToken.None);

            Assert.Equal(3u, info.FrameCount);
            Assert.Null(info.FrameTimes);
            Assert.Equal(2, count); // stops at the end of the file
            Assert.Equal([2u, 0u], received.Select(f => f.Index));
            Assert.Equal(new byte[] { 3, 3, 3 }, received[0].Data);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>Real recording from <c>GVRV_SAMPLE_AVI</c>: every frame has a time from the text stream.</summary>
    [Fact]
    public void Read_SampleRecording_HasFrameTimesForEveryFrame()
    {
        var path = GeoVisionFrameNormalizerTests.SamplePath("GVRV_SAMPLE_AVI");
        if (path is null)
        {
            return;
        }

        var index = AviFrameIndex.Read(path);

        Assert.True(index.Frames.Count > 100);
        Assert.NotNull(index.FrameTimes);
        Assert.Equal(index.Frames.Count, index.FrameTimes!.Count);
        var evenDuration = index.Frames.Count / index.Fps;
        Assert.InRange(index.FrameTimes[^1].TotalSeconds, evenDuration * 0.8, evenDuration * 1.3);
    }

    /// <summary>Minimal AVI like the recordings: stream 0 video (25 fps), stream 1 text, chunks 00dc / 01dc in movi.</summary>
    internal static byte[] BuildAvi(IReadOnlyList<byte[]> frames, IReadOnlyList<string> texts)
    {
        var strh = new byte[56];
        "vids"u8.CopyTo(strh);
        BinaryPrimitives.WriteUInt32LittleEndian(strh.AsSpan(20), 10);  // scale
        BinaryPrimitives.WriteUInt32LittleEndian(strh.AsSpan(24), 250); // rate
        var strf = new byte[40];
        BinaryPrimitives.WriteInt32LittleEndian(strf, 40);
        BinaryPrimitives.WriteInt32LittleEndian(strf.AsSpan(4), 704);
        BinaryPrimitives.WriteInt32LittleEndian(strf.AsSpan(8), 576);
        "GMP4"u8.CopyTo(strf.AsSpan(16));
        var textStrh = new byte[56];
        "txts"u8.CopyTo(textStrh);

        var movi = new List<byte[]>();
        for (var i = 0; i < frames.Count; i++)
        {
            movi.Add(Chunk("00dc", frames[i]));
            if (i < texts.Count)
            {
                movi.Add(Chunk("01dc", [.. Encoding.ASCII.GetBytes(texts[i]), 0]));
            }
        }

        var hdrl = List("hdrl",
            List("strl", Chunk("strh", strh), Chunk("strf", strf)),
            List("strl", Chunk("strh", textStrh)));
        return Riff(hdrl, List("movi", [.. movi]));
    }

    private static byte[] Chunk(string id, byte[] data)
    {
        var result = new byte[8 + data.Length + (data.Length & 1)];
        Encoding.ASCII.GetBytes(id).CopyTo(result, 0);
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(4), data.Length);
        data.CopyTo(result, 8);
        return result;
    }

    private static byte[] List(string type, params byte[][] items) =>
        Chunk("LIST", [.. Encoding.ASCII.GetBytes(type), .. items.SelectMany(static b => b)]);

    private static byte[] Riff(params byte[][] items)
    {
        var chunk = Chunk("RIFF", [.. "AVI "u8.ToArray(), .. items.SelectMany(static b => b)]);
        return chunk;
    }
}
