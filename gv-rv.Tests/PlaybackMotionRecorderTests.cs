using GvRv.Core.Models;
using GvRv.Core.Services;
using Xunit;

namespace GvRv.Tests;

public sealed class PlaybackMotionRecorderTests : IDisposable
{
    private const int W = 320;
    private const int H = 240;
    private const int Stride = W * 3;
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"gv-rv-remote-motion-{Guid.NewGuid():N}");

    private static readonly ArchiveSegment Segment = new(
        3, new DateTime(2026, 12, 13, 8, 45, 3), new DateTime(2026, 12, 13, 8, 45, 23),
        "remote5552://server:5552/cam03/20261213084503003", 1_200_000, IsRemote: true, RemoteRecordId: "20261213084503003");

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    /// <summary>Grey frame with a bright square at <paramref name="x"/> (none when negative).</summary>
    private static byte[] Frame(int x)
    {
        var pixels = new byte[Stride * H];
        Array.Fill(pixels, (byte)60);
        if (x >= 0)
        {
            for (var y = 80; y < 160; y++)
            {
                for (var px = x; px < x + 80 && px < W; px++)
                {
                    var i = y * Stride + px * 3;
                    pixels[i] = pixels[i + 1] = pixels[i + 2] = 230;
                }
            }
        }

        return pixels;
    }

    private static void Play(PlaybackMotionRecorder recorder, IEnumerable<(double Seconds, int X, bool Key)> frames)
    {
        foreach (var (seconds, x, key) in frames)
        {
            recorder.AddFrame(key, TimeSpan.FromSeconds(seconds), Frame(x), W, H, Stride);
        }
    }

    [Fact]
    public void StillPicture_WholeRecordingWithoutMotion()
    {
        var recorder = new PlaybackMotionRecorder(Segment);
        Play(recorder, Enumerable.Range(0, 5).Select(i => (i * 4.0, -1, true)));
        recorder.MarkEnded();

        var result = recorder.GetResult();
        Assert.False(result.HasMotion);
        Assert.True(recorder.IsComplete);
        Assert.Equal(5, recorder.SampledFrames);
    }

    [Fact]
    public void MovingObject_FoundAtItsTime()
    {
        var recorder = new PlaybackMotionRecorder(Segment);
        Play(recorder, [(0, -1, true), (4, -1, true), (8, 40, true), (12, 200, true), (16, -1, true)]);

        var result = recorder.GetResult();
        Assert.True(result.HasMotion);
        // Samples 4 s apart are not merged (merge gap 3 s), as in the search of files.
        Assert.All(result.Intervals, i => Assert.InRange(i.StartTime, Segment.StartTime.AddSeconds(8), Segment.StartTime.AddSeconds(16)));
    }

    [Fact]
    public void OnlyKeyFramesAtTheSampleStepAreUsed()
    {
        var recorder = new PlaybackMotionRecorder(Segment);
        // Delta frames and a key frame 0.5 s after the last sample are skipped, as by the file search.
        Play(recorder, [(0, -1, true), (0.04, 100, false), (0.5, 100, true), (1.0, -1, true), (1.04, 200, false)]);

        Assert.Equal(2, recorder.SampledFrames);
        Assert.False(recorder.GetResult().HasMotion);
    }

    [Fact]
    public void RecordingOpenedInTheMiddle_IsNotComplete()
    {
        var recorder = new PlaybackMotionRecorder(Segment);
        Play(recorder, [(8, -1, true), (12, -1, true), (16, -1, true)]);

        Assert.False(recorder.IsComplete);
    }

    [Fact]
    public void SeekOrRestart_MakesItPartial()
    {
        var recorder = new PlaybackMotionRecorder(Segment);
        Play(recorder, [(0, -1, true), (4, -1, true)]);
        recorder.Interrupt();
        Play(recorder, [(12, -1, true), (16, -1, true)]);
        recorder.MarkEnded();
        Assert.False(recorder.IsComplete);

        var restarted = new PlaybackMotionRecorder(Segment);
        Play(restarted, [(0, -1, true), (4, -1, true), (0, -1, true), (4, -1, true)]);
        Assert.False(restarted.IsComplete);
    }

    [Fact]
    public void LeftBeforeTheEnd_IsNotComplete()
    {
        // Opened from the start, a few still seconds watched, then another recording chosen.
        var recorder = new PlaybackMotionRecorder(Segment);
        Play(recorder, [(0, -1, true), (4, -1, true)]);

        Assert.False(recorder.IsComplete);
        recorder.MarkEnded();
        Assert.True(recorder.IsComplete);
    }

    [Fact]
    public void SameKeyFrameAgain_AfterSpeedChange_KeepsItComplete()
    {
        // From key frames only back to every frame, playback restarts at the shown key frame.
        var recorder = new PlaybackMotionRecorder(Segment);
        Play(recorder, [(0, -1, true), (4, -1, true), (4, -1, true), (8, -1, true)]);
        recorder.MarkEnded();

        Assert.True(recorder.IsComplete);
        Assert.Equal(3, recorder.SampledFrames);
    }

    [Fact]
    public void FirstFrameAfterSeek_IsNotComparedWithTheNewPlace()
    {
        // The frame shown before the seek may come once more: it must not produce motion against the new place.
        var recorder = new PlaybackMotionRecorder(Segment);
        Play(recorder, [(0, 40, true), (4, 40, true)]);
        recorder.Interrupt();
        Play(recorder, [(4.5, 40, true), (12, -1, true), (16, -1, true)]);

        Assert.False(recorder.GetResult().HasMotion);
    }

    [Fact]
    public void MotionAfterTheEstimatedEnd_IsKept()
    {
        // The end of a server recording is estimated from its size; the frames may go past it.
        var recorder = new PlaybackMotionRecorder(Segment);
        Play(recorder, [(0, -1, true), (20, -1, true), (24, 40, true), (28, 200, true)]);

        var result = recorder.GetResult();
        Assert.True(result.HasMotion);
        Assert.True(result.SegmentEndTime >= Segment.StartTime.AddSeconds(28));
    }

    [Fact]
    public void Cache_StoresTrustedResultsBetweenRuns()
    {
        var cache = new RemoteMotionCache(_tempDir);
        var withMotion = new SegmentMotionResult(Segment.FilePath, 3, Segment.StartTime, Segment.EndTime,
            [new MotionInterval(Segment.StartTime.AddSeconds(5), Segment.StartTime.AddSeconds(9), 0.2)], 5);
        var withoutMotion = withMotion with { Intervals = [] };

        Assert.True(cache.ShouldStore(withMotion, isComplete: false));
        Assert.True(cache.ShouldStore(withoutMotion, isComplete: true));
        Assert.False(cache.ShouldStore(withoutMotion, isComplete: false));

        Assert.False(cache.TryLoad(Segment, out _));
        cache.Save(Segment, withMotion);

        Assert.True(new RemoteMotionCache(_tempDir).TryLoad(Segment, out var loaded));
        var interval = Assert.Single(loaded.Intervals);
        Assert.Equal(Segment.StartTime.AddSeconds(5), interval.StartTime);
        Assert.Equal(5, loaded.SampledFrames);
    }

    [Fact]
    public void Cache_IsPerRecording()
    {
        var cache = new RemoteMotionCache(_tempDir);
        cache.Save(Segment, new SegmentMotionResult(Segment.FilePath, 3, Segment.StartTime, Segment.EndTime, [], 5));

        var otherCamera = Segment with { CameraId = 4, FilePath = "remote5552://server:5552/cam04/20261213084503004" };
        var resized = Segment with { FileSizeBytes = 900_000 };
        Assert.False(cache.TryLoad(otherCamera, out _));
        Assert.False(cache.TryLoad(resized, out _));
    }
}
