using System.Diagnostics;
using System.Globalization;
using GvRv.Core.Models;
using GvRv.Core.Services;

namespace GvRv.Probe;

/// <summary>
/// Timing of playback while downloading (item 52.4) over port 5552, with the same session, decoder and
/// connection layout as gv-rv: time to the first frame, seeks, 8x, the next segment opened on demand and
/// prepared in advance, and, for comparison, the full download that playback waited for before item 52.4.
/// </summary>
internal static class Play5552
{
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan FullReadTimeout = TimeSpan.FromSeconds(120);

    public static async Task RunAsync(
        string host,
        int port,
        string username,
        string password,
        int cameraOneBased,
        DateOnly? date)
    {
        using var codecDialogSuppressor = CodecDialogSuppressor.StartOnDedicatedThread();

        var sw = Stopwatch.StartNew();
        var profile = await RemoteLatencyProbe.MeasureAsync(host, port);
        Console.WriteLine($"RTT: {(profile.MeasuredRttMs?.ToString(CultureInfo.InvariantCulture) ?? "n/a")} ms");

        using var indexClient = new RemoteViewLogClient(host, port, username, password, profile);
        await indexClient.ConnectAndLoginAsync();
        var camera = await indexClient.GetCameraInfoAsync(cameraOneBased)
            ?? throw new InvalidOperationException($"Camera {cameraOneBased} is not active.");
        var day = date ?? camera.AvailableDates.Max();
        var segments = (await indexClient.GetDaySegmentsAsync(camera, day)).OrderBy(static s => s.StartTime).ToList();

        // Skip the newest segment (it may still be recording); three consecutive segments from the middle of the day.
        var usable = segments.Take(Math.Max(0, segments.Count - 1)).ToList();
        if (usable.Count < 3)
        {
            Console.WriteLine($"Day {day:yyyy-MM-dd}: fewer than 3 complete segments.");
            return;
        }

        var first = Math.Min(usable.Count / 2, usable.Count - 3);
        var (segA, segB, segC) = (usable[first], usable[first + 1], usable[first + 2]);
        Console.WriteLine($"Camera '{camera.Name}', day {day:yyyy-MM-dd}: segments {segA.StartTime:HH:mm:ss}, {segB.StartTime:HH:mm:ss}, {segC.StartTime:HH:mm:ss}");
        Console.WriteLine();
        Console.WriteLine("| Step | Time, ms | Notes |");
        Console.WriteLine("|---|---|---|");

        // Two playback connections, as tile 0 in single view (slots 0 and 1); both connect on first use.
        using var connection1 = new RemoteViewLogClient(host, port, username, password, profile);
        using var connection2 = new RemoteViewLogClient(host, port, username, password, profile);

        int? keyInterval;

        // --- Segment A: first click (cold connection, includes connect and login) ---
        await using (var a = CreateSession(connection1, segA, keyIntervalHint: null))
        {
            sw.Restart();
            await a.OpenAsync();
            var openMs = sw.ElapsedMilliseconds;
            var firstFrame = await WaitFrameAsync(a, sw);
            Row("A: open (connect+login+open file)", openMs, $"{a.FrameCount} frames, {a.Fps:F1} fps, {a.Duration.TotalSeconds:F1} s");
            Row("A: first frame", firstFrame, "from the click");
            var playing = await WaitStateAsync(a, sw, PlaybackState.Playing);
            Row("A: playing (prebuffer 1 s)", playing, string.Empty);
            var run = await PlayForAsync(a, TimeSpan.FromSeconds(5));
            Row("A: 5 s at 1x", null, run.ToString());

            var middle = TimeSpan.FromTicks(a.Duration.Ticks / 2);
            await MeasureSeekAsync(a, sw, middle, "A: seek to middle");
            await MeasureSeekAsync(a, sw, TimeSpan.FromTicks(a.Duration.Ticks / 10), "A: seek back to 10%");

            sw.Restart();
            await a.SetSpeedAsync(8.0);
            var keyFrame = await WaitFrameAsync(a, sw, static f => f.IsKeyFrame);
            Row("A: 8x first key frame", keyFrame, a.IsKeyFramesOnly ? "key frames only" : "all frames");
            run = await PlayForAsync(a, TimeSpan.FromSeconds(5));
            Row("A: 5 s at 8x", null, run.ToString());
            await a.SetSpeedAsync(1.0);

            keyInterval = a.KeyFrameInterval;
            Row("A: key frame interval", null, keyInterval?.ToString(CultureInfo.InvariantCulture) ?? "not confirmed");
        }

        // --- Segment B: next segment opened on demand (warm connection, known key interval) ---
        await using var b = CreateSession(connection1, segB, keyInterval);
        sw.Restart();
        await b.OpenAsync();
        var bOpen = sw.ElapsedMilliseconds;
        var bFirst = await WaitFrameAsync(b, sw);
        var bPlaying = await WaitStateAsync(b, sw, PlaybackState.Playing);
        Row("B: open on demand", bOpen, "warm connection");
        Row("B: first frame", bFirst, string.Empty);
        Row("B: playing", bPlaying, string.Empty);

        // In gv-rv the next segment is prepared once the current one is fully read.
        sw.Restart();
        var fullyRead = await PlayUntilAsync(b, () => b.IsFullyRead, FullReadTimeout);
        Row("B: fully read while playing", fullyRead.Done ? sw.ElapsedMilliseconds : null,
            (fullyRead.Done ? string.Empty : $"not within {FullReadTimeout.TotalSeconds:F0} s; ") + fullyRead.Stats);

        // --- Segment C: prepared in advance on the second connection, then switched to ---
        await using (var c = CreateSession(connection2, segC, keyInterval, startPaused: true))
        {
            sw.Restart();
            await c.OpenAsync();
            Row("C: prepared open (paused, background)", sw.ElapsedMilliseconds, "includes connect+login of connection 2");
            await PlayForAsync(b, TimeSpan.FromSeconds(2)); // let the prepared session fill its buffer

            sw.Restart();
            c.Play();
            var cFirst = await WaitFrameAsync(c, sw);
            var cPlaying = await WaitStateAsync(c, sw, PlaybackState.Playing);
            Row("C: first frame after switch", cFirst, string.Empty);
            Row("C: playing after switch", cPlaying, string.Empty);
        }

        // --- Before item 52.4: playback started only after the whole segment was downloaded ---
        var path = Path.Combine(Path.GetTempPath(), $"gv-rv-play5552-{segB.StartTime:yyyyMMddHHmmss}.avi");
        try
        {
            sw.Restart();
            await indexClient.DownloadSegmentToAviAsync(segB.CameraId, segB.StartTime, path);
            var mb = new FileInfo(path).Length / 1024.0 / 1024.0;
            Row("B: full download (old start time)", sw.ElapsedMilliseconds,
                string.Create(CultureInfo.InvariantCulture, $"{mb:F2} MB, {mb / Math.Max(0.001, sw.Elapsed.TotalSeconds):F2} MB/s"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static RemotePlaybackSession CreateSession(
        RemoteViewLogClient connection,
        ArchiveSegment segment,
        int? keyIntervalHint,
        bool startPaused = false) =>
        new(
            new RemoteViewLogFrameSource(connection, segment.CameraId, segment.StartTime),
            new RemotePlaybackOptions { StartPaused = startPaused, KeyIntervalHint = keyIntervalHint });

    private static async Task MeasureSeekAsync(RemotePlaybackSession session, Stopwatch sw, TimeSpan target, string label)
    {
        var halfFrame = TimeSpan.FromSeconds(0.5 / Math.Max(1.0, session.Fps));
        sw.Restart();
        await session.SeekAsync(target);
        long? shown = null;
        long? moving = null;
        long? atTarget = null;
        var frames = 0;
        var deadline = sw.Elapsed + StepTimeout;
        while (atTarget is null && sw.Elapsed < deadline)
        {
            if (session.Tick() is { } frame)
            {
                frames++;
                shown ??= sw.ElapsedMilliseconds;
                if (frames == 2)
                {
                    moving = sw.ElapsedMilliseconds;
                }

                if (frame.MediaTime >= target - halfFrame)
                {
                    atTarget = sw.ElapsedMilliseconds;
                }
            }

            ThrowIfFailed(session);
            await Task.Delay(10);
        }

        var playing = await WaitStateAsync(session, sw, PlaybackState.Playing);
        Row($"{label}: first frame", shown, $"target {target.TotalSeconds:F1} s (key frame before it)");
        Row($"{label}: first motion (2nd frame)", moving, $"{frames} frames shown up to the target");
        Row($"{label}: frame at target", atTarget, string.Empty);
        Row($"{label}: playing", playing, string.Empty);
    }

    /// <summary>Calls Tick() like the render loop until a new frame is shown; null on timeout.</summary>
    private static async Task<long?> WaitFrameAsync(
        RemotePlaybackSession session,
        Stopwatch sw,
        Func<PlaybackFrame, bool>? accept = null)
    {
        var deadline = sw.Elapsed + StepTimeout;
        while (sw.Elapsed < deadline)
        {
            var frame = session.Tick();
            if (frame is not null && (accept is null || accept(frame)))
            {
                return sw.ElapsedMilliseconds;
            }

            ThrowIfFailed(session);
            await Task.Delay(10);
        }

        return null;
    }

    private static async Task<long?> WaitStateAsync(RemotePlaybackSession session, Stopwatch sw, PlaybackState state)
    {
        var deadline = sw.Elapsed + StepTimeout;
        while (sw.Elapsed < deadline)
        {
            session.Tick();
            if (session.State == state)
            {
                return sw.ElapsedMilliseconds;
            }

            ThrowIfFailed(session);
            await Task.Delay(10);
        }

        return null;
    }

    private static async Task<PlayStats> PlayForAsync(RemotePlaybackSession session, TimeSpan duration) =>
        (await PlayUntilAsync(session, static () => false, duration)).Stats;

    /// <summary>Renders at ~60 Hz until <paramref name="done"/> or timeout; counts shown frames and stalls.</summary>
    private static async Task<(bool Done, PlayStats Stats)> PlayUntilAsync(
        RemotePlaybackSession session,
        Func<bool> done,
        TimeSpan timeout)
    {
        var stats = new PlayStats();
        var sw = Stopwatch.StartNew();
        var startPosition = session.Position;
        var wasBuffering = false;
        long bufferingSince = 0;
        while (sw.Elapsed < timeout)
        {
            if (session.Tick() is not null)
            {
                stats.Frames++;
            }

            var buffering = session.State == PlaybackState.Buffering;
            if (buffering && !wasBuffering)
            {
                stats.Stalls++;
                bufferingSince = sw.ElapsedMilliseconds;
            }
            else if (!buffering && wasBuffering)
            {
                stats.StallMs += sw.ElapsedMilliseconds - bufferingSince;
            }

            wasBuffering = buffering;
            ThrowIfFailed(session);
            if (done() || session.State == PlaybackState.Ended)
            {
                break;
            }

            await Task.Delay(16);
        }

        if (wasBuffering)
        {
            stats.StallMs += sw.ElapsedMilliseconds - bufferingSince;
        }

        stats.WallSeconds = sw.Elapsed.TotalSeconds;
        stats.MediaSeconds = (session.Position - startPosition).TotalSeconds;
        return (done(), stats);
    }

    private static void ThrowIfFailed(RemotePlaybackSession session)
    {
        if (session.State == PlaybackState.Failed)
        {
            throw new InvalidOperationException($"Session failed: {session.Error?.Message}", session.Error);
        }
    }

    private static void Row(string step, long? ms, string notes) =>
        Console.WriteLine($"| {step} | {(ms?.ToString(CultureInfo.InvariantCulture) ?? "—")} | {notes} |");

    private sealed class PlayStats
    {
        public int Frames { get; set; }
        public int Stalls { get; set; }
        public long StallMs { get; set; }
        public double WallSeconds { get; set; }
        public double MediaSeconds { get; set; }

        public override string ToString() => string.Create(
            CultureInfo.InvariantCulture,
            $"{Frames} frames in {WallSeconds:F1} s ({Frames / Math.Max(0.001, WallSeconds):F1}/s), video advanced {MediaSeconds:F1} s, buffering {Stalls}x / {StallMs} ms");
    }
}
