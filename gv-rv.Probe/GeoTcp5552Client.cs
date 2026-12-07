using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using GvRv.Core.Services;

namespace GvRv.Probe;

internal static class GeoTcp5552Client
{
    public static async Task RunAsync(
        string host,
        int port,
        string username,
        string password,
        int camIndex = 1,
        DateTime? seekTime = null)
    {
        var stage = Stopwatch.StartNew();
        using var tcp = new TcpClient { NoDelay = true };
        await tcp.ConnectAsync(host, port);
        Console.WriteLine($"[t] TCP connect: {stage.ElapsedMilliseconds} ms");
        stage.Restart();
        using var stream = tcp.GetStream();
        stream.ReadTimeout = 10000;
        stream.WriteTimeout = 10000;

        uint reqId = 0x3D90;
        uint channel = 0x1AAC;

        // 1. Handshake 0x04/0x00
        var hsReq = BuildHeader(221, 0x04, 0x00, 0x01, channel, reqId++);
        await SendFrameAsync(stream, hsReq);
        var hsResp = await ReadFrameAsync(stream);
        var rootLen = BinaryPrimitives.ReadInt32LittleEndian(hsResp.AsSpan(69, 4));
        var rootPath = rootLen > 0 && 73 + rootLen <= hsResp.Length
            ? Encoding.ASCII.GetString(hsResp, 73, rootLen).TrimEnd('\0')
            : string.Empty;
        Console.WriteLine($"Handshake OK: root={rootPath} [t] {stage.ElapsedMilliseconds} ms");
        stage.Restart();

        // 2. Get RSA Public Key 0x04/0x03
        var keyReq = BuildHeader(69, 0x04, 0x03, 0x01, channel, reqId++);
        await SendFrameAsync(stream, keyReq);
        var keyResp = await ReadFrameAsync(stream);
        var blobLen = BinaryPrimitives.ReadInt32LittleEndian(keyResp.AsSpan(69, 4));
        var blob = keyResp.AsSpan(73, blobLen).ToArray();
        Console.WriteLine($"RSA key blob: {blobLen} B, magic={Encoding.ASCII.GetString(blob, 8, 4)} [t] {stage.ElapsedMilliseconds} ms");
        stage.Restart();

        // 3. Login 0x04/0x04 (try '@' first, then '~^o^y~', then ':')
        byte[]? authResp = null;
        string? usedDelim = null;
        foreach (var delim in new[] { "@", "~^o^y~", ":" })
        {
            var authority = $"{username}{delim}{password}";
            var enc = EncryptWithCryptoApiBlob(blob, Encoding.ASCII.GetBytes(authority));
            var authReq = BuildHeader(205, 0x04, 0x04, 0x01, channel, reqId++);
            authReq[69] = 0x01;
            authReq[70] = 0x01;
            BinaryPrimitives.WriteUInt32LittleEndian(authReq.AsSpan(73, 4), (uint)enc.Length);
            enc.CopyTo(authReq, 77);

            await SendFrameAsync(stream, authReq);
            var resp = await ReadFrameAsync(stream);
            Console.WriteLine($"Auth attempt delim='{delim}': status={BitConverter.ToString(resp, 69, 4)} len={resp.Length}");
            if (resp.Length >= 80 && resp[69] == 0x01)
            {
                authResp = resp;
                usedDelim = delim;
                break;
            }
        }

        if (authResp is null)
        {
            Console.WriteLine("Authentication failed for all delimiters.");
            return;
        }

        var svrNameEnd = Array.IndexOf(authResp, (byte)0, 73);
        var svrName = svrNameEnd > 73 ? Encoding.ASCII.GetString(authResp, 73, svrNameEnd - 73) : "?";
        Console.WriteLine($"Auth OK (delim='{usedDelim}'): server={svrName} [t] {stage.ElapsedMilliseconds} ms");
        stage.Restart();

        // 4. Query camera info & dates 0x05/0x11
        uint camHandle = 0;
        DateTime lastWrite = default;
        var dates = new List<uint>();
        var camReq = BuildHeader(117, 0x05, 0x11, 0x01, channel, reqId++);
        camReq[69] = (byte)camIndex;
        camReq[71] = 0x04;
        await SendFrameAsync(stream, camReq);
        var camResp = await ReadFrameAsync(stream);
        if (camResp.Length >= 134 && camResp[69] == 0x01)
        {
            var nameEnd = Array.IndexOf(camResp, (byte)0, 77);
            var camName = nameEnd > 77 ? Encoding.ASCII.GetString(camResp, 77, nameEnd - 77) : $"Camera {camIndex}";
            camHandle = BinaryPrimitives.ReadUInt32LittleEndian(camResp.AsSpan(113, 4));
            GeoSystemTime.TryRead(camResp.AsSpan(117, 16), out lastWrite);
            for (var off = 134; off + 4 <= camResp.Length; off += 4)
            {
                var d = BinaryPrimitives.ReadUInt32LittleEndian(camResp.AsSpan(off, 4));
                if (d == 0) break;
                dates.Add(d);
            }
            Console.WriteLine($"Camera {camIndex}: name='{camName}', handle=0x{camHandle:X}, lastWrite={lastWrite:yyyy-MM-dd HH:mm:ss}, dates=[{string.Join(", ", dates)}] [t] {stage.ElapsedMilliseconds} ms");
            stage.Restart();
        }

        if (camHandle == 0)
        {
            Console.WriteLine($"Camera {camIndex} not active or no handle.");
            return;
        }

        // 4b. Query timeline 0x05/0x02 for the newest available date
        DateTime? firstSegmentTime = null;
        var newestDate = dates.Count > 0 ? dates.Max() : 0u;
        foreach (var tlDate in newestDate != 0 ? new[] { newestDate } : Array.Empty<uint>())
        {
            var tlReq = BuildHeader(81, 0x05, 0x02, 0x01, channel, reqId++);
            BinaryPrimitives.WriteUInt32LittleEndian(tlReq.AsSpan(69, 4), tlDate);
            BinaryPrimitives.WriteUInt32LittleEndian(tlReq.AsSpan(73, 4), camHandle);
            BinaryPrimitives.WriteUInt32LittleEndian(tlReq.AsSpan(77, 4), 4);
            await SendFrameAsync(stream, tlReq);
            var tlResp = await ReadFrameAsync(stream);
            var tlCount = tlResp.Length >= 73 ? BinaryPrimitives.ReadUInt16LittleEndian(tlResp.AsSpan(71, 2)) : 0;
            Console.WriteLine($"Timeline {tlDate}: len={tlResp.Length}, count={tlCount} [t] {stage.ElapsedMilliseconds} ms");
            var date = DateOnly.FromDateTime(DateTime.ParseExact(tlDate.ToString(), "yyyyMMdd", null));
            for (var i = 0; i < tlCount; i++)
            {
                var tVal = BinaryPrimitives.ReadUInt32LittleEndian(tlResp.AsSpan(73 + i * 4, 4));
                var hhmmss = tVal % 1_000_000;
                var hh = (int)(hhmmss / 10000);
                var mm = (int)((hhmmss / 100) % 100);
                var ss = (int)(hhmmss % 100);
                var segDt = date.ToDateTime(new TimeOnly(hh, mm, ss));
                if (i == Math.Max(0, tlCount - 2))
                {
                    firstSegmentTime = segDt.AddMilliseconds(1);
                }

                if (i < 3 || i >= tlCount - 2)
                {
                    var dVal = BinaryPrimitives.ReadUInt32LittleEndian(tlResp.AsSpan(73 + tlCount * 4 + i * 4, 4));
                    var ev = tlResp[73 + tlCount * 8 + i];
                    Console.WriteLine($"  [{i}] {segDt:yyyy-MM-dd HH:mm:ss} (raw=0x{tVal:X8}), sizeOrDur={dVal}, ev={ev}");
                }
            }
        }

        // 5. Find AVI file 0x05/0x08 (default: last complete segment of the newest date)
        if (seekTime is null && firstSegmentTime is null)
        {
            Console.WriteLine("No segments found on the newest date.");
            return;
        }

        stage.Restart();
        var targetTime = seekTime ?? firstSegmentTime!.Value;
        var findReq = BuildHeader(93, 0x05, 0x08, 0x01, channel, reqId++);
        BinaryPrimitives.WriteUInt32LittleEndian(findReq.AsSpan(69, 4), camHandle);
        GeoSystemTime.Write(findReq.AsSpan(73, 16), targetTime);
        BinaryPrimitives.WriteUInt32LittleEndian(findReq.AsSpan(89, 4), 4);
        await SendFrameAsync(stream, findReq);
        var findResp = await ReadFrameAsync(stream);
        var pathLen = findResp.Length >= 73 ? BinaryPrimitives.ReadUInt16LittleEndian(findResp.AsSpan(71, 2)) : (ushort)0;
        var aviPath = pathLen > 0 && 73 + pathLen <= findResp.Length
            ? Encoding.ASCII.GetString(findResp, 73, pathLen).TrimEnd('\0')
            : string.Empty;
        Console.WriteLine($"FindFile ({targetTime:yyyy-MM-dd HH:mm:ss.fff}) -> len={findResp.Length}, ok={findResp[69]}, path='{aviPath}' [t] {stage.ElapsedMilliseconds} ms");
        stage.Restart();
        if (string.IsNullOrEmpty(aviPath)) return;

        // 6. Open AVI 0x00/0x12
        var pathBytes = Encoding.ASCII.GetBytes(aviPath);
        var openReq = BuildHeader(85 + pathBytes.Length, 0x00, 0x12, 0x01, channel, reqId++);
        BinaryPrimitives.WriteUInt32LittleEndian(openReq.AsSpan(69, 4), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(openReq.AsSpan(73, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(openReq.AsSpan(75, 2), (ushort)pathBytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(openReq.AsSpan(77, 4), 0x20);
        pathBytes.CopyTo(openReq, 85);
        await SendFrameAsync(stream, openReq);
        var openResp = await ReadFrameAsync(stream);
        var fileHandle = BinaryPrimitives.ReadUInt32LittleEndian(openResp.AsSpan(73, 4));
        var bih = openResp.AsSpan(77, 40).ToArray();
        var w = BinaryPrimitives.ReadInt32LittleEndian(bih.AsSpan(4, 4));
        var h = BinaryPrimitives.ReadInt32LittleEndian(bih.AsSpan(8, 4));
        var fourcc = Encoding.ASCII.GetString(bih, 16, 4);
        var frameCount = BinaryPrimitives.ReadUInt32LittleEndian(openResp.AsSpan(149, 4));
        Console.WriteLine($"OpenAVI -> fileHandle=0x{fileHandle:X}, {w}x{h} {fourcc}, frames={frameCount} [t] {stage.ElapsedMilliseconds} ms");

        // 7. Read all frames via pipelined 0x00/0x02 (batch=16, idx@73, fh@81) and write AVI
        var sw = Stopwatch.StartNew();
        var frames = new List<RemoteVideoFrame>((int)frameCount);
        GeoSystemTime.TryRead(openResp.AsSpan(117, 16), out var aviStart);
        GeoSystemTime.TryRead(openResp.AsSpan(133, 16), out var aviEnd);
        const int batchSize = 16;
        uint f = 0;
        while (f < frameCount)
        {
            var count = (int)Math.Min(batchSize, frameCount - f);
            var batchBuf = new byte[count * 85];
            for (var i = 0; i < count; i++)
            {
                var rfReq = BuildHeader(85, 0x00, 0x02, 0x01, channel, reqId++);
                BinaryPrimitives.WriteUInt32LittleEndian(rfReq.AsSpan(73, 4), f + (uint)i);
                BinaryPrimitives.WriteUInt32LittleEndian(rfReq.AsSpan(81, 4), fileHandle);
                rfReq.CopyTo(batchBuf, i * 85);
            }

            await SendFrameAsync(stream, batchBuf);
            var eof = false;
            for (var i = 0; i < count; i++)
            {
                var rfResp = await ReadFrameAsync(stream);
                if (rfResp.Length <= 93)
                {
                    eof = true;
                    continue;
                }

                var dataLen = (int)BinaryPrimitives.ReadUInt32LittleEndian(rfResp.AsSpan(73, 4));
                if (dataLen <= 0 || 93 + dataLen > rfResp.Length)
                {
                    eof = true;
                    continue;
                }

                var idx = f + (uint)i;
                if (idx < 3)
                {
                    Console.WriteLine($"Frame[{idx}]: dataLen={dataLen}, meta={BitConverter.ToString(rfResp, 77, 16)}");
                }

                var payload = rfResp.AsSpan(93, dataLen).ToArray();
                var isKey = idx == 0 || (rfResp[77] & 1) != 0;
                frames.Add(new RemoteVideoFrame(payload, isKey, default));
            }

            if (eof) break;
            f += (uint)count;
        }
        sw.Stop();
        var totalBytes = frames.Sum(static fr => (long)fr.Data.Length);
        var mbps = sw.ElapsedMilliseconds > 0 ? totalBytes / 1024.0 / 1024.0 / (sw.ElapsedMilliseconds / 1000.0) : 0;
        Console.WriteLine($"Downloaded {frames.Count} frames ({totalBytes} B) in {sw.ElapsedMilliseconds} ms, {mbps:F2} MB/s (pipelined batch={batchSize}).");

        var outAvi = Path.Combine(Path.GetTempPath(), "gv-rv-test-5552.avi");
        var durSec = (aviEnd - aviStart).TotalSeconds;
        var fps = durSec > 0.2 ? frames.Count / durSec : 15.0;
        AviMuxer.WriteAvi(outAvi, bih, frames, fps);
        Console.WriteLine($"Wrote {frames.Count} frames to {outAvi}, Valid={AviHeaderValidator.IsValidAviFile(outAvi)}, Size={new FileInfo(outAvi).Length}");

        // 8. Close AVI 0x00/0x01
        var closeReq = BuildHeader(73, 0x00, 0x01, 0x00, channel, reqId++);
        BinaryPrimitives.WriteUInt32LittleEndian(closeReq.AsSpan(69, 4), fileHandle);
        await SendFrameAsync(stream, closeReq);
        Console.WriteLine("Closed AVI handle.");
    }

    private static byte[] EncryptWithCryptoApiBlob(byte[] publicKeyBlob, byte[] plainBytes)
    {
        // PUBLICKEYBLOB: 8-byte BLOBHEADER, 12-byte RSAPUBKEY ("RSA1", bitlen, pubexp), modulus (LE)
        var bitLen = BinaryPrimitives.ReadInt32LittleEndian(publicKeyBlob.AsSpan(12, 4));
        var modLen = bitLen / 8;
        var exp = publicKeyBlob.AsSpan(16, 4).ToArray();
        Array.Reverse(exp);
        var mod = publicKeyBlob.AsSpan(20, modLen).ToArray();
        Array.Reverse(mod);

        using var rsa = RSA.Create();
        rsa.ImportParameters(new RSAParameters
        {
            Exponent = exp.SkipWhile(static b => b == 0).ToArray(),
            Modulus = mod
        });

        var cipherBigEndian = rsa.Encrypt(plainBytes, RSAEncryptionPadding.Pkcs1);
        Array.Reverse(cipherBigEndian); // CryptoAPI expects little-endian
        return cipherBigEndian;
    }

    private static byte[] BuildHeader(int totalBytes, byte type, byte cmd, byte flags, uint channel, uint reqId)
    {
        var frame = new byte[totalBytes];
        var payloadLen = (uint)(totalBytes - 5);
        frame[0] = 0x00;
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(1, 4), payloadLen);
        frame[5] = 0xB8;
        frame[6] = type;
        frame[7] = cmd;
        frame[8] = flags;
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(9, 4), channel);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(13, 4), payloadLen);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(17, 4), reqId);
        frame[21] = 0x05;
        return frame;
    }

    private static async Task SendFrameAsync(NetworkStream stream, byte[] frame)
    {
        await stream.WriteAsync(frame);
        await stream.FlushAsync();
    }

    private static async Task<byte[]> ReadFrameAsync(NetworkStream stream)
    {
        var hdr = new byte[5];
        await ReadExactAsync(stream, hdr, 0, 5);
        var len = BinaryPrimitives.ReadInt32LittleEndian(hdr.AsSpan(1, 4));
        var full = new byte[5 + len];
        hdr.CopyTo(full, 0);
        await ReadExactAsync(stream, full, 5, len);
        return full;
    }

    private static async Task ReadExactAsync(NetworkStream stream, byte[] buf, int offset, int count)
    {
        var read = 0;
        while (read < count)
        {
            var n = await stream.ReadAsync(buf.AsMemory(offset + read, count - read));
            if (n <= 0) throw new EndOfStreamException("Server closed 5552 socket.");
            read += n;
        }
    }
}
