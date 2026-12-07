using System.Buffers.Binary;
using GvRv.Core.Models;
using GvRv.Core.Services;
using Xunit;

namespace GvRv.Tests;

public class RemoteSessionPlaybackSourceTests : IDisposable
{
    private readonly string _cacheDir = Path.Combine(Path.GetTempPath(), $"gv-rv-session-src-{Guid.NewGuid():N}");

    [Fact]
    public void TryGetLocalSegmentPath_IsTrueOnlyForValidCachedOrLocalFiles()
    {
        using var source = CreateSource();
        var segment = new ArchiveSegment(2, new DateTime(2026, 12, 6, 0, 1, 39), new DateTime(2026, 12, 6, 0, 2, 39),
            string.Empty, 0, IsRemote: true, RemoteRecordId: "rec1");

        Assert.False(source.TryGetLocalSegmentPath(segment, out var missingPath));
        Assert.Equal(Path.Combine(_cacheDir, "cam02", "rec1.avi"), missingPath);

        WriteValidAvi(missingPath);
        Assert.True(source.TryGetLocalSegmentPath(segment, out var cachedPath));
        Assert.Equal(missingPath, cachedPath);

        var localFile = Path.Combine(_cacheDir, "local.avi");
        WriteValidAvi(localFile);
        var localSegment = segment with { IsRemote = false, FilePath = localFile, RemoteRecordId = null };
        Assert.True(source.TryGetLocalSegmentPath(localSegment, out var localPath));
        Assert.Equal(localFile, localPath);
    }

    [Fact]
    public void CreatePlaybackSession_DoesNotConnect_AndFailsAfterDispose()
    {
        var source = CreateSource();
        var segment = new ArchiveSegment(1, new DateTime(2026, 12, 6, 0, 1, 39), new DateTime(2026, 12, 6, 0, 2, 39),
            string.Empty, 0, IsRemote: true, RemoteRecordId: "rec1");

        Assert.True(source.SupportsSessionPlayback);
        var session = source.CreatePlaybackSession(segment, connectionSlot: 0);
        Assert.False(session.IsOpen);
        Assert.Equal(PlaybackState.Opening, session.State);

        source.Dispose();
        Assert.Throws<ObjectDisposedException>(() => source.CreatePlaybackSession(segment, connectionSlot: 1));
    }

    public void Dispose()
    {
        if (Directory.Exists(_cacheDir))
        {
            Directory.Delete(_cacheDir, recursive: true);
        }
    }

    private RemoteViewLogArchiveSource CreateSource() =>
        new(new RemoteViewLogConnectionOptions("192.0.2.10", 5552, "u", "p"), cacheDirectory: _cacheDir);

    private static void WriteValidAvi(string path)
    {
        var bih = new byte[40];
        BinaryPrimitives.WriteUInt32LittleEndian(bih.AsSpan(0, 4), 40);
        BinaryPrimitives.WriteInt32LittleEndian(bih.AsSpan(4, 4), 704);
        BinaryPrimitives.WriteInt32LittleEndian(bih.AsSpan(8, 4), 576);
        BinaryPrimitives.WriteUInt16LittleEndian(bih.AsSpan(12, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bih.AsSpan(14, 2), 24);
        bih[16] = (byte)'G'; bih[17] = (byte)'M'; bih[18] = (byte)'P'; bih[19] = (byte)'4';
        var frames = new List<RemoteVideoFrame>
        {
            new([0x01, 0x02, 0x03, 0x04, 0x05], true, new DateTime(2026, 12, 6, 0, 1, 39)),
            new([0x06, 0x07, 0x08], false, new DateTime(2026, 12, 6, 0, 1, 40)),
        };
        AviMuxer.WriteAvi(path, bih, frames, 2.0);
    }
}
