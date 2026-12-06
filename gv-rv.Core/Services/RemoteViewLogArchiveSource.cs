using System.Diagnostics;
using GvRv.Core.Models;

namespace GvRv.Core.Services;

/// <summary>
/// Archive source backed by a remote GeoVision server (HTTP/WebSocket index + remote AVI cache).
/// </summary>
public sealed class RemoteViewLogArchiveSource : IArchiveSource
{
    private readonly RemoteViewLogConnectionOptions _options;
    private readonly RemoteHttpArchiveClient _httpClient;
    private readonly RemoteWsPlaybackClient _wsClient;
    private readonly int _httpPort;
    private readonly DateTime? _rangeStart;
    private readonly DateTime? _rangeEnd;
    private readonly string _cacheRoot;
    private RemoteTimeoutProfile _timeoutProfile;

    public RemoteViewLogArchiveSource(
        RemoteViewLogConnectionOptions options,
        int httpPort = 80,
        DateTime? rangeStart = null,
        DateTime? rangeEnd = null,
        RemoteHttpArchiveClient? httpClient = null,
        RemoteWsPlaybackClient? wsClient = null,
        string? cacheDirectory = null,
        RemoteTimeoutProfile? timeoutProfile = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        if (httpPort is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(httpPort), "HTTP port must be between 1 and 65535.");
        }

        _httpPort = httpPort;
        _rangeStart = rangeStart;
        _rangeEnd = rangeEnd;
        _timeoutProfile = timeoutProfile ?? RemoteTimeoutProfile.Default;
        _httpClient = httpClient ?? new RemoteHttpArchiveClient(requestTimeout: _timeoutProfile.HttpRequestTimeout);
        _wsClient = wsClient ?? new RemoteWsPlaybackClient();

        var safeHost = string.Concat(_options.Host.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
        _cacheRoot = cacheDirectory ?? Path.Combine(Path.GetTempPath(), "gv-rv-remote-cache", $"{safeHost}_{_httpPort}");
    }

    public ArchiveSourceKind Kind => ArchiveSourceKind.RemoteViewLogServer;

    public string DisplayName => $"{_options.Host}:{_options.Port}";

    public Task<ArchiveIndexResult> LoadIndexAsync(CancellationToken cancellationToken = default)
        => LoadIndexAsync(progress: null, cancellationToken);

    public async Task<ArchiveIndexResult> LoadIndexAsync(
        IProgress<ArchiveIndexResult>? progress,
        CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        var baseUri = new Uri($"http://{_options.Host}:{_httpPort}");
        var idKey = await _httpClient.LoginAsync(baseUri, _options.Username, _options.Password, cancellationToken)
            .ConfigureAwait(false);
        var cameras = await _httpClient.GetCamerasAsync(baseUri, idKey, cancellationToken).ConfigureAwait(false);

        var end = _rangeEnd ?? DateTime.Today.AddDays(1).AddSeconds(-1);
        var start = _rangeStart ?? DateTime.Today.AddDays(-6);
        if (end < start)
        {
            (start, end) = (end, start);
        }

        var daySlices = BuildDaySlicesDescending(start, end);
        var orderedCameras = cameras
            .OrderBy(static c => c.ZeroBasedIndex == 0 ? 0 : 1)
            .ThenBy(static c => c.ZeroBasedIndex)
            .ToList();

        var allSegments = new List<ArchiveSegment>();
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var isFirstBatch = true;

        foreach (var cam in orderedCameras)
        {
            foreach (var (dayStart, dayEnd) in daySlices)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var segments = await _httpClient.GetSegmentsAsync(
                    baseUri,
                    idKey,
                    cam.ZeroBasedIndex,
                    dayStart,
                    dayEnd,
                    cancellationToken: cancellationToken).ConfigureAwait(false);

                var added = 0;
                foreach (var seg in segments)
                {
                    var key = !string.IsNullOrWhiteSpace(seg.RemoteRecordId)
                        ? $"{seg.CameraId}:{seg.RemoteRecordId}"
                        : $"{seg.CameraId}:{seg.StartTime.Ticks}";
                    if (seenKeys.Add(key))
                    {
                        allSegments.Add(seg);
                        added++;
                    }
                }

                if (progress is not null && (isFirstBatch || added > 0))
                {
                    var snapshot = allSegments.ToList();
                    snapshot.Sort(CompareSegments);
                    progress.Report(new ArchiveIndexResult(snapshot, Array.Empty<string>(), sw.Elapsed));
                }

                isFirstBatch = false;
            }
        }

        allSegments.Sort(CompareSegments);
        sw.Stop();
        return new ArchiveIndexResult(allSegments, Array.Empty<string>(), sw.Elapsed);
    }

    private static List<(DateTime Start, DateTime End)> BuildDaySlicesDescending(DateTime start, DateTime end)
    {
        var slices = new List<(DateTime Start, DateTime End)>();
        for (var day = end.Date; day >= start.Date; day = day.AddDays(-1))
        {
            var sliceStart = day == start.Date ? start : day;
            var sliceEnd = day == end.Date ? end : day.AddDays(1).AddSeconds(-1);
            if (sliceEnd >= sliceStart)
            {
                slices.Add((sliceStart, sliceEnd));
            }
        }

        return slices;
    }

    private static int CompareSegments(ArchiveSegment a, ArchiveSegment b)
    {
        var cmp = a.CameraId.CompareTo(b.CameraId);
        return cmp != 0 ? cmp : a.StartTime.CompareTo(b.StartTime);
    }

    public async Task<string> MaterializeSegmentAsync(ArchiveSegment segment, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(segment);
        if (!segment.IsRemote && !string.IsNullOrWhiteSpace(segment.FilePath) && File.Exists(segment.FilePath))
        {
            return segment.FilePath;
        }

        var recordId = !string.IsNullOrWhiteSpace(segment.RemoteRecordId)
            ? segment.RemoteRecordId
            : $"{segment.StartTime:yyyyMMddHHmmss}{segment.CameraId:D3}";
        var cachedAvi = Path.Combine(_cacheRoot, $"cam{segment.CameraId:D2}", $"{recordId}.avi");

        if (File.Exists(cachedAvi) && AviHeaderValidator.IsValidAviFile(cachedAvi))
        {
            return cachedAvi;
        }

        await _wsClient.DownloadSegmentToAviAsync(
            _options.Host,
            _httpPort,
            _options.Username,
            _options.Password,
            segment.CameraId,
            segment.StartTime,
            segment.EndTime,
            cachedAvi,
            cancellationToken,
            _timeoutProfile).ConfigureAwait(false);

        return cachedAvi;
    }
}
