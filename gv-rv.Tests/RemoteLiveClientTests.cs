using System.Buffers.Binary;
using System.Text;
using GvRv.Core.Models;
using GvRv.Core.Services;
using Xunit;

namespace GvRv.Tests;

public sealed class RemoteLiveClientTests
{
    [Theory]
    [InlineData(RemoteLiveStreamProfile.Stream1, 3840, 2160)]
    [InlineData(RemoteLiveStreamProfile.Stream2, 320, 240)]
    public void StartCommands_AskForTheSizeOfTheStreamBeforeTheStart(RemoteLiveStreamProfile profile, int width, int height)
    {
        var commands = RemoteLiveClient.StartCommands(2, profile);

        var size = commands.FindIndex(c => c.Data[0] == 0x5C);
        Assert.True(size >= 0);
        Assert.Equal(1, commands[size].Channel);
        Assert.Equal(width, BinaryPrimitives.ReadUInt16LittleEndian(commands[size].Data.AsSpan(2)));
        Assert.Equal(height, BinaryPrimitives.ReadUInt16LittleEndian(commands[size].Data.AsSpan(4)));
        Assert.Single(commands, c => c.Data[0] == 0x5C);
        // After the camera is chosen and before the stream starts.
        Assert.True(size > commands.FindIndex(c => c.Data[0] == 0x0A && c.Data[1] == 2));
        Assert.True(size < commands.FindIndex(c => c.Channel == 1 && c.Data is [0x01, 0x00]));
    }

    [Fact]
    public void EncodePassword_EncodesAsciiWithDescendingOffsetHex()
    {
        Assert.Equal(string.Empty, RemoteLiveClient.EncodePassword(string.Empty));
        Assert.Equal("35353535", RemoteLiveClient.EncodePassword("1234"));
    }

