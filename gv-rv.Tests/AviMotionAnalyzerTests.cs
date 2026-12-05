using System.Buffers.Binary;
using System.Text;
using GvRv.Core.Models;
using GvRv.Core.Services;
using Xunit;

namespace GvRv.Tests;

public sealed class AviMotionAnalyzerTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"gv-rv-motion-{Guid.NewGuid():N}");

    public AviMotionAnalyzerTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public async Task AnalyzeSegmentAsync_DecodesKeyframesDetectsMotionAndUsesCache()
    {
        var aviPath = Path.Combine(_tempDir, "Cam01_20261204_080000.avi");
        WriteSyntheticAvi(aviPath, width: 64, height: 48, fps: 1, keyframeCount: 4);

        var decodeCalls = 0;
        var analyzer = new AviMotionAnalyzer(
            cacheDirectory: Path.Combine(_tempDir, "cache"),
            sessionFactory: fmt => new StubSession(fmt.Width, () => decodeCalls++));

        var start = new DateTime(2026, 12, 4, 8, 0, 0);
        var segment = new ArchiveSegment(1, start, start.AddSeconds(4), aviPath, new FileInfo(aviPath).Length);

        var first = await analyzer.AnalyzeSegmentAsync(segment, start.AddSeconds(4));

        Assert.Equal(4, first.SampledFrames);
        Assert.True(first.HasMotion);
        Assert.Equal(4, decodeCalls);

        // Second run must hit disk cache without invoking decoder again
        var second = await analyzer.AnalyzeSegmentAsync(segment, start.AddSeconds(4));
        Assert.True(second.HasMotion);
        Assert.Equal(first.Intervals.Count, second.Intervals.Count);
        Assert.Equal(4, decodeCalls);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private static void WriteSyntheticAvi(string path, int width, int height, int fps, int keyframeCount)
    {
        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs);

        bw.Write(Encoding.ASCII.GetBytes("RIFF"));
        var riffSizePos = fs.Position;
        bw.Write(0u);
        bw.Write(Encoding.ASCII.GetBytes("AVI "));

        // hdrl LIST
        bw.Write(Encoding.ASCII.GetBytes("LIST"));
        var hdrlSizePos = fs.Position;
        bw.Write(0u);
        bw.Write(Encoding.ASCII.GetBytes("hdrl"));

        // avih
        bw.Write(Encoding.ASCII.GetBytes("avih"));
        bw.Write(56u);
        var avih = new byte[56];
        BinaryPrimitives.WriteUInt32LittleEndian(avih.AsSpan(0, 4), (uint)(1_000_000 / fps));
        BinaryPrimitives.WriteUInt32LittleEndian(avih.AsSpan(16, 4), (uint)keyframeCount);
        BinaryPrimitives.WriteInt32LittleEndian(avih.AsSpan(32, 4), width);
        BinaryPrimitives.WriteInt32LittleEndian(avih.AsSpan(36, 4), height);
        bw.Write(avih);

        // strl LIST
        bw.Write(Encoding.ASCII.GetBytes("LIST"));
        var strlSizePos = fs.Position;
        bw.Write(0u);
        bw.Write(Encoding.ASCII.GetBytes("strl"));

        bw.Write(Encoding.ASCII.GetBytes("strh"));
        bw.Write(56u);
        var strh = new byte[56];
        Encoding.ASCII.GetBytes("vids").CopyTo(strh, 0);
        Encoding.ASCII.GetBytes("GMP4").CopyTo(strh, 4);
        BinaryPrimitives.WriteUInt32LittleEndian(strh.AsSpan(20, 4), 1u);
        BinaryPrimitives.WriteUInt32LittleEndian(strh.AsSpan(24, 4), (uint)fps);
        bw.Write(strh);

        bw.Write(Encoding.ASCII.GetBytes("strf"));
        bw.Write(40u);
        var strf = new byte[40];
        BinaryPrimitives.WriteUInt32LittleEndian(strf.AsSpan(0, 4), 40u);
        BinaryPrimitives.WriteInt32LittleEndian(strf.AsSpan(4, 4), width);
        BinaryPrimitives.WriteInt32LittleEndian(strf.AsSpan(8, 4), height);
        BinaryPrimitives.WriteUInt16LittleEndian(strf.AsSpan(12, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(strf.AsSpan(14, 2), 24);
        bw.Write(strf);

        PatchSize(fs, bw, strlSizePos);
        PatchSize(fs, bw, hdrlSizePos);

        // movi LIST
        bw.Write(Encoding.ASCII.GetBytes("LIST"));
        var moviSizePos = fs.Position;
        bw.Write(0u);
        var moviStart = fs.Position;
        bw.Write(Encoding.ASCII.GetBytes("movi"));

        var idxEntries = new List<(uint Offset, uint Size)>();
        for (var i = 0; i < keyframeCount; i++)
        {
            var relOff = (uint)(fs.Position - moviStart);
            bw.Write(Encoding.ASCII.GetBytes("00dc"));
            bw.Write(4u);
            bw.Write((uint)i);
            idxEntries.Add((relOff, 4u));
        }

        PatchSize(fs, bw, moviSizePos);

        // idx1
        bw.Write(Encoding.ASCII.GetBytes("idx1"));
        bw.Write((uint)(idxEntries.Count * 16));
        foreach (var (off, sz) in idxEntries)
        {
            bw.Write(Encoding.ASCII.GetBytes("00dc"));
            bw.Write(0x10u);
            bw.Write(off);
            bw.Write(sz);
        }

        PatchSize(fs, bw, riffSizePos);
    }

    private static void PatchSize(FileStream fs, BinaryWriter bw, long sizePos)
    {
        var end = fs.Position;
        fs.Position = sizePos;
        bw.Write((uint)(end - sizePos - 4));
        fs.Position = end;
    }

    private sealed class StubSession(int width, Action onDecode) : AviMotionAnalyzer.IVideoKeyframeSession
    {
        public int OutputStride => width * 3;

        public bool TryDecodeBgr24(ReadOnlySpan<byte> compressedFrame, Span<byte> outputBgr24)
        {
            onDecode();
            outputBgr24.Clear();
            var frameIndex = BinaryPrimitives.ReadInt32LittleEndian(compressedFrame);
            if (frameIndex >= 2)
            {
                // Paint bright middle block on frames 2 & 3
                for (var y = 16; y < 32; y++)
                {
                    for (var x = 16; x < 32; x++)
                    {
                        var px = y * OutputStride + x * 3;
                        outputBgr24[px] = 220;
                        outputBgr24[px + 1] = 220;
                        outputBgr24[px + 2] = 220;
                    }
                }
            }
            return true;
        }

        public void Dispose()
        {
        }
    }
}
