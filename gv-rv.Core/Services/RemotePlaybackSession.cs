using System.Threading.Channels;

namespace GvRv.Core.Services;

public enum PlaybackState
{
    Opening,
    Buffering,
    Playing,
    Paused,
    Ended,
    Failed,
}

public sealed record RemotePlaybackOptions
{
    public double InitialSpeed { get; init; } = 1.0;

    public bool StartPaused { get; init; }

    /// <summary>From this speed on only key frames are read and shown (about one frame per key frame interval).</summary>
    public double KeyFramesOnlyFromSpeed { get; init; } = 4.0;

    /// <summary>Capacity of the compressed frame buffer (frames read ahead of decoding).</summary>
    public int MaxBufferedFrames { get; init; } = 250;

    /// <summary>Wall-clock seconds of playback that must be buffered before playback starts or resumes.</summary>
    public double PrebufferSeconds { get; init; } = 1.0;

    /// <summary>Number of decoded frame buffers (one is shown, the rest are decoded ahead).</summary>
    public int DecodedFrameSlots { get; init; } = 4;

    /// <summary>Key frame interval known in advance, e.g. <see cref="RemotePlaybackSession.KeyFrameInterval"/> of the previous segment.</summary>
    public int? KeyIntervalHint { get; init; }

    /// <summary>See <see cref="KeyFrameMap"/>: distance back to a known key frame still read when the interval is unknown.</summary>
    public int FallbackScanFrames { get; init; } = 300;

    /// <summary>Consecutive read failures without new frames before the session fails.</summary>
    public int MaxReadRetries { get; init; } = 3;

    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromMilliseconds(200);

    /// <summary>Wall-clock delay of the next frame after which playback pauses for buffering.</summary>
    public TimeSpan StallTolerance { get; init; } = TimeSpan.FromMilliseconds(250);
}

/// <summary>A decoded frame returned by <see cref="RemotePlaybackSession.Tick"/>.</summary>
public sealed class PlaybackFrame
{
    internal PlaybackFrame(uint index, TimeSpan mediaTime, bool isKeyFrame, byte[] pixels, int width, int height, int stride)
    {
        Index = index;
        MediaTime = mediaTime;
        IsKeyFrame = isKeyFrame;
        Pixels = pixels;
        Width = width;
        Height = height;
        Stride = stride;
    }

    public uint Index { get; }

    /// <summary>Time from the start of the segment.</summary>
    public TimeSpan MediaTime { get; }

    public bool IsKeyFrame { get; }

    /// <summary>Top-down BGR24 pixels. The buffer is reused: copy it before the next <see cref="RemotePlaybackSession.Tick"/>.</summary>
    public byte[] Pixels { get; }

    public int Width { get; }

    public int Height { get; }

    public int Stride { get; }
}

/// <summary>
/// Plays one remote segment while it downloads: frames are read ahead into a bounded buffer, decoded ahead into a few
/// frame buffers and handed out by <see cref="Tick"/>, which the UI calls on every render tick.
/// <list type="bullet">
/// <item>Speeds below <see cref="RemotePlaybackOptions.KeyFramesOnlyFromSpeed"/> read and decode every frame;
/// from that speed on only key frames are read and shown.</item>
/// <item>Seeking starts at the key frame at or before the target (known, or predicted from the key frame interval);
/// without an interval reading starts <see cref="RemotePlaybackOptions.FallbackScanFrames"/> before the target and
/// frames are held back until the target so playback starts at the last key frame before it.</item>
/// <item>After opening or seeking the first decoded frame is shown at once as a still; the clock starts after buffering.</item>
/// <item>The first frame after a start, a seek or a key-frames-only jump is decoded twice and only the second output
/// is shown: the first output of a decoder after a discontinuity differs from a continuous decode.</item>
/// <item>When the next frame is late playback switches to <see cref="PlaybackState.Buffering"/> and resumes once
/// <see cref="RemotePlaybackOptions.PrebufferSeconds"/> of playback are buffered.</item>
/// </list>
/// </summary>
public sealed class RemotePlaybackSession : IAsyncDisposable
{
    private const int MaxConsecutiveDecodeFailures = 50;

    private readonly object _sync = new();
    private readonly IRemoteFrameSource _source;
    private readonly RemotePlaybackOptions _options;
    private readonly Func<byte[], IVideoFrameDecoder?> _decoderFactory;
    private readonly TimeProvider _time;
    private readonly PlaybackClock _clock;
    private readonly SemaphoreSlim _controlGate = new(1, 1);
    private readonly Queue<FrameSlot> _ready = new();
    private readonly Stack<FrameSlot> _free = new();

