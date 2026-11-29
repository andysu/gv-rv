using GvRv.Core.Models;
using GvRv.Core.Services;
using Xunit;

namespace GvRv.Tests;

public class ArchiveSourceTests
{
    [Fact]
    public void RemoteViewLogConnectionOptions_ValidatesHostPortAndTimeouts()
    {
        var opts = new RemoteViewLogConnectionOptions(" 192.168.1.50 ", username: "admin", password: "secret");
        Assert.Equal("192.168.1.50", opts.Host);
        Assert.Equal(RemoteViewLogConnectionOptions.DefaultPort, opts.Port);
        Assert.Equal(5552, opts.Port);

        Assert.Throws<ArgumentException>(() => new RemoteViewLogConnectionOptions(" "));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RemoteViewLogConnectionOptions("127.0.0.1", port: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RemoteViewLogConnectionOptions("127.0.0.1", port: 70000));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RemoteViewLogConnectionOptions("127.0.0.1", connectTimeout: TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RemoteViewLogConnectionOptions("127.0.0.1", readTimeout: TimeSpan.FromSeconds(-1)));
    }

    [Fact]
    public async Task LocalDirectoryArchiveSource_LoadsIndexAndMaterializesPath()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"gv-rv-src-{Guid.NewGuid():N}");
        var camDir = Path.Combine(tempRoot, "Cam02");
        Directory.CreateDirectory(camDir);
        var aviPath = Path.Combine(camDir, "20261129_101500.avi");
        await File.WriteAllBytesAsync(aviPath, new byte[64]);

        try
        {
            IArchiveSource source = new LocalDirectoryArchiveSource(tempRoot);
            Assert.Equal(ArchiveSourceKind.LocalDirectory, source.Kind);
            Assert.Equal(tempRoot, source.DisplayName);

            var index = await source.LoadIndexAsync();
            var seg = Assert.Single(index.Segments);
            Assert.False(seg.IsRemote);
            Assert.Null(seg.RemoteRecordId);

            var materialized = await source.MaterializeSegmentAsync(seg);
            Assert.Equal(aviPath, materialized);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void ArchiveSegment_SupportsRemoteMetadataWithoutBreakingLocalDefaults()
    {
        var t0 = new DateTime(2026, 11, 29, 12, 0, 0);
        var local = new ArchiveSegment(1, t0, t0.AddMinutes(3), @"D:\Cam01\120000.avi", 1234);
        Assert.False(local.IsRemote);
        Assert.Null(local.RemoteRecordId);

        var remote = new ArchiveSegment(1, t0, t0.AddMinutes(3), "remote://1/rec-42", 0, IsRemote: true, RemoteRecordId: "rec-42");
        Assert.True(remote.IsRemote);
        Assert.Equal("rec-42", remote.RemoteRecordId);
    }
}
