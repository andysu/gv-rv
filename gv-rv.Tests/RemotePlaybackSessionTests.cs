using System.Buffers.Binary;
using System.Diagnostics;
using GvRv.Core.Services;
using Xunit;

namespace GvRv.Tests;

public class RemotePlaybackSessionTests
{
    // Fake segment: 10 fps, frame i is a key frame when i % keyInterval == 0.
    private static RemotePlaybackOptions Options(int maxBuffered = 50, int? hint = null, double speed = 1.0) => new()
    {
        InitialSpeed = speed,
        PrebufferSeconds = 0.5,
        MaxBufferedFrames = maxBuffered,
        DecodedFrameSlots = 4,
        KeyIntervalHint = hint,
        FallbackScanFrames = 10,
        StallTolerance = TimeSpan.FromMilliseconds(100),
        RetryDelay = TimeSpan.FromMilliseconds(10),
    };

    [Fact]
    public async Task Open_PrimesFirstKeyFrame_AndShowsItAfterPrebuffer()
    {
        var source = new FakeFrameSource(frameCount: 100, keyInterval: 20);
        var decoder = new FakeDecoder();
        var time = new ManualTimeProvider();
        await using var session = new RemotePlaybackSession(source, Options(), _ => decoder, time);

        await session.OpenAsync();
        Assert.Equal(PlaybackState.Buffering, session.State);
        await WaitUntilAsync(() => session.LastEnqueuedIndex >= 5 && session.ReadyFrameCount >= 1, "prebuffer");

        var frame = session.Tick();

        Assert.NotNull(frame);
        Assert.Equal(0u, frame!.Index);
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(frame.Pixels));
        Assert.Equal(PlaybackState.Playing, session.State);
        Assert.Equal(TimeSpan.FromSeconds(10), session.Duration);
        Assert.Equal(new uint[] { 0, 0, 1 }, decoder.Calls.Take(3));
    }

    [Fact]
    public async Task OpenAtPosition_StartsFromKeyFrameBeforeIt()
    {
        var source = new FakeFrameSource(100, 20);
        var decoder = new FakeDecoder();
        await using var session = new RemotePlaybackSession(source, Options(hint: 20), _ => decoder, new ManualTimeProvider());

        await session.OpenAsync(TimeSpan.FromSeconds(4.5));
        await WaitUntilAsync(() => session.ReadyFrameCount >= 1, "first frame");

        Assert.Equal(40u, source.Calls[0][0]);
        Assert.InRange(session.Tick()!.Index, 40u, 44u); // on the way from the key frame to the target
        Assert.Equal(TimeSpan.FromSeconds(4.5), session.Position);
        Assert.Equal(45u, (await TickUntilAsync(session, f => f.Index >= 45)).Index);
    }

    [Fact]
    public async Task FrameTimes_FromSource_SetDurationSeekTargetAndFrameTime()
    {
        // Frames every 100 ms with a 1 s gap before frame 5 (irregular recording).
        var times = Enumerable.Range(0, 10).Select(i => TimeSpan.FromMilliseconds(i * 100 + (i >= 5 ? 1000 : 0))).ToList();
        var source = new FakeFrameSource(10, 5) { FrameTimes = times };
        await using var session = new RemotePlaybackSession(source, Options(hint: 5), _ => new FakeDecoder(), new ManualTimeProvider());

        await session.OpenAsync(TimeSpan.FromSeconds(1.45)); // inside the gap: frame 4 (0.4 s) is shown

        Assert.Equal(TimeSpan.FromSeconds(2.0), session.Duration); // last frame 1.9 s + one step at 10 fps
        var frame = await TickUntilAsync(session, f => f.Index >= 4);
        Assert.Equal(0u, source.Calls[0][0]); // read from the key frame before the target
        Assert.Equal(times[(int)frame.Index], frame.MediaTime);
    }

    [Fact]
    public async Task IsFullyRead_BecomesTrueWhenEveryFrameWasRead()
    {
        var source = new FakeFrameSource(10, 5);
        await using var session = new RemotePlaybackSession(source, Options(), _ => new FakeDecoder(), new ManualTimeProvider());
        Assert.False(session.IsOpen);

        await session.OpenAsync();
        Assert.True(session.IsOpen);
        await WaitUntilAsync(() => session.IsFullyRead, "all frames read");

        Assert.Equal(9, session.LastEnqueuedIndex);
    }

    [Fact]
    public async Task Clock_ShowsFramesAtTheirTime_AndFollowsSpeed()
    {
        var (session, _, time) = await OpenPlayingAsync(new FakeFrameSource(100, 20), Options());
        await using var sessionScope = session;

        for (var i = 1u; i <= 3; i++)
        {
            time.Advance(100);
            await WaitUntilAsync(() => session.ReadyFrameCount >= 1, $"frame {i}");
            Assert.Equal(i, session.Tick()?.Index);
        }

        await session.SetSpeedAsync(2.0);
        Assert.False(session.IsKeyFramesOnly);
        await WaitUntilAsync(() => session.ReadyFrameCount >= 2, "frames 4-5");
        time.Advance(100); // 0.2 s of media at 2x: frame 4 is skipped
        Assert.Equal(5u, session.Tick()?.Index);
        Assert.Equal(TimeSpan.FromSeconds(0.5), session.Position);
    }

    [Fact]
    public async Task Pause_FreezesPosition_AndPlayResumes()
    {
        var (session, _, time) = await OpenPlayingAsync(new FakeFrameSource(100, 20), Options());
        await using var sessionScope = session;

        time.Advance(100);
        await WaitUntilAsync(() => session.ReadyFrameCount >= 1, "frame 1");
        Assert.Equal(1u, session.Tick()?.Index);

        session.Pause();
        time.Advance(1000);
        Assert.Null(session.Tick());
        Assert.Equal(PlaybackState.Paused, session.State);
        Assert.Equal(TimeSpan.FromSeconds(0.1), session.Position);

        session.Play();
        time.Advance(100);
        await WaitUntilAsync(() => session.ReadyFrameCount >= 1, "frame 2");
        Assert.Equal(2u, session.Tick()?.Index);
        Assert.Equal(PlaybackState.Playing, session.State);
    }

    [Fact]
    public async Task Seek_WithKnownInterval_StartsAtPredictedKeyFrameBeforeTarget()
    {
        var source = new FakeFrameSource(100, 20);
        var (session, decoder, _) = await OpenPlayingAsync(source, Options(maxBuffered: 5, hint: 20));
        await using var sessionScope = session;

        await session.SeekAsync(TimeSpan.FromSeconds(4.5));
        Assert.Equal(PlaybackState.Buffering, session.State);
        await WaitUntilAsync(() => session.ReadyFrameCount >= 1, "frames after seek");

        var frame = session.Tick(); // on the way to the target, before buffering completes

        Assert.InRange(frame!.Index, 40u, 44u);
        Assert.Equal(TimeSpan.FromSeconds(4.5), session.Position);
        Assert.Equal(40u, source.Calls[^1][0]);
        Assert.True(ContainsPair(decoder.Calls, 40), "key frame after seek must be decoded twice");
    }

    [Fact]
    public async Task Seek_WithoutInterval_ScansFromBeforeTarget_AndStartsAtLastKeyFrameBeforeIt()
    {
        var source = new FakeFrameSource(100, 20);
        var (session, decoder, _) = await OpenPlayingAsync(source, Options(maxBuffered: 5));
        await using var sessionScope = session;

        await session.SeekAsync(TimeSpan.FromSeconds(4.5)); // frame 45; FallbackScanFrames = 10
        await WaitUntilAsync(() => session.ReadyFrameCount >= 1, "frames after seek");

        Assert.InRange(session.Tick()!.Index, 40u, 44u);
        Assert.Equal(TimeSpan.FromSeconds(4.5), session.Position);
        Assert.Equal(35u, source.Calls[^1][0]);
        Assert.DoesNotContain(decoder.Calls, i => i > 10 && i < 40);
        Assert.True(ContainsPair(decoder.Calls, 40), "key frame after seek must be decoded twice");
    }

    [Fact]
    public async Task Seek_ShowsFramesUpToTargetWithoutWaitingForTheClock_ThenPlaysFromTarget()
    {
        var source = new FakeFrameSource(100, 20);
        var (session, _, time) = await OpenPlayingAsync(source, Options(hint: 20));
        await using var sessionScope = session;

        await session.SeekAsync(TimeSpan.FromSeconds(5.8)); // frame 58, key frame 40
        var shown = new List<uint>();
        var target = await TickUntilAsync(session, f => f.Index >= 58, shown.Add); // the clock does not move

        Assert.Equal(58u, target.Index);
        Assert.True(shown.Count >= 2, $"expected intermediate frames, got [{string.Join(",", shown)}]");
        Assert.All(shown.Take(shown.Count - 1), i => Assert.InRange(i, 40u, 57u));
        Assert.Equal(shown.OrderBy(i => i), shown);
        Assert.Equal(TimeSpan.FromSeconds(5.8), session.Position);

        // Then normal playback from the target.
        await WaitUntilAsync(() => session.LastEnqueuedIndex >= 64 && session.ReadyFrameCount >= 1, "prebuffer after target");
        session.Tick();
        time.Advance(100);
        Assert.Equal(59u, (await TickUntilAsync(session, f => f.Index >= 59)).Index);
    }

    [Fact]
    public async Task Seek_WhilePaused_StillReachesTheTargetFrame()
    {
        var (session, _, _) = await OpenPlayingAsync(new FakeFrameSource(100, 20), Options(hint: 20));
        await using var sessionScope = session;
        session.Pause();

        await session.SeekAsync(TimeSpan.FromSeconds(3.3));

        Assert.Equal(33u, (await TickUntilAsync(session, f => f.Index >= 33)).Index);
        await WaitUntilAsync(() => { session.Tick(); return session.State == PlaybackState.Paused; }, "paused after seek");
        Assert.Equal(TimeSpan.FromSeconds(3.3), session.Position);
    }

    [Fact]
    public async Task SpeedChangeRightAfterSeek_StartsFromSeekTarget()
    {
        var source = new FakeFrameSource(100, 20);
        var (session, _, _) = await OpenPlayingAsync(source, Options(maxBuffered: 5, hint: 20));
        await using var sessionScope = session;

        await session.SeekAsync(TimeSpan.FromSeconds(4.5));
        await session.SetSpeedAsync(8.0); // no Tick in between: the shown frame is still frame 0
        await WaitUntilAsync(() => session.LastEnqueuedIndex >= 60, "key frames after the speed change");

        Assert.True(session.IsKeyFramesOnly);
        Assert.Equal(60u, source.Calls[^1][0]);
    }

    [Fact]
    public async Task RapidSpeedToggle_EndsInTheLastRequestedMode()
    {
        var (session, _, _) = await OpenPlayingAsync(new FakeFrameSource(100, 20), Options(hint: 20));
        await using var sessionScope = session;

        var toFast = session.SetSpeedAsync(8.0);
        var toNormal = session.SetSpeedAsync(1.0);
        await Task.WhenAll(toFast, toNormal);

        Assert.False(session.IsKeyFramesOnly);
        Assert.Equal(1.0, session.Speed);
    }

    [Fact]
    public async Task DisposeDuringOpen_ReleasesDecoderAndSource()
    {
        var openGate = new TaskCompletionSource();
        var source = new FakeFrameSource(100, 20) { OpenGate = openGate.Task };
        var decoder = new FakeDecoder();
        var session = new RemotePlaybackSession(source, Options(), _ => decoder, new ManualTimeProvider());

        var open = session.OpenAsync();
        await session.DisposeAsync();
        openGate.SetResult();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => open);
        Assert.True(decoder.Disposed);
        Assert.True(source.Disposed);
        Assert.Empty(source.Calls);
    }

    [Fact]
    public async Task KeyFramesOnly_RequestsAndDecodesOnlyPredictedKeyFrames()
    {
        var source = new FakeFrameSource(100, 20);
        var decoder = new FakeDecoder();
        var time = new ManualTimeProvider();
        await using var session = new RemotePlaybackSession(source, Options(hint: 20, speed: 8), _ => decoder, time);

        await session.OpenAsync();
        await WaitUntilAsync(() => session.ReaderCompleted && session.ReadyFrameCount >= 2, "key frames");

        Assert.True(session.IsKeyFramesOnly);
        Assert.Equal(new uint[] { 0, 20, 40, 60, 80 }, source.AllRequested);
        Assert.All(decoder.Calls, i => Assert.Equal(0u, i % 20));
        Assert.Equal(0u, session.Tick()?.Index);
        time.Advance(250); // 2 s of media at 8x
        Assert.Equal(20u, session.Tick()?.Index);
    }

    [Fact]
    public async Task KeyFramesOnly_WrongIntervalHint_FallsBackToScanAndLearnsInterval()
    {
        var source = new FakeFrameSource(100, 20);
        var decoder = new FakeDecoder();
        await using var session = new RemotePlaybackSession(source, Options(hint: 25, speed: 8), _ => decoder, new ManualTimeProvider());

        await session.OpenAsync();
        await WaitUntilAsync(() => session.DecodeCompleted, "all key frames decoded");

        Assert.Equal(new uint[] { 0, 25, 50, 75 }, source.Calls[0]);
        Assert.Equal(26u, source.Calls[1][0]);
        Assert.Equal(new uint[] { 0, 40, 60, 80 }, decoder.Calls.Distinct());
        Assert.Equal(20, session.KeyFrameInterval);
    }

    [Fact]
    public async Task LateFrames_SwitchToBuffering_AndResumeFromNextFrame()
    {
        var gate = new SemaphoreSlim(10);
        var source = new FakeFrameSource(100, 20) { Gate = gate };
        var (session, _, time) = await OpenPlayingAsync(source, Options());
        await using var sessionScope = session;

        for (var i = 1u; i <= 9; i++)
        {
            time.Advance(100);
            await WaitUntilAsync(() => session.ReadyFrameCount >= 1, $"frame {i}");
            Assert.Equal(i, session.Tick()?.Index);
        }

        time.Advance(100);
        Assert.Null(session.Tick());
        Assert.Equal(PlaybackState.Playing, session.State);
        time.Advance(150);
        Assert.Null(session.Tick());
        Assert.Equal(PlaybackState.Buffering, session.State);
        time.Advance(1000);
        Assert.Equal(TimeSpan.FromMilliseconds(1150), session.Position);

        gate.Release(20);
        await WaitUntilAsync(() => session.ReadyFrameCount >= 1 && session.LastEnqueuedIndex >= 15, "frames after the stall");
        Assert.Equal(10u, session.Tick()?.Index);
        Assert.Equal(PlaybackState.Playing, session.State);
        Assert.Equal(TimeSpan.FromSeconds(1), session.Position);
    }

    [Fact]
    public async Task LastFrame_EndsPlaybackAfterItsDuration()
    {
        var (session, _, time) = await OpenPlayingAsync(new FakeFrameSource(10, 5), Options());
        await using var sessionScope = session;

        for (var i = 1u; i <= 9; i++)
        {
            time.Advance(100);
            await WaitUntilAsync(() => session.ReadyFrameCount >= 1, $"frame {i}");
            Assert.Equal(i, session.Tick()?.Index);
        }

        await WaitUntilAsync(() => session.DecodeCompleted, "decode completion");
        Assert.Null(session.Tick());
        Assert.Equal(PlaybackState.Playing, session.State);
        time.Advance(100);
        session.Tick();
        Assert.Equal(PlaybackState.Ended, session.State);
    }

    [Fact]
    public async Task ReadFailure_ContinuesAfterLastReceivedFrame()
    {
        var source = new FakeFrameSource(100, 20) { FailOnceAt = 15 };
        await using var session = new RemotePlaybackSession(source, Options(), _ => new FakeDecoder(), new ManualTimeProvider());

        await session.OpenAsync();
        await WaitUntilAsync(() => source.Calls.Count >= 2 && session.LastEnqueuedIndex >= 20, "read after the failure");

        Assert.Equal(15u, source.Calls[1][0]);
        Assert.Null(session.Error);
        Assert.NotEqual(PlaybackState.Failed, session.State);
    }

    [Fact]
    public async Task RepeatedReadFailures_FailTheSession()
    {
        var source = new FakeFrameSource(100, 20) { FailAlways = true };
        await using var session = new RemotePlaybackSession(source, Options(), _ => new FakeDecoder(), new ManualTimeProvider());

        await session.OpenAsync();
        await WaitUntilAsync(() => session.State == PlaybackState.Failed, "failed state");

        Assert.IsType<IOException>(session.Error);
        Assert.Equal(4, source.Calls.Count); // first attempt + 3 retries
    }

    [Fact]
    public async Task Dispose_StopsReadingAndDisposesSource()
    {
        var source = new FakeFrameSource(100, 20);
        var session = new RemotePlaybackSession(source, Options(), _ => new FakeDecoder(), new ManualTimeProvider());
        await session.OpenAsync();
        await WaitUntilAsync(() => session.LastEnqueuedIndex >= 5, "reading");

        await session.DisposeAsync();

        Assert.True(source.Disposed);
        Assert.Null(session.Tick());
    }

    private static async Task<(RemotePlaybackSession Session, FakeDecoder Decoder, ManualTimeProvider Time)> OpenPlayingAsync(
        FakeFrameSource source,
        RemotePlaybackOptions options)
    {
        var decoder = new FakeDecoder();
        var time = new ManualTimeProvider();
        var session = new RemotePlaybackSession(source, options, _ => decoder, time);
        await session.OpenAsync();
        await WaitUntilAsync(() => session.LastEnqueuedIndex >= 5 && session.ReadyFrameCount >= 1, "prebuffer");
        Assert.Equal(0u, session.Tick()?.Index);
        return (session, decoder, time);
    }

    /// <summary>Calls Tick() like the render loop until a shown frame matches; time does not advance.</summary>
    private static async Task<PlaybackFrame> TickUntilAsync(
        RemotePlaybackSession session,
        Func<PlaybackFrame, bool> match,
        Action<uint>? onShown = null,
        int timeoutMs = 5000)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds <= timeoutMs)
        {
            if (session.Tick() is { } frame)
            {
                onShown?.Invoke(frame.Index);
                if (match(frame))
                {
                    return frame;
                }
            }

            await Task.Delay(2);
        }

        throw new TimeoutException("Timed out waiting for the frame.");
    }

    private static bool ContainsPair(IReadOnlyList<uint> calls, uint index)
    {
        for (var i = 0; i + 1 < calls.Count; i++)
        {
            if (calls[i] == index && calls[i + 1] == index)
            {
                return true;
            }
        }

        return false;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string what, int timeoutMs = 5000)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > timeoutMs)
            {
                throw new TimeoutException($"Timed out waiting for {what}.");
            }

            await Task.Delay(5);
        }
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        private long _milliseconds;

        public override long TimestampFrequency => 1000;

        public override long GetTimestamp() => Interlocked.Read(ref _milliseconds);

        public void Advance(int milliseconds) => Interlocked.Add(ref _milliseconds, milliseconds);
    }

    /// <summary>Decodes the frame index from the fake payload; a non-key frame without a previous key frame fails.</summary>
    private sealed class FakeDecoder : IVideoFrameDecoder
    {
        private readonly object _lock = new();
        private readonly List<uint> _calls = new();
        private bool _hasReference;

        public int Width => 2;

        public int Height => 1;

        public int OutputStride => 8;

        public int OutputSize => 8;

        public IReadOnlyList<uint> Calls
        {
            get { lock (_lock) { return _calls.ToList(); } }
        }

        public bool TryDecode(ReadOnlySpan<byte> compressedFrame, Span<byte> output)
        {
            var index = BinaryPrimitives.ReadUInt32LittleEndian(compressedFrame);
            var isKey = compressedFrame[4] == 1;
            lock (_lock)
            {
                _calls.Add(index);
            }

            if (!isKey && !_hasReference)
            {
                return false;
            }

            _hasReference = true;
            BinaryPrimitives.WriteUInt32LittleEndian(output, index);
            return true;
        }

        public bool Disposed { get; private set; }

        public void Dispose() => Disposed = true;
    }

    /// <summary>In-memory segment with a request window like the VLSvr reader: requests run ahead of delivered frames.</summary>
    private sealed class FakeFrameSource : IRemoteFrameSource
    {
        private readonly object _lock = new();
        private readonly List<List<uint>> _calls = new();
        private readonly uint _frameCount;
        private readonly uint _keyInterval;

        public FakeFrameSource(uint frameCount, uint keyInterval)
        {
            _frameCount = frameCount;
            _keyInterval = keyInterval;
        }

        public int Window { get; init; } = 4;

        public SemaphoreSlim? Gate { get; init; }

        public uint? FailOnceAt { get; set; }

        public bool FailAlways { get; init; }

        public Task? OpenGate { get; init; }

        public bool Disposed { get; private set; }

        public IReadOnlyList<TimeSpan>? FrameTimes { get; init; }

        public IReadOnlyList<IReadOnlyList<uint>> Calls
        {
            get { lock (_lock) { return _calls.Select(static c => (IReadOnlyList<uint>)c.ToList()).ToList(); } }
        }

        public IReadOnlyList<uint> AllRequested => Calls.SelectMany(static c => c).ToList();

        public async Task<RemoteFrameSourceInfo> OpenAsync(CancellationToken cancellationToken)
        {
            if (OpenGate is not null)
            {
                await OpenGate;
            }

            return new RemoteFrameSourceInfo(new byte[40], _frameCount, 10.0) { FrameTimes = FrameTimes };
        }

        public async Task<int> ReadFramesAsync(
            IEnumerable<uint> frameIndices,
            Func<RemoteSegmentFrame, CancellationToken, ValueTask> onFrame,
            CancellationToken cancellationToken)
        {
            var requested = new List<uint>();
            lock (_lock)
            {
                _calls.Add(requested);
            }

            var inFlight = new Queue<uint>();
            var delivered = 0;
            var ended = false;
            var eof = false;
            using var enumerator = frameIndices.GetEnumerator();
            while (true)
            {
                while (!ended && !eof && inFlight.Count < Window)
                {
                    if (!enumerator.MoveNext())
                    {
                        ended = true;
                        break;
                    }

                    lock (_lock)
                    {
                        requested.Add(enumerator.Current);
                    }

                    inFlight.Enqueue(enumerator.Current);
                }

                if (inFlight.Count == 0)
                {
                    return delivered;
                }

                var index = inFlight.Dequeue();
                if (Gate is not null)
                {
                    await Gate.WaitAsync(cancellationToken);
                }

                await Task.Yield();
                cancellationToken.ThrowIfCancellationRequested();
                if (FailAlways || FailOnceAt == index)
                {
                    FailOnceAt = null;
                    throw new IOException("Fake read failure.");
                }

                if (index >= _frameCount)
                {
                    eof = true;
                    continue;
                }

                var isKey = index % _keyInterval == 0;
                var payload = new byte[5];
                BinaryPrimitives.WriteUInt32LittleEndian(payload, index);
                payload[4] = isKey ? (byte)1 : (byte)0;
                await onFrame(new RemoteSegmentFrame(index, payload, isKey), cancellationToken);
                delivered++;
            }
        }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}

