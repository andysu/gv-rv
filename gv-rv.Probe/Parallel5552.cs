using System.Diagnostics;
using System.Globalization;
using GvRv.Core.Models;
using GvRv.Core.Services;

namespace GvRv.Probe;

/// <summary>
/// Distinguishes a link bandwidth limit from a per-connection limit: downloads the same segment
/// concurrently over 1, 2, 4 and again 1 independent 5552 connections and compares aggregate throughput.
/// </summary>
internal static class Parallel5552
{
    private static readonly int[] Rounds = [1, 2, 4, 1];

    public static async Task RunAsync(
        string host,
        int port,
        string username,
        string password,
        int cameraOneBased,
        DateOnly? date,
        TimeOnly? time)
    {
        var profile = await RemoteLatencyProbe.MeasureAsync(host, port);
        Console.WriteLine($"RTT: {(profile.MeasuredRttMs?.ToString(CultureInfo.InvariantCulture) ?? "n/a")} ms");

        var segment = await PickSegmentAsync(host, port, username, password, profile, cameraOneBased, date, time);
        if (segment is null)
        {
            Console.WriteLine("No matching segment.");
            return;
        }

        Console.WriteLine($"Segment: Cam{segment.CameraId:D2} {segment.StartTime:yyyy-MM-dd HH:mm:ss}, ~{segment.FileSizeBytes / 1024.0 / 1024.0:F2} MB (timeline size)");
        var outDir = Path.Combine(Path.GetTempPath(), "gv-rv-par", DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(outDir);

        Console.WriteLine();
        Console.WriteLine("| Round | Connections | Elapsed, ms | Total, MB | Aggregate MB/s | Per connection MB/s |");
        Console.WriteLine("|---|---|---|---|---|---|");

        for (var r = 0; r < Rounds.Length; r++)
        {
            var n = Rounds[r];
            var clients = new List<RemoteViewLogClient>(n);
            try
            {
                // Log in before timing so that only the transfer is measured.
                for (var i = 0; i < n; i++)
                {
                    var c = new RemoteViewLogClient(host, port, username, password, profile);
                    clients.Add(c);
                    await c.ConnectAndLoginAsync();
                    await c.GetCameraInfoAsync(segment.CameraId);
                }

                var sw = Stopwatch.StartNew();
                var paths = Enumerable.Range(0, n)
                    .Select(i => Path.Combine(outDir, $"r{r + 1}_c{i + 1}.avi"))
                    .ToArray();
                await Task.WhenAll(clients.Select((c, i) =>
                    c.DownloadSegmentToAviAsync(segment.CameraId, segment.StartTime, paths[i])));
                sw.Stop();

                var totalMb = paths.Sum(static p => new FileInfo(p).Length) / 1024.0 / 1024.0;
                var sec = Math.Max(0.001, sw.ElapsedMilliseconds / 1000.0);
                Console.WriteLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"| {r + 1} | {n} | {sw.ElapsedMilliseconds} | {totalMb:F2} | {totalMb / sec:F2} | {totalMb / n / sec:F2} |"));
            }
            finally
            {
                foreach (var c in clients)
                {
                    c.Dispose();
                }
            }
        }

        Console.WriteLine();
        Console.WriteLine("Aggregate MB/s growing with connections -> per-connection limit; flat -> link limit.");
        Console.WriteLine("Round 4 much faster than round 1 -> server disk cache effect.");
        Console.WriteLine($"Files in {outDir}");
    }

    private static async Task<ArchiveSegment?> PickSegmentAsync(
        string host,
        int port,
        string username,
        string password,
        RemoteTimeoutProfile profile,
        int cameraOneBased,
        DateOnly? date,
        TimeOnly? time)
    {
        using var client = new RemoteViewLogClient(host, port, username, password, profile);
        await client.ConnectAndLoginAsync();
        var camera = await client.GetCameraInfoAsync(cameraOneBased);
        if (camera is null || camera.AvailableDates.Count == 0)
        {
            return null;
        }

        var day = date ?? camera.AvailableDates.Max();
        var segments = (await client.GetDaySegmentsAsync(camera, day)).OrderBy(static s => s.StartTime).ToList();
        if (segments.Count < 2)
        {
            return null;
        }

        if (time is { } t)
        {
            // Segment containing the requested time, else the nearest start.
            var at = day.ToDateTime(t);
            return segments.LastOrDefault(s => s.StartTime <= at)
                ?? segments.MinBy(s => Math.Abs((s.StartTime - at).Ticks));
        }

        // Default: middle of the day, never the newest (possibly still recording) segment.
        return segments[Math.Min(segments.Count / 2, segments.Count - 2)];
    }
}
