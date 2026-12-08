using System.Diagnostics;
using GvRv.Core.Models;

namespace GvRv.Core.Services;

/// <summary>
/// Archive source backed by a remote GeoVision Remote ViewLog server (TCP port 5552 by default).
/// Also retains optional HTTP client injection for legacy unit tests.
/// </summary>
public sealed class RemoteViewLogArchiveSource : IArchiveSource, IDisposable
{
    private const int MaxRemoteCameras = 16;

    private readonly RemoteViewLogConnectionOptions _options;
    private readonly RemoteHttpArchiveClient? _legacyHttpClient;
    private readonly RemoteWsPlaybackClient? _legacyWsClient;
    private readonly RemoteViewLogClient? _tcpClient;
    private readonly int _httpPort;
    private readonly DateTime? _rangeStart;
    private readonly DateTime? _rangeEnd;
    private readonly string _cacheRoot;
    private readonly RemoteTimeoutProfile _timeoutProfile;
    private readonly Dictionary<int, RemoteViewLogClient> _playbackClients = new();
    private readonly SharedTaskRunner _downloads = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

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

        if (httpClient is not null)
        {
            _legacyHttpClient = httpClient;
            _legacyWsClient = wsClient ?? new RemoteWsPlaybackClient();
        }
        else
        {
            _tcpClient = new RemoteViewLogClient(
                _options.Host,
                _options.Port,
                _options.Username,
                _options.Password,
                _timeoutProfile);
        }

        var safeHost = string.Concat(_options.Host.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
        var cachePort = _tcpClient is not null ? _options.Port : _httpPort;
        _cacheRoot = cacheDirectory ?? Path.Combine(Path.GetTempPath(), "gv-rv-remote-cache", $"{safeHost}_{cachePort}");
    }

    public ArchiveSourceKind Kind => ArchiveSourceKind.RemoteViewLogServer;

    public string DisplayName => $"{_options.Host}:{_options.Port}";

    public Task<ArchiveIndexResult> LoadIndexAsync(CancellationToken cancellationToken = default)
        => LoadIndexAsync(progress: null, cancellationToken);

    public async Task<ArchiveIndexResult> LoadIndexAsync(
        IProgress<ArchiveIndexResult>? progress,
        CancellationToken cancellationToken = default)
    {
        if (_legacyHttpClient is not null)
        {
            return await LoadLegacyHttpIndexAsync(progress, cancellationToken).ConfigureAwait(false);
        }

        var sw = Stopwatch.StartNew();
        await _tcpClient!.ConnectAndLoginAsync(cancellationToken).ConfigureAwait(false);

        var end = _rangeEnd ?? DateTime.Today.AddDays(1).AddSeconds(-1);
        var start = _rangeStart ?? DateTime.Today.AddDays(-6);
        if (end < start)
        {
            (start, end) = (end, start);
        }

        var startDate = DateOnly.FromDateTime(start);
        var endDate = DateOnly.FromDateTime(end);

        var allSegments = new List<ArchiveSegment>();
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var isFirstBatch = true;

        var cameras = new List<Remote5552Camera>();
        for (var camId = 1; camId <= MaxRemoteCameras; camId++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var cam = await _tcpClient.GetCameraInfoAsync(camId, cancellationToken).ConfigureAwait(false);
            if (cam is not null)
            {
                cameras.Add(cam);
            }
        }

        var orderedCameras = cameras
            .OrderBy(static c => c.CameraId == 1 ? 0 : 1)
            .ThenBy(static c => c.CameraId)
            .ToList();

        foreach (var cam in orderedCameras)
        {
            var datesInRange = cam.AvailableDates
                .Where(d => d >= startDate && d <= endDate)
                .OrderByDescending(static d => d)
                .ToList();

            if (datesInRange.Count == 0)
            {
                continue;
            }

            foreach (var day in datesInRange)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var segments = await _tcpClient.GetDaySegmentsAsync(cam, day, cancellationToken).ConfigureAwait(false);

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

    /// <summary>True when segments can be played while they download (<see cref="CreatePlaybackSession"/>).</summary>
    public bool SupportsSessionPlayback => _tcpClient is not null;

    /// <summary>Returns the local file of a segment that needs no download: a local file or a valid cached AVI.</summary>
    public bool TryGetLocalSegmentPath(ArchiveSegment segment, out string path)
    {
        ArgumentNullException.ThrowIfNull(segment);
        if (!segment.IsRemote && !string.IsNullOrWhiteSpace(segment.FilePath) && File.Exists(segment.FilePath))
        {
            path = segment.FilePath;
            return true;
        }

        path = GetCachedAviPath(segment);
        return File.Exists(path) && AviHeaderValidator.IsValidAviFile(path);
    }

    /// <summary>
    /// Creates a playback session for a remote segment (not opened yet). Sessions with the same
    /// <paramref name="connectionSlot"/> share one server connection, separate from the index connection;
    /// two sessions reading at the same time need different slots.
    /// </summary>
    public RemotePlaybackSession CreatePlaybackSession(
        ArchiveSegment segment,
        int connectionSlot,
        RemotePlaybackOptions? options = null,
        Func<byte[], IVideoFrameDecoder?>? decoderFactory = null)
    {
        ArgumentNullException.ThrowIfNull(segment);
        if (_tcpClient is null)
        {
            throw new NotSupportedException("Playback sessions need the native 5552 connection.");
        }

        RemoteViewLogClient client;
        lock (_playbackClients)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_playbackClients.TryGetValue(connectionSlot, out var existing))
            {
                client = existing;
            }
            else
            {
                client = new RemoteViewLogClient(
                    _options.Host,
                    _options.Port,
                    _options.Username,
                    _options.Password,
                    _timeoutProfile);
                _playbackClients[connectionSlot] = client;
            }
        }

        return new RemotePlaybackSession(
            new RemoteViewLogFrameSource(client, segment.CameraId, segment.StartTime),
            options,
            decoderFactory);
    }

