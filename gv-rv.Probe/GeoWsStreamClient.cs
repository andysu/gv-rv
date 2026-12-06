using System.Buffers.Binary;
using System.Net.WebSockets;

namespace GvRv.Probe;

internal static class GeoWsStreamClient
{
    // Captured GVClientModule.wasm check_user payload (Type=0x04, Cmd=0x04) for protocol verification.
    // Replace or generate dynamically once encryption key schedule is extracted.
    private static readonly byte[] SampleCheckUserFrame =
    [
        0x00, 0x9e, 0x00, 0x00, 0x00,
        0xab, 0x04, 0x04, 0x01, 0x00, 0x00, 0x00, 0x00, 0x9e, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x04, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x00, 0x00, 0x04, 0x00, 0x56, 0x00, 0x00, 0x00, 0x20, 0x00, 0x20, 0x00, 0x10, 0x00,
        0xb1, 0x76, 0x35, 0xf2, 0xe6, 0x70, 0xbf, 0x31, 0x97, 0x6c, 0xb0, 0xbf, 0xca, 0xda, 0x9e, 0x6d,
        0x97, 0x6c, 0xb0, 0xbf, 0xca, 0xda, 0x9e, 0x6d, 0x97, 0x6c, 0xb0, 0xbf, 0xca, 0xda, 0x9e, 0x6d,
        0x75, 0xc8, 0x16, 0xb5, 0x64, 0x5b, 0xdd, 0xce, 0x97, 0x6c, 0xb0, 0xbf, 0xca, 0xda, 0x9e, 0x6d,
        0x97, 0x6c, 0xb0, 0xbf, 0xca, 0xda, 0x9e, 0x6d, 0x97, 0x6c, 0xb0, 0xbf, 0xca, 0xda, 0x9e, 0x6d,
        0x1e, 0x01, 0x4e, 0xc0, 0xff, 0x62, 0x05, 0xe5, 0xf3, 0x04, 0x5b, 0x06, 0x3b
    ];

    public static async Task RunPlaybackProbeAsync(string host, int port, int camOneBased, DateTime startLocal, int durationSec)
    {
        using var ws = new ClientWebSocket();
        ws.Options.AddSubProtocol("binary");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var uri = new Uri($"ws://{host}:{port}/rpb");
        await ws.ConnectAsync(uri, cts.Token);
        Console.WriteLine($"Connected to {uri} (SubProtocol={ws.SubProtocol})");

        var recvBuf = new byte[1024 * 1024];
        var initFrame = await ReceiveSingleMessageAsync(ws, recvBuf, cts.Token);
        Console.WriteLine($"[1] INIT_IDENTIFY ({initFrame.Length} B): {BitConverter.ToString(initFrame, 0, Math.Min(32, initFrame.Length))}");

        await ws.SendAsync(SampleCheckUserFrame, WebSocketMessageType.Binary, true, cts.Token);
        Console.WriteLine($"[2] Sent check_user ({SampleCheckUserFrame.Length} B)");

        var authResp = await ReceiveSingleMessageAsync(ws, recvBuf, cts.Token);
        Console.WriteLine($"[3] Auth response ({authResp.Length} B): {BitConverter.ToString(authResp, 0, Math.Min(96, authResp.Length))}");

        var endLocal = startLocal.AddSeconds(durationSec);
        var seekFrame = BuildSeekFrame(camOneBased, startLocal, startLocal, endLocal);
        await ws.SendAsync(seekFrame, WebSocketMessageType.Binary, true, cts.Token);
        Console.WriteLine($"[4] Sent seek Cam{camOneBased:D2} [{startLocal:HH:mm:ss}..{endLocal:HH:mm:ss}] ({seekFrame.Length} B)");

        var seekResp = await ReceiveSingleMessageAsync(ws, recvBuf, cts.Token);
        Console.WriteLine($"[5] Seek response ({seekResp.Length} B): {BitConverter.ToString(seekResp, 0, Math.Min(96, seekResp.Length))}");

        var playFrame = BuildPlayFrame(DateTime.Now);
        await ws.SendAsync(playFrame, WebSocketMessageType.Binary, true, cts.Token);
        Console.WriteLine($"[6] Sent play ({playFrame.Length} B)");

        for (var i = 0; i < 15; i++)
        {
            var pkt = await ReceiveSingleMessageAsync(ws, recvBuf, cts.Token);
            if (pkt.Length == 0)
            {
                break;
            }

            var type = pkt.Length > 6 ? pkt[6] : 0;
            var cmd = pkt.Length > 7 ? pkt[7] : 0;
            var previewLen = Math.Min(pkt.Length, 48);
            Console.WriteLine($"[pkt #{i + 1}] len={pkt.Length} Type=0x{type:X2} Cmd=0x{cmd:X2} head={BitConverter.ToString(pkt, 0, previewLen)}");
        }
    }

    private static async Task<byte[]> ReceiveSingleMessageAsync(ClientWebSocket ws, byte[] buffer, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        while (true)
        {
            var res = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
            if (res.MessageType == WebSocketMessageType.Close)
            {
                return ms.ToArray();
            }

            ms.Write(buffer, 0, res.Count);
            if (res.EndOfMessage)
            {
                return ms.ToArray();
            }
        }
    }

    private static byte[] BuildSeekFrame(int camOneBased, DateTime start, DateTime seek, DateTime end)
    {
        var frame = new byte[149];
        frame[0] = 0x00;
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(1, 4), 144);
        frame[5] = 0xAB;
        frame[6] = 0x07;
        frame[7] = 0x00;
        frame[8] = 0x01;
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(13, 4), 144);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(21, 4), 4);
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(75, 2), (ushort)camOneBased);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(77, 4), 10000);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(81, 4), 10000);
        WriteSystemTime(frame.AsSpan(85, 16), start);
        WriteSystemTime(frame.AsSpan(101, 16), seek);
        WriteSystemTime(frame.AsSpan(117, 16), end);
        WriteSystemTime(frame.AsSpan(133, 16), DateTime.Now);
        return frame;
    }

    private static byte[] BuildPlayFrame(DateTime now)
    {
        var frame = new byte[89];
        frame[0] = 0x00;
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(1, 4), 84);
        frame[5] = 0xAB;
        frame[6] = 0x07;
        frame[7] = 0x01;
        frame[8] = 0x01;
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(13, 4), 84);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(21, 4), 4);
        WriteSystemTime(frame.AsSpan(73, 16), now);
        return frame;
    }

    private static void WriteSystemTime(Span<byte> dest, DateTime dt)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(dest.Slice(0, 2), (ushort)dt.Year);
        BinaryPrimitives.WriteUInt16LittleEndian(dest.Slice(2, 2), (ushort)dt.Month);
        BinaryPrimitives.WriteUInt16LittleEndian(dest.Slice(4, 2), (ushort)dt.DayOfWeek);
        BinaryPrimitives.WriteUInt16LittleEndian(dest.Slice(6, 2), (ushort)dt.Day);
        BinaryPrimitives.WriteUInt16LittleEndian(dest.Slice(8, 2), (ushort)dt.Hour);
        BinaryPrimitives.WriteUInt16LittleEndian(dest.Slice(10, 2), (ushort)dt.Minute);
        BinaryPrimitives.WriteUInt16LittleEndian(dest.Slice(12, 2), (ushort)dt.Second);
        BinaryPrimitives.WriteUInt16LittleEndian(dest.Slice(14, 2), (ushort)dt.Millisecond);
    }
}
