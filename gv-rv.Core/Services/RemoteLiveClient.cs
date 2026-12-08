using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;
using GvRv.Core.Models;

namespace GvRv.Core.Services;

/// <summary>
/// Client for GeoVision Remote Live View protocol over TCP ports 4550 (control/auth) and 5550 (media stream).
/// </summary>
public sealed class RemoteLiveClient
{
    public const int StreamHeaderSize = 152;
    public const int FrameHeaderSize = 184;
    public const int BitmapInfoHeaderOffset = 12;
    public const int BitmapInfoHeaderSize = 40;

    private static readonly byte[] CmdQueryCameras =
        [0x77, 0x00, 0x78, 0x01, 0x01, 0x00, 0x00, 0x00, 0xFF, 0xFF, 0xFF, 0xFF];

    /// <summary>
    /// Encodes a plaintext password using GeoVision's 4550 login obfuscation scheme.
    /// </summary>
    public static string EncodePassword(string password)
    {
        ArgumentNullException.ThrowIfNull(password);
        var bytes = Encoding.ASCII.GetBytes(password);
        var sb = new StringBuilder(bytes.Length * 2);
        for (var i = 0; i < bytes.Length; i++)
        {
            var encoded = (byte)(bytes[i] + (bytes.Length - i));
            sb.Append(encoded.ToString("X2"));
        }

        return sb.ToString();
    }

