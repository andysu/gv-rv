using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GvRv.Probe;

internal sealed record RemoteCameraInfo(int CamIndex, string CamName);

internal sealed record RemoteSegmentInfo(int CameraIndex, DateTime StartTime, DateTime EndTime, string FileName);

internal static partial class GeoHttpIndexClient
{
    private static readonly string[] TimestampFormats = ["yyyyMMddHHmmssfff", "yyyyMMddHHmmss"];

    public static async Task RunAsync(
        string host,
        int port,
        string user,
        string password,
        DateTime from,
        DateTime to,
        int? onlyCameraOneBased = null)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var handler = new HttpClientHandler
        {
            CookieContainer = new CookieContainer(),
            UseCookies = true
        };

        using var http = new HttpClient(handler)
        {
            BaseAddress = new Uri($"http://{host}:{port}"),
            Timeout = TimeSpan.FromSeconds(15)
        };

        var idKey = await LoginAsync(http, user, password);
        Console.WriteLine($"Logged in as '{user}', IDKey={idKey}");

        var cameras = await GetCamerasAsync(http, idKey);
        Console.WriteLine($"Found {cameras.Count} cameras:");
        foreach (var cam in cameras)
        {
            Console.WriteLine($"  Cam {cam.CamIndex + 1:D2} (index={cam.CamIndex}): {cam.CamName}");
        }

        var targetCameras = onlyCameraOneBased.HasValue
            ? cameras.Where(c => c.CamIndex + 1 == onlyCameraOneBased.Value).ToList()
            : cameras;

        foreach (var cam in targetCameras)
        {
            var segments = await GetSegmentsAsync(http, idKey, cam.CamIndex, from, to);
            Console.WriteLine();
            Console.WriteLine($"=== Cam {cam.CamIndex + 1:D2} ({cam.CamName}): {segments.Count} segments ===");

            var byDate = segments
                .GroupBy(s => DateOnly.FromDateTime(s.StartTime))
                .OrderByDescending(g => g.Key);

            foreach (var grp in byDate)
            {
                var first = grp.Min(s => s.StartTime);
                var last = grp.Max(s => s.EndTime);
                Console.WriteLine($"  {grp.Key:yyyy-MM-dd}: {grp.Count()} segments ({first:HH:mm:ss} .. {last:HH:mm:ss})");
            }

            foreach (var sample in segments.Take(3))
            {
                Console.WriteLine($"    sample: {sample.FileName} [{sample.StartTime:yyyy-MM-dd HH:mm:ss.fff} .. {sample.EndTime:HH:mm:ss.fff}]");
            }
        }

        sw.Stop();
        Console.WriteLine();
        Console.WriteLine($"Completed in {sw.Elapsed.TotalSeconds:F2}s");
    }

    private static async Task<string> LoginAsync(HttpClient http, string user, string password)
    {
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["id"] = user,
            ["pwd"] = password,
            ["ViewType"] = "2",
            ["Login"] = "Login"
        });

        using var resp = await http.PostAsync("/webcam_login", content);
        resp.EnsureSuccessStatusCode();
        var html = await resp.Content.ReadAsStringAsync();

        var match = IdKeyRegex().Match(html);
        if (!match.Success)
        {
            throw new InvalidOperationException("Login failed: IDKey not found in /webcam_login response.");
        }

        return match.Groups[1].Value;
    }

    private static async Task<List<RemoteCameraInfo>> GetCamerasAsync(HttpClient http, string idKey)
    {
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["IDKey"] = idKey,
            ["viewType"] = "2"
        });

        using var resp = await http.PostAsync("/Webcam_ext.htm", content);
        resp.EnsureSuccessStatusCode();
        var html = await resp.Content.ReadAsStringAsync();

        var match = CamListRegex().Match(html);
        if (!match.Success)
        {
            throw new InvalidOperationException("GetCameraList() array not found in /Webcam_ext.htm.");
        }

        var json = match.Groups[1].Value;
        using var doc = JsonDocument.Parse(json);
        var list = new List<RemoteCameraInfo>();
        foreach (var el in doc.RootElement.EnumerateArray())
        {
            var idx = el.GetProperty("cam_index").GetInt32();
            var name = el.GetProperty("cam_name").GetString() ?? $"Camera {idx + 1}";
            list.Add(new RemoteCameraInfo(idx, name));
        }

        return list;
    }

    private static async Task<List<RemoteSegmentInfo>> GetSegmentsAsync(
        HttpClient http,
        string idKey,
        int camIndex,
        DateTime from,
        DateTime to)
    {
        const int pageSize = 100;
        var results = new List<RemoteSegmentInfo>();
        var page = 1;
        var totalCount = int.MaxValue;

        while (results.Count < totalCount)
        {
            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["IDKey"] = idKey,
                ["camera_list"] = camIndex.ToString(CultureInfo.InvariantCulture),
                ["txtDateFrom"] = from.ToString("yyyy/MM/dd-HH:mm:ss", CultureInfo.InvariantCulture),
                ["txtDateTo"] = to.ToString("yyyy/MM/dd-HH:mm:ss", CultureInfo.InvariantCulture),
                ["cur_page"] = page.ToString(CultureInfo.InvariantCulture),
                ["per_page_count"] = pageSize.ToString(CultureInfo.InvariantCulture),
                ["dst"] = "0"
            });

            using var resp = await http.PostAsync("/WebSocket/PlayBack.htm", content);
            resp.EnsureSuccessStatusCode();
            var html = await resp.Content.ReadAsStringAsync();

            var match = RpbListRegex().Match(html);
            if (!match.Success)
            {
                break;
            }

            using var doc = JsonDocument.Parse(match.Groups[1].Value);
            var root = doc.RootElement;
            if (!root.TryGetProperty("success", out var okProp) || !okProp.GetBoolean())
            {
                break;
            }

            totalCount = root.TryGetProperty("total_count", out var totalProp) ? totalProp.GetInt32() : 0;
            if (!root.TryGetProperty("list", out var listProp) || listProp.ValueKind != JsonValueKind.Array)
            {
                break;
            }

            var addedOnPage = 0;
            foreach (var item in listProp.EnumerateArray())
            {
                var cIdx = item.TryGetProperty("camera_index", out var cProp) ? cProp.GetInt32() : camIndex;
                var startStr = item.GetProperty("start_time").GetString() ?? string.Empty;
                var endStr = item.GetProperty("end_time").GetString() ?? string.Empty;
                var file = item.GetProperty("filename").GetString() ?? string.Empty;

                if (TryParseTimestamp(startStr, out var startDt) && TryParseTimestamp(endStr, out var endDt))
                {
                    results.Add(new RemoteSegmentInfo(cIdx, startDt, endDt, file));
                    addedOnPage++;
                }
            }

            if (addedOnPage == 0 || results.Count >= totalCount)
            {
                break;
            }

            page++;
        }

        return results;
    }

    private static bool TryParseTimestamp(string value, out DateTime dt) =>
        DateTime.TryParseExact(value, TimestampFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt);

    [GeneratedRegex(@"id=""IDKey""[^>]*value=""([^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex IdKeyRegex();

    [GeneratedRegex(@"var\s+camList\s*=\s*(\[[\s\S]*?\]);", RegexOptions.IgnoreCase)]
    private static partial Regex CamListRegex();

    [GeneratedRegex(@"var\s+rpb_list_data\s*=\s*'([^']+)';", RegexOptions.IgnoreCase)]
    private static partial Regex RpbListRegex();
}
