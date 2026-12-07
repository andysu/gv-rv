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
    uint FrameCount)
{
    /// <summary>Connection the handle belongs to; a reconnect invalidates it.</summary>
    internal long ConnectionId { get; init; }
}

/// <summary>
/// One compressed video frame read from a remote AVI (0x00/0x02). <see cref="IsKeyFrame"/> comes from the bitstream
/// (<see cref="VideoKeyFrameDetector"/>) because the server leaves the frame metadata bytes empty.
/// </summary>
public sealed record RemoteSegmentFrame(uint Index, byte[] Data, bool IsKeyFrame);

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
    private long _connectionId;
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

    /// <summary>Number of frame read requests kept in flight on the connection.</summary>
    public const int DefaultFrameWindow = 16;

    /// <summary>
    /// How long a cancelled frame read may take to receive the responses already in flight. Within this time the
    /// connection and the open file stay usable; past it the connection is reset.
    /// </summary>
    public static readonly TimeSpan DefaultCancelDrainTimeout = TimeSpan.FromSeconds(1);

    /// <summary>True when <paramref name="file"/> was opened on the current connection (no reset since).</summary>
    public bool IsOpenOnCurrentConnection(Remote5552OpenAviInfo file)
    {
        ArgumentNullException.ThrowIfNull(file);
        return Volatile.Read(ref _stream) is not null && file.ConnectionId == Interlocked.Read(ref _connectionId);
    }

    /// <summary>
    /// Downloads a whole remote segment into a playable AVI. Frames are streamed straight into the file
    /// (<see cref="ProgressiveAviWriter"/>) with a sliding window of frame requests.
    /// </summary>
    public async Task DownloadSegmentToAviAsync(
        int cameraOneBased,
        DateTime segmentStartLocal,
        string outputAviPath,
        CancellationToken cancellationToken = default)
    {
        await _ioGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var cancelledCleanly = false;
        try
        {
            await EnsureConnectedCoreAsync(cancellationToken).ConfigureAwait(false);
            var openInfo = await OpenSegmentCoreAsync(cameraOneBased, segmentStartLocal, cancellationToken).ConfigureAwait(false);

            using var writer = ProgressiveAviWriter.Create(
                outputAviPath,
                openInfo.BitmapInfoHeader,
                ComputeFps(openInfo, openInfo.FrameCount));
            try
            {
                await ReadFramesPipelinedAsync(
                    _stream!,
                    _channel,
                    NextReqId,
                    openInfo.FileHandle,
                    FrameRange(0, openInfo.FrameCount),
                    GetFourCc(openInfo.BitmapInfoHeader),
                    DefaultFrameWindow,
                    _timeoutProfile.HttpRequestTimeout,
                    (frame, _) =>
                    {
                        writer.WriteFrame(frame.Data, frame.IsKeyFrame);
                        return ValueTask.CompletedTask;
                    },
                    _host,
                    _port,
                    cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                await TrySendCloseAsync(openInfo.FileHandle).ConfigureAwait(false);
            }

            if (cancellationToken.IsCancellationRequested)
            {
                // The read drained its responses: the connection stays usable, the partial file is dropped.
                cancelledCleanly = true;
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (writer.FrameCount == 0)
            {
                throw new InvalidOperationException($"No video frames read for Cam{cameraOneBased:D2} at {segmentStartLocal:yyyy-MM-dd HH:mm:ss}.");
            }

            writer.Complete(ComputeFps(openInfo, (uint)writer.FrameCount));
        }
        catch (Exception ex) when (!cancelledCleanly)
        {
            LogFailure($"Download cam {cameraOneBased} {segmentStartLocal:yyyy-MM-dd HH:mm:ss}", ex, cancellationToken);
            ResetConnection();
            throw;
        }
        finally
        {
            _ioGate.Release();
        }
    }

    /// <summary>
    /// Finds and opens the remote AVI that starts at <paramref name="segmentStartLocal"/>.
    /// The returned handle is valid on this connection until <see cref="CloseSegmentAsync"/> or a reconnect.
    /// </summary>
    public async Task<Remote5552OpenAviInfo> OpenSegmentAsync(
        int cameraOneBased,
        DateTime segmentStartLocal,
        CancellationToken cancellationToken = default)
    {
        await _ioGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureConnectedCoreAsync(cancellationToken).ConfigureAwait(false);
            return await OpenSegmentCoreAsync(cameraOneBased, segmentStartLocal, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LogFailure($"Open cam {cameraOneBased} {segmentStartLocal:yyyy-MM-dd HH:mm:ss}", ex, cancellationToken);
            ResetConnection();
            throw;
        }
        finally
        {
            _ioGate.Release();
        }
    }

    /// <summary>
    /// Reads the given frames of an opened remote AVI, keeping up to <paramref name="window"/> requests in flight,
    /// and passes each frame to <paramref name="onFrame"/> in request order. Stops early at the end of the file.
    /// Frame indices may be sparse (e.g. key frames only). On cancellation no new requests are sent and the responses
    /// in flight are received and dropped (up to <see cref="DefaultCancelDrainTimeout"/>), so the connection and the
    /// file handle stay usable; then <see cref="OperationCanceledException"/> is thrown. On an error, or when draining
    /// takes too long, the connection is reset, which invalidates the file handle (<see cref="IsOpenOnCurrentConnection"/>).
    /// </summary>
    /// <returns>The number of frames delivered.</returns>
    public async Task<int> ReadFramesAsync(
        Remote5552OpenAviInfo file,
        IEnumerable<uint> frameIndices,
        Func<RemoteSegmentFrame, CancellationToken, ValueTask> onFrame,
        int window = DefaultFrameWindow,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(frameIndices);
        ArgumentNullException.ThrowIfNull(onFrame);

        int delivered;
        await _ioGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        if (_stream is null || file.ConnectionId != _connectionId)
        {
            // A stale handle: the current connection is fine and is not reset.
            _ioGate.Release();
            throw new InvalidOperationException("Connection was reset; the remote AVI must be opened again.");
        }

        try
        {
            delivered = await ReadFramesPipelinedAsync(
                _stream,
                _channel,
                NextReqId,
                file.FileHandle,
                frameIndices,
                GetFourCc(file.BitmapInfoHeader),
                window,
                _timeoutProfile.HttpRequestTimeout,
                onFrame,
                _host,
                _port,
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LogFailure($"Read frames (handle 0x{file.FileHandle:X})", ex, cancellationToken);
            ResetConnection();
            throw;
        }
        finally
        {
            _ioGate.Release();
        }

        // Cancelled after the in-flight responses were drained: the connection is kept.
        cancellationToken.ThrowIfCancellationRequested();
        return delivered;
    }

    /// <summary>Closes a remote AVI handle (best effort).</summary>
    public async Task CloseSegmentAsync(Remote5552OpenAviInfo file)
    {
        ArgumentNullException.ThrowIfNull(file);
        await _ioGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (file.ConnectionId == _connectionId)
            {
                // A handle from an earlier connection is gone already; its number may belong to another file now.
                await TrySendCloseAsync(file.FileHandle).ConfigureAwait(false);
            }
        }
        finally
        {
            _ioGate.Release();
        }
    }

    /// <summary>
    /// Diagnostics (Probe find5552): sends a find-file request (0x05/0x08) with the given camera field (offset 69),
    /// time and mode field (offset 89) and returns the raw response.
    /// </summary>
    public async Task<byte[]> SendFindFileRequestAsync(
        uint cameraField,
        DateTime time,
        uint modeField,
        CancellationToken cancellationToken = default)
    {
        await _ioGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureConnectedCoreAsync(cancellationToken).ConfigureAwait(false);
            var findReq = BuildHeader(93, 0x05, 0x08, 0x01, _channel, _reqId++);
            BinaryPrimitives.WriteUInt32LittleEndian(findReq.AsSpan(69, 4), cameraField);
            GeoSystemTime.Write(findReq.AsSpan(73, 16), time);
            BinaryPrimitives.WriteUInt32LittleEndian(findReq.AsSpan(89, 4), modeField);
            return await SendAndReceiveAsync(findReq, cancellationToken).ConfigureAwait(false);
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

    /// <summary>Frames per second from the open response time span; 15 fps when the span is unusable.</summary>
    public static double ComputeFps(Remote5552OpenAviInfo info, uint frameCount)
    {
        var durSec = (info.EndTime - info.StartTime).TotalSeconds;
        return durSec > 0.2 && frameCount > 0 ? frameCount / durSec : 15.0;
    }

    public static string GetFourCc(byte[] bitmapInfoHeader) =>
        bitmapInfoHeader is { Length: >= 20 } ? Encoding.ASCII.GetString(bitmapInfoHeader, 16, 4) : string.Empty;

    public static IEnumerable<uint> FrameRange(uint first, uint count)
    {
        for (var i = 0u; i < count; i++)
        {
            yield return first + i;
        }
    }

    private uint NextReqId() => _reqId++;

    private async Task<Remote5552OpenAviInfo> OpenSegmentCoreAsync(
        int cameraOneBased,
        DateTime segmentStartLocal,
        CancellationToken cancellationToken)
    {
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
        foreach (var candidateTime in FindFileCandidateTimes(cameraOneBased, segmentStartLocal))
        {
            var findReq = BuildHeader(93, 0x05, 0x08, 0x01, _channel, _reqId++);
            BinaryPrimitives.WriteUInt32LittleEndian(findReq.AsSpan(69, 4), camHandle);
            GeoSystemTime.Write(findReq.AsSpan(73, 16), candidateTime);
            BinaryPrimitives.WriteUInt32LittleEndian(findReq.AsSpan(89, 4), 4);
            var findResp = await SendAndReceiveAsync(findReq, cancellationToken).ConfigureAwait(false);
            aviPath = ParseFindFileResponse(findResp);
            AppLog.Info("5552", $"Find file cam {cameraOneBased} handle 0x{camHandle:X} at {candidateTime:yyyy-MM-dd HH:mm:ss.fff}: " +
                (string.IsNullOrWhiteSpace(aviPath)
                    ? $"not found (len={findResp.Length}, status={(findResp.Length > 69 ? findResp[69] : -1)})"
                    : $"'{aviPath}'"));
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
        var info = ParseOpenAviResponse(openResp);
        if (info is null)
        {
            AppLog.Warn("5552", $"Open failed for '{aviPath}' (len={openResp.Length})");
            throw new InvalidDataException($"Failed to open remote AVI '{aviPath}'.");
        }

        AppLog.Info("5552", $"Opened '{aviPath}': handle 0x{info.FileHandle:X}, {info.FrameCount} frames, " +
            $"{GetFourCc(info.BitmapInfoHeader)} {BinaryPrimitives.ReadInt32LittleEndian(info.BitmapInfoHeader.AsSpan(4, 4))}x" +
            $"{Math.Abs(BinaryPrimitives.ReadInt32LittleEndian(info.BitmapInfoHeader.AsSpan(8, 4)))}, " +
            $"{info.StartTime:HH:mm:ss}-{info.EndTime:HH:mm:ss}");
        return info with { ConnectionId = _connectionId };
    }

    private async Task TrySendCloseAsync(uint fileHandle)
    {
        if (_stream is null)
        {
            return;
        }

        try
        {
            var closeReq = BuildHeader(73, 0x00, 0x01, 0x00, _channel, _reqId++);
            BinaryPrimitives.WriteUInt32LittleEndian(closeReq.AsSpan(69, 4), fileHandle);
            await SendFrameAsync(_stream, closeReq, CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort handle close.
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

    /// <summary>
    /// Times tried by the find-file request (0x05/0x08), in order. The server matches the exact start time of the
    /// file, and GeoVision names files <c>EventYYYYMMDDhhmmssNNN.Avi</c> where NNN is the camera number, stored in the
    /// millisecond field (camera 9: 12:00:00.009). The index gives whole seconds only.
    /// </summary>
    public static IReadOnlyList<DateTime> FindFileCandidateTimes(int cameraOneBased, DateTime segmentStartLocal)
    {
        var start = segmentStartLocal.AddTicks(-(segmentStartLocal.Ticks % TimeSpan.TicksPerSecond));
        return new[]
            {
                start.AddMilliseconds(Math.Clamp(cameraOneBased, 0, 999)),
                start.AddMilliseconds(1),
                start,
                start.AddSeconds(1),
            }
            .Distinct()
            .ToArray();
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
        var connectWatch = System.Diagnostics.Stopwatch.StartNew();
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
                AppLog.Info("5552", $"Connected to {_host}:{_port} (server '{ServerName}') in {connectWatch.ElapsedMilliseconds} ms");
                return;
            }
        }

        ResetConnection();
        AppLog.Warn("5552", $"Authentication failed on {_host}:{_port}");
        // The user name stays out of the message: it is shown on tiles and written to the log.
        throw new UnauthorizedAccessException($"Remote ViewLog authentication failed on {_host}:{_port}.");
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

    /// <summary>
    /// Sliding-window frame reader over any duplex stream (testable without a network).
    /// Keeps between <c>window/2</c> and <c>window</c> read requests (0x00/0x02) in flight, matches responses by
    /// request order, detects key frames from the bitstream and stops sending at the first end-of-file response,
    /// draining the requests already in flight so the stream stays aligned.
    /// Cancellation works the same way: nothing more is sent, the responses in flight are received and dropped within
    /// <paramref name="drainTimeout"/>, and the method returns normally (the stream is aligned; callers check the token).
    /// If draining takes longer, an <see cref="OperationCanceledException"/> is thrown and the stream must be dropped.
    /// </summary>
    internal static async Task<int> ReadFramesPipelinedAsync(
        Stream stream,
        uint channel,
        Func<uint> nextReqId,
        uint fileHandle,
        IEnumerable<uint> frameIndices,
        string? fourCc,
        int window,
        TimeSpan inactivityTimeout,
        Func<RemoteSegmentFrame, CancellationToken, ValueTask> onFrame,
        string host,
        int port,
        CancellationToken cancellationToken,
        TimeSpan? drainTimeout = null)
    {
        const int requestSize = 85;
        window = Math.Clamp(window, 1, 256);
        var inFlight = new Queue<uint>(window);
        var sendBuffer = new byte[window * requestSize];
        var delivered = 0;
        var stopSending = false;
        var eofSeen = false;

        using var enumerator = frameIndices.GetEnumerator();

        // Network operations use their own token: the caller's cancellation must not interrupt a frame half-read.
        // It switches the timer to the drain deadline instead; the timer is not re-armed afterwards.
        using var timeoutCts = new CancellationTokenSource();
        var ct = timeoutCts.Token;
        var timerLock = new object();
        var cancelled = false;
        void ArmTimer(TimeSpan delay)
        {
            lock (timerLock)
            {
                if (!cancelled)
                {
                    timeoutCts.CancelAfter(delay);
                }
            }
        }

        using var cancelRegistration = cancellationToken.Register(() =>
        {
            lock (timerLock)
            {
                cancelled = true;
                try
                {
                    timeoutCts.CancelAfter(drainTimeout ?? DefaultCancelDrainTimeout);
                }
                catch (ObjectDisposedException)
                {
                    // The read has already finished.
                }
            }
        });

        // Reads the token too: Cancel() sets it before it runs the callback above (callbacks run in reverse order,
        // so a consumer's own registration may already have reacted).
        bool IsCancelled()
        {
            lock (timerLock)
            {
                if (!cancelled && cancellationToken.IsCancellationRequested)
                {
                    cancelled = true;
                    timeoutCts.CancelAfter(drainTimeout ?? DefaultCancelDrainTimeout);
                }

                return cancelled;
            }
        }

        try
        {
            while (true)
            {
                if (!stopSending && IsCancelled())
                {
                    stopSending = true;
                }

                if (!stopSending && inFlight.Count <= window / 2)
                {
                    var queued = 0;
                    while (inFlight.Count < window)
                    {
                        if (!enumerator.MoveNext())
                        {
                            stopSending = true;
                            break;
                        }

                        var frameIndex = enumerator.Current;
                        WriteReadFrameRequest(sendBuffer, queued * requestSize, channel, nextReqId(), frameIndex, fileHandle);
                        inFlight.Enqueue(frameIndex);
                        queued++;
                    }

                    if (queued > 0)
                    {
                        ArmTimer(inactivityTimeout);
                        await stream.WriteAsync(sendBuffer.AsMemory(0, queued * requestSize), ct).ConfigureAwait(false);
                        await stream.FlushAsync(ct).ConfigureAwait(false);
                    }
                }

                if (inFlight.Count == 0)
                {
                    break;
                }

                ArmTimer(inactivityTimeout);
                var response = await ReadFrameAsync(stream, ct).ConfigureAwait(false);
                var index = inFlight.Dequeue();
                if (IsCancelled())
                {
                    continue; // draining after cancellation
                }

                var dataLen = response.Length > 93
                    ? (int)BinaryPrimitives.ReadUInt32LittleEndian(response.AsSpan(73, 4))
                    : 0;
                if (eofSeen)
                {
                    continue; // draining requests sent before the end of file was detected
                }

                if (dataLen <= 0 || dataLen > response.Length - 93)
                {
                    // End of file (or an empty/invalid frame): send nothing more, drain what is in flight.
                    eofSeen = true;
                    stopSending = true;
                    continue;
                }

                var payload = response.AsSpan(93, dataLen).ToArray();
                var isKey = index == 0 || VideoKeyFrameDetector.IsKeyFrame(payload, fourCc);
                // The consumer may hold the frame back (a full playback buffer); that is not network inactivity.
                ArmTimer(Timeout.InfiniteTimeSpan);
                try
                {
                    await onFrame(new RemoteSegmentFrame(index, payload, isKey), cancellationToken).ConfigureAwait(false);
                    delivered++;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    // The consumer gave up on this frame: drain the rest below.
                }
            }
        }
        catch (OperationCanceledException) when (!IsCancelled())
        {
            throw new TimeoutException($"Timed out reading video frames from {host}:{port}.");
        }
        catch (OperationCanceledException)
        {
            // The drain deadline passed: the stream is not aligned any more.
            throw new OperationCanceledException(
                $"Cancelled while reading video frames from {host}:{port}; responses in flight were not drained in time.",
                cancellationToken);
        }

        return delivered;
    }

    /// <summary>Builds an 85-byte read-frame request (0x00/0x02): frame index at 73, file handle at 81.</summary>
    internal static void WriteReadFrameRequest(byte[] buffer, int offset, uint channel, uint reqId, uint frameIndex, uint fileHandle)
    {
        var request = buffer.AsSpan(offset, 85);
        request.Clear();
        WriteHeader(request, 85, 0x00, 0x02, 0x01, channel, reqId);
        BinaryPrimitives.WriteUInt32LittleEndian(request.Slice(73, 4), frameIndex);
        BinaryPrimitives.WriteUInt32LittleEndian(request.Slice(81, 4), fileHandle);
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

    private static async Task SendFrameAsync(Stream stream, byte[] frame, CancellationToken ct)
    {
        await stream.WriteAsync(frame, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private static async Task<byte[]> ReadFrameAsync(Stream stream, CancellationToken ct)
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

    private static async Task ReadExactAsync(Stream stream, byte[] buf, int offset, int count, CancellationToken ct)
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

    private static void LogFailure(string operation, Exception error, CancellationToken cancellationToken)
    {
        if (error is OperationCanceledException && cancellationToken.IsCancellationRequested)
        {
            AppLog.Info("5552", $"{operation}: cancelled ({error.Message})");
        }
        else
        {
            AppLog.Warn("5552", $"{operation} failed: {error.GetType().Name}: {error.Message}");
        }
    }

    private void ResetConnection()
    {
        if (_stream is not null)
        {
            AppLog.Info("5552", $"Connection to {_host}:{_port} reset");
        }

        Interlocked.Increment(ref _connectionId);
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
