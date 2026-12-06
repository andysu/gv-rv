using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using GvRv.Core.Services;
using Xunit;

namespace GvRv.Tests;

public class RemoteViewLogClientTests
{
    [Fact]
    public void ParseCameraInfoResponse_ParsesNameHandleAndDates()
    {
        var pkt = new byte[146];
        pkt[5] = 0x50;
        pkt[6] = 0x05;
        pkt[7] = 0x11;
        pkt[69] = 0x01;
        Encoding.ASCII.GetBytes("Camera 1\0").CopyTo(pkt, 77);
        BinaryPrimitives.WriteUInt32LittleEndian(pkt.AsSpan(113, 4), 0x8C);
        GeoSystemTime.Write(pkt.AsSpan(117, 16), new DateTime(2026, 12, 6, 19, 15, 22));
        BinaryPrimitives.WriteUInt32LittleEndian(pkt.AsSpan(134, 4), 20261205);
        BinaryPrimitives.WriteUInt32LittleEndian(pkt.AsSpan(138, 4), 20261206);
        BinaryPrimitives.WriteUInt32LittleEndian(pkt.AsSpan(142, 4), 0);

        var cam = RemoteViewLogClient.ParseCameraInfoResponse(pkt, 1);

        Assert.NotNull(cam);
        Assert.Equal(1, cam.CameraId);
        Assert.Equal("Camera 1", cam.Name);
        Assert.Equal(0x8Cu, cam.CameraHandle);
        Assert.Equal(new DateTime(2026, 12, 6, 19, 15, 22), cam.LastWriteTime);
        Assert.Equal(new[] { new DateOnly(2026, 12, 5), new DateOnly(2026, 12, 6) }, cam.AvailableDates);
    }

    [Fact]
    public void ParseTimelineResponse_DecodesTimestampsAndFiltersPreviousDayRollover()
    {
        // 3 items: [0] Dec 6 23:57:18 (rollover), [1] Dec 7 00:05:18, [2] Dec 7 00:22:53
        var count = 3;
        var pkt = new byte[73 + count * 9];
        pkt[5] = 0x50;
        pkt[6] = 0x05;
        pkt[7] = 0x02;
        pkt[70] = 0x01;
        BinaryPrimitives.WriteUInt16LittleEndian(pkt.AsSpan(71, 2), (ushort)count);

        BinaryPrimitives.WriteUInt32LittleEndian(pkt.AsSpan(73, 4), 1106235718u);
        BinaryPrimitives.WriteUInt32LittleEndian(pkt.AsSpan(77, 4), 1107000518u);
        BinaryPrimitives.WriteUInt32LittleEndian(pkt.AsSpan(81, 4), 1107002253u);

        BinaryPrimitives.WriteUInt32LittleEndian(pkt.AsSpan(85, 4), 9124294u);
        BinaryPrimitives.WriteUInt32LittleEndian(pkt.AsSpan(89, 4), 9693756u);
        BinaryPrimitives.WriteUInt32LittleEndian(pkt.AsSpan(93, 4), 9130672u);

        pkt[97] = 1;
        pkt[98] = 3;
        pkt[99] = 1;

        var segments = RemoteViewLogClient.ParseTimelineResponse(
            pkt,
            cameraId: 1,
            date: new DateOnly(2026, 12, 7),
            host: "192.0.2.10",
            port: 5552);

        Assert.Equal(2, segments.Count);
        Assert.Equal(new DateTime(2026, 12, 7, 0, 5, 18), segments[0].StartTime);
        Assert.Equal(new DateTime(2026, 12, 7, 0, 22, 53), segments[1].StartTime);
        Assert.True(segments[0].IsRemote);
        Assert.Equal(9693756L, segments[0].FileSizeBytes);
    }

    [Fact]
    public void ParseFindFileAndOpenAviResponses_ExtractPathAndMetadata()
    {
        var path = @"E:\Data-E\cam01\1206\Event20261206002758001.Avi";
        var pathBytes = Encoding.ASCII.GetBytes(path);
        var findResp = new byte[73 + pathBytes.Length];
        findResp[5] = 0x50;
        findResp[6] = 0x05;
        findResp[7] = 0x08;
        findResp[69] = 0x01;
        BinaryPrimitives.WriteUInt16LittleEndian(findResp.AsSpan(71, 2), (ushort)pathBytes.Length);
        pathBytes.CopyTo(findResp, 73);

        Assert.Equal(path, RemoteViewLogClient.ParseFindFileResponse(findResp));

        var openResp = new byte[153];
        openResp[5] = 0x50;
        openResp[6] = 0x00;
        openResp[7] = 0x00;
        BinaryPrimitives.WriteUInt32LittleEndian(openResp.AsSpan(73, 4), 0x10);
        BinaryPrimitives.WriteInt32LittleEndian(openResp.AsSpan(77, 4), 40);
        BinaryPrimitives.WriteInt32LittleEndian(openResp.AsSpan(81, 4), 704);
        BinaryPrimitives.WriteInt32LittleEndian(openResp.AsSpan(85, 4), 576);
        Encoding.ASCII.GetBytes("GMP4").CopyTo(openResp, 93);
        GeoSystemTime.Write(openResp.AsSpan(117, 16), new DateTime(2026, 12, 6, 0, 27, 58));
        GeoSystemTime.Write(openResp.AsSpan(133, 16), new DateTime(2026, 12, 6, 0, 28, 14));
        BinaryPrimitives.WriteUInt32LittleEndian(openResp.AsSpan(149, 4), 383);

        var openInfo = RemoteViewLogClient.ParseOpenAviResponse(openResp);
        Assert.NotNull(openInfo);
        Assert.Equal(0x10u, openInfo.FileHandle);
        Assert.Equal(383u, openInfo.FrameCount);
        Assert.Equal(40, openInfo.BitmapInfoHeader.Length);
    }

    [Fact]
    public void EncryptWithCryptoApiBlob_ProducesLittleEndianPkcs1Ciphertext()
    {
        using var rsa = RSA.Create(1024);
        var p = rsa.ExportParameters(true);

        var blob = new byte[20 + p.Modulus!.Length];
        blob[0] = 0x06;
        blob[1] = 0x02;
        BinaryPrimitives.WriteUInt32LittleEndian(blob.AsSpan(8, 4), 0x31415352); // "RSA1"
        BinaryPrimitives.WriteInt32LittleEndian(blob.AsSpan(12, 4), 1024);
        var expRev = p.Exponent!.Reverse().ToArray();
        expRev.CopyTo(blob, 16);
        var modRev = p.Modulus.Reverse().ToArray();
        modRev.CopyTo(blob, 20);

        var plain = Encoding.ASCII.GetBytes("test-user:testpass");
        var cipherLe = RemoteViewLogClient.EncryptWithCryptoApiBlob(blob, plain);

        Assert.Equal(128, cipherLe.Length);
        var cipherBe = cipherLe.Reverse().ToArray();
        var decrypted = rsa.Decrypt(cipherBe, RSAEncryptionPadding.Pkcs1);
        Assert.Equal(plain, decrypted);
    }
}
