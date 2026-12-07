using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;

namespace GvRv.Probe;

internal static class GeoLive4550Client
{
    public static async Task RunAsync(
        string host,
        int commandPort,
        int streamPort,
        string username,
        string password,
        int cameraIndexZeroBased = 0,
        int durationSeconds = 5)
    {
        var guidStr = $"_%{Guid.NewGuid():D}\0";

        using var tcp1 = new TcpClient { NoDelay = true };
        using var tcp2 = new TcpClient { NoDelay = true };
        await Task.WhenAll(tcp1.ConnectAsync(host, commandPort), tcp2.ConnectAsync(host, commandPort));
        using var stream1 = tcp1.GetStream();
        using var stream2 = tcp2.GetStream();

        // Step 1: 4550 greeting + role tag
        var echo1 = await InitRole4550Async("1-VID", stream1, 1);
        var echo2 = await InitRole4550Async("2-CTL", stream2, 2);

        // Step 2: Connect 5550 sockets and send 4-byte role tags BEFORE waiting for RDY on 4550!
        using var media1 = new TcpClient { NoDelay = true };
        using var media2 = new TcpClient { NoDelay = true };
        await Task.WhenAll(media1.ConnectAsync(host, streamPort), media2.ConnectAsync(host, streamPort));
        using var mStream1 = media1.GetStream();
        using var mStream2 = media2.GetStream();
        await mStream1.WriteAsync(echo1);
        await mStream2.WriteAsync(echo2);
        Console.WriteLine($"Connected 5550 sockets and sent tags {BitConverter.ToString(echo1)} / {BitConverter.ToString(echo2)} (before RDY)");

        // Step 3: Wait for RDY and complete auth + config on 4550
        await LoginChannelAsync("1-VID", stream1, username, password, guidStr);
        await LoginChannelAsync("2-CTL", stream2, username, password, null);

        // On channel 2: send 0x3E + 0x01-0x00
        await stream2.WriteAsync(new byte[] { 0x3E, 0x00, 0x50, 0x00, 0x96, 0x00, 0x27, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 });
        await Task.Delay(80);
        await stream2.WriteAsync(new byte[] { 0x01, 0x00 });
        await Task.Delay(80);

        // On channel 1: select camera & resolution & 0x60-0x00 -> starts 5550 stream
        await stream1.WriteAsync(new byte[] { 0x0A, (byte)cameraIndexZeroBased, 0x0C, 0x00, 0x0B, 0x00 });
        await Task.Delay(80);
        await stream1.WriteAsync(new byte[] { 0x5C, 0x00, 0x40, 0x01, 0xF0, 0x00 });
        await Task.Delay(80);
        await stream1.WriteAsync(new byte[] { 0x60, 0x00 });
        await Task.Delay(80);
        await stream1.WriteAsync(new byte[] { 0x01, 0x00 });
        await stream2.WriteAsync(new byte[] { 0x73, 0x00 });
        var ack = await ReadUpToAsync(stream1, 6, 500);
        Console.WriteLine($"4550 start ack ({ack.Length} B): {BitConverter.ToString(ack)}");

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(durationSeconds));
        var t1 = ReadStreamPreviewAsync("5550-VID", mStream1, cts.Token);
        var t2 = ReadStreamPreviewAsync("5550-CTL", mStream2, cts.Token);
        var (c1, b1) = await t1;
        var (c2, b2) = await t2;
        Console.WriteLine($"Live stream summary ({durationSeconds}s): VID=({c1} chunks, {b1} B), CTL=({c2} chunks, {b2} B)");
    }

    private static async Task<byte[]> InitRole4550Async(string label, NetworkStream stream, byte role)
    {
        var ver = await ReadExactBytesAsync(stream, 4);
        Console.WriteLine($"[{label}] ver={BinaryPrimitives.ReadUInt32LittleEndian(ver)}");
        await stream.WriteAsync(new byte[] { role, 0x00, 0x00, 0x00 });
        var echo = await ReadExactBytesAsync(stream, 4);
        Console.WriteLine($"[{label}] echo={BitConverter.ToString(echo)}");
        return echo;
    }

    private static async Task LoginChannelAsync(
        string label,
        NetworkStream stream,
        string username,
        string password,
        string? guidStr)
    {
        var rdy = await ReadExactBytesAsync(stream, 4); // 52-44-59-00 ("RDY\0")
        Console.WriteLine($"[{label}] rdy={BitConverter.ToString(rdy)}");

        await stream.WriteAsync(new byte[] { 0xFE, 0x00, 0xD0, 0x20, 0x00, 0x00 });
        var b1 = await ReadExactBytesAsync(stream, 1);

        await stream.WriteAsync(new byte[] { 0x43, 0x00 });
        var b5 = await ReadExactBytesAsync(stream, 5);

        var encodedPwd = EncodePassword(password);
        var pwdBytes = Encoding.ASCII.GetBytes(encodedPwd);
        var userBytes = Encoding.ASCII.GetBytes(username);
        var bodyLen = pwdBytes.Length + 1 + userBytes.Length + 5;
        var authBody = new byte[6 + bodyLen];
        authBody[0] = 0x44;
        BinaryPrimitives.WriteInt32LittleEndian(authBody.AsSpan(2, 4), bodyLen);
        pwdBytes.CopyTo(authBody, 6);
        userBytes.CopyTo(authBody, 6 + pwdBytes.Length + 1);
        authBody[^1] = 0xC6;
        await stream.WriteAsync(authBody);

        var authResp = await ReadExactBytesAsync(stream, 5);
        Console.WriteLine($"[{label}] b1={b1[0]:X2}, b5={BitConverter.ToString(b5)}, authResp={BitConverter.ToString(authResp)}");

        if (guidStr is not null)
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes(guidStr));
            var svrInfo = await ReadUpToAsync(stream, 210, 600);
            Console.WriteLine($"[{label}] guid+svrInfo={svrInfo.Length} B");
        }
        else
        {
            var svrInfo = await ReadUpToAsync(stream, 209, 600);
            Console.WriteLine($"[{label}] svrInfo={svrInfo.Length} B");
        }

        foreach (var (cmd, expectedLen) in new[]
                 {
                     (new byte[] { 0x77, 0x00, 0x78, 0x01, 0x01, 0x00, 0x00, 0x00, 0xFF, 0xFF, 0xFF, 0xFF }, 425),
                     (new byte[] { 0x79, 0x00, 0x01, 0x00, 0x00, 0x00, 0x7F, 0x01, 0x00, 0x00 }, 1125),
                     (new byte[] { 0x7A, 0x00, 0x01, 0x00, 0x00, 0x00, 0x7F, 0x01, 0x00, 0x00 }, 141),
                     (new byte[] { 0x7B, 0x00, 0x01, 0x00, 0x00, 0x00, 0x7F, 0x01, 0x00, 0x00 }, 141),
                     (new byte[] { 0x78, 0x02, 0x01, 0x00, 0x00, 0x00, 0xFF, 0xFF, 0xFF, 0xFF }, 433),
                     (new byte[] { 0x78, 0x03, 0x01, 0x00, 0x00, 0x00, 0xFF, 0xFF, 0xFF, 0xFF }, 81),
                     (new byte[] { 0x78, 0x04, 0x01, 0x00, 0x00, 0x00, 0xFF, 0xFF, 0xFF, 0xFF }, 81),
                     (new byte[] { 0x78, 0x05, 0x09, 0x00, 0x00, 0x00, 0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0 }, 17),
                     (new byte[] { 0x78, 0x06, 0x01, 0x00, 0x00, 0x00, 0x0F, 0x00, 0x00, 0x00 }, 21)
                 })
        {
            await stream.WriteAsync(cmd);
            var resp = await ReadUpToAsync(stream, expectedLen, 600);
        }
        var leftover = await ReadUpToAsync(stream, 1024, 300);
        Console.WriteLine($"[{label}] config queries complete (leftover={leftover.Length} B).");
    }

    private static async Task<(int Chunks, long Bytes)> ReadStreamPreviewAsync(string tag, NetworkStream stream, CancellationToken ct)
    {
        var buf = new byte[65536];
        long totalBytes = 0;
        var chunks = 0;
        using var dump = tag == "5550-VID"
            ? File.Create(Path.Combine(Path.GetTempPath(), "gv-live-5550-vid.bin"))
            : null;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var n = await stream.ReadAsync(buf, ct);
                if (n <= 0) break;
                totalBytes += n;
                chunks++;
                if (dump is not null && totalBytes <= 131072)
                {
                    dump.Write(buf, 0, n);
                }
                if (chunks <= 5)
                {
                    Console.WriteLine($"{tag} chunk[{chunks}] {n} B: {BitConverter.ToString(buf, 0, Math.Min(n, 48))}");
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        return (chunks, totalBytes);
    }

    public static string EncodePassword(string password)
    {
        var bytes = Encoding.ASCII.GetBytes(password);
        var sb = new StringBuilder(bytes.Length * 2);
        for (var i = 0; i < bytes.Length; i++)
        {
            var encoded = (byte)(bytes[i] + (bytes.Length - i));
            sb.Append(encoded.ToString("X2"));
        }

        return sb.ToString();
    }

    private static async Task<byte[]> ReadExactBytesAsync(NetworkStream stream, int count)
    {
        var buf = new byte[count];
        var read = 0;
        while (read < count)
        {
            var n = await stream.ReadAsync(buf.AsMemory(read, count - read));
            if (n <= 0) throw new EndOfStreamException();
            read += n;
        }
        return buf;
    }

    private static async Task<byte[]> ReadUpToAsync(NetworkStream stream, int maxBytes, int timeoutMs)
    {
        var buf = new byte[maxBytes];
        var read = 0;
        using var cts = new CancellationTokenSource(timeoutMs);
        try
        {
            while (read < maxBytes)
            {
                var n = await stream.ReadAsync(buf.AsMemory(read, maxBytes - read), cts.Token);
                if (n <= 0) break;
                read += n;
            }
        }
        catch (OperationCanceledException)
        {
        }
        return buf.AsSpan(0, read).ToArray();
    }
}
