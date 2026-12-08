using System.Globalization;
using System.Text;
using GvRv.Core.Models;
using GvRv.Core.Services;

namespace GvRv.Probe;

/// <summary>
/// Saves live frames (ports 4550/5550) per camera to AVI files as received and prints the FourCC, size and how many
/// frames carry the GeoVision marker (<see cref="GeoVisionFrameNormalizer"/>). No decoding, so it also runs on Linux
/// and macOS. Used to check the live frame format (item 59).
/// </summary>
internal static class Live5550
{
    private static readonly TimeSpan PerCameraTimeout = TimeSpan.FromSeconds(30);

    public static async Task RunAsync(
        string host,
        string username,
        string password,
        IReadOnlyList<int> camerasOneBased,
        int frameCount,
        RemoteLiveStreamProfile profile,
        string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);
        var options = new RemoteLiveConnectionOptions { Host = host, Username = username, Password = password };

        Console.WriteLine("| Camera | Stream | FourCC (header) | FourCC (frames) | Size | Frames | Marked | Key |");
        Console.WriteLine("|---|---|---|---|---|---|---|---|");
        foreach (var cam in camerasOneBased)
        {
            try
            {
                await SaveCameraAsync(options, cam, frameCount, profile, outputDirectory);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Console.WriteLine($"| {cam} | {profile} | — | — | — | — | — | {ex.GetType().Name}: {ex.Message} |");
            }
        }

        Console.WriteLine();
        Console.WriteLine($"Files: {Path.GetFullPath(outputDirectory)}");
    }

    private static async Task SaveCameraAsync(
        RemoteLiveConnectionOptions options,
        int cam,
        int frameCount,
        RemoteLiveStreamProfile profile,
        string outputDirectory)
    {
        using var cts = new CancellationTokenSource(PerCameraTimeout);
        var path = Path.Combine(outputDirectory, $"live-cam{cam:00}-{profile}.avi");
        ProgressiveAviWriter? writer = null;
        var headerFourCc = "?";
        var frameFourCcs = new SortedSet<string>(StringComparer.Ordinal);
        var size = "?";
        var frames = 0;
        var marked = 0;
        var keys = 0;
        try
        {
            await new RemoteLiveClient().StreamCameraAsync(
                options,
                cam - 1,
                onStreamHeader: bmi =>
                {
                    headerFourCc = bmi.Length >= 20 ? Encoding.ASCII.GetString(bmi, 16, 4) : "?";
                    writer?.Dispose();
                    writer = ProgressiveAviWriter.Create(path, bmi, 25.0);
                    return ValueTask.CompletedTask;
                },
                onFrame: frame =>
                {
                    if (writer is null || frames >= frameCount)
                    {
                        return ValueTask.CompletedTask;
                    }

                    var isKey = VideoKeyFrameDetector.IsKeyFrame(frame.Payload, headerFourCc);
                    writer.WriteFrame(frame.Payload, isKey);
                    frameFourCcs.Add(Encoding.ASCII.GetString(BitConverter.GetBytes(frame.FourCc)));
                    size = $"{frame.Width}x{frame.Height}";
                    frames++;
                    marked += GeoVisionFrameNormalizer.HasMarker(frame.Payload) ? 1 : 0;
                    keys += isKey ? 1 : 0;
                    if (frames >= frameCount)
                    {
                        cts.Cancel();
                    }

                    return ValueTask.CompletedTask;
                },
                cts.Token,
                profile);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        finally
        {
            writer?.Complete();
            writer?.Dispose();
        }

        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"| {cam} | {profile} | {headerFourCc} | {string.Join(",", frameFourCcs)} | {size} | {frames} | {marked} | {keys} |"));
    }
}
