using System.Buffers.Binary;
using System.Globalization;
using GvRv.Core.Models;
using GvRv.Core.Services;

namespace GvRv.Probe;

/// <summary>
/// Item 56: the find-file request (0x05/0x08) returns nothing for some cameras. Sends variants of the request for
/// one segment (time offsets, values of the mode field at offset 89, camera number instead of the handle) and prints
/// the raw answers, to see which form the server expects.
/// </summary>
internal static class Find5552
{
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
        using var client = new RemoteViewLogClient(host, port, username, password, profile);
        await client.ConnectAndLoginAsync();
        var camera = await client.GetCameraInfoAsync(cameraOneBased)
            ?? throw new InvalidOperationException($"Camera {cameraOneBased} is not active.");
        var day = date ?? camera.AvailableDates.Max();
        var segments = (await client.GetDaySegmentsAsync(camera, day)).OrderBy(static s => s.StartTime).ToList();
        Console.WriteLine($"Camera {cameraOneBased} '{camera.Name}', handle 0x{camera.CameraHandle:X}, day {day:yyyy-MM-dd}: {segments.Count} segments");
        if (segments.Count == 0)
        {
            return;
        }

        ArchiveSegment segment = time is { } t
            ? segments.FirstOrDefault(s => TimeOnly.FromDateTime(s.StartTime) == t) ?? segments[0]
            : segments[Math.Max(0, segments.Count - 2)];
        var start = segment.StartTime;
        Console.WriteLine($"Segment {start:HH:mm:ss}, size {segment.FileSizeBytes} B");
        Console.WriteLine();
        Console.WriteLine("| Camera field | Time | Mode | Len | Status | Path / bytes 69.. |");
        Console.WriteLine("|---|---|---|---|---|---|");

        var handle = camera.CameraHandle;
        var found = 0;

        async Task TryAsync(uint cameraField, string cameraLabel, DateTime when, uint mode)
        {
            var response = await client.SendFindFileRequestAsync(cameraField, when, mode);
            var path = RemoteViewLogClient.ParseFindFileResponse(response);
            var status = response.Length > 69 ? response[69].ToString(CultureInfo.InvariantCulture) : "-";
            var tail = response.Length > 69
                ? Convert.ToHexString(response.AsSpan(69, Math.Min(16, response.Length - 69)))
                : string.Empty;
            if (!string.IsNullOrWhiteSpace(path))
            {
                found++;
            }

            Console.WriteLine($"| {cameraLabel} | {when:HH:mm:ss.fff} | {mode} | {response.Length} | {status} | {(string.IsNullOrWhiteSpace(path) ? tail : path)} |");
        }

        // 0. Current client form: camera number in the millisecond field (file name EventYYYYMMDDhhmmssNNN.Avi).
        await TryAsync(handle, "handle", start.AddMilliseconds(cameraOneBased), 4);

        // 1. Time offsets with the current request form (handle, mode 4).
        foreach (var offset in new[] { -5000, -2000, -1000, 0, 1, 1000, 2000, 5000, 30000 })
        {
            await TryAsync(handle, "handle", start.AddMilliseconds(offset), 4);
        }

        // 2. Other values of the mode field.
        foreach (var mode in new uint[] { 0, 1, 2, 3, 5, 6, 7, 8, 16, 0xFF })
        {
            await TryAsync(handle, "handle", start.AddMilliseconds(1), mode);
        }

        // 3. Camera number instead of the handle (1-based and 0-based).
        foreach (var mode in new uint[] { 4, 0 })
        {
            await TryAsync((uint)cameraOneBased, "cam 1-based", start.AddMilliseconds(1), mode);
            await TryAsync((uint)(cameraOneBased - 1), "cam 0-based", start.AddMilliseconds(1), mode);
        }

        // 4. Handle in the high word with the camera number (guess at a packed form).
        await TryAsync((handle << 16) | (uint)cameraOneBased, "handle<<16|cam", start.AddMilliseconds(1), 4);

        Console.WriteLine();
        Console.WriteLine($"Found in {found} of the variants.");
    }
}