    private IVideoFrameDecoder? _decoder;
    private KeyFrameMap? _map;
    private FrameSlot[] _slots = Array.Empty<FrameSlot>();
    private FrameSlot? _presented;
    private SemaphoreSlim _freeSlots = new(0);
    private Channel<BufferedFrame>? _channel;
    private CancellationTokenSource? _runCts;
    private Task _readerTask = Task.CompletedTask;
    private Task _decoderTask = Task.CompletedTask;
    private int _generation;
    private double _fps = 15.0;
    private IReadOnlyList<TimeSpan>? _frameTimes;
    private uint _frameCount;
    private long _lastEnqueuedIndex = -1;
    private TimeSpan _lastPresentedTime;
    private bool _opened;
    private bool _paused;
    private bool _buffering = true;
    private bool _restarting;

    // After a seek in all-frames mode: frames from the key frame up to this index are shown as fast as they are
    // decoded (the clock waits at the target), then playback continues from the target.
    private uint? _catchUpTarget;
    private bool _readerCompleted;
    private bool _decodeCompleted;
    private bool _ended;
    private bool _keyOnly;
    private bool _requestedKeyOnly;
    private bool _presentedStale = true;
    private bool _disposed;
    private Exception? _error;

    public RemotePlaybackSession(
        IRemoteFrameSource source,
        RemotePlaybackOptions? options = null,
        Func<byte[], IVideoFrameDecoder?>? decoderFactory = null,
        TimeProvider? timeProvider = null)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _options = options ?? new RemotePlaybackOptions();
        _decoderFactory = decoderFactory ?? DefaultDecoderFactory;
        _time = timeProvider ?? TimeProvider.System;
        _clock = new PlaybackClock(_time.TimestampFrequency);
        ValidateSpeed(_options.InitialSpeed);
        _clock.SetSpeed(_options.InitialSpeed, _time.GetTimestamp());
    }

    public PlaybackState State
    {
        get
        {
            lock (_sync)
            {
                if (_error is not null)
                {
                    return PlaybackState.Failed;
                }

                if (!_opened)
                {
                    return PlaybackState.Opening;
                }

                if (_ended)
                {
                    return PlaybackState.Ended;
                }

                if (_buffering)
                {
                    return PlaybackState.Buffering;
                }

                return _paused ? PlaybackState.Paused : PlaybackState.Playing;
            }
        }
    }

    public Exception? Error
    {
        get { lock (_sync) { return _error; } }
    }

    public TimeSpan Duration
    {
        get { lock (_sync) { return _opened ? FrameTime(_frameCount) : TimeSpan.Zero; } }
    }

    /// <summary>Current playback position (media clock), from the start of the segment.</summary>
    public TimeSpan Position
    {
        get
        {
            var ts = _time.GetTimestamp();
            lock (_sync)
            {
                var time = _clock.GetTime(ts);
                if (time < TimeSpan.Zero)
                {
                    return TimeSpan.Zero;
                }

                var duration = _opened ? FrameTime(_frameCount) : TimeSpan.Zero;
                return time > duration ? duration : time;
            }
        }
    }

    public double Speed
    {
        get { lock (_sync) { return _clock.Speed; } }
    }

    public bool IsKeyFramesOnly
    {
        get { lock (_sync) { return _keyOnly; } }
    }

    public double Fps
    {
        get { lock (_sync) { return _fps; } }
    }

    public uint FrameCount
    {
        get { lock (_sync) { return _frameCount; } }
    }

    /// <summary>Key frame interval measured in this segment; pass it as <see cref="RemotePlaybackOptions.KeyIntervalHint"/> to the next one.</summary>
    public int? KeyFrameInterval
    {
        get { lock (_sync) { return _map is { IsIntervalConfirmed: true } map ? map.Interval : null; } }
    }

    public int Width => _decoder?.Width ?? 0;

    public int Height => _decoder?.Height ?? 0;

    /// <summary>True once <see cref="OpenAsync"/> has completed.</summary>
    public bool IsOpen
    {
        get { lock (_sync) { return _opened; } }
    }

    /// <summary>True when every frame of the segment has been read (the connection is no longer needed for it).</summary>
    public bool IsFullyRead
    {
        get { lock (_sync) { return _opened && _readerCompleted && _error is null && !_restarting; } }
    }

    internal int ReadyFrameCount
    {
        get { lock (_sync) { return _ready.Count; } }
    }

    internal long LastEnqueuedIndex
    {
        get { lock (_sync) { return _lastEnqueuedIndex; } }
    }

    internal bool ReaderCompleted
    {
        get { lock (_sync) { return _readerCompleted; } }
    }

    internal bool DecodeCompleted
    {
        get { lock (_sync) { return _decodeCompleted; } }
    }

    /// <summary>
    /// Opens the segment, creates the decoder and starts reading at <paramref name="startPosition"/>
    /// (from the key frame at or before it; frame 0 when omitted).
    /// </summary>
    public async Task OpenAsync(TimeSpan? startPosition = null, CancellationToken cancellationToken = default)
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_opened)
            {
                throw new InvalidOperationException("The session is already open.");
            }
        }

        var info = await _source.OpenAsync(cancellationToken).ConfigureAwait(false);
        if (info.FrameCount == 0)
        {
            throw new InvalidDataException("The remote segment has no video frames.");
        }

        var decoder = _decoderFactory(info.BitmapInfoHeader);
        if (decoder is null)
        {
            var fourCc = RemoteViewLogClient.GetFourCc(info.BitmapInfoHeader);
            AppLog.Warn("session", $"No video decoder for '{fourCc}'");
            throw new NotSupportedException($"No video decoder for '{fourCc}'.");
        }

        AppLog.Info("session", $"Opened: {info.FrameCount} frames, {info.Fps:F1} fps, decoder {decoder.Width}x{decoder.Height}, start at {startPosition?.TotalSeconds ?? 0:F1} s");

        bool disposedMeanwhile;
        lock (_sync)
        {
            disposedMeanwhile = _disposed;
            if (!disposedMeanwhile)
            {
                _decoder = decoder;
                _fps = double.IsFinite(info.Fps) && info.Fps > 0.1 ? info.Fps : 15.0;
                _frameCount = info.FrameCount;
                _frameTimes = info.FrameTimes is { } times && times.Count == info.FrameCount ? times : null;
                _map = new KeyFrameMap(info.FrameCount, _options.KeyIntervalHint, _options.FallbackScanFrames);
                _slots = new FrameSlot[Math.Max(2, _options.DecodedFrameSlots)];
                for (var i = 0; i < _slots.Length; i++)
                {
                    _slots[i] = new FrameSlot(new byte[decoder.OutputSize]);
                }

                _keyOnly = _clock.Speed >= _options.KeyFramesOnlyFromSpeed;
                _requestedKeyOnly = _keyOnly;
                _paused = _options.StartPaused;
                _opened = true;
            }
        }

        if (disposedMeanwhile)
        {
            // DisposeAsync ran while the segment was opening: release what was opened after it.
            decoder.Dispose();
            await _source.DisposeAsync().ConfigureAwait(false);
            throw new ObjectDisposedException(nameof(RemotePlaybackSession));
        }

        uint target;
        lock (_sync)
        {
            target = startPosition is { } position && position > TimeSpan.Zero ? IndexAt(position) : 0u;
        }

        await RestartAsync(map => SelectSeekStart(map, target), FrameTimeUnlocked(target), keyOnly: null, catchUpTarget: target).ConfigureAwait(false);
    }

    public void Play()
    {
        var ts = _time.GetTimestamp();
        lock (_sync)
        {
            _paused = false;
            if (_opened && !_buffering && !_ended && _error is null)
            {
                _clock.Start(ts);
            }
        }
    }

    public void Pause()
    {
        var ts = _time.GetTimestamp();
        lock (_sync)
        {
            _paused = true;
            _clock.Stop(ts);
        }
    }

    /// <summary>Changes the speed; crossing <see cref="RemotePlaybackOptions.KeyFramesOnlyFromSpeed"/> restarts reading at the current position.</summary>
    public Task SetSpeedAsync(double speed)
    {
        ValidateSpeed(speed);
        var ts = _time.GetTimestamp();
        uint current;
        bool keyOnly;
        lock (_sync)
        {
            _clock.SetSpeed(speed, ts);
            keyOnly = speed >= _options.KeyFramesOnlyFromSpeed;
            // Compared with the requested mode, not the running one: a queued restart may not have switched it yet.
            if (!_opened || _disposed || keyOnly == _requestedKeyOnly)
            {
                return Task.CompletedTask;
            }

            _requestedKeyOnly = keyOnly;
            // After a seek the shown frame is the old one until Tick shows a new one; the clock already holds the target.
            current = _catchUpTarget
                ?? (!_presentedStale && _presented is not null ? _presented.Index : IndexAt(_clock.GetTime(ts)));
        }

        var clockTime = FrameTimeUnlocked(current);
        return keyOnly
            ? RestartAsync(map => (map.FindKeyAfter(current) ?? Math.Min(current + 1, map.FrameCount - 1), null), clockTime, keyOnly: true)
            : RestartAsync(map => SelectSeekStart(map, current), clockTime, keyOnly: false, catchUpTarget: current);
    }

    /// <summary>Moves playback to <paramref name="position"/>; it continues from the key frame at or before it.</summary>
    public Task SeekAsync(TimeSpan position)
    {
        uint target;
        lock (_sync)
        {
            if (!_opened)
            {
                throw new InvalidOperationException("The session is not open.");
            }

            if (_disposed)
            {
                return Task.CompletedTask;
            }

            target = IndexAt(position);
        }

        AppLog.Info("session", $"Seek to {position.TotalSeconds:F1} s (frame {target})");

        return RestartAsync(map => SelectSeekStart(map, target), FrameTimeUnlocked(target), keyOnly: null, catchUpTarget: target);
    }

    /// <summary>
    /// Advances playback to the current time. Returns the frame to show when it changed since the previous call,
    /// otherwise null. Call it from the UI on every render tick.
    /// </summary>
    public PlaybackFrame? Tick()
    {
        var ts = _time.GetTimestamp();
        lock (_sync)
        {
            if (!_opened || _disposed || _restarting)
            {
                return null;
            }

            if (_catchUpTarget is uint catchUp)
            {
                // Frames before the seek target: show the newest decoded one at once, without the clock.
                FrameSlot? latest = null;
                while (_ready.Count > 0 && _ready.Peek().Index < catchUp)
                {
                    if (latest is not null)
                    {
                        ReturnSlot(latest);
                    }

                    latest = _ready.Dequeue();
                }

                var reached = _ready.Count > 0 || (_readerCompleted && _decodeCompleted) || _error is not null;
                var shown = latest is not null ? Present(latest) : null;
                if (reached)
                {
                    // The target frame is shown next as the first frame after the seek; the clock starts from it.
                    _catchUpTarget = null;
                    _presentedStale = true;
                }

                if (shown is not null || !reached)
                {
                    return shown;
                }
            }

            FrameSlot? chosen = null;
            if (_buffering)
            {
                if (_ready.Count == 0 && _readerCompleted && _decodeCompleted)
                {
                    _buffering = false;
                    _ended = true;
                }
                else if (_ready.Count > 0 && IsPrebuffered())
                {
                    _buffering = false;
                    var next = _ready.Peek().MediaTime;
                    if (_presentedStale || _clock.GetTime(ts) > next)
                    {
                        _clock.Set(next, ts);
                    }
                }
                else if (_ready.Count > 0 && _presentedStale)
                {
                    // First frame after opening or seeking: show it as a still while buffering continues.
                    chosen = _ready.Dequeue();
                    _clock.Set(chosen.MediaTime, ts);
                }
            }

            if (!_buffering && !_paused && !_ended && _error is null)
            {
                _clock.Start(ts);
            }

            var now = _clock.GetTime(ts);
            while (_ready.Count > 0 && _ready.Peek().MediaTime <= now)
            {
                if (chosen is not null)
                {
                    ReturnSlot(chosen); // late frame: skipped
                }

                chosen = _ready.Dequeue();
            }

            var frame = chosen is not null ? Present(chosen) : null;

            if (!_buffering && !_ended && _clock.IsRunning && _ready.Count == 0)
            {
                var step = FrameStep();
                if (_readerCompleted && _decodeCompleted)
                {
                    if (now >= _lastPresentedTime + step)
                    {
                        _ended = true;
                        _clock.Stop(ts);
                    }
                }
                else if (now > _lastPresentedTime + step + _options.StallTolerance * _clock.Speed)
                {
                    _buffering = true;
                    _clock.Stop(ts);
                }
            }

            return frame;
        }
    }

    /// <summary>Makes <paramref name="slot"/> the shown frame (under the lock).</summary>
    private PlaybackFrame Present(FrameSlot slot)
    {
        if (_presented is not null)
        {
            ReturnSlot(_presented);
        }

        _presented = slot;
        _presentedStale = false;
        _lastPresentedTime = slot.MediaTime;
        return new PlaybackFrame(
            slot.Index,
            slot.MediaTime,
            slot.IsKeyFrame,
            slot.Pixels,
            _decoder!.Width,
            _decoder.Height,
            _decoder.OutputStride);
    }

    public async ValueTask DisposeAsync()
    {
        CancellationTokenSource? cts;
        Task reader;
        Task decoder;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _generation++;
            cts = _runCts;
            _runCts = null;
            reader = _readerTask;
            decoder = _decoderTask;
        }

        cts?.Cancel();
        await WhenAllQuietly(reader, decoder).ConfigureAwait(false);
        cts?.Dispose();

        // A restart in progress finishes before the decoder goes away.
        await _controlGate.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (_sync)
            {
                cts = _runCts;
                _runCts = null;
                reader = _readerTask;
                decoder = _decoderTask;
            }

            cts?.Cancel();
            await WhenAllQuietly(reader, decoder).ConfigureAwait(false);
            cts?.Dispose();
            _decoder?.Dispose();
        }
        finally
        {
            _controlGate.Release();
        }

        await _source.DisposeAsync().ConfigureAwait(false);
    }

    private static IVideoFrameDecoder? DefaultDecoderFactory(byte[] bitmapInfoHeader) => VfwFrameDecoder.TryCreate(bitmapInfoHeader);

    private static void ValidateSpeed(double speed)
    {
        if (!double.IsFinite(speed) || speed < 0.1 || speed > 16.0)
        {
            throw new ArgumentOutOfRangeException(nameof(speed), speed, "Speed must be between 0.1 and 16.");
        }
    }

    /// <summary>
    /// Start of reading for playback at <paramref name="target"/>, and the target itself when reading starts at a frame
    /// that is not a known or predicted key frame (frames are then held back until the target).
    /// </summary>
    private static (uint Start, uint? ScanTarget) SelectSeekStart(KeyFrameMap map, uint target)
    {
        var start = map.FindKeyAtOrBefore(target);
        var isKeyStart = map.Interval is not null || map.IsKnownKey(start);
        return (start, isKeyStart || start == target ? null : target);
    }

    private static async Task WhenAllQuietly(Task first, Task second)
    {
        try
        {
            await Task.WhenAll(first, second).ConfigureAwait(false);
        }
        catch
        {
            // Loop failures are reported through Error.
        }
    }

    private TimeSpan FrameTime(uint index)
    {
        if (_frameTimes is { Count: > 0 } times)
        {
            // Past the last frame (the duration): one frame step after it.
            return index < times.Count
                ? times[(int)index]
                : times[^1] + TimeSpan.FromTicks((long)Math.Round((index - times.Count + 1) * (double)TimeSpan.TicksPerSecond / _fps));
        }

        return TimeSpan.FromTicks((long)Math.Round(index * (double)TimeSpan.TicksPerSecond / _fps));
    }

    private TimeSpan FrameTimeUnlocked(uint index)
    {
        lock (_sync)
        {
            return FrameTime(index);
        }
    }

    private uint IndexAt(TimeSpan time)
    {
        if (_frameTimes is { Count: > 0 } times)
        {
            // Last frame at or before the time.
            int lo = 0, hi = times.Count - 1;
            while (lo < hi)
            {
                var mid = (lo + hi + 1) / 2;
                if (times[mid] <= time)
                {
                    lo = mid;
                }
                else
                {
                    hi = mid - 1;
                }
            }

            return (uint)lo;
        }

        var index = Math.Floor(Math.Max(0, time.TotalSeconds) * _fps + 1e-6);
        return (uint)Math.Min(_frameCount - 1, index);
    }

    /// <summary>Expected media time between shown frames.</summary>
    private TimeSpan FrameStep()
    {
        var frames = _keyOnly ? _map?.Interval ?? _options.FallbackScanFrames : 1;
        return TimeSpan.FromTicks((long)Math.Round(frames * (double)TimeSpan.TicksPerSecond / _fps));
    }

    private bool IsPrebuffered()
    {
        if (_readerCompleted)
        {
            return true;
        }

        if (_channel is not null && _channel.Reader.Count >= _options.MaxBufferedFrames)
        {
            return true;
        }

        var aheadFrames = _lastEnqueuedIndex - _ready.Peek().Index;
        return aheadFrames / _fps >= _options.PrebufferSeconds * _clock.Speed;
    }

    private void ReturnSlot(FrameSlot slot)
    {
        _free.Push(slot);
        _freeSlots.Release();
    }

    private void SetError(Exception error, int generation)
    {
        lock (_sync)
        {
            if (generation == _generation && _error is null)
            {
                _error = error;
                AppLog.Warn("session", $"Failed: {error.GetType().Name}: {error.Message}");
            }
        }
    }

    /// <summary>
    /// Stops reading and decoding, drops buffered frames and starts again at the frame chosen by
    /// <paramref name="selectStart"/> (called under the lock with the key frame map).
    /// </summary>
    private async Task RestartAsync(
        Func<KeyFrameMap, (uint Start, uint? ScanTarget)> selectStart,
        TimeSpan clockTime,
        bool? keyOnly,
        uint? catchUpTarget = null)
    {
        await _controlGate.WaitAsync().ConfigureAwait(false);
        try
        {
            CancellationTokenSource? oldCts;
            Task oldReader;
            Task oldDecoder;
            var ts = _time.GetTimestamp();
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                // A new generation makes the old loops drop whatever they still produce.
                _generation++;
                _restarting = true;
                _buffering = true;
                _ended = false;
                _readerCompleted = false;
                _decodeCompleted = false;
                _error = null;
                _presentedStale = true;
                _catchUpTarget = null;
                _clock.Stop(ts);
                _clock.Set(clockTime, ts);
                _ready.Clear();
                if (keyOnly is bool k)
                {
                    _keyOnly = k;
                }

                oldCts = _runCts;
                _runCts = null;
                oldReader = _readerTask;
                oldDecoder = _decoderTask;
            }

            oldCts?.Cancel();
            await WhenAllQuietly(oldReader, oldDecoder).ConfigureAwait(false);
            oldCts?.Dispose();

            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                // The shown frame stays out of the pool until the next Tick replaces it.
                _free.Clear();
                foreach (var slot in _slots)
                {
                    if (!ReferenceEquals(slot, _presented))
                    {
                        _free.Push(slot);
                    }
                }

                _freeSlots = new SemaphoreSlim(_free.Count);
                var channel = Channel.CreateBounded<BufferedFrame>(new BoundedChannelOptions(Math.Max(1, _options.MaxBufferedFrames))
                {
                    SingleReader = true,
                    SingleWriter = true,
                    FullMode = BoundedChannelFullMode.Wait,
                });
                _channel = channel;
                _lastEnqueuedIndex = -1;

                var generation = _generation;
                var (start, scanTarget) = selectStart(_map!);
                _catchUpTarget = !_keyOnly && catchUpTarget is uint goal && goal > start ? goal : null;
                var run = new ReadRun(this, generation, start, scanTarget, _keyOnly);
                var cts = new CancellationTokenSource();
                var ct = cts.Token;
                var freeSlots = _freeSlots;
                _runCts = cts;
                _readerTask = Task.Run(() => ReaderLoopAsync(run, channel.Writer, ct));
                _decoderTask = Task.Run(() => DecodeLoopAsync(generation, channel.Reader, freeSlots, ct));
                _restarting = false;
            }
        }
        finally
        {
            _controlGate.Release();
        }
    }

    private async Task ReaderLoopAsync(ReadRun run, ChannelWriter<BufferedFrame> writer, CancellationToken ct)
    {
        var failures = 0;
        try
        {
            while (true)
            {
                int delivered;
                try
                {
                    delivered = await _source.ReadFramesAsync(
                        run.Indices(),
                        (frame, token) => OnFrameAsync(run, writer, frame, token),
                        ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    bool progressed;
                    lock (_sync)
                    {
                        progressed = run.TakeProgress();
                        run.ResumeAfterLastReceived();
                    }

                    failures = progressed ? 1 : failures + 1;
                    if (failures > _options.MaxReadRetries)
                    {
                        SetError(ex, run.Generation);
                        return;
                    }

                    await Task.Delay(_options.RetryDelay, ct).ConfigureAwait(false);
                    continue;
                }

                bool more;
                lock (_sync)
                {
                    if (run.TakeProgress())
                    {
                        failures = 0;
                    }

                    // The index sequence can end while a misprediction is still in flight; read again if frames remain.
                    more = delivered > 0 && run.PrepareNextCall();
                }

                if (!more)
                {
                    BufferedFrame[]? rest;
                    lock (_sync)
                    {
                        rest = run.TakePending();
                    }

                    await EnqueueAsync(run, writer, rest, ct).ConfigureAwait(false);
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Restart or dispose.
        }
        catch (Exception ex)
        {
            SetError(ex, run.Generation);
        }
        finally
        {
            writer.TryComplete();
            lock (_sync)
            {
                if (run.Generation == _generation)
                {
                    _readerCompleted = true;
                }
            }
        }
    }

    private async ValueTask OnFrameAsync(ReadRun run, ChannelWriter<BufferedFrame> writer, RemoteSegmentFrame frame, CancellationToken ct)
    {
        BufferedFrame[]? items;
        lock (_sync)
        {
            items = run.Accept(frame);
        }

        await EnqueueAsync(run, writer, items, ct).ConfigureAwait(false);
    }

    private async ValueTask EnqueueAsync(ReadRun run, ChannelWriter<BufferedFrame> writer, BufferedFrame[]? items, CancellationToken ct)
    {
        if (items is null)
        {
            return;
        }

        foreach (var item in items)
        {
            await writer.WriteAsync(item, ct).ConfigureAwait(false);
            lock (_sync)
            {
                if (run.Generation == _generation)
                {
                    _lastEnqueuedIndex = item.Frame.Index;
                }
            }
        }
    }

    private async Task DecodeLoopAsync(int generation, ChannelReader<BufferedFrame> reader, SemaphoreSlim freeSlots, CancellationToken ct)
    {
        var decoder = _decoder!;
        var failures = 0;
        try
        {
            await foreach (var item in reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                await freeSlots.WaitAsync(ct).ConfigureAwait(false);
                FrameSlot slot;
                lock (_sync)
                {
                    if (generation != _generation)
                    {
                        return;
                    }

                    slot = _free.Pop();
                }

                var data = item.Frame.Data;
                if (item.Prime)
                {
                    decoder.TryDecode(data, slot.Pixels); // first output after a discontinuity is not shown
                }

                var ok = decoder.TryDecode(data, slot.Pixels);
                lock (_sync)
                {
                    if (generation != _generation)
                    {
                        return;
                    }

                    if (!ok)
                    {
                        _free.Push(slot);
                        freeSlots.Release();
                        if (++failures > MaxConsecutiveDecodeFailures)
                        {
                            throw new InvalidDataException($"{failures} consecutive video frames could not be decoded.");
                        }

                        continue;
                    }

                    failures = 0;
                    slot.Index = item.Frame.Index;
                    slot.MediaTime = FrameTime(item.Frame.Index);
                    slot.IsKeyFrame = item.Frame.IsKeyFrame;
                    _ready.Enqueue(slot);
                }
            }

            lock (_sync)
            {
                if (generation == _generation)
                {
                    _decodeCompleted = true;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Restart or dispose.
        }
        catch (Exception ex)
        {
            SetError(ex, generation);
        }
    }

    private readonly record struct BufferedFrame(RemoteSegmentFrame Frame, bool Prime);

    private sealed class FrameSlot
    {
        public FrameSlot(byte[] pixels)
        {
            Pixels = pixels;
        }

        public byte[] Pixels { get; }

        public uint Index { get; set; }

        public TimeSpan MediaTime { get; set; }

        public bool IsKeyFrame { get; set; }
    }

    /// <summary>
    /// Which frames one reading run requests and which of the received frames it keeps. All members are called
    /// under the session lock; the key frame map is shared with seeking.
    /// </summary>
    private sealed class ReadRun
    {
        private readonly RemotePlaybackSession _session;
        private readonly uint _start;
        private readonly List<BufferedFrame> _pending = new();
        private uint? _scanTarget;
        private uint _next;
        private bool _sparse;
        private uint? _firstSparse;
        private uint _sparseFrom;
        private uint _lastSparse;
        private bool _seenKey;
        private uint? _awaitIndex;
        private long _lastReceived = -1;
        private uint? _runKey;
        private bool _progress;

        public ReadRun(RemotePlaybackSession session, int generation, uint start, uint? scanTarget, bool keyOnly)
        {
            _session = session;
            Generation = generation;
            KeyOnly = keyOnly;
            _start = start;
            _scanTarget = scanTarget;
            StartFromBeginning();
        }

        public int Generation { get; }

        public bool KeyOnly { get; }

        private KeyFrameMap Map => _session._map!;

        private uint FrameCount => _session._frameCount;

        /// <summary>Lazy index sequence: sequential frames, or predicted key frames in key-frames-only mode.</summary>
        public IEnumerable<uint> Indices()
        {
            while (true)
            {
                uint? next;
                lock (_session._sync)
                {
                    next = NextIndex(consume: true);
                }

                if (next is null)
                {
                    yield break;
                }

                yield return next.Value;
            }
        }

        /// <summary>
        /// Decides which frames go to the decoder after <paramref name="frame"/> was received: none, this one, or the
        /// frames held back from the last key frame before the scan target.
        /// </summary>
        public BufferedFrame[]? Accept(RemoteSegmentFrame frame)
        {
            _progress = true;
            var index = frame.Index;
            if (_awaitIndex is uint awaited)
            {
                if (index != awaited)
                {
                    return null; // requested before a misprediction was detected
                }

                _awaitIndex = null;
            }

            var contiguous = _lastReceived >= 0 && index == _lastReceived + 1;
            _lastReceived = index;
            if (frame.IsKeyFrame)
            {
                Map.AddKey(index);
                if (contiguous && _runKey is uint previousKey)
                {
                    Map.LearnInterval(previousKey, index);
                }

                _runKey = index;
            }
            else if (!contiguous)
            {
                _runKey = null;
            }

            var item = KeyOnly ? AcceptKeyOnly(frame) : AcceptSequential(frame);
            if (_scanTarget is not uint target)
            {
                return item is { } single ? new[] { single } : null;
            }

            if (index < target)
            {
                // Before the target only the frames from the latest key frame are kept.
                if (item is { } candidate)
                {
                    if (frame.IsKeyFrame)
                    {
                        _pending.Clear();
                        _pending.Add(candidate with { Prime = true });
                    }
                    else if (_pending.Count > 0)
                    {
                        _pending.Add(candidate);
                    }
                }

                return null;
            }

            _scanTarget = null;
            if (_pending.Count == 0)
            {
                return item is { } first ? new[] { first } : null;
            }

            if (item is { } last)
            {
                _pending.Add(last);
            }

            return TakePending();
        }

        /// <summary>Frames held back for a scan target that was not reached (end of file).</summary>
        public BufferedFrame[]? TakePending()
        {
            if (_pending.Count == 0)
            {
                return null;
            }

            var frames = _pending.ToArray();
            _pending.Clear();
            return frames;
        }

        public bool TakeProgress()
        {
            var progress = _progress;
            _progress = false;
            return progress;
        }

        /// <summary>After a read failure: continue right after the last received frame.</summary>
        public void ResumeAfterLastReceived()
        {
            _awaitIndex = null;
            if (_lastReceived < 0)
            {
                StartFromBeginning();
                return;
            }

            var last = (uint)_lastReceived;
            if (_sparse)
            {
                _firstSparse = null;
                _lastSparse = last;
                _sparseFrom = last + 1;
            }
            else
            {
                _next = last + 1;
            }
        }

        /// <summary>Before another read call: nothing from the previous call is in flight any more.</summary>
        public bool PrepareNextCall()
        {
            _awaitIndex = null;
            return NextIndex(consume: false) is not null;
        }

        private void StartFromBeginning()
        {
            _next = _start;
            // A known or predicted key frame start in key-frames-only mode goes straight to sparse requests.
            _sparse = KeyOnly && _scanTarget is null && Map.Interval is not null;
            _firstSparse = _sparse ? _start : null;
            _sparseFrom = _start;
            _lastSparse = _start;
        }

        private BufferedFrame? AcceptSequential(RemoteSegmentFrame frame)
        {
            if (_seenKey)
            {
                return new BufferedFrame(frame, Prime: false);
            }

            if (!frame.IsKeyFrame)
            {
                return null; // cannot be decoded before the first key frame
            }

            _seenKey = true;
            return new BufferedFrame(frame, Prime: true);
        }

        private BufferedFrame? AcceptKeyOnly(RemoteSegmentFrame frame)
        {
            var index = frame.Index;
            if (!frame.IsKeyFrame)
            {
                if (_sparse && index >= _sparseFrom)
                {
                    // A predicted key frame is not one: forget the interval and scan sequentially from here.
                    Map.InvalidateInterval();
                    _sparse = false;
                    _firstSparse = null;
                    _next = index + 1;
                    _awaitIndex = _next < FrameCount ? _next : null;
                    _runKey = null;
                }

                return null;
            }

            if (!_sparse && Map.Interval is not null)
            {
                _sparse = true;
                _firstSparse = null;
                _sparseFrom = _next;
                _lastSparse = Math.Max(index, _next - 1);
            }

            _seenKey = true;
            return new BufferedFrame(frame, Prime: true);
        }

        private uint? NextIndex(bool consume)
        {
            if (!_sparse)
            {
                if (_next >= FrameCount)
                {
                    return null;
                }

                var index = _next;
                if (consume)
                {
                    _next++;
                }

                return index;
            }

            if (_firstSparse is uint first)
            {
                if (consume)
                {
                    _firstSparse = null;
                    _lastSparse = first;
                }

                return first;
            }

            var key = Map.FindKeyAfter(_lastSparse);
            if (key is uint k && consume)
            {
                _lastSparse = k;
            }

            return key;
        }
    }
}
