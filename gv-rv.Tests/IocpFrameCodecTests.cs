using GvRv.Core.Services;
using Xunit;

namespace GvRv.Tests;

public class IocpFrameCodecTests
{
    [Fact]
    public async Task ReadPayloadAsync_DecodesCapturedInitIdentifyPacket()
    {
        // Real 85-byte INIT_IDENTIFY packet captured from ws://192.0.2.10:80/rpb
        byte[] captured =
        [
            0x00, 0x50, 0x00, 0x00, 0x00,
            0x50, 0x04, 0x07, 0x00, 0xD4, 0x19, 0x00, 0x00, 0x50, 0x00, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00,
            0xEA, 0x07, 0x0C, 0x00, 0x00, 0x00, 0x06, 0x00, 0x10, 0x00, 0x1E, 0x00, 0x1C, 0x00, 0x75, 0x03
        ];

        using var ms = new MemoryStream(captured);
        var payload = await IocpFrameCodec.ReadPayloadAsync(ms);

        Assert.NotNull(payload);
        Assert.Equal(80, payload!.Length);
        Assert.True(GvNetHeader.TryParse(payload, out var hdr));
        Assert.Equal((byte)0x50, hdr.Marker);
        Assert.Equal((byte)0x04, hdr.Type);
        Assert.Equal((byte)0x07, hdr.Command);
        Assert.Equal((byte)0x00, hdr.Direction);
        Assert.Equal(80u, hdr.PayloadLength);

        Assert.True(GeoSystemTime.TryRead(payload.AsSpan(GvNetHeader.Size, GeoSystemTime.Size), out var serverTime));
        Assert.Equal(new DateTime(2026, 12, 6, 16, 30, 28, 885), serverTime);
    }

    [Fact]
    public async Task ReadPayloadAsync_RejectsOversizedOrCorruptHeader()
    {
        byte[] oversized = [0x00, 0xFF, 0xFF, 0xFF, 0x7F];
        using var ms1 = new MemoryStream(oversized);
        await Assert.ThrowsAsync<InvalidDataException>(() => IocpFrameCodec.ReadPayloadAsync(ms1, maxFrameLength: 1024 * 1024));

        byte[] badMarker = [0x01, 0x10, 0x00, 0x00, 0x00];
        using var ms2 = new MemoryStream(badMarker);
        await Assert.ThrowsAsync<InvalidDataException>(() => IocpFrameCodec.ReadPayloadAsync(ms2));
    }

    [Fact]
    public void EncodeFrame_AndSystemTime_RoundTrip()
    {
        var payload = new byte[GvNetHeader.Size + GeoSystemTime.Size];
        var hdr = new GvNetHeader(0xAB, 0x07, 0x01, 0x01, 0, (uint)payload.Length, 42, 4);
        hdr.WriteTo(payload);
        var dt = new DateTime(2026, 12, 6, 19, 28, 1, 67);
        GeoSystemTime.Write(payload.AsSpan(GvNetHeader.Size, GeoSystemTime.Size), dt);

        var frame = IocpFrameCodec.EncodeFrame(payload);
        Assert.Equal(IocpFrameCodec.HeaderSize + payload.Length, frame.Length);
        Assert.True(IocpFrameCodec.TryReadHeader(frame, out var len));
        Assert.Equal(payload.Length, len);

        Assert.True(GvNetHeader.TryParse(frame.AsSpan(IocpFrameCodec.HeaderSize), out var parsedHdr));
        Assert.Equal(hdr, parsedHdr);
        Assert.True(GeoSystemTime.TryRead(frame.AsSpan(IocpFrameCodec.HeaderSize + GvNetHeader.Size), out var parsedDt));
        Assert.Equal(dt, parsedDt);
    }
}
