using System.Buffers.Binary;
using System.Text;
using GvRv.Core.Services;
using Xunit;

namespace GvRv.Tests;

public sealed class AviRepairServiceTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"gv-rv-repair-test-{Guid.NewGuid():N}");

    public AviRepairServiceTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public async Task EnsurePlayablePathAsync_HealthyIndexedAvi_ReturnsOriginalPathWithoutCaching()
    {
        var cacheDir = Path.Combine(_tempRoot, "cache");
        var srcPath = Path.Combine(_tempRoot, "healthy.avi");
        var healthy = BuildSyntheticAvi(includeIdx1: true, truncateBytes: 0, declaredTotalFramesOverride: null);
        await File.WriteAllBytesAsync(srcPath, healthy);

        var service = new AviRepairService(cacheDir);
        var playable = await service.EnsurePlayablePathAsync(srcPath);

        Assert.Equal(srcPath, playable);
        Assert.False(Directory.Exists(cacheDir));
    }

    [Fact]
    public async Task EnsurePlayablePathAsync_TruncatedMidChunkWithoutIdx1_RepairsToCacheAndReusesCache()
    {
        var cacheDir = Path.Combine(_tempRoot, "cache");
        var srcPath = Path.Combine(_tempRoot, "truncated.avi");
        var full = BuildSyntheticAvi(includeIdx1: true, truncateBytes: 0, declaredTotalFramesOverride: 7500);

        // Keep headers + first 2 pairs of chunks (00db, 01db, 00dc, 01dc) plus 11 bytes of a cut 3rd frame.
        var idx1Offset = FindTagOffset(full, "idx1");
        Assert.True(idx1Offset > 0);
        // Cut inside the final 00dc frame before idx1 so we drop partial tail + idx1, preserving wrong huge headers.
        var cutLength = idx1Offset - 11;
        var truncated = full[..cutLength];
        // Also inflate RIFF size to mimic GeoVision pre-allocated header.
        BinaryPrimitives.WriteUInt32LittleEndian(truncated.AsSpan(4, 4), 250_000_000u);
        await File.WriteAllBytesAsync(srcPath, truncated);

        var service = new AviRepairService(cacheDir);
        var repairedPath = await service.EnsurePlayablePathAsync(srcPath);

        Assert.NotEqual(srcPath, repairedPath);
        Assert.True(File.Exists(repairedPath));
        // Original truncated file must remain untouched.
        Assert.Equal(cutLength, new FileInfo(srcPath).Length);

        var repaired = await File.ReadAllBytesAsync(repairedPath);
        var riffSize = BinaryPrimitives.ReadUInt32LittleEndian(repaired.AsSpan(4, 4));
        Assert.Equal((uint)(repaired.Length - 8), riffSize);

        var moviOffset = FindTagOffset(repaired, "LIST");
        // Skip hdrl/strl LISTs to locate movi LIST.
        moviOffset = FindListMoviOffset(repaired);
        var moviSize = BinaryPrimitives.ReadUInt32LittleEndian(repaired.AsSpan(moviOffset + 4, 4));

        var repairedIdx1 = FindTagOffset(repaired, "idx1");
        Assert.Equal(moviOffset + 8 + (int)moviSize, repairedIdx1);

        var avihOffset = FindTagOffset(repaired, "avih");
        var avihFrames = BinaryPrimitives.ReadUInt32LittleEndian(repaired.AsSpan(avihOffset + 8 + 16, 4));
        Assert.Equal(2u, avihFrames); // 00db + first 00dc complete; cut frame dropped.

        var idx1Size = BinaryPrimitives.ReadUInt32LittleEndian(repaired.AsSpan(repairedIdx1 + 4, 4));
        Assert.Equal(4u * 16u, idx1Size); // 00db, 01db, 00dc, 01dc

        // Entry 0 (00db) must have keyframe flag 0x10 and offset 4; entry 2 (00dc) flag 0x00.
        Assert.Equal(0x10u, BinaryPrimitives.ReadUInt32LittleEndian(repaired.AsSpan(repairedIdx1 + 8 + 4, 4)));
        Assert.Equal(4u, BinaryPrimitives.ReadUInt32LittleEndian(repaired.AsSpan(repairedIdx1 + 8 + 8, 4)));
        Assert.Equal(0x00u, BinaryPrimitives.ReadUInt32LittleEndian(repaired.AsSpan(repairedIdx1 + 8 + 32 + 4, 4)));

        // Second call hits existing cache cleanly.
        var secondHit = await service.EnsurePlayablePathAsync(srcPath);
        Assert.Equal(repairedPath, secondHit);
    }

    [Fact]
    public async Task EnsurePlayablePathAsync_ZeroCompleteVideoFrames_ReturnsOriginalPath()
    {
        var cacheDir = Path.Combine(_tempRoot, "cache");
        var srcPath = Path.Combine(_tempRoot, "empty_movi.avi");
        var full = BuildSyntheticAvi(includeIdx1: false, truncateBytes: 0, declaredTotalFramesOverride: 10);
        var moviOff = FindListMoviOffset(full);
        // Truncate right in the middle of the very first chunk.
        var truncated = full[..(moviOff + 12 + 10)];
        await File.WriteAllBytesAsync(srcPath, truncated);

        var service = new AviRepairService(cacheDir);
        var result = await service.EnsurePlayablePathAsync(srcPath);

        Assert.Equal(srcPath, result);
        Assert.True(!Directory.Exists(cacheDir) || Directory.GetFiles(cacheDir).Length == 0);
    }

    [Fact]
    public async Task IsHealthyAvi_FlagsDamagedWithoutSlowingIndexer()
    {
        var archiveDir = Path.Combine(_tempRoot, "archive");
        var camDir = Path.Combine(archiveDir, "Cam01", "2026_11_29");
        Directory.CreateDirectory(camDir);

        var healthyPath = Path.Combine(camDir, "10_00_00.avi");
        var damagedPath = Path.Combine(camDir, "10_03_00.avi");

        await File.WriteAllBytesAsync(healthyPath, BuildSyntheticAvi(includeIdx1: true, truncateBytes: 0, declaredTotalFramesOverride: 125));
        await File.WriteAllBytesAsync(damagedPath, BuildSyntheticAvi(includeIdx1: false, truncateBytes: 12, declaredTotalFramesOverride: 999));

        var healthyInspection = AviRepairService.InspectAvi(healthyPath);
        var damagedInspection = AviRepairService.InspectAvi(damagedPath);

        Assert.True(healthyInspection.IsHealthy);
        Assert.Equal(TimeSpan.FromSeconds(5), healthyInspection.Duration);
        Assert.False(damagedInspection.IsHealthy);
        Assert.Null(damagedInspection.Duration);

        // Indexing stays metadata-only for speed; UI inspects expanded camera dates lazily.
        var index = await new ArchiveIndexer().IndexAsync(archiveDir);
        Assert.Equal(2, index.Segments.Count);
        Assert.False(index.Segments[0].IsDamaged);
        Assert.False(index.Segments[1].IsDamaged);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    private static byte[] BuildSyntheticAvi(bool includeIdx1, int truncateBytes, uint? declaredTotalFramesOverride)
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);

        // Minimal RIFF AVI with hdrl (avih + strh0 + strh1) + LIST movi containing 3 frames (00db, 01db, 00dc, 01dc, 00dc).
        bw.Write(Encoding.ASCII.GetBytes("RIFF"));
        bw.Write(0u); // placeholder
        bw.Write(Encoding.ASCII.GetBytes("AVI "));

        // hdrl
        bw.Write(Encoding.ASCII.GetBytes("LIST"));
        var hdrlSizePos = ms.Position;
        bw.Write(0u);
        bw.Write(Encoding.ASCII.GetBytes("hdrl"));

        // avih (56 bytes)
        bw.Write(Encoding.ASCII.GetBytes("avih"));
        bw.Write(56u);
        var avihPayloadStart = ms.Position;
        bw.Write(new byte[56]);
        var framesToWrite = declaredTotalFramesOverride ?? 3u;
        ms.Position = avihPayloadStart + 16;
        bw.Write(framesToWrite);
        ms.Position = avihPayloadStart + 56;

        // strl #0 (vids)
        WriteStrl(bw, ms, "vids", "GMP4", framesToWrite);
        // strl #1 (txts)
        WriteStrl(bw, ms, "txts", "GRV.", 2u);

        var hdrlEnd = ms.Position;
        ms.Position = hdrlSizePos;
        bw.Write((uint)(hdrlEnd - hdrlSizePos - 4));
        ms.Position = hdrlEnd;

        // LIST movi
        var moviPos = ms.Position;
        bw.Write(Encoding.ASCII.GetBytes("LIST"));
        var moviSizePos = ms.Position;
        bw.Write(0u);
        bw.Write(Encoding.ASCII.GetBytes("movi"));

        var idxEntries = new List<(string tag, uint flags, uint relOff, uint size)>();
        void WriteChunk(string tag, byte[] payload, uint flags)
        {
            var rel = (uint)(ms.Position - (moviPos + 8));
            bw.Write(Encoding.ASCII.GetBytes(tag));
            bw.Write((uint)payload.Length);
            bw.Write(payload);
            if ((payload.Length & 1) != 0) bw.Write((byte)0);
            idxEntries.Add((tag, flags, rel, (uint)payload.Length));
        }

        WriteChunk("00db", new byte[32], 0x10u);
        WriteChunk("01db", new byte[8], 0x10u);
        WriteChunk("00dc", new byte[24], 0x00u);
        WriteChunk("01dc", new byte[8], 0x00u);
        WriteChunk("00dc", new byte[20], 0x00u);

        var moviEnd = ms.Position;
        ms.Position = moviSizePos;
        bw.Write((uint)(moviEnd - (moviPos + 8)));
        ms.Position = moviEnd;

        if (includeIdx1)
        {
            bw.Write(Encoding.ASCII.GetBytes("idx1"));
            bw.Write((uint)(idxEntries.Count * 16));
            foreach (var e in idxEntries)
            {
                bw.Write(Encoding.ASCII.GetBytes(e.tag));
                bw.Write(e.flags);
                bw.Write(e.relOff);
                bw.Write(e.size);
            }
        }

        var totalEnd = ms.Position;
        ms.Position = 4;
        bw.Write((uint)(totalEnd - 8));
        var bytes = ms.ToArray();
        return truncateBytes > 0 ? bytes[..^truncateBytes] : bytes;
    }

    private static void WriteStrl(BinaryWriter bw, MemoryStream ms, string type, string handler, uint length)
    {
        bw.Write(Encoding.ASCII.GetBytes("LIST"));
        var sizePos = ms.Position;
        bw.Write(0u);
        bw.Write(Encoding.ASCII.GetBytes("strl"));

        bw.Write(Encoding.ASCII.GetBytes("strh"));
        bw.Write(56u);
        var start = ms.Position;
        bw.Write(new byte[56]);
        ms.Position = start;
        bw.Write(Encoding.ASCII.GetBytes(type));
        bw.Write(Encoding.ASCII.GetBytes(handler));
        ms.Position = start + 20;
        bw.Write(10u); // dwScale
        bw.Write(250u); // dwRate -> 25 fps
        ms.Position = start + 32;
        bw.Write(length);
        ms.Position = start + 56;

        var end = ms.Position;
        ms.Position = sizePos;
        bw.Write((uint)(end - sizePos - 4));
        ms.Position = end;
    }

    private static int FindTagOffset(byte[] data, string tag) =>
        Encoding.ASCII.GetString(data).IndexOf(tag, StringComparison.Ordinal);

    private static int FindListMoviOffset(byte[] data)
    {
        var s = Encoding.ASCII.GetString(data);
        var idx = s.IndexOf("movi", StringComparison.Ordinal);
        return idx >= 8 ? idx - 8 : -1;
    }
}
