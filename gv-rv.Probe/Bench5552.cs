using System.Diagnostics;
using System.Globalization;
using GvRv.Core.Models;
using GvRv.Core.Services;

namespace GvRv.Probe;

/// <summary>
/// Baseline timing of remote playback over port 5552 using the same client code path as gv-rv
/// (<see cref="RemoteViewLogClient"/>): login, index, cold segment downloads and cancel-then-reload.
/// </summary>
internal static class Bench5552
{
    public static async Task RunAsync(
        string host,
        int port,
        string username,
        string password,
        int cameraOneBased,
        int count,
        DateOnly? date)
    {
        var total = Stopwatch.StartNew();
        var cacheDir = Path.Combine(Path.GetTempPath(), "gv-rv-bench", DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(cacheDir);

        var sw = Stopwatch.StartNew();
        var profile = await RemoteLatencyProbe.MeasureAsync(host, port);
        Console.WriteLine($"RTT: {(profile.MeasuredRttMs?.ToString(CultureInfo.InvariantCulture) ?? "n/a")} ms (measured in {sw.ElapsedMilliseconds} ms)");

        using var client = new RemoteViewLogClient(host, port, username, password, profile);

        sw.Restart();
        await client.ConnectAndLoginAsync();
        Console.WriteLine($"Connect+login: {sw.ElapsedMilliseconds} ms (server={client.ServerName})");

        sw.Restart();
        var camera = await client.GetCameraInfoAsync(cameraOneBased)
            ?? throw new InvalidOperationException($"Camera {cameraOneBased} is not active.");
        Console.WriteLine($"Camera info: {sw.ElapsedMilliseconds} ms ('{camera.Name}', {camera.AvailableDates.Count} dates)");

        var day = date ?? camera.AvailableDates.Max();
        sw.Restart();
        var segments = await client.GetDaySegmentsAsync(camera, day);
        Console.WriteLine($"Day index {day:yyyy-MM-dd}: {sw.ElapsedMilliseconds} ms ({segments.Count} segments)");

        // Skip the newest segment (it may still be recording); take consecutive segments from the middle of the day.
        var usable = segments.OrderBy(static s => s.StartTime).Take(Math.Max(0, segments.Count - 1)).ToList();
        if (usable.Count == 0)
        {
            Console.WriteLine("No complete segments for this day.");
            return;
        }

        var first = Math.Max(0, Math.Min(usable.Count / 2, usable.Count - count - 1));
        var picked = usable.Skip(first).Take(count + 1).ToList();
        var measured = picked.Take(count).ToList();

        Console.WriteLine();
        Console.WriteLine("| # | Segment | Clip, s | Size, MB | Download, ms | MB/s | Download / clip |");
        Console.WriteLine("|---|---|---|---|---|---|---|");
        var times = new List<long>();
        for (var i = 0; i < measured.Count; i++)
        {
            var seg = measured[i];
            var (ms, bytes, clip) = await DownloadAsync(client, seg, cacheDir, CancellationToken.None);
            times.Add(ms);
            PrintRow(i + 1, seg, ms, bytes, clip);
        }

        if (times.Count > 0)
        {
            Console.WriteLine($"Segment download: first={times[0]} ms, avg={times.Average():F0} ms, max={times.Max()} ms");
        }

        // Click during background download: cancel a download after 300 ms, then load another segment.
        if (picked.Count > count)
        {
            var victim = picked[count];
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
            sw.Restart();
            try
            {
                await DownloadAsync(client, victim, cacheDir, cts.Token);
                Console.WriteLine("Cancel test: download finished before 300 ms, cancellation not exercised.");
            }
            catch (Exception ex) when (cts.IsCancellationRequested)
            {
                Console.WriteLine($"Cancel test: cancelled after {sw.ElapsedMilliseconds} ms ({ex.GetType().Name})");
            }

            var again = measured[0];
            var againPath = SegmentPath(cacheDir, again, suffix: "-after-cancel");
            sw.Restart();
            await client.DownloadSegmentToAviAsync(again.CameraId, again.StartTime, againPath);
            Console.WriteLine($"Load after cancel (includes reconnect+login): {sw.ElapsedMilliseconds} ms (vs {times[0]} ms cold on live connection)");
        }

        Console.WriteLine($"Total bench time: {total.ElapsedMilliseconds} ms; files in {cacheDir}");
    }

    private static async Task<(long Ms, long Bytes, TimeSpan Clip)> DownloadAsync(
        RemoteViewLogClient client,
        ArchiveSegment segment,
        string cacheDir,
        CancellationToken cancellationToken)
    {
        var path = SegmentPath(cacheDir, segment);
        var sw = Stopwatch.StartNew();
        await client.DownloadSegmentToAviAsync(segment.CameraId, segment.StartTime, path, cancellationToken);
        sw.Stop();
        // Real clip length from the AVI header; the timeline only has a size-based estimate.
        var clip = AviRepairService.InspectAvi(path).Duration ?? segment.Duration;
        return (sw.ElapsedMilliseconds, new FileInfo(path).Length, clip);
    }

    private static string SegmentPath(string cacheDir, ArchiveSegment segment, string suffix = "")
        => Path.Combine(cacheDir, $"cam{segment.CameraId:D2}_{segment.StartTime:yyyyMMddHHmmss}{suffix}.avi");

    private static void PrintRow(int n, ArchiveSegment seg, long ms, long bytes, TimeSpan clip)
    {
        var mb = bytes / 1024.0 / 1024.0;
        var mbps = ms > 0 ? mb / (ms / 1000.0) : 0;
        var clipSec = clip.TotalSeconds;
        var ratio = clipSec > 0 ? (ms / 1000.0) / clipSec : 0;
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"| {n} | {seg.StartTime:HH:mm:ss} | {clipSec:F1} | {mb:F2} | {ms} | {mbps:F2} | {ratio:F2} |"));
    }
}
