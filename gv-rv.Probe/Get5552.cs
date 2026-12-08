using System.Globalization;
using System.Text;
using GvRv.Core.Services;

namespace GvRv.Probe;

/// <summary>
/// Saves the first frames of one segment per camera over port 5552 to AVI files as received, and prints the codec
/// FourCC and how many frames carry the GeoVision marker (<see cref="GeoVisionFrameNormalizer"/>). No decoding, so it
/// also runs on Linux and macOS. Used to check the frame format of the 5552 stream (item 59).
/// </summary>
internal static class Get5552
{
    public static async Task RunAsync(
        string host,
        int port,
        string username,
        string password,
        IReadOnlyList<int> cameras,
        DateOnly? date,
        int frameCount,
        string outputDirectory,
        string segmentChoice = "middle")
    {
        Directory.CreateDirectory(outputDirectory);
        var profile = await RemoteLatencyProbe.MeasureAsync(host, port);
        using var client = new RemoteViewLogClient(host, port, username, password, profile);
        await client.ConnectAndLoginAsync();

        Console.WriteLine("| Camera | Day | Segment | FourCC | Size | Frames saved | Marked | Key |");
        Console.WriteLine("|---|---|---|---|---|---|---|---|");
        foreach (var cam in cameras)
        {
            try
            {
                await SaveCameraAsync(client, cam, date, frameCount, outputDirectory, segmentChoice);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Console.WriteLine($"| {cam} | — | — | — | — | — | — | {ex.GetType().Name}: {ex.Message} |");
            }
        }

        Console.WriteLine();
        Console.WriteLine($"Files: {Path.GetFullPath(outputDirectory)}");
    }

    private static async Task SaveCameraAsync(
        RemoteViewLogClient client,
        int cam,
        DateOnly? date,
        int frameCount,
        string outputDirectory,
        string segmentChoice)
    {
        var camera = await client.GetCameraInfoAsync(cam);
        if (camera is null || camera.AvailableDates.Count == 0)
        {
            Console.WriteLine($"| {cam} | — | — | — | — | — | — | not active |");
            return;
        }

        var day = date ?? camera.AvailableDates.Max();
        var segments = (await client.GetDaySegmentsAsync(camera, day)).OrderBy(static s => s.StartTime).ToList();
        if (segments.Count < 2)
        {
            Console.WriteLine($"| {cam} | {day:yyyy-MM-dd} | — | — | — | — | — | fewer than 2 segments |");
            return;
        }

        // "middle" (default): a complete segment from the middle of the day; "last": the newest complete one
        // (the very last may still be recording); HH:mm:ss: the segment that covers that time.
        var segment = segmentChoice switch
        {
            "last" => segments[^2],
            _ when TimeOnly.TryParseExact(segmentChoice, "HH:mm:ss", out var at) =>
                segments.LastOrDefault(s => TimeOnly.FromDateTime(s.StartTime) <= at) ?? segments[0],
            _ => segments[(segments.Count - 1) / 2],
        };
        var file = await client.OpenSegmentAsync(segment.CameraId, segment.StartTime);
        var bih = file.BitmapInfoHeader;
        var fourCc = bih.Length >= 20 ? Encoding.ASCII.GetString(bih, 16, 4) : "?";
        var width = bih.Length >= 12 ? BitConverter.ToInt32(bih, 4) : 0;
        var height = bih.Length >= 12 ? BitConverter.ToInt32(bih, 8) : 0;
        var count = (uint)Math.Min(frameCount, (int)file.FrameCount);
        var seconds = Math.Max(0.001, (file.EndTime - file.StartTime).TotalSeconds);
        var fps = file.FrameCount > 1 ? file.FrameCount / seconds : 25.0;

        var path = Path.Combine(outputDirectory, $"cam{cam:00}-{segment.StartTime:yyyyMMdd-HHmmss}.avi");
        var marked = 0;
        var keys = 0;
        using (var writer = ProgressiveAviWriter.Create(path, bih, fps))
        {
            var frames = new SortedDictionary<uint, RemoteSegmentFrame>();
            await client.ReadFramesAsync(
                file,
                Enumerable.Range(0, (int)count).Select(static i => (uint)i),
                (frame, _) =>
                {
                    frames[frame.Index] = frame;
                    return ValueTask.CompletedTask;
                });
            foreach (var frame in frames.Values)
            {
                writer.WriteFrame(frame.Data, frame.IsKeyFrame);
                marked += GeoVisionFrameNormalizer.HasMarker(frame.Data) ? 1 : 0;
                keys += frame.IsKeyFrame ? 1 : 0;
            }

            writer.Complete(fps);
        }

        await client.CloseSegmentAsync(file);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"| {cam} | {day:yyyy-MM-dd} | {segment.StartTime:HH:mm:ss} | {fourCc} | {width}x{height} | {count}/{file.FrameCount} | {marked} | {keys} |"));
    }
}
