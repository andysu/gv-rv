using System.Diagnostics;
using GvRv.Core.Models;

namespace GvRv.Core.Services;

/// <summary>
/// Archive source backed by a remote GeoVision server (HTTP/WebSocket index + remote stream).
/// </summary>
public sealed class RemoteViewLogArchiveSource : IArchiveSource
{
    private readonly RemoteViewLogConnectionOptions _options;
    private readonly RemoteHttpArchiveClient _httpClient;
    private readonly int _httpPort;
    private readonly DateTime? _rangeStart;
    private readonly DateTime? _rangeEnd;

    public RemoteViewLogArchiveSource(
        RemoteViewLogConnectionOptions options,
        int httpPort = 80,
        DateTime? rangeStart = null,
        DateTime? rangeEnd = null,
        RemoteHttpArchiveClient? httpClient = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        if (httpPort is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(httpPort), "HTTP port must be between 1 and 65535.");
        }

        _httpPort = httpPort;
        _rangeStart = rangeStart;
        _rangeEnd = rangeEnd;
        _httpClient = httpClient ?? new RemoteHttpArchiveClient();
    }

    public ArchiveSourceKind Kind => ArchiveSourceKind.RemoteViewLogServer;

    public string DisplayName => $"{_options.Host}:{_options.Port}";

    public async Task<ArchiveIndexResult> LoadIndexAsync(CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        var baseUri = new Uri($"http://{_options.Host}:{_httpPort}");
        var idKey = await _httpClient.LoginAsync(baseUri, _options.Username, _options.Password, cancellationToken)
            .ConfigureAwait(false);
        var cameras = await _httpClient.GetCamerasAsync(baseUri, idKey, cancellationToken).ConfigureAwait(false);

        var end = _rangeEnd ?? DateTime.Today.AddDays(1).AddSeconds(-1);
        var start = _rangeStart ?? DateTime.Today.AddDays(-6);

        var allSegments = new List<ArchiveSegment>();
        foreach (var cam in cameras)
        {
            var segments = await _httpClient.GetSegmentsAsync(
                baseUri,
                idKey,
                cam.ZeroBasedIndex,
                start,
                end,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            allSegments.AddRange(segments);
        }

        allSegments.Sort((a, b) =>
        {
            var cmp = a.CameraId.CompareTo(b.CameraId);
            return cmp != 0 ? cmp : a.StartTime.CompareTo(b.StartTime);
        });

        sw.Stop();
        return new ArchiveIndexResult(allSegments, Array.Empty<string>(), sw.Elapsed);
    }

    public Task<string> MaterializeSegmentAsync(ArchiveSegment segment, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(segment);
        if (!string.IsNullOrWhiteSpace(segment.FilePath) && File.Exists(segment.FilePath))
        {
            return Task.FromResult(segment.FilePath);
        }

        throw new NotSupportedException(
            $"Remote segment '{segment.RemoteRecordId ?? segment.FilePath}' streaming/caching is not yet wired to WPF playback.");
    }
}
