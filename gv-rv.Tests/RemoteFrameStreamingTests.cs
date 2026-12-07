using System.Buffers.Binary;
using GvRv.Core.Services;
using Xunit;

namespace GvRv.Tests;

public class RemoteFrameStreamingTests : IDisposable
{
    private const uint Channel = 0x1AAC;
    private const uint FileHandle = 0x275;
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"gv-rv-stream-test-{Guid.NewGuid():N}");

    // GMP4-like payloads: key frames carry an I-VOP start code, other frames carry no VOP start code (as observed on VLSvr).
    private static byte[] KeyFrame(int n) => [0x00, 0x00, 0x01, 0xB6, 0x10, (byte)n, 0xAA, 0xBB];

    private static byte[] DeltaFrame(int n) => [0x21, (byte)n, 0x33, 0x44, 0x55];

    private static byte[][] BuildFrames(int count, int keyInterval) =>
        Enumerable.Range(0, count).Select(i => i % keyInterval == 0 ? KeyFrame(i) : DeltaFrame(i)).ToArray();

    private static async Task<(List<RemoteSegmentFrame> Frames, int Delivered)> ReadAsync(
        FakeVlsvrStream server,
        IEnumerable<uint> indices,
        int window)
    {
        var received = new List<RemoteSegmentFrame>();
        var reqId = 0x3D90u;
        var delivered = await RemoteViewLogClient.ReadFramesPipelinedAsync(
            server,
            Channel,
            () => reqId++,
            FileHandle,
            indices,
            "GMP4",
            window,
            TimeSpan.FromSeconds(5),
            (frame, _) =>
            {
                received.Add(frame);
                return ValueTask.CompletedTask;
            },
            "test",
            5552,
            CancellationToken.None);
        return (received, delivered);
    }

    [Fact]
    public async Task ReadFrames_DeliversAllFramesInOrder_WithBitstreamKeyFlags()
    {
        var frames = BuildFrames(40, keyInterval: 15);
        var server = new FakeVlsvrStream(frames);

        var (received, delivered) = await ReadAsync(server, RemoteViewLogClient.FrameRange(0, 40), window: 8);

        Assert.Equal(40, delivered);
        Assert.Equal(Enumerable.Range(0, 40).Select(i => (uint)i), received.Select(f => f.Index));
        for (var i = 0; i < 40; i++)
        {
            Assert.Equal(frames[i], received[i].Data);
            Assert.Equal(i % 15 == 0, received[i].IsKeyFrame);
        }

        Assert.Equal(0, server.UnreadBytes);
    }

    [Fact]
    public async Task ReadFrames_KeepsSlidingWindowInFlight_WithoutExceedingIt()
    {
        var server = new FakeVlsvrStream(BuildFrames(64, keyInterval: 16));

        await ReadAsync(server, RemoteViewLogClient.FrameRange(0, 64), window: 8);

        Assert.Equal(64, server.RequestsReceived);
        Assert.True(server.MaxOutstanding <= 8, $"Max outstanding {server.MaxOutstanding} exceeded window 8");
        Assert.True(server.MaxOutstanding >= 5, $"Expected pipelining, max outstanding was {server.MaxOutstanding}");
        Assert.True(server.MinOutstandingAfterRefill >= 4, $"Window drained to {server.MinOutstandingAfterRefill} before refill");
    }

    [Fact]
    public async Task ReadFrames_StopsAtEndOfFile_AndDrainsInFlightResponses()
    {
        // The open response may report more frames than the file actually has.
        var server = new FakeVlsvrStream(BuildFrames(10, keyInterval: 5));

        var (received, delivered) = await ReadAsync(server, RemoteViewLogClient.FrameRange(0, 30), window: 8);

        Assert.Equal(10, delivered);
        Assert.Equal(Enumerable.Range(0, 10).Select(i => (uint)i), received.Select(f => f.Index));
        Assert.True(server.RequestsReceived < 30, $"Requests should stop after end of file, got {server.RequestsReceived}");
        Assert.Equal(0, server.UnreadBytes);
    }

    [Fact]
    public async Task ReadFrames_SupportsSparseIndices()
    {
        var frames = BuildFrames(50, keyInterval: 10);
        var server = new FakeVlsvrStream(frames);
        uint[] keys = [0, 10, 20, 30, 40];

        var (received, delivered) = await ReadAsync(server, keys, window: 4);

        Assert.Equal(5, delivered);
        Assert.Equal(keys, received.Select(f => f.Index));
        Assert.All(received, f => Assert.True(f.IsKeyFrame));
        Assert.Equal(keys, server.RequestedFrameIndices);
    }

    [Fact]
    public async Task ReadFrames_WritesWellFormedRequests()
    {
        var server = new FakeVlsvrStream(BuildFrames(3, keyInterval: 3));

        await ReadAsync(server, RemoteViewLogClient.FrameRange(0, 3), window: 4);

        Assert.All(server.RawRequests, r =>
        {
            Assert.Equal(85, r.Length);
            Assert.Equal(0x00, r[0]);
            Assert.Equal(80u, BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(1, 4)));
            Assert.Equal(0xB8, r[5]);
            Assert.Equal(0x00, r[6]);
            Assert.Equal(0x02, r[7]);
            Assert.Equal(Channel, BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(9, 4)));
            Assert.Equal(FileHandle, BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(81, 4)));
        });
    }

    [Fact]
    public async Task ReadFrames_Cancelled_StopsSending_DrainsInFlight_AndKeepsStreamAligned()
    {
        var frames = BuildFrames(200, keyInterval: 50);
        var server = new FakeVlsvrStream(frames);
        using var cts = new CancellationTokenSource();
        var received = new List<uint>();
        var reqId = 1u;

        var delivered = await RemoteViewLogClient.ReadFramesPipelinedAsync(
            server, Channel, () => reqId++, FileHandle, RemoteViewLogClient.FrameRange(0, 200), "GMP4", 8,
            TimeSpan.FromSeconds(5),
            (frame, _) =>
            {
                received.Add(frame.Index);
                if (frame.Index == 5)
                {
                    cts.Cancel();
                }

                return ValueTask.CompletedTask;
            },
            "test", 5552, cts.Token);

        // No exception: the caller checks its token. Nothing after the cancelling frame is delivered.
        Assert.Equal(6, delivered);
        Assert.Equal(Enumerable.Range(0, 6).Select(i => (uint)i), received);
        Assert.True(server.RequestsReceived <= 6 + 8, $"Requests kept going after cancellation: {server.RequestsReceived}");
        Assert.Equal(0, server.UnreadBytes);

        // The same stream serves the next read (a seek) without reconnecting.
        var (next, nextDelivered) = await ReadAsync(server, RemoteViewLogClient.FrameRange(100, 5), window: 8);
        Assert.Equal(5, nextDelivered);
        Assert.Equal(Enumerable.Range(100, 5).Select(i => (uint)i), next.Select(f => f.Index));
        Assert.Equal(frames[100], next[0].Data);
    }

    [Fact]
    public async Task ReadFrames_ConsumerThrowsOnCancellation_IsDrainedNotFailed()
    {
        var server = new FakeVlsvrStream(BuildFrames(100, keyInterval: 25));
        using var cts = new CancellationTokenSource();
        var reqId = 1u;

        var delivered = await RemoteViewLogClient.ReadFramesPipelinedAsync(
            server, Channel, () => reqId++, FileHandle, RemoteViewLogClient.FrameRange(0, 100), "GMP4", 8,
            TimeSpan.FromSeconds(5),
            (frame, token) =>
            {
                if (frame.Index == 3)
                {
                    // Like a playback buffer whose write is cancelled by a seek.
                    cts.Cancel();
                    token.ThrowIfCancellationRequested();
                }

                return ValueTask.CompletedTask;
            },
            "test", 5552, cts.Token);

        Assert.Equal(3, delivered);
        Assert.Equal(0, server.UnreadBytes);
    }

    [Fact]
    public async Task ReadFrames_Cancelled_DrainTimeout_ThrowsSoTheConnectionIsReset()
    {
        var server = new FakeVlsvrStream(BuildFrames(100, keyInterval: 25));
        using var cts = new CancellationTokenSource();
        var reqId = 1u;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RemoteViewLogClient.ReadFramesPipelinedAsync(
            server, Channel, () => reqId++, FileHandle, RemoteViewLogClient.FrameRange(0, 100), "GMP4", 8,
            TimeSpan.FromSeconds(5),
            (frame, _) =>
            {
                if (frame.Index == 2)
                {
                    server.Stall = true; // the server stops answering
                    cts.Cancel();
                }

                return ValueTask.CompletedTask;
            },
            "test", 5552, cts.Token, drainTimeout: TimeSpan.FromMilliseconds(100)));
    }

    [Fact]
    public async Task ReadFrames_CancelledBeforeStart_SendsNothing()
    {
        var server = new FakeVlsvrStream(BuildFrames(10, keyInterval: 5));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var reqId = 1u;

        var delivered = await RemoteViewLogClient.ReadFramesPipelinedAsync(
            server, Channel, () => reqId++, FileHandle, RemoteViewLogClient.FrameRange(0, 10), "GMP4", 4,
            TimeSpan.FromSeconds(5), (_, _) => ValueTask.CompletedTask, "test", 5552, cts.Token);

        Assert.Equal(0, delivered);
        Assert.Equal(0, server.RequestsReceived);
    }

    [Fact]
    public void ProgressiveAviWriter_ProducesSameFileAsAviMuxer_AndMarksKeyFrames()
    {
        Directory.CreateDirectory(_tempDir);
        var bih = Bih();
        var frames = BuildFrames(12, keyInterval: 5);
        var muxed = Path.Combine(_tempDir, "muxed.avi");
        var progressive = Path.Combine(_tempDir, "progressive.avi");

        AviMuxer.WriteAvi(
            muxed,
            bih,
            frames.Select((f, i) => new RemoteVideoFrame(f, i % 5 == 0, default)).ToList(),
            25.0);

        using (var writer = ProgressiveAviWriter.Create(progressive, bih, 10.0))
        {
            for (var i = 0; i < frames.Length; i++)
            {
                writer.WriteFrame(frames[i], i % 5 == 0);
            }

            Assert.Equal(12, writer.FrameCount);
            Assert.Equal(3, writer.KeyFrameCount);
            writer.Complete(25.0);
        }

        Assert.Equal(File.ReadAllBytes(muxed), File.ReadAllBytes(progressive));
        Assert.True(AviHeaderValidator.IsValidAviFile(progressive));
        var inspection = AviRepairService.InspectAvi(progressive);
        Assert.True(inspection.IsHealthy);
        Assert.Equal(12 / 25.0, inspection.Duration!.Value.TotalSeconds, 2);
        Assert.Equal(new[] { true, false, false, false, false, true, false, false, false, false, true, false }, ReadIdx1KeyFlags(progressive));
        Assert.False(File.Exists(progressive + ".part"));
    }

    [Fact]
    public void ProgressiveAviWriter_DisposeWithoutComplete_LeavesNoFiles()
    {
        Directory.CreateDirectory(_tempDir);
        var path = Path.Combine(_tempDir, "aborted.avi");

        using (var writer = ProgressiveAviWriter.Create(path, Bih(), 25.0))
        {
            writer.WriteFrame(KeyFrame(0), true);
        }

        Assert.False(File.Exists(path));
        Assert.False(File.Exists(path + ".part"));
    }

    private static byte[] Bih()
    {
        var bih = new byte[40];
        BinaryPrimitives.WriteUInt32LittleEndian(bih.AsSpan(0, 4), 40);
        BinaryPrimitives.WriteInt32LittleEndian(bih.AsSpan(4, 4), 704);
        BinaryPrimitives.WriteInt32LittleEndian(bih.AsSpan(8, 4), 576);
        BinaryPrimitives.WriteUInt16LittleEndian(bih.AsSpan(12, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bih.AsSpan(14, 2), 24);
        bih[16] = (byte)'G'; bih[17] = (byte)'M'; bih[18] = (byte)'P'; bih[19] = (byte)'4';
        return bih;
    }

    private static bool[] ReadIdx1KeyFlags(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var pos = 12;
        while (pos + 8 <= bytes.Length)
        {
            var id = System.Text.Encoding.ASCII.GetString(bytes, pos, 4);
            var size = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(pos + 4, 4));
            if (id == "idx1")
            {
                return Enumerable.Range(0, size / 16)
                    .Select(i => (BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(pos + 8 + i * 16 + 4, 4)) & 0x10) != 0)
                    .ToArray();
            }

            pos += 8 + size + (size & 1);
        }

        return [];
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    /// <summary>
    /// In-memory VLSvr stand-in: answers each 0x00/0x02 read-frame request written to it with a frame response
    /// (or a short end-of-file response past the last frame) and tracks how many requests are outstanding.
    /// </summary>
    private sealed class FakeVlsvrStream : Stream
    {
        private readonly byte[][] _frames;
        private readonly List<byte> _inbound = new();
        private readonly List<long> _responseEnds = new();
        private byte[] _outbound = [];
        private long _outboundBase;
        private long _readPos;

        public FakeVlsvrStream(byte[][] frames) => _frames = frames;

        public int RequestsReceived { get; private set; }

        public int MaxOutstanding { get; private set; }

        public int MinOutstandingAfterRefill { get; private set; } = int.MaxValue;

        public List<uint> RequestedFrameIndices { get; } = new();

        public List<byte[]> RawRequests { get; } = new();

        public long UnreadBytes => _outboundBase + _outbound.Length - _readPos;

        /// <summary>When set, reads wait until cancelled (a server that stopped answering).</summary>
        public bool Stall { get; set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var available = (int)Math.Min(count, UnreadBytes);
            if (available <= 0)
            {
                return 0; // simulated connection close: the client read past what the server sent
            }

            Array.Copy(_outbound, (int)(_readPos - _outboundBase), buffer, offset, available);
            _readPos += available;
            return available;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Stall)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            var tmp = new byte[buffer.Length];
            var n = Read(tmp, 0, tmp.Length);
            tmp.AsSpan(0, n).CopyTo(buffer.Span);
            return n;
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            var outstandingBefore = Outstanding();
            if (RequestsReceived > 0)
            {
                MinOutstandingAfterRefill = Math.Min(MinOutstandingAfterRefill, outstandingBefore);
            }

            _inbound.AddRange(buffer.AsSpan(offset, count).ToArray());
            while (_inbound.Count >= 5)
            {
                var len = (int)BinaryPrimitives.ReadUInt32LittleEndian(_inbound.GetRange(1, 4).ToArray());
                if (_inbound.Count < 5 + len)
                {
                    break;
                }

                var request = _inbound.GetRange(0, 5 + len).ToArray();
                _inbound.RemoveRange(0, 5 + len);
                Handle(request);
            }

            MaxOutstanding = Math.Max(MaxOutstanding, Outstanding());
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Write(buffer.ToArray(), 0, buffer.Length);
            return ValueTask.CompletedTask;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        private int Outstanding() => _responseEnds.Count(end => end > _readPos);

        private void Handle(byte[] request)
        {
            if (request.Length != 85 || request[6] != 0x00 || request[7] != 0x02)
            {
                return;
            }

            RawRequests.Add(request);
            RequestsReceived++;
            var reqId = BinaryPrimitives.ReadUInt32LittleEndian(request.AsSpan(17, 4));
            var frameIndex = BinaryPrimitives.ReadUInt32LittleEndian(request.AsSpan(73, 4));
            RequestedFrameIndices.Add(frameIndex);

            byte[] response;
            if (frameIndex < _frames.Length)
            {
                var data = _frames[frameIndex];
                response = new byte[93 + data.Length];
                BinaryPrimitives.WriteUInt32LittleEndian(response.AsSpan(73, 4), (uint)data.Length);
                data.CopyTo(response, 93);
            }
            else
            {
                response = new byte[85]; // end of file: header only, no frame data
            }

            response[0] = 0x00;
            BinaryPrimitives.WriteUInt32LittleEndian(response.AsSpan(1, 4), (uint)(response.Length - 5));
            response[5] = 0x50;
            response[6] = 0x00;
            response[7] = 0x02;
            BinaryPrimitives.WriteUInt32LittleEndian(response.AsSpan(17, 4), reqId);
            Append(response);
        }

        private void Append(byte[] response)
        {
            // Compact already-read bytes, then append.
            var unread = _outbound.AsSpan((int)(_readPos - _outboundBase)).ToArray();
            _outboundBase = _readPos;
            _outbound = unread.Concat(response).ToArray();
            _responseEnds.Add(_outboundBase + _outbound.Length);
        }
    }
}
