using System.Buffers.Binary;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using GvRv.Core.Models;

namespace GvRv.Core.Services;

/// <summary>
/// Camera descriptor and available recording dates returned by GeoVision VLSvr (0x05/0x11).
/// </summary>
public sealed record Remote5552Camera(
    int CameraId,
    string Name,
    uint CameraHandle,
    DateTime LastWriteTime,
    IReadOnlyList<DateOnly> AvailableDates);

/// <summary>
/// Metadata returned by opening a remote AVI file on VLSvr (0x00/0x12).
/// </summary>
public sealed record Remote5552OpenAviInfo(
    uint FileHandle,
    byte[] BitmapInfoHeader,
    DateTime StartTime,
    DateTime EndTime,
    uint FrameCount);

/// <summary>
/// Native TCP client for GeoVision Remote ViewLog server (VLSvr, port 5552).
/// Uses IOCPLink framing ([0x00, uint32_le len]) and GVNet_Header packets.
/// </summary>
public sealed class RemoteViewLogClient : IDisposable
{
    private readonly string _host;
    private readonly int _port;
    private readonly string _username;
    private readonly string _password;
    private readonly RemoteTimeoutProfile _timeoutProfile;
    private readonly SemaphoreSlim _ioGate = new(1, 1);

    private TcpClient? _tcp;
    private NetworkStream? _stream;
    private uint _reqId = 0x3D90;
    private readonly uint _channel = 0x1AAC;
    private readonly Dictionary<int, uint> _cameraHandles = new();

