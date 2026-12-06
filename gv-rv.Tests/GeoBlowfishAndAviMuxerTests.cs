using System.Buffers.Binary;
using GvRv.Core.Services;
using Xunit;

namespace GvRv.Tests;

public class GeoBlowfishAndAviMuxerTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"gv-rv-mux-test-{Guid.NewGuid():N}");

    [Fact]
    public void BuildCheckUserFrame_MatchesCapturedWasmEncryption()
    {
        byte[] capturedKey = [0x2D, 0xEB, 0xB7, 0x25, 0x1D, 0x05, 0x30, 0xAA, 0x7A, 0x07, 0xC7, 0x46, 0xAE, 0x27, 0xC0, 0xF8];
        byte[] expectedUserBlock = [0x5D, 0x01, 0xD2, 0x6D, 0x5E, 0x98, 0x39, 0xE4];
        byte[] expectedZeroBlock = [0x8A, 0x87, 0xC7, 0x85, 0x24, 0xA8, 0xF5, 0xAF];

        var frame = GeoBlowfishCipher.BuildCheckUserFrame("test-user", "test-password", capturedKey);

        Assert.Equal(163, frame.Length);
        Assert.Equal(expectedUserBlock, frame.AsSpan(83, 8).ToArray());
        Assert.Equal(expectedZeroBlock, frame.AsSpan(91, 8).ToArray());
        Assert.Equal(capturedKey, frame.AsSpan(147, 16).ToArray());
    }

    [Fact]
    public void WriteAvi_ProducesValidPlayableRiffAvi()
    {
        Directory.CreateDirectory(_tempDir);
        var outPath = Path.Combine(_tempDir, "test.avi");

        // 40-byte BITMAPINFOHEADER (704x576 GMP4)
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

        AviMuxer.WriteAvi(outPath, bih, frames, 2.0);

        Assert.True(File.Exists(outPath));
        Assert.True(AviHeaderValidator.IsValidAviFile(outPath));
        var inspection = AviRepairService.InspectAvi(outPath);
        Assert.True(inspection.IsHealthy);
        Assert.True(inspection.Duration > TimeSpan.Zero);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
