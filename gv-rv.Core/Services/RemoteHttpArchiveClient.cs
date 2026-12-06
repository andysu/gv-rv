using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using GvRv.Core.Models;

namespace GvRv.Core.Services;

/// <summary>
/// Camera descriptor returned by GeoHttpServer Webcam_ext.htm.
/// </summary>
public sealed record RemoteCameraDescriptor(int ZeroBasedIndex, string Name)
{
    public int OneBasedCameraId => ZeroBasedIndex + 1;
}

/// <summary>
/// Parsed page from GeoHttpServer WebSocket/PlayBack.htm.
/// </summary>
public sealed record RemotePlayBackPage(
    bool Success,
    int TotalCount,
    int CurrentPage,
    IReadOnlyList<ArchiveSegment> Segments);

/// <summary>
/// HTTP client for indexing cameras and archive segments from GeoVision GeoHttpServer (port 80).
/// </summary>
public sealed partial class RemoteHttpArchiveClient : IDisposable
{
    private static readonly string[] TimestampFormats = ["yyyyMMddHHmmssfff", "yyyyMMddHHmmss"];
    private readonly HttpClient _http;
    private readonly bool _ownsClient;

    public RemoteHttpArchiveClient(HttpClient? httpClient = null, TimeSpan? requestTimeout = null)
    {
        if (httpClient is not null)
        {
            _http = httpClient;
            _ownsClient = false;
        }
        else
        {
            var handler = new HttpClientHandler
            {
                CookieContainer = new CookieContainer(),
                UseCookies = true
            };
            _http = new HttpClient(handler)
            {
                Timeout = requestTimeout ?? TimeSpan.FromSeconds(25)
            };
            _ownsClient = true;
        }
    }