    [Fact]
    public void ParseCameraListResponse_ReadsNullTerminatedCameraNamesFromOffset33()
    {
        var buffer = new byte[425];
        buffer[0] = 0x01;
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(1, 4), 420);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(5, 4), 2);
        Encoding.ASCII.GetBytes("Camera 1\0Cam Two\0\0").CopyTo(buffer, 33);

        var cameras = RemoteLiveClient.ParseCameraListResponse(buffer);

        Assert.Equal(2, cameras.Count);
        Assert.Equal(0, cameras[0].Index);
        Assert.Equal("Camera 1", cameras[0].Name);
        Assert.Equal(1, cameras[1].Index);
        Assert.Equal("Cam Two", cameras[1].Name);
    }

    [Fact]
    public void ParseCameraListResponse_UsesActiveBitmaskAtOffset13ForChannelIndices()
    {
        var buffer = new byte[425];
        buffer[0] = 0x01;
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(1, 4), 420);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(5, 4), 8);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(13, 4), 0x0000017F); // bits 0..6 and 8
        Encoding.ASCII.GetBytes(
            "Camera 1\0Camera 2\0Camera 3\0Camera 4\0Camera 5\0Camera 6\0Camera 7\0Camera 9\0\0")
            .CopyTo(buffer, 33);

        var cameras = RemoteLiveClient.ParseCameraListResponse(buffer);

        Assert.Equal(8, cameras.Count);
        Assert.Equal([0, 1, 2, 3, 4, 5, 6, 8], cameras.Select(c => c.Index).ToArray());
        Assert.Equal("Camera 9", cameras[^1].Name);
    }

    [Fact]
    public void ParseCameraListResponse_HandlesPrependedServerInfo_AndIgnoresStandaloneServerInfo()
    {
        var standaloneServerInfo = new byte[209];
        standaloneServerInfo[0] = 0x01;
        Encoding.ASCII.GetBytes("DESKTOP-1DVUEFQ\0").CopyTo(standaloneServerInfo, 25);
        Assert.Empty(RemoteLiveClient.ParseCameraListResponse(standaloneServerInfo));

        var buffer = new byte[209 + 425];
        buffer[0] = 0x01;
        buffer[209] = 0x01;
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(210, 4), 420);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(214, 4), 1);
        Encoding.ASCII.GetBytes("Entrance\0").CopyTo(buffer, 209 + 33);

        var cameras = RemoteLiveClient.ParseCameraListResponse(buffer);

        var cam = Assert.Single(cameras);
        Assert.Equal("Entrance", cam.Name);
    }

    [Fact]
    public void ParseStreamHeaderBitmapInfo_Extracts40ByteHeaderAtOffset12()
    {
        Assert.Null(RemoteLiveClient.ParseStreamHeaderBitmapInfo(new byte[100]));

        var header = new byte[RemoteLiveClient.StreamHeaderSize];
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(12, 4), 40);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(16, 4), 320);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(20, 4), 240);

        var bmi = RemoteLiveClient.ParseStreamHeaderBitmapInfo(header);

        Assert.NotNull(bmi);
        Assert.Equal(40, bmi!.Length);
        Assert.Equal(320, BinaryPrimitives.ReadInt32LittleEndian(bmi.AsSpan(4, 4)));
        Assert.Equal(240, BinaryPrimitives.ReadInt32LittleEndian(bmi.AsSpan(8, 4)));
    }

    [Fact]
    public void TryParseVideoFrame_HandlesPartialAndMultiFrameBuffers()
    {
        var frame1 = BuildSyntheticFrame(320, 240, [1, 2, 3, 4, 5]);
        var frame2 = BuildSyntheticFrame(640, 480, [9, 8, 7]);
        var combined = new byte[frame1.Length + frame2.Length];
        frame1.CopyTo(combined, 0);
        frame2.CopyTo(combined, frame1.Length);

        // Partial header
        Assert.False(RemoteLiveClient.TryParseVideoFrame(combined.AsSpan(0, 100), out var partialFrame, out var consumed));
        Assert.Null(partialFrame);
        Assert.Equal(0, consumed);

        // Header present, payload incomplete
        Assert.False(RemoteLiveClient.TryParseVideoFrame(combined.AsSpan(0, frame1.Length - 1), out partialFrame, out consumed));
        Assert.Null(partialFrame);
        Assert.Equal(0, consumed);

        // First frame
        Assert.True(RemoteLiveClient.TryParseVideoFrame(combined, out var parsed1, out var consumed1));
        Assert.NotNull(parsed1);
        Assert.Equal(frame1.Length, consumed1);
        Assert.Equal(320, parsed1!.Width);
        Assert.Equal(240, parsed1.Height);
        Assert.Equal(new DateTime(2026, 12, 7, 14, 30, 15, 250), parsed1.Timestamp);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5 }, parsed1.Payload);

        // Second frame
        Assert.True(RemoteLiveClient.TryParseVideoFrame(combined.AsSpan(consumed1), out var parsed2, out var consumed2));
        Assert.NotNull(parsed2);
        Assert.Equal(frame2.Length, consumed2);
        Assert.Equal(640, parsed2!.Width);
        Assert.Equal(480, parsed2.Height);
        Assert.Equal(new byte[] { 9, 8, 7 }, parsed2.Payload);
    }

    [Fact]
    public void VfwFrameDecoder_TryCreate_ReturnsNullForInvalidInput()
    {
        Assert.Null(VfwFrameDecoder.TryCreate([]));
        Assert.Null(VfwFrameDecoder.TryCreate(new byte[10]));
    }

    private static byte[] BuildSyntheticFrame(int width, int height, byte[] payload)
    {
        var buffer = new byte[RemoteLiveClient.FrameHeaderSize + payload.Length];
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0, 4), 100);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(4, 4), 8700);
        Encoding.ASCII.GetBytes("GMP4").CopyTo(buffer, 56);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(60, 4), width);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(64, 4), height);

        // SYSTEMTIME at offset 76: 2026-12-07 14:30:15.250
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(76, 2), 2026);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(78, 2), 12);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(82, 2), 7);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(84, 2), 14);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(86, 2), 30);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(88, 2), 15);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(90, 2), 250);

        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(172, 4), payload.Length);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(176, 4), payload.Length);
        payload.CopyTo(buffer, RemoteLiveClient.FrameHeaderSize);
        return buffer;
    }
}