    public async Task<string> MaterializeSegmentAsync(ArchiveSegment segment, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(segment);
        if (!segment.IsRemote && !string.IsNullOrWhiteSpace(segment.FilePath) && File.Exists(segment.FilePath))
        {
            return segment.FilePath;
        }

        var cachedAvi = GetCachedAviPath(segment);

        if (File.Exists(cachedAvi) && AviHeaderValidator.IsValidAviFile(cachedAvi))
        {
            return cachedAvi;
        }

        if (_tcpClient is not null)
        {
            // Opening a segment and saving a clip may ask for the same file: they share one download.
            var client = _tcpClient;
            await _downloads.RunAsync(
                cachedAvi,
                async ct =>
                {
                    if (File.Exists(cachedAvi) && AviHeaderValidator.IsValidAviFile(cachedAvi))
                    {
                        return; // finished by a previous run meanwhile
                    }

                    await client.DownloadSegmentToAviAsync(segment.CameraId, segment.StartTime, cachedAvi, ct).ConfigureAwait(false);
                },
                cancellationToken).ConfigureAwait(false);
            return cachedAvi;
        }

        await _legacyWsClient!.DownloadSegmentToAviAsync(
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

    private async Task<ArchiveIndexResult> LoadLegacyHttpIndexAsync(
        IProgress<ArchiveIndexResult>? progress,
        CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        var baseUri = new Uri($"http://{_options.Host}:{_httpPort}");
        var idKey = await _legacyHttpClient!.LoginAsync(baseUri, _options.Username, _options.Password, cancellationToken)
            .ConfigureAwait(false);
        var cameras = await _legacyHttpClient.GetCamerasAsync(baseUri, idKey, cancellationToken).ConfigureAwait(false);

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

                var segments = await _legacyHttpClient.GetSegmentsAsync(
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

    private string GetCachedAviPath(ArchiveSegment segment)
    {
        var recordId = !string.IsNullOrWhiteSpace(segment.RemoteRecordId)
            ? segment.RemoteRecordId
            : $"{segment.StartTime:yyyyMMddHHmmss}{segment.CameraId:D3}";
        return Path.Combine(_cacheRoot, $"cam{segment.CameraId:D2}", $"{recordId}.avi");
    }

    private static int CompareSegments(ArchiveSegment a, ArchiveSegment b)
    {
        var cmp = a.CameraId.CompareTo(b.CameraId);
        return cmp != 0 ? cmp : a.StartTime.CompareTo(b.StartTime);
    }

    public void Dispose()
    {
        _tcpClient?.Dispose();
        List<RemoteViewLogClient> clients;
        lock (_playbackClients)
        {
            _disposed = true;
            clients = _playbackClients.Values.ToList();
            _playbackClients.Clear();
        }

        foreach (var client in clients)
        {
            client.Dispose();
        }
    }
}