    public async Task<string> LoginAsync(
        Uri baseUri,
        string username,
        string password,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(baseUri);

        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["id"] = username ?? string.Empty,
            ["pwd"] = password ?? string.Empty,
            ["ViewType"] = "2",
            ["Login"] = "Login"
        });

        var url = new Uri(baseUri, "/webcam_login");
        using var resp = await _http.PostAsync(url, content, cancellationToken).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var html = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return ExtractIdKey(html);
    }

    public async Task<IReadOnlyList<RemoteCameraDescriptor>> GetCamerasAsync(
        Uri baseUri,
        string idKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(baseUri);
        ArgumentException.ThrowIfNullOrWhiteSpace(idKey);

        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["IDKey"] = idKey,
            ["viewType"] = "2"
        });

        var url = new Uri(baseUri, "/Webcam_ext.htm");
        using var resp = await _http.PostAsync(url, content, cancellationToken).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var html = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return ParseCamerasHtml(html);
    }

    public async Task<IReadOnlyList<ArchiveSegment>> GetSegmentsAsync(
        Uri baseUri,
        string idKey,
        int zeroBasedCamIndex,
        DateTime from,
        DateTime to,
        int pageSize = 100,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(baseUri);
        ArgumentException.ThrowIfNullOrWhiteSpace(idKey);

        var results = new List<ArchiveSegment>();
        var page = 1;
        var totalCount = int.MaxValue;

        while (results.Count < totalCount)
        {
            cancellationToken.ThrowIfCancellationRequested();

            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["IDKey"] = idKey,
                ["camera_list"] = zeroBasedCamIndex.ToString(CultureInfo.InvariantCulture),
                ["txtDateFrom"] = from.ToString("yyyy/MM/dd-HH:mm:ss", CultureInfo.InvariantCulture),
                ["txtDateTo"] = to.ToString("yyyy/MM/dd-HH:mm:ss", CultureInfo.InvariantCulture),
                ["cur_page"] = page.ToString(CultureInfo.InvariantCulture),
                ["per_page_count"] = pageSize.ToString(CultureInfo.InvariantCulture),
                ["dst"] = "0"
            });

            var url = new Uri(baseUri, "/WebSocket/PlayBack.htm");
            using var resp = await _http.PostAsync(url, content, cancellationToken).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            var html = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            var parsed = ParsePlayBackPage(html, zeroBasedCamIndex);
            if (!parsed.Success || parsed.Segments.Count == 0)
            {
                break;
            }

            totalCount = parsed.TotalCount;
            results.AddRange(parsed.Segments);

            if (results.Count >= totalCount)
            {
                break;
            }

            page++;
        }

        return results;
    }

    public static string ExtractIdKey(string html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            throw new InvalidOperationException("Empty login response from GeoHttpServer.");
        }

        var match = IdKeyRegex().Match(html);
        if (!match.Success)
        {
            throw new InvalidOperationException("GeoHttpServer login failed: IDKey was not returned.");
        }

        return match.Groups[1].Value;
    }

    public static IReadOnlyList<RemoteCameraDescriptor> ParseCamerasHtml(string html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return [];
        }

        var match = CamListRegex().Match(html);
        if (!match.Success)
        {
            throw new InvalidOperationException("GetCameraList() array not found in Webcam_ext.htm.");
        }

        using var doc = JsonDocument.Parse(match.Groups[1].Value);
        var list = new List<RemoteCameraDescriptor>();
        foreach (var el in doc.RootElement.EnumerateArray())
        {
            var idx = el.GetProperty("cam_index").GetInt32();
            var name = el.GetProperty("cam_name").GetString() ?? $"Camera {idx + 1}";
            list.Add(new RemoteCameraDescriptor(idx, name));
        }

        return list;
    }

    public static RemotePlayBackPage ParsePlayBackPage(string html, int fallbackZeroBasedCamIndex = 0)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return new RemotePlayBackPage(false, 0, 0, []);
        }

        var match = RpbListRegex().Match(html);
        if (!match.Success)
        {
            return new RemotePlayBackPage(false, 0, 0, []);
        }

        using var doc = JsonDocument.Parse(match.Groups[1].Value);
        var root = doc.RootElement;
        var success = root.TryGetProperty("success", out var okProp) && okProp.GetBoolean();
        if (!success)
        {
            return new RemotePlayBackPage(false, 0, 0, []);
        }

        var totalCount = root.TryGetProperty("total_count", out var totalProp) ? totalProp.GetInt32() : 0;
        var curPage = root.TryGetProperty("cur_page", out var pageProp) ? pageProp.GetInt32() : 1;
        var segments = new List<ArchiveSegment>();

        if (root.TryGetProperty("list", out var listProp) && listProp.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in listProp.EnumerateArray())
            {
                var cIdx = item.TryGetProperty("camera_index", out var cProp)
                    ? cProp.GetInt32()
                    : fallbackZeroBasedCamIndex;
                var startStr = item.TryGetProperty("start_time", out var sProp) ? sProp.GetString() ?? string.Empty : string.Empty;
                var endStr = item.TryGetProperty("end_time", out var eProp) ? eProp.GetString() ?? string.Empty : string.Empty;
                var file = item.TryGetProperty("filename", out var fProp) ? fProp.GetString() ?? string.Empty : string.Empty;

                if (TryParseTimestamp(startStr, out var startDt) && TryParseTimestamp(endStr, out var endDt))
                {
                    segments.Add(new ArchiveSegment(
                        CameraId: cIdx + 1,
                        StartTime: startDt,
                        EndTime: endDt,
                        FilePath: file,
                        FileSizeBytes: 0,
                        IsRemote: true,
                        RemoteRecordId: file));
                }
            }
        }

        return new RemotePlayBackPage(true, totalCount, curPage, segments);
    }

    private static bool TryParseTimestamp(string value, out DateTime dt) =>
        DateTime.TryParseExact(value, TimestampFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt);

    public void Dispose()
    {
        if (_ownsClient)
        {
            _http.Dispose();
        }
    }

    [GeneratedRegex(@"id=""IDKey""[^>]*value=""([^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex IdKeyRegex();

    [GeneratedRegex(@"var\s+camList\s*=\s*(\[[\s\S]*?\]);", RegexOptions.IgnoreCase)]
    private static partial Regex CamListRegex();

    [GeneratedRegex(@"var\s+rpb_list_data\s*=\s*'([^']+)';", RegexOptions.IgnoreCase)]
    private static partial Regex RpbListRegex();
}