    /// <summary>
    /// Parses null-terminated ASCII camera names starting at offset 33 of the 0x77/0x78 camera list response.
    /// </summary>
    public static IReadOnlyList<RemoteLiveCamera> ParseCameraListResponse(ReadOnlySpan<byte> response)
    {
        if (response.Length <= 33)
        {
            return [];
        }

        // If 209-byte serverInfo arrived concatenated before the camera response, skip it.
        var startOffset = 0;
        if (response.Length > 209 + 33 &&
            response[0] == 0x01 &&
            BinaryPrimitives.ReadInt32LittleEndian(response.Slice(1, 4)) == 0)
        {
            startOffset = 209;
        }

        var payload = response[startOffset..];
        if (payload.Length <= 33)
        {
            return [];
        }

        // Standard 425 B response starts with [0x01, int32 payloadLen (>0), int32 camCount].
        var declaredCount = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(5, 4));
        if (payload[0] == 0x01 && BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(1, 4)) == 0)
        {
            // This is a 209-byte serverInfo packet, not a camera list.
            return [];
        }

        var cameras = new List<RemoteLiveCamera>();
        var pos = 33;
        var seqIndex = 0;
        while (pos < payload.Length)
        {
            var relEnd = payload[pos..].IndexOf((byte)0);
            var end = relEnd >= 0 ? pos + relEnd : payload.Length;
            if (end == pos)
            {
                break;
            }

            var name = Encoding.ASCII.GetString(payload[pos..end]);
            cameras.Add(new RemoteLiveCamera
            {
                Index = seqIndex++,
                Name = name
            });

            pos = end + 1;
            if (declaredCount is > 0 and <= 64 && cameras.Count >= declaredCount)
            {
                break;
            }
        }

        // Map real 0-based channel index from active camera bitmask at offset 13 (when popcount matches).
        if (declaredCount > 0 && cameras.Count == declaredCount)
        {
            var activeMask = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(13, 4));
            if (System.Numerics.BitOperations.PopCount(activeMask) == declaredCount)
            {
                var remainingMask = activeMask;
                for (var i = 0; i < cameras.Count; i++)
                {
                    var bitIndex = System.Numerics.BitOperations.TrailingZeroCount(remainingMask);
                    remainingMask &= remainingMask - 1;
                    cameras[i] = new RemoteLiveCamera
                    {
                        Index = bitIndex,
                        Name = cameras[i].Name
                    };
                }
            }
        }

        return cameras;
    }

    /// <summary>
    /// Extracts the 40-byte BITMAPINFOHEADER from the 152-byte 5550-VID stream header.
    /// </summary>
    public static byte[]? ParseStreamHeaderBitmapInfo(ReadOnlySpan<byte> streamHeader)
    {
        if (streamHeader.Length < StreamHeaderSize)
        {
            return null;
        }

        var bmi = streamHeader.Slice(BitmapInfoHeaderOffset, BitmapInfoHeaderSize);
        var biSize = BinaryPrimitives.ReadInt32LittleEndian(bmi);
        var width = BinaryPrimitives.ReadInt32LittleEndian(bmi.Slice(4, 4));
        var height = BinaryPrimitives.ReadInt32LittleEndian(bmi.Slice(8, 4));
        if (biSize != BitmapInfoHeaderSize || width <= 0 || height == 0)
        {
            return null;
        }

        return bmi.ToArray();
    }

    /// <summary>
    /// Attempts to parse one 5550-VID video frame (184-byte header + compressed payload) from a stream buffer.
    /// </summary>
    public static bool TryParseVideoFrame(
        ReadOnlySpan<byte> buffer,
        out RemoteLiveFrame? frame,
        out int bytesConsumed)
    {
        frame = null;
        bytesConsumed = 0;

        if (buffer.Length < FrameHeaderSize)
        {
            return false;
        }

        var payloadLen = BinaryPrimitives.ReadInt32LittleEndian(buffer.Slice(172, 4));
        if (payloadLen <= 0 || payloadLen > 16 * 1024 * 1024)
        {
            throw new InvalidDataException($"Invalid 5550-VID frame payload length: {payloadLen}.");
        }

        var totalLen = FrameHeaderSize + payloadLen;
        if (buffer.Length < totalLen)
        {
            return false;
        }

        var fourCc = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(56, 4));
        var width = BinaryPrimitives.ReadInt32LittleEndian(buffer.Slice(60, 4));
        var height = BinaryPrimitives.ReadInt32LittleEndian(buffer.Slice(64, 4));
        if (!GeoSystemTime.TryRead(buffer.Slice(76, 16), out var timestamp))
        {
            timestamp = DateTime.Now;
        }

        var payload = buffer.Slice(FrameHeaderSize, payloadLen).ToArray();
        frame = new RemoteLiveFrame
        {
            Timestamp = timestamp,
            FourCc = fourCc,
            Width = width,
            Height = height,
            Payload = payload,
            Header = buffer[..FrameHeaderSize].ToArray()
        };
        bytesConsumed = totalLen;
        return true;
    }

    /// <summary>
    /// Connects to the server, authenticates, and retrieves the list of configured cameras.
    /// </summary>
    public async Task<IReadOnlyList<RemoteLiveCamera>> GetCamerasAsync(
        RemoteLiveConnectionOptions options,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        using var session = await ConnectAndLoginAsync(options, queryCameras: true, ct).ConfigureAwait(false);
        return session.Cameras;
    }

    /// <summary>
    /// Connects, authenticates, starts live video for a single camera, and streams parsed frames until cancelled.
    /// </summary>
    public async Task StreamCameraAsync(
        RemoteLiveConnectionOptions options,
        int cameraIndexZeroBased,
        Func<byte[], ValueTask> onStreamHeader,
        Func<RemoteLiveFrame, ValueTask> onFrame,
        CancellationToken ct = default,
        RemoteLiveStreamProfile streamProfile = RemoteLiveStreamProfile.Stream2,
        Action<uint>? onMotionMask = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        await StreamCameraAsync(options, StartCommands(cameraIndexZeroBased, streamProfile), onStreamHeader, onFrame, ct, onMotionMask: onMotionMask)
            .ConfigureAwait(false);
    }

    /// <summary>One command of the stream start: control channel 1 or 2, bytes, pause after it (ms).</summary>
    internal readonly record struct StartCommand(int Channel, byte[] Data, int DelayAfterMs = 25);

    /// <summary>Commands that start live video of one camera (channel 2 setup, then camera, size and start on channel 1).</summary>
    internal static List<StartCommand> StartCommands(int cameraIndexZeroBased, RemoteLiveStreamProfile streamProfile)
    {
        var commands = new List<StartCommand>
        {
            new(2, [0x3E, 0x00, 0x50, 0x00, 0x96, 0x00, 0x27, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]),
            new(2, [0x01, 0x00]),
            new(1, [0x0A, (byte)cameraIndexZeroBased, 0x0C, 0x00, 0x0B, 0x00]),
        };
        // The server sends the largest size it has up to the one asked, and 320x240 when none is asked.
        commands.Add(streamProfile == RemoteLiveStreamProfile.Stream1
            ? new(1, SizeCommand(LargestWidth, LargestHeight))
            : new(1, SizeCommand(320, 240)));

        commands.Add(new(1, [0x60, 0x00]));
        commands.Add(new(1, [0x01, 0x00], DelayAfterMs: 0));
        commands.Add(new(2, [0x73, 0x00], DelayAfterMs: 0));
        return commands;
    }

    /// <summary>Asked for HI: larger than any camera here, so the server answers with the camera's largest size.</summary>
    internal const int LargestWidth = 3840;
    internal const int LargestHeight = 2160;

    /// <summary>Asks for a picture size.</summary>
    internal static byte[] SizeCommand(int width, int height) =>
        [0x5C, 0x00, (byte)width, (byte)(width >> 8), (byte)height, (byte)(height >> 8)];

    internal async Task StreamCameraAsync(
        RemoteLiveConnectionOptions options,
        IReadOnlyList<StartCommand> startCommands,
        Func<byte[], ValueTask> onStreamHeader,
        Func<RemoteLiveFrame, ValueTask> onFrame,
        CancellationToken ct = default,
        Action<int, byte[]>? onOtherChannelData = null,
        Action<uint>? onMotionMask = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(onStreamHeader);
        ArgumentNullException.ThrowIfNull(onFrame);

        using var session = await ConnectAndLoginAsync(options, queryCameras: false, ct).ConfigureAwait(false);
        foreach (var command in startCommands)
        {
            await (command.Channel == 1 ? session.Stream1 : session.Stream2).WriteAsync(command.Data, ct).ConfigureAwait(false);
            if (command.DelayAfterMs > 0)
            {
                await Task.Delay(command.DelayAfterMs, ct).ConfigureAwait(false);
            }
        }

        // Drain initial 4550 start ACK if present
        _ = await ReadUpToAsync(session.Stream1, 6, 400, ct).ConfigureAwait(false);

        // Read 152-byte 5550-VID stream header
        var headerBuf = await ReadExactAsync(session.MediaStream1, StreamHeaderSize, ct).ConfigureAwait(false);
        var bmi = ParseStreamHeaderBitmapInfo(headerBuf)
            ?? throw new InvalidDataException("Invalid 5550-VID stream header (BITMAPINFOHEADER not found).");
        await onStreamHeader(bmi).ConfigureAwait(false);

        // The second media connection carries status records (cameras with motion); the probe also looks at what
        // the control channels send while the video plays (1, 2 — control channels, 3 — second media connection).
        var status = new RemoteLiveStatusReader();
        var otherChannels = new List<(int Channel, NetworkStream Stream)>();
        if (onMotionMask is not null || onOtherChannelData is not null)
        {
            otherChannels.Add((3, session.MediaStream2));
        }

        if (onOtherChannelData is not null)
        {
            otherChannels.Add((1, session.Stream1));
            otherChannels.Add((2, session.Stream2));
        }

        foreach (var (channel, stream) in otherChannels)
        {
            _ = Task.Run(async () =>
            {
                var buffer = new byte[4096];
                try
                {
                    while (!ct.IsCancellationRequested)
                    {
                        var read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
                        if (read <= 0)
                        {
                            return;
                        }

                        onOtherChannelData?.Invoke(channel, buffer[..read]);
                        if (channel == 3 && onMotionMask is not null)
                        {
                            foreach (var mask in status.Feed(buffer.AsSpan(0, read)))
                            {
                                onMotionMask(mask);
                            }
                        }
                    }
                }
                catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
                {
                }
            }, CancellationToken.None);
        }

        // Read and parse continuous 5550-VID frames
        var accumulator = new List<byte>(131072);
        var readBuf = new byte[65536];
        while (!ct.IsCancellationRequested)
        {
            var n = await session.MediaStream1.ReadAsync(readBuf, ct).ConfigureAwait(false);
            if (n <= 0)
            {
                break;
            }

            accumulator.AddRange(readBuf.AsSpan(0, n));

            var frames = DrainFrames(accumulator);
            foreach (var frame in frames)
            {
                await onFrame(frame).ConfigureAwait(false);
            }
        }
    }

    private static List<RemoteLiveFrame> DrainFrames(List<byte> accumulator)
    {
        var frames = new List<RemoteLiveFrame>();
        var consumedTotal = 0;
        var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(accumulator);
        while (TryParseVideoFrame(span[consumedTotal..], out var frame, out var consumed))
        {
            consumedTotal += consumed;
            if (frame is not null)
            {
                frames.Add(frame);
            }
        }

        if (consumedTotal > 0)
        {
            accumulator.RemoveRange(0, consumedTotal);
        }

        return frames;
    }

    private static async Task<LiveSession> ConnectAndLoginAsync(
        RemoteLiveConnectionOptions options,
        bool queryCameras,
        CancellationToken ct)
    {
        var guidStr = $"_%{Guid.NewGuid():D}\0";

        var tcp1 = new TcpClient { NoDelay = true };
        var tcp2 = new TcpClient { NoDelay = true };
        var media1 = new TcpClient { NoDelay = true };
        var media2 = new TcpClient { NoDelay = true };

        try
        {
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            connectCts.CancelAfter(options.ConnectTimeoutMs);

            await Task.WhenAll(
                tcp1.ConnectAsync(options.Host, options.Port4550, connectCts.Token).AsTask(),
                tcp2.ConnectAsync(options.Host, options.Port4550, connectCts.Token).AsTask()).ConfigureAwait(false);

            var stream1 = tcp1.GetStream();
            var stream2 = tcp2.GetStream();

            var echoTasks = await Task.WhenAll(
                InitRole4550Async(stream1, 1, options.ReadTimeoutMs, ct),
                InitRole4550Async(stream2, 2, options.ReadTimeoutMs, ct)).ConfigureAwait(false);

            await Task.WhenAll(
                media1.ConnectAsync(options.Host, options.Port5550, connectCts.Token).AsTask(),
                media2.ConnectAsync(options.Host, options.Port5550, connectCts.Token).AsTask()).ConfigureAwait(false);

            var mStream1 = media1.GetStream();
            var mStream2 = media2.GetStream();
            await Task.WhenAll(
                mStream1.WriteAsync(echoTasks[0], ct).AsTask(),
                mStream2.WriteAsync(echoTasks[1], ct).AsTask()).ConfigureAwait(false);

            var loginTask1 = LoginChannelAsync(
                stream1, options.Username, options.Password, guidStr, queryCameras, options.ReadTimeoutMs, ct);
            var loginTask2 = LoginChannelAsync(
                stream2, options.Username, options.Password, null, queryCameras: false, options.ReadTimeoutMs, ct);

            await Task.WhenAll(loginTask1, loginTask2).ConfigureAwait(false);
            var cameras1 = await loginTask1.ConfigureAwait(false);

            return new LiveSession(tcp1, tcp2, media1, media2, stream1, stream2, mStream1, mStream2, cameras1);
        }
        catch
        {
            tcp1.Dispose();
            tcp2.Dispose();
            media1.Dispose();
            media2.Dispose();
            throw;
        }
    }

    private static async Task<byte[]> InitRole4550Async(
        NetworkStream stream,
        byte role,
        int readTimeoutMs,
        CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(readTimeoutMs);

        _ = await ReadExactAsync(stream, 4, timeoutCts.Token).ConfigureAwait(false);
        await stream.WriteAsync(new byte[] { role, 0x00, 0x00, 0x00 }, ct).ConfigureAwait(false);
        return await ReadExactAsync(stream, 4, timeoutCts.Token).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<RemoteLiveCamera>> LoginChannelAsync(
        NetworkStream stream,
        string username,
        string password,
        string? guidStr,
        bool queryCameras,
        int readTimeoutMs,
        CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(readTimeoutMs);

        var rdy = await ReadExactAsync(stream, 4, timeoutCts.Token).ConfigureAwait(false);
        if (rdy[0] != (byte)'R' || rdy[1] != (byte)'D' || rdy[2] != (byte)'Y')
        {
            throw new InvalidDataException($"Unexpected 4550 greeting: {BitConverter.ToString(rdy)}.");
        }

        await stream.WriteAsync(new byte[] { 0xFE, 0x00, 0xD0, 0x20, 0x00, 0x00 }, ct).ConfigureAwait(false);
        _ = await ReadExactAsync(stream, 1, timeoutCts.Token).ConfigureAwait(false);

        await stream.WriteAsync(new byte[] { 0x43, 0x00 }, ct).ConfigureAwait(false);
        _ = await ReadExactAsync(stream, 5, timeoutCts.Token).ConfigureAwait(false);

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
        await stream.WriteAsync(authBody, ct).ConfigureAwait(false);

        var authResp = await ReadExactAsync(stream, 5, timeoutCts.Token).ConfigureAwait(false);
        if (authResp[0] == 0x44 && authResp[4] != 0x00 && authResp[1] != 0x00)
        {
            // Tolerant check; standard ack is 5 bytes.
        }

        if (guidStr is not null)
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes(guidStr), ct).ConfigureAwait(false);
            _ = await ReadExactAsync(stream, 1, timeoutCts.Token).ConfigureAwait(false);
        }

        if (!queryCameras)
        {
            _ = await ReadUpToAsync(stream, 256, 30, ct).ConfigureAwait(false);
            return [];
        }

        await stream.WriteAsync(CmdQueryCameras, ct).ConfigureAwait(false);
        var camResp = await ReadFramed4550ResponseAsync(stream, timeoutCts.Token).ConfigureAwait(false);
        return ParseCameraListResponse(camResp);
    }

    private static async Task<byte[]> ReadFramed4550ResponseAsync(NetworkStream stream, CancellationToken ct)
    {
        while (true)
        {
            var hdr = await ReadExactAsync(stream, 5, ct).ConfigureAwait(false);
            var len = BinaryPrimitives.ReadInt32LittleEndian(hdr.AsSpan(1, 4));
            if (hdr[0] == 0x01 && len == 0)
            {
                // Unexpected 209-byte serverInfo packet; drain remaining 204 bytes and read next header.
                _ = await ReadExactAsync(stream, 204, ct).ConfigureAwait(false);
                continue;
            }

            if (len < 0 || len > 1024 * 1024)
            {
                throw new InvalidDataException($"Invalid 4550 response length: {len}.");
            }

            var full = new byte[5 + len];
            hdr.CopyTo(full, 0);
            if (len > 0)
            {
                var body = await ReadExactAsync(stream, len, ct).ConfigureAwait(false);
                body.CopyTo(full, 5);
            }

            return full;
        }
    }

    private static async Task<byte[]> ReadExactAsync(NetworkStream stream, int count, CancellationToken ct)
    {
        var buf = new byte[count];
        var offset = 0;
        while (offset < count)
        {
            var n = await stream.ReadAsync(buf.AsMemory(offset, count - offset), ct).ConfigureAwait(false);
            if (n <= 0)
            {
                throw new EndOfStreamException($"Remote closed connection while reading {count} bytes (got {offset}).");
            }

            offset += n;
        }

        return buf;
    }

    private static async Task<byte[]> ReadUpToAsync(NetworkStream stream, int maxBytes, int timeoutMs, CancellationToken ct)
    {
        var buf = new byte[maxBytes];
        var offset = 0;
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeoutMs);

        try
        {
            while (offset < maxBytes)
            {
                var n = await stream.ReadAsync(buf.AsMemory(offset, maxBytes - offset), timeoutCts.Token).ConfigureAwait(false);
                if (n <= 0)
                {
                    break;
                }

                offset += n;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Read timeout reached; return bytes collected so far.
        }

        return offset == maxBytes ? buf : buf[..offset];
    }

    private sealed class LiveSession(
        TcpClient tcp1,
        TcpClient tcp2,
        TcpClient media1,
        TcpClient media2,
        NetworkStream stream1,
        NetworkStream stream2,
        NetworkStream mediaStream1,
        NetworkStream mediaStream2,
        IReadOnlyList<RemoteLiveCamera> cameras) : IDisposable
    {
        public NetworkStream Stream1 { get; } = stream1;
        public NetworkStream Stream2 { get; } = stream2;
        public NetworkStream MediaStream1 { get; } = mediaStream1;
        public NetworkStream MediaStream2 { get; } = mediaStream2;
        public IReadOnlyList<RemoteLiveCamera> Cameras { get; } = cameras;

        public void Dispose()
        {
            media2.Dispose();
            media1.Dispose();
            tcp2.Dispose();
            tcp1.Dispose();
        }
    }
}