public class KeyFrameMapTests
{
    [Fact]
    public void WithoutInterval_UsesKnownKeyNearby_OrScansFromTarget()
    {
        var map = new KeyFrameMap(100, intervalHint: null, fallbackScanFrames: 10);

        Assert.Equal(0u, map.FindKeyAtOrBefore(5));
        Assert.Equal(35u, map.FindKeyAtOrBefore(45)); // scan start: 10 frames before the target
        Assert.Null(map.FindKeyAfter(5));
        Assert.True(map.IsKnownKey(0));
        Assert.False(map.IsKnownKey(40));

        map.AddKey(40);
        Assert.True(map.IsKnownKey(40));
        Assert.Equal(40u, map.FindKeyAtOrBefore(45));
        Assert.Equal(40u, map.FindKeyAfter(5));
    }

    [Fact]
    public void WithInterval_PredictsFromNearestKnownKey()
    {
        var map = new KeyFrameMap(100, intervalHint: 20);

        Assert.Equal(40u, map.FindKeyAtOrBefore(45));
        Assert.Equal(60u, map.FindKeyAfter(45));
        Assert.Null(map.FindKeyAfter(85));
        Assert.Equal(80u, map.FindKeyAtOrBefore(500)); // target clamped to the last frame
        Assert.False(map.IsIntervalConfirmed);

        // GOP not aligned to frame 0: predictions follow the latest known key frame.
        map.AddKey(23);
        Assert.Equal(43u, map.FindKeyAtOrBefore(50));
        Assert.Equal(63u, map.FindKeyAfter(50));
    }