    public RemoteViewLogClient(
        string host,
        int port,
        string username,
        string password,
        RemoteTimeoutProfile? timeoutProfile = null)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            throw new ArgumentException("Host must not be empty.", nameof(host));
        }

        if (port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port), "Port must be between 1 and 65535.");
        }

        _host = host.Trim();
        _port = port;
        _username = username ?? string.Empty;
        _password = password ?? string.Empty;
        _timeoutProfile = timeoutProfile ?? RemoteTimeoutProfile.Default;
    }

    public string ServerRootPath { get; private set; } = string.Empty;

    public string ServerName { get; private set; } = string.Empty;

    public async Task ConnectAndLoginAsync(CancellationToken cancellationToken = default)
    {
        await _ioGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureConnectedCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _ioGate.Release();
        }
    }

    public async Task<Remote5552Camera?> GetCameraInfoAsync(int cameraOneBased, CancellationToken cancellationToken = default)
    {
        if (cameraOneBased is < 1 or > 64)
        {
            throw new ArgumentOutOfRangeException(nameof(cameraOneBased));
        }

        await _ioGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureConnectedCoreAsync(cancellationToken).ConfigureAwait(false);
            var req = BuildHeader(117, 0x05, 0x11, 0x01, _channel, _reqId++);
            req[69] = (byte)cameraOneBased;
            req[71] = 0x04;

            var resp = await SendAndReceiveAsync(req, cancellationToken).ConfigureAwait(false);
            var cam = ParseCameraInfoResponse(resp, cameraOneBased);
            if (cam is not null)
            {
                _cameraHandles[cameraOneBased] = cam.CameraHandle;
            }

            return cam;
        }
        finally
        {
            _ioGate.Release();
        }
    }

    public async Task<IReadOnlyList<ArchiveSegment>> GetDaySegmentsAsync(
        Remote5552Camera camera,
        DateOnly date,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(camera);

        await _ioGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureConnectedCoreAsync(cancellationToken).ConfigureAwait(false);
            if (!_cameraHandles.TryGetValue(camera.CameraId, out var handle) || handle == 0)
            {
                handle = camera.CameraHandle;
            }

            var packedDate = (uint)(date.Year * 10000 + date.Month * 100 + date.Day);
            var req = BuildHeader(81, 0x05, 0x02, 0x01, _channel, _reqId++);
            BinaryPrimitives.WriteUInt32LittleEndian(req.AsSpan(69, 4), packedDate);
            BinaryPrimitives.WriteUInt32LittleEndian(req.AsSpan(73, 4), handle);
            BinaryPrimitives.WriteUInt32LittleEndian(req.AsSpan(77, 4), 4);

            var resp = await SendAndReceiveAsync(req, cancellationToken).ConfigureAwait(false);
            return ParseTimelineResponse(resp, camera.CameraId, date, _host, _port);
        }
        finally
        {
            _ioGate.Release();
        }
    }

    public async Task DownloadSegmentToAviAsync(
        int cameraOneBased,
        DateTime segmentStartLocal,
        string outputAviPath,
        CancellationToken cancellationToken = default)
    {
        await _ioGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureConnectedCoreAsync(cancellationToken).ConfigureAwait(false);

            if (!_cameraHandles.TryGetValue(cameraOneBased, out var camHandle) || camHandle == 0)
            {
                var camReq = BuildHeader(117, 0x05, 0x11, 0x01, _channel, _reqId++);
                camReq[69] = (byte)cameraOneBased;
                camReq[71] = 0x04;
                var camResp = await SendAndReceiveAsync(camReq, cancellationToken).ConfigureAwait(false);
                var cam = ParseCameraInfoResponse(camResp, cameraOneBased)
                    ?? throw new InvalidOperationException($"Camera {cameraOneBased} is not available on {_host}:{_port}.");
                camHandle = cam.CameraHandle;
                _cameraHandles[cameraOneBased] = camHandle;
            }

            string? aviPath = null;
            foreach (var candidateTime in new[]
                     {
                         segmentStartLocal.AddMilliseconds(1),
                         segmentStartLocal,
                         segmentStartLocal.AddSeconds(1)
                     })
            {
                var findReq = BuildHeader(93, 0x05, 0x08, 0x01, _channel, _reqId++);
                BinaryPrimitives.WriteUInt32LittleEndian(findReq.AsSpan(69, 4), camHandle);
                GeoSystemTime.Write(findReq.AsSpan(73, 16), candidateTime);
                BinaryPrimitives.WriteUInt32LittleEndian(findReq.AsSpan(89, 4), 4);
                var findResp = await SendAndReceiveAsync(findReq, cancellationToken).ConfigureAwait(false);
                aviPath = ParseFindFileResponse(findResp);
                if (!string.IsNullOrWhiteSpace(aviPath))
                {
                    break;
                }
            }

            if (string.IsNullOrWhiteSpace(aviPath))
            {
                throw new FileNotFoundException(
                    $"Remote AVI not found for Cam{cameraOneBased:D2} at {segmentStartLocal:yyyy-MM-dd HH:mm:ss}.");
            }

            var pathBytes = Encoding.ASCII.GetBytes(aviPath);
            var openReq = BuildHeader(85 + pathBytes.Length, 0x00, 0x12, 0x01, _channel, _reqId++);
            BinaryPrimitives.WriteUInt32LittleEndian(openReq.AsSpan(69, 4), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(openReq.AsSpan(73, 2), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(openReq.AsSpan(75, 2), (ushort)pathBytes.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(openReq.AsSpan(77, 4), 0x20);
            pathBytes.CopyTo(openReq, 85);

            var openResp = await SendAndReceiveAsync(openReq, cancellationToken).ConfigureAwait(false);
            var openInfo = ParseOpenAviResponse(openResp)
                ?? throw new InvalidDataException($"Failed to open remote AVI '{aviPath}'.");

            List<RemoteVideoFrame> frames;
            try
            {
                frames = await ReadFramesPipelinedAsync(
                    _stream!,
                    openInfo.FileHandle,
                    openInfo.FrameCount,
                    cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                try
                {
                    var closeReq = BuildHeader(73, 0x00, 0x01, 0x00, _channel, _reqId++);
                    BinaryPrimitives.WriteUInt32LittleEndian(closeReq.AsSpan(69, 4), openInfo.FileHandle);
                    await SendFrameAsync(_stream!, closeReq, CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                    // Best-effort handle close.
                }
            }

            if (frames.Count == 0)
            {
                throw new InvalidOperationException($"No video frames read from '{aviPath}'.");
            }

            var durSec = (openInfo.EndTime - openInfo.StartTime).TotalSeconds;
            var fps = durSec > 0.2 ? frames.Count / durSec : 15.0;

            var dir = Path.GetDirectoryName(outputAviPath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var tempPath = outputAviPath + ".tmp";
            AviMuxer.WriteAvi(tempPath, openInfo.BitmapInfoHeader, frames, fps);
            File.Move(tempPath, outputAviPath, overwrite: true);
        }
        catch
        {
            ResetConnection();
            throw;
        }
        finally
        {
            _ioGate.Release();
        }
    }

    public static Remote5552Camera? ParseCameraInfoResponse(byte[] resp, int cameraOneBased)
    {
        if (resp.Length < 134 || resp[6] != 0x05 || resp[7] != 0x11 || resp[69] != 0x01)
        {
            return null;
        }

        var nameEnd = Array.IndexOf(resp, (byte)0, 77);
        var camName = nameEnd > 77
            ? Encoding.ASCII.GetString(resp, 77, nameEnd - 77)
            : $"Camera {cameraOneBased}";

        var handle = BinaryPrimitives.ReadUInt32LittleEndian(resp.AsSpan(113, 4));
        if (handle == 0)
        {
            return null;
        }

        var hasValidLastWrite = GeoSystemTime.TryRead(resp.AsSpan(117, 16), out var lastWrite);
        var dates = new List<DateOnly>();
        for (var off = 134; off + 4 <= resp.Length; off += 4)
        {
            var packed = BinaryPrimitives.ReadUInt32LittleEndian(resp.AsSpan(off, 4));
            if (packed == 0)
            {
                break;
            }

            var y = (int)(packed / 10000);
            var m = (int)((packed / 100) % 100);
            var d = (int)(packed % 100);
            if (y is >= 2000 and <= 2100 && m is >= 1 and <= 12 && d is >= 1 and <= 31)
            {
                try
                {
                    dates.Add(new DateOnly(y, m, d));
                }
                catch
                {
                    // Skip invalid calendar date.
                }
            }
        }

        if (!hasValidLastWrite || dates.Count == 0)
        {
            return null;
        }

        return new Remote5552Camera(cameraOneBased, camName, handle, lastWrite, dates);
    }

    public static IReadOnlyList<ArchiveSegment> ParseTimelineResponse(
        byte[] resp,
        int cameraId,
        DateOnly date,
        string host,
        int port)
    {
        if (resp.Length < 73 || resp[6] != 0x05 || resp[7] != 0x02)
        {
            return Array.Empty<ArchiveSegment>();
        }

        var count = BinaryPrimitives.ReadUInt16LittleEndian(resp.AsSpan(71, 2));
        if (count == 0 || 73 + count * 9 > resp.Length)
        {
            return Array.Empty<ArchiveSegment>();
        }

        var list = new List<ArchiveSegment>(count);
        for (var i = 0; i < count; i++)
        {
            var tVal = BinaryPrimitives.ReadUInt32LittleEndian(resp.AsSpan(73 + i * 4, 4));
            var day = (int)((tVal / 1_000_000) % 100);
            if (day != date.Day)
            {
                continue;
            }

            var hhmmss = tVal % 1_000_000;
            var hh = (int)(hhmmss / 10000);
            var mm = (int)((hhmmss / 100) % 100);
            var ss = (int)(hhmmss % 100);
            if (hh is < 0 or > 23 || mm is < 0 or > 59 || ss is < 0 or > 59)
            {
                continue;
            }

            var start = date.ToDateTime(new TimeOnly(hh, mm, ss));
            var sizeBytes = BinaryPrimitives.ReadUInt32LittleEndian(resp.AsSpan(73 + count * 4 + i * 4, 4));
            var ev = resp[73 + count * 8 + i];

            // Approximate duration from AVI byte size (~600 KB/s for 704x576 GMP4) until opened.
            var estSeconds = Math.Clamp(Math.Round(sizeBytes / 600_000.0), 10, 120);
            var duration = TimeSpan.FromSeconds(estSeconds);

            var recordId = $"{start:yyyyMMddHHmmss}{cameraId:D3}";
            var remoteUri = $"remote5552://{host}:{port}/cam{cameraId:D2}/{recordId}";
            list.Add(new ArchiveSegment(
                cameraId,
                start,
                start + duration,
                remoteUri,
                sizeBytes,
                IsRemote: true,
                RemoteRecordId: recordId));
            _ = ev; // Event type preserved for future motion-highlight integration.
        }

        return list;
    }

    public static string? ParseFindFileResponse(byte[] resp)
    {
        if (resp.Length < 73 || resp[6] != 0x05 || resp[7] != 0x08 || resp[69] != 0x01)
        {
            return null;
        }

        var pathLen = BinaryPrimitives.ReadUInt16LittleEndian(resp.AsSpan(71, 2));
        if (pathLen == 0 || 73 + pathLen > resp.Length)
        {
            return null;
        }

        return Encoding.ASCII.GetString(resp, 73, pathLen).TrimEnd('\0');
    }

    public static Remote5552OpenAviInfo? ParseOpenAviResponse(byte[] resp)
    {
        if (resp.Length < 153 || resp[6] != 0x00 || resp[7] != 0x00)
        {
            return null;
        }

        var fileHandle = BinaryPrimitives.ReadUInt32LittleEndian(resp.AsSpan(73, 4));
        if (fileHandle == 0)
        {
            return null;
        }

        var bih = resp.AsSpan(77, 40).ToArray();
        GeoSystemTime.TryRead(resp.AsSpan(117, 16), out var startTime);
        GeoSystemTime.TryRead(resp.AsSpan(133, 16), out var endTime);
        var frameCount = BinaryPrimitives.ReadUInt32LittleEndian(resp.AsSpan(149, 4));
        return new Remote5552OpenAviInfo(fileHandle, bih, startTime, endTime, frameCount);
    }

    public static byte[] EncryptWithCryptoApiBlob(byte[] publicKeyBlob, byte[] plainBytes)
    {
        if (publicKeyBlob.Length < 20)
        {
            throw new ArgumentException("Invalid CryptoAPI PUBLICKEYBLOB.", nameof(publicKeyBlob));
        }

        var bitLen = BinaryPrimitives.ReadInt32LittleEndian(publicKeyBlob.AsSpan(12, 4));
        var modLen = bitLen / 8;
        if (20 + modLen > publicKeyBlob.Length)
        {
            throw new ArgumentException("Truncated CryptoAPI PUBLICKEYBLOB modulus.", nameof(publicKeyBlob));
        }

        var exp = publicKeyBlob.AsSpan(16, 4).ToArray();
        Array.Reverse(exp);
        var trimmedExp = exp.SkipWhile(static b => b == 0).ToArray();
        if (trimmedExp.Length == 0)
        {
            trimmedExp = [0x01, 0x00, 0x01];
        }

        var mod = publicKeyBlob.AsSpan(20, modLen).ToArray();
        Array.Reverse(mod);

        using var rsa = RSA.Create();
        rsa.ImportParameters(new RSAParameters
        {
            Exponent = trimmedExp,
            Modulus = mod
        });

        var cipherBigEndian = rsa.Encrypt(plainBytes, RSAEncryptionPadding.Pkcs1);
        Array.Reverse(cipherBigEndian); // CryptoAPI RSA outputs little-endian
        return cipherBigEndian;
    }

    private async Task EnsureConnectedCoreAsync(CancellationToken cancellationToken)
    {
        if (_tcp is { Connected: true } && _stream is not null)
        {
            return;
        }

        ResetConnection();
        var tcp = new TcpClient { NoDelay = true };
        using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            connectCts.CancelAfter(_timeoutProfile.HttpRequestTimeout);
            await tcp.ConnectAsync(_host, _port, connectCts.Token).ConfigureAwait(false);
        }

        _tcp = tcp;
        _stream = tcp.GetStream();

        // 1. Handshake 0x04/0x00
        var hsReq = BuildHeader(221, 0x04, 0x00, 0x01, _channel, _reqId++);
        var hsResp = await SendAndReceiveAsync(hsReq, cancellationToken).ConfigureAwait(false);
        if (hsResp.Length >= 73)
        {
            var rootLen = BinaryPrimitives.ReadInt32LittleEndian(hsResp.AsSpan(69, 4));
            if (rootLen > 0 && 73 + rootLen <= hsResp.Length)
            {
                ServerRootPath = Encoding.ASCII.GetString(hsResp, 73, rootLen).TrimEnd('\0');
            }
        }

        // 2. Get RSA Public Key 0x04/0x03
        var keyReq = BuildHeader(69, 0x04, 0x03, 0x01, _channel, _reqId++);
        var keyResp = await SendAndReceiveAsync(keyReq, cancellationToken).ConfigureAwait(false);
        if (keyResp.Length < 73)
        {
            throw new InvalidDataException("Invalid RSA public key response from 5552 server.");
        }

        var blobLen = BinaryPrimitives.ReadInt32LittleEndian(keyResp.AsSpan(69, 4));
        if (blobLen <= 0 || 73 + blobLen > keyResp.Length)
        {
            throw new InvalidDataException("Invalid RSA public key blob length from 5552 server.");
        }

        var blob = keyResp.AsSpan(73, blobLen).ToArray();

        // 3. Authenticate 0x04/0x04
        foreach (var delim in new[] { ":", "@", "~^o^y~" })
        {
            var authority = $"{_username}{delim}{_password}";
            var enc = EncryptWithCryptoApiBlob(blob, Encoding.ASCII.GetBytes(authority));
            var authReq = BuildHeader(205, 0x04, 0x04, 0x01, _channel, _reqId++);
            authReq[69] = 0x01;
            authReq[70] = 0x01;
            BinaryPrimitives.WriteUInt32LittleEndian(authReq.AsSpan(73, 4), (uint)enc.Length);
            enc.CopyTo(authReq, 77);

            var authResp = await SendAndReceiveAsync(authReq, cancellationToken).ConfigureAwait(false);
            if (authResp.Length >= 80 && authResp[69] == 0x01)
            {
                var svrEnd = Array.IndexOf(authResp, (byte)0, 73);
                ServerName = svrEnd > 73
                    ? Encoding.ASCII.GetString(authResp, 73, svrEnd - 73)
                    : _host;
                return;
            }
        }

        ResetConnection();
        throw new UnauthorizedAccessException($"Remote ViewLog authentication failed for user '{_username}' on {_host}:{_port}.");
    }

    private async Task<byte[]> SendAndReceiveAsync(byte[] requestFrame, CancellationToken cancellationToken)
    {
        if (_stream is null)
        {
            throw new InvalidOperationException("Not connected.");
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_timeoutProfile.HttpRequestTimeout);
        var ct = timeoutCts.Token;

        try
        {
            await SendFrameAsync(_stream, requestFrame, ct).ConfigureAwait(false);
            return await ReadFrameAsync(_stream, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"Timed out waiting for response from {_host}:{_port}.");
        }
    }

    private async Task<List<RemoteVideoFrame>> ReadFramesPipelinedAsync(
        NetworkStream stream,
        uint fileHandle,
        uint frameCount,
        CancellationToken cancellationToken)
    {
        const int batchSize = 16;
        var frames = new List<RemoteVideoFrame>((int)Math.Min(frameCount, 65536));
        var reqIdToIndex = new Dictionary<uint, int>(batchSize);
        var batchFrames = new RemoteVideoFrame?[batchSize];

        uint f = 0;
        while (f < frameCount)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = (int)Math.Min(batchSize, frameCount - f);
            var batchBuffer = new byte[count * 85];
            reqIdToIndex.Clear();
            Array.Clear(batchFrames, 0, count);

            for (var i = 0; i < count; i++)
            {
                var reqId = _reqId++;
                reqIdToIndex[reqId] = i;
                var reqOffset = i * 85;
                WriteHeader(batchBuffer.AsSpan(reqOffset, 85), 85, 0x00, 0x02, 0x01, _channel, reqId);
                BinaryPrimitives.WriteUInt32LittleEndian(batchBuffer.AsSpan(reqOffset + 73, 4), f + (uint)i);
                BinaryPrimitives.WriteUInt32LittleEndian(batchBuffer.AsSpan(reqOffset + 81, 4), fileHandle);
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(_timeoutProfile.HttpRequestTimeout);
            var ct = timeoutCts.Token;

            try
            {
                await stream.WriteAsync(batchBuffer, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);

                var eofReached = false;
                for (var i = 0; i < count; i++)
                {
                    var rfResp = await ReadFrameAsync(stream, ct).ConfigureAwait(false);
                    if (rfResp.Length <= 93)
                    {
                        eofReached = true;
                        continue;
                    }

                    var dataLen = (int)BinaryPrimitives.ReadUInt32LittleEndian(rfResp.AsSpan(73, 4));
                    if (dataLen <= 0 || 93 + dataLen > rfResp.Length)
                    {
                        eofReached = true;
                        continue;
                    }

                    var respReqId = BinaryPrimitives.ReadUInt32LittleEndian(rfResp.AsSpan(17, 4));
                    var slot = reqIdToIndex.TryGetValue(respReqId, out var mapped) ? mapped : i;
                    var frameIndex = f + (uint)slot;
                    var payload = rfResp.AsSpan(93, dataLen).ToArray();
                    var isKey = frameIndex == 0 || (rfResp[77] & 0x01) != 0;
                    batchFrames[slot] = new RemoteVideoFrame(payload, isKey, default);
                }

                for (var i = 0; i < count; i++)
                {
                    if (batchFrames[i] is { } frame)
                    {
                        frames.Add(frame);
                    }
                    else
                    {
                        eofReached = true;
                        break;
                    }
                }

                if (eofReached)
                {
                    break;
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException($"Timed out reading video frames from {_host}:{_port}.");
            }

            f += (uint)count;
        }

        return frames;
    }

    private static byte[] BuildHeader(int totalBytes, byte type, byte cmd, byte flags, uint channel, uint reqId)
    {
        var frame = new byte[totalBytes];
        WriteHeader(frame, totalBytes, type, cmd, flags, channel, reqId);
        return frame;
    }

    private static void WriteHeader(Span<byte> frame, int totalBytes, byte type, byte cmd, byte flags, uint channel, uint reqId)
    {
        var payloadLen = (uint)(totalBytes - 5);
        frame[0] = 0x00;
        BinaryPrimitives.WriteUInt32LittleEndian(frame.Slice(1, 4), payloadLen);
        frame[5] = 0xB8;
        frame[6] = type;
        frame[7] = cmd;
        frame[8] = flags;
        BinaryPrimitives.WriteUInt32LittleEndian(frame.Slice(9, 4), channel);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.Slice(13, 4), payloadLen);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.Slice(17, 4), reqId);
        frame[21] = 0x05;
    }

    private static async Task SendFrameAsync(NetworkStream stream, byte[] frame, CancellationToken ct)
    {
        await stream.WriteAsync(frame, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private static async Task<byte[]> ReadFrameAsync(NetworkStream stream, CancellationToken ct)
    {
        var hdr = new byte[5];
        await ReadExactAsync(stream, hdr, 0, 5, ct).ConfigureAwait(false);
        var len = BinaryPrimitives.ReadInt32LittleEndian(hdr.AsSpan(1, 4));
        if (len < GvNetHeader.Size || len > IocpFrameCodec.DefaultMaxFrameLength)
        {
            throw new InvalidDataException($"Invalid IOCP frame length {len} from 5552 server.");
        }

        var full = new byte[5 + len];
        hdr.CopyTo(full, 0);
        await ReadExactAsync(stream, full, 5, len, ct).ConfigureAwait(false);
        return full;
    }

    private static async Task ReadExactAsync(NetworkStream stream, byte[] buf, int offset, int count, CancellationToken ct)
    {
        var read = 0;
        while (read < count)
        {
            var n = await stream.ReadAsync(buf.AsMemory(offset + read, count - read), ct).ConfigureAwait(false);
            if (n <= 0)
            {
                throw new EndOfStreamException("Remote 5552 server closed connection.");
            }

            read += n;
        }
    }

    private void ResetConnection()
    {
        _cameraHandles.Clear();
        try { _stream?.Dispose(); } catch { }
        try { _tcp?.Dispose(); } catch { }
        _stream = null;
        _tcp = null;
    }

    public void Dispose()
    {
        ResetConnection();
        _ioGate.Dispose();
    }
}
