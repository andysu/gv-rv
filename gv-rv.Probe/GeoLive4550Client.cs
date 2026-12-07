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

        using var tcp = new TcpClient { NoDelay = true };
        await tcp.ConnectAsync(host, commandPort);
        using var stream = tcp.GetStream();

        // 1. Greeting: 4 B version (+ 4 B tag if sent immediately)
        var verBytes = await ReadExactBytesAsync(stream, 4);
        var svrVer = BinaryPrimitives.ReadUInt32LittleEndian(verBytes);
        var connTag = new byte[] { 0x01, 0x00, 0x00, 0x00 };
        Console.WriteLine($"4550 greeting: ver={svrVer}");

        // 2. Client hello
        var hello = new byte[10];
        connTag.CopyTo(hello, 0);
        hello[4] = 0xFE;
        hello[6] = 0xD0;
        hello[7] = 0x20;
        await stream.WriteAsync(hello);
        // Wait for 5 B response to hello
        var rdy = await ReadExactBytesAsync(stream, 5);
        Console.WriteLine($"4550 RDY ({rdy.Length} B): {BitConverter.ToString(rdy)}");

        // 3. Login
        var encodedPwd = EncodePassword(password);
        var pwdBytes = Encoding.ASCII.GetBytes(encodedPwd);
        var userBytes = Encoding.ASCII.GetBytes(username);
        var bodyLen = pwdBytes.Length + 1 + userBytes.Length + 5;
        var auth = new byte[8 + bodyLen];
        auth[0] = 0x43;
        auth[2] = 0x44;
        BinaryPrimitives.WriteInt32LittleEndian(auth.AsSpan(4, 4), bodyLen);
        pwdBytes.CopyTo(auth, 8);
        userBytes.CopyTo(auth, 8 + pwdBytes.Length + 1);
        auth[^1] = 0xC6;
        await stream.WriteAsync(auth);
        var authResp = await ReadExactBytesAsync(stream, 10);
        Console.WriteLine($"4550 authResp ({authResp.Length} B): {BitConverter.ToString(authResp)}");
        if (authResp[5] != 0x01)
        {
            Console.WriteLine("Auth failed.");
            return;
        }

        // 4. Send GUID -> serverInfo
        await stream.WriteAsync(Encoding.ASCII.GetBytes(guidStr));
        var svrInfo = await ReadUpToAsync(stream, 210, 1000);
        Console.WriteLine($"4550 serverInfo ({svrInfo.Length} B): {BitConverter.ToString(svrInfo, 0, Math.Min(16, svrInfo.Length))}");

        // 5. Query configs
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
            var resp = await ReadUpToAsync(stream, expectedLen, 800);
            Console.WriteLine($"4550 cmd 0x{cmd[0]:X2}-0x{cmd[1]:X2} -> {resp.Length}/{expectedLen} B");
        }

        // Drain any remaining buffered bytes before 0x0A / 0x5C
        var leftover = await ReadUpToAsync(stream, 2048, 500);
        Console.WriteLine($"4550 leftover before 0x0A: {leftover.Length} B");

        // 6. Connect 2 sockets on 5550, then send 0x0A and 0x5C
        using var media1 = new TcpClient { NoDelay = true };
        using var media2 = new TcpClient { NoDelay = true };
        await Task.WhenAll(media1.ConnectAsync(host, streamPort), media2.ConnectAsync(host, streamPort));
        using var mStream1 = media1.GetStream();
        using var mStream2 = media2.GetStream();
        Console.WriteLine($"Connected 2 sockets to {host}:{streamPort}");

        await stream.WriteAsync(new byte[] { 0x0A, (byte)cameraIndexZeroBased, 0x0C, 0x00, 0x0B, 0x00 });
        var r0A = await ReadUpToAsync(stream, 64, 400);
        Console.WriteLine($"4550 cmd 0x0A -> {r0A.Length} B: {BitConverter.ToString(r0A)}");

        await stream.WriteAsync(new byte[] { 0x5C, 0x00, 0x40, 0x01, 0xF0, 0x00 });
        var r5C = await ReadUpToAsync(stream, 64, 400);
        Console.WriteLine($"4550 cmd 0x5C -> {r5C.Length} B: {BitConverter.ToString(r5C)}");

        // Try sending 4-byte stream role tags on 5550 sockets
        await mStream1.WriteAsync(new byte[] { 0x01, 0x00, 0x00, 0x00 });
        await mStream2.WriteAsync(new byte[] { 0x02, 0x00, 0x00, 0x00 });

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(durationSeconds));
        var t1 = ReadStreamPreviewAsync("5550-1", mStream1, cts.Token);
        var t2 = ReadStreamPreviewAsync("5550-2", mStream2, cts.Token);
        var (c1, b1) = await t1;
        var (c2, b2) = await t2;
        Console.WriteLine($"Live stream summary ({durationSeconds}s): 1=({c1} chunks, {b1} B), 2=({c2} chunks, {b2} B)");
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

    private static async Task<(int Chunks, long Bytes)> ReadStreamPreviewAsync(string tag, NetworkStream stream, CancellationToken ct)
    {
        var buf = new byte[65536];
        long totalBytes = 0;
        var chunks = 0;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var n = await stream.ReadAsync(buf, ct);
                if (n <= 0) break;
                totalBytes += n;
                chunks++;
                if (chunks <= 3)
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

    private static async Task<byte[]> DrainAvailableAsync(NetworkStream stream)
    {
        var ms = new MemoryStream();
        var buf = new byte[4096];
        while (stream.DataAvailable)
        {
            var n = await stream.ReadAsync(buf);
            if (n <= 0) break;
            ms.Write(buf, 0, n);
        }
        return ms.ToArray();
    }
}