    [Fact]
    public void LearnAndInvalidateInterval()
    {
        var map = new KeyFrameMap(300);
        Assert.Null(map.Interval);

        map.LearnInterval(135, 270);
        Assert.Equal(135, map.Interval);
        Assert.True(map.IsIntervalConfirmed);

        map.InvalidateInterval();
        Assert.Null(map.Interval);
        Assert.False(map.IsIntervalConfirmed);
    }
}

public class PlaybackClockTests
{
    [Fact]
    public void Clock_RunsAtSpeed_AndHoldsWhenStopped()
    {
        var clock = new PlaybackClock(1000);
        Assert.Equal(TimeSpan.Zero, clock.GetTime(500));

        clock.Start(0);
        Assert.Equal(TimeSpan.FromSeconds(0.5), clock.GetTime(500));

        clock.SetSpeed(2.0, 500);
        Assert.Equal(TimeSpan.FromSeconds(1.5), clock.GetTime(1000));

        clock.Stop(1000);
        Assert.Equal(TimeSpan.FromSeconds(1.5), clock.GetTime(5000));

        clock.Set(TimeSpan.FromSeconds(10), 5000);
        clock.Start(6000);
        Assert.Equal(TimeSpan.FromSeconds(12), clock.GetTime(7000));
    }
}
