using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GvRv.Core.Models;

namespace GvRv.Core.Services;

/// <summary>
/// Motion of a recording found from the frames shown while it plays (server recordings, which are not files on disk).
/// Uses the same samples and detector as <see cref="AviMotionAnalyzer"/>: key frames at least
/// <see cref="MotionDetectionOptions.SampleStepSeconds"/> apart, compared on a luma grid. No extra download or decoding.
/// </summary>
public sealed class PlaybackMotionRecorder
{
    private readonly MotionDetectionOptions _options;
    private readonly List<(DateTime Timestamp, double Score)> _samples = new();
    private byte[]? _previousGrid;
    private TimeSpan? _lastSampled;
    private bool _startedAtBeginning;
    private bool _interrupted;
    private bool _reachedEnd;
    private bool _skipNext;

    public PlaybackMotionRecorder(ArchiveSegment segment, MotionDetectionOptions? options = null)
    {
        Segment = segment ?? throw new ArgumentNullException(nameof(segment));
        _options = options ?? new MotionDetectionOptions();
    }

    public ArchiveSegment Segment { get; }

    /// <summary>Key frames compared so far.</summary>
    public int SampledFrames { get; private set; }

    /// <summary>
    /// The whole recording was seen: sampling started at its first key frame, playback reached the end
    /// (<see cref="MarkEnded"/>) and no seek interrupted it. Only then a result without motion means there is none.
    /// </summary>
    public bool IsComplete => _startedAtBeginning && _reachedEnd && !_interrupted && SampledFrames > 1;

    /// <summary>Playback reached the end of the recording.</summary>
    public void MarkEnded() => _reachedEnd = true;

    /// <summary>Adds a shown frame; only key frames at the sampling step are used.</summary>
    public void AddFrame(bool isKeyFrame, TimeSpan mediaTime, ReadOnlySpan<byte> bgr24, int width, int height, int stride)
    {
        if (!isKeyFrame || width <= 0 || height <= 0)
        {
            return;
        }

        if (_skipNext)
        {
            // The first frame after a seek may still be the one shown before it: not compared with the new place.
            _skipNext = false;
            return;
        }

        if (_lastSampled is { } last)
        {
            if (mediaTime == last)
            {
                // The same key frame again, as after switching from key frames only back to every frame.
                return;
            }

            if (mediaTime < last)
            {
                // Playback went back (seek or restart): the samples no longer follow each other.
                Interrupt();
                return;
            }

            if ((mediaTime - last).TotalSeconds < _options.SampleStepSeconds)
            {
                return;
            }
        }
        else
        {
            // A recording opened in the middle (from the timeline) misses its start.
            _startedAtBeginning = mediaTime.TotalSeconds < _options.SampleStepSeconds;
        }

        var grid = MotionDetector.DownsampleBgr24ToLumaGrid(bgr24, width, height, stride, _options.GridCols, _options.GridRows);
        if (_previousGrid is not null)
        {
            var score = MotionDetector.ComputeMotionScore(
                _previousGrid,
                grid,
                _options.GridCols,
                _options.GridRows,
                _options.BlockDeltaThreshold,
                _options.IgnoreTopRows,
                _options.IgnoreBottomRows);
            _samples.Add((Segment.StartTime + mediaTime, score));
        }

        _previousGrid = grid;
        _lastSampled = mediaTime;
        SampledFrames++;
    }

    /// <summary>A seek inside the recording: the result covers only part of it from now on.</summary>
    public void Interrupt()
    {
        _interrupted = true;
        _previousGrid = null;
        _lastSampled = null;
        _skipNext = true;
    }

    public SegmentMotionResult GetResult()
    {
        // The end of a server recording is estimated from its size: never cut off what was actually seen.
        var end = _samples.Count > 0 && _samples[^1].Timestamp > Segment.EndTime ? _samples[^1].Timestamp : Segment.EndTime;
        var intervals = MotionDetector.ExtractIntervals(
            _samples,
            Segment.StartTime,
            end,
            _options.MinActiveBlockRatio,
            _options.MaxActiveBlockRatio,
            _options.MergeGapSeconds);
        return new SegmentMotionResult(Segment.FilePath, Segment.CameraId, Segment.StartTime, end, intervals, SampledFrames);
    }
}

/// <summary>
/// Motion results of server recordings between runs, keyed by the recording (server, camera, start time and size).
/// Next to the cache of <see cref="AviMotionAnalyzer"/> in <c>motion-cache/remote</c>.
/// </summary>
public sealed class RemoteMotionCache
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };
    private readonly string _directory;

    public RemoteMotionCache(string? directory = null)
    {
        _directory = string.IsNullOrWhiteSpace(directory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "gv-rv",
                "motion-cache",
                "remote")
            : directory;
    }

    /// <summary>
    /// Keeps a result that can be trusted: one with motion, or a complete one without. A partial result without
    /// motion is not kept, so the recording is checked again when it is watched in full.
    /// </summary>
    public bool ShouldStore(SegmentMotionResult result, bool isComplete) => result.HasMotion || isComplete;

    public bool TryLoad(ArchiveSegment segment, out SegmentMotionResult result)
    {
        result = default!;
        try
        {
            var path = GetPath(segment);
            if (!File.Exists(path))
            {
                return false;
            }

            var entry = JsonSerializer.Deserialize<Entry>(File.ReadAllText(path), JsonOptions);
            if (entry is null || entry.FileSizeBytes != segment.FileSizeBytes)
            {
                return false;
            }

            result = new SegmentMotionResult(
                segment.FilePath,
                segment.CameraId,
                segment.StartTime,
                segment.EndTime,
                entry.Intervals ?? Array.Empty<MotionInterval>(),
                entry.SampledFrames);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }

    public void Save(ArchiveSegment segment, SegmentMotionResult result)
    {
        try
        {
            Directory.CreateDirectory(_directory);
            var entry = new Entry(segment.FileSizeBytes, result.SampledFrames, result.Intervals);
            File.WriteAllText(GetPath(segment), JsonSerializer.Serialize(entry, JsonOptions));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A cache that cannot be written only means the recording is checked again next time.
        }
    }

    private string GetPath(ArchiveSegment segment)
    {
        var key = $"{segment.FilePath}|{segment.StartTime:O}";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        return Path.Combine(_directory, hash + ".json");
    }

    private sealed record Entry(long FileSizeBytes, int SampledFrames, IReadOnlyList<MotionInterval>? Intervals);
}
