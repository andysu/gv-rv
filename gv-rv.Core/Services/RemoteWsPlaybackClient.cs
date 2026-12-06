using System.Buffers.Binary;
using System.Net.WebSockets;

namespace GvRv.Core.Services;

/// <summary>
/// Downloads a recorded video segment from GeoHttpServer WebSocket /rpb into a local AVI file.
/// </summary>
public sealed class RemoteWsPlaybackClient
{
    public async Task DownloadSegmentToAviAsync(
        string host,
        int httpPort,
        string username,
        string password,
        int cameraOneBased,
        DateTime startLocal,
        DateTime endLocal,
        string outputAviPath,
        CancellationToken cancellationToken = default,
        RemoteTimeoutProfile? timeoutProfile = null)
    {
        var profile = timeoutProfile ?? RemoteTimeoutProfile.Default;
        using var ws = new ClientWebSocket();
        ws.Options.AddSubProtocol("binary");

        var uri = new Uri($"ws://{host}:{httpPort}/rpb");
        using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            connectCts.CancelAfter(profile.HttpRequestTimeout);
            await ws.ConnectAsync(uri, connectCts.Token).ConfigureAwait(false);
        }

        var recvBuf = new byte[1024 * 1024];

        // 1. Receive INIT_IDENTIFY (85 B)
        var initFrame = await ReceiveMessageAsync(ws, recvBuf, cancellationToken).ConfigureAwait(false);
        if (initFrame.Length < IocpFrameCodec.HeaderSize)
        {
            throw new InvalidDataException("GeoHttpServer /rpb closed before sending INIT_IDENTIFY.");
        }

        // 2. Send dynamic Blowfish check_user
        var checkUserFrame = GeoBlowfishCipher.BuildCheckUserFrame(username, password);
        await ws.SendAsync(checkUserFrame, WebSocketMessageType.Binary, true, cancellationToken).ConfigureAwait(false);

        var authResp = await ReceiveMessageAsync(ws, recvBuf, cancellationToken).ConfigureAwait(false);
        if (authResp.Length < 73 || authResp[5] != 0x50 || authResp[6] != 0x04 || authResp[7] != 0x04)
        {
            throw new InvalidOperationException("Remote authentication failed on /rpb.");
        }

        // 3. Send seek [start, end, start]
        var seekFrame = BuildSeekFrame(cameraOneBased, startLocal, endLocal, startLocal);
        await ws.SendAsync(seekFrame, WebSocketMessageType.Binary, true, cancellationToken).ConfigureAwait(false);

        var seekResp = await ReceiveMessageAsync(ws, recvBuf, cancellationToken).ConfigureAwait(false);
        if (seekResp.Length >= 73 && BinaryPrimitives.ReadUInt32LittleEndian(seekResp.AsSpan(69, 4)) != 0)
        {
            throw new InvalidOperationException($"Remote seek failed for Cam{cameraOneBased:D2} at {startLocal:yyyy-MM-dd HH:mm:ss}.");
        }

        // 4. Send play
        var playFrame = BuildPlayFrame(DateTime.Now);
        await ws.SendAsync(playFrame, WebSocketMessageType.Binary, true, cancellationToken).ConfigureAwait(false);

        byte[]? bitmapInfoHeader = null;
        var frames = new List<RemoteVideoFrame>();

        while (true)
        {
            using var idleCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            idleCts.CancelAfter(frames.Count == 0 ? profile.WsFirstFrameTimeout : profile.WsInterFrameTimeout);

            byte[] pkt;
            try
            {
                pkt = await ReceiveMessageAsync(ws, recvBuf, idleCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                if (frames.Count > 0)
                {
                    // End of segment stream idle timeout after frames were received.
                    break;
                }

                throw new TimeoutException($"Timed out waiting for video frames from /rpb for Cam{cameraOneBased:D2}.");
            }

            if (pkt.Length == 0)
            {
                break;
            }

            if (pkt.Length < IocpFrameCodec.HeaderSize + GvNetHeader.Size)
            {
                continue;
            }

            var type = pkt[6];
            var cmd = pkt[7];

            if (type == 0x00 && cmd == 0x00 && pkt.Length >= 117)
            {
                bitmapInfoHeader = pkt.AsSpan(77, 40).ToArray();
            }
            else if (type == 0x00 && cmd == 0x07 && pkt.Length > 125)
            {
                var dataLen = (int)BinaryPrimitives.ReadUInt32LittleEndian(pkt.AsSpan(73, 4));
                if (dataLen <= 0 || 125 + dataLen > pkt.Length)
                {
                    continue;
                }

                var isKey = (pkt[89] & 0x01) != 0;
                GeoSystemTime.TryRead(pkt.AsSpan(93, 16), out var frameTs);
                var frameBytes = pkt.AsSpan(125, dataLen).ToArray();
                frames.Add(new RemoteVideoFrame(frameBytes, isKey, frameTs));

                if (frameTs != default && frameTs >= endLocal.AddMilliseconds(500))
                {
                    break;
                }
            }
            else if (type == 0x00 && cmd == 0x01)
            {
                break;
            }
        }

        if (bitmapInfoHeader is null || frames.Count == 0)
        {
            throw new InvalidOperationException($"No video frames received for Cam{cameraOneBased:D2} [{startLocal:HH:mm:ss}..{endLocal:HH:mm:ss}].");
        }

        var duration = (endLocal - startLocal).TotalSeconds;
        var fps = duration > 0.2 ? frames.Count / duration : 15.0;
        AviMuxer.WriteAvi(outputAviPath, bitmapInfoHeader, frames, fps);
    }

    private static async Task<byte[]> ReceiveMessageAsync(ClientWebSocket ws, byte[] buffer, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        while (true)
        {
            var res = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct).ConfigureAwait(false);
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

    private static byte[] BuildSeekFrame(int camOneBased, DateTime start, DateTime end, DateTime seek)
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
        GeoSystemTime.Write(frame.AsSpan(85, 16), start);
        GeoSystemTime.Write(frame.AsSpan(101, 16), end);
        GeoSystemTime.Write(frame.AsSpan(117, 16), seek);
        GeoSystemTime.Write(frame.AsSpan(133, 16), DateTime.Now);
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
        GeoSystemTime.Write(frame.AsSpan(73, 16), now);
        return frame;
    }
}
