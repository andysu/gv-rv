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
        string outputDirectory,
        string variant = "")
    {
        Directory.CreateDirectory(outputDirectory);
        var options = new RemoteLiveConnectionOptions { Host = host, Username = username, Password = password };

        Console.WriteLine("| Camera | Stream | Variant | FourCC (header) | FourCC (frames) | Size (header) | Sizes (frames) | Frames | Marked | Key | fps | KB/frame |");
        Console.WriteLine("|---|---|---|---|---|---|---|---|---|---|---|---|");
        foreach (var cam in camerasOneBased)
        {
            try
            {
                await SaveCameraAsync(options, cam, frameCount, profile, outputDirectory, variant);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Console.WriteLine($"| {cam} | {profile} | {variant} | — | — | — | — | — | — | {ex.GetType().Name}: {ex.Message} |");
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
        string outputDirectory,
        string variant)
    {
        using var cts = new CancellationTokenSource(PerCameraTimeout);
        var label = string.IsNullOrEmpty(variant) ? string.Empty : "-" + string.Concat(variant.Split(Path.GetInvalidFileNameChars().Append(':').ToArray()));
        var path = Path.Combine(outputDirectory, $"live-cam{cam:00}-{profile}{label}.avi");
        var headerSize = "?";
        var sizes = new SortedSet<string>(StringComparer.Ordinal);
        long bytes = 0;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        TimeSpan? firstFrame = null;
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
                Commands(cam - 1, profile, variant),
                onStreamHeader: bmi =>
                {
                    headerFourCc = bmi.Length >= 20 ? Encoding.ASCII.GetString(bmi, 16, 4) : "?";
                    headerSize = bmi.Length >= 12 ? $"{BitConverter.ToInt32(bmi, 4)}x{Math.Abs(BitConverter.ToInt32(bmi, 8))}" : "?";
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
                    sizes.Add(size);
                    bytes += frame.Payload.Length;
                    firstFrame ??= clock.Elapsed;
                    frames++;
                    marked += GeoVisionFrameNormalizer.HasMarker(frame.Payload) ? 1 : 0;
                    keys += isKey ? 1 : 0;
                    if (frames >= frameCount)
                    {
                        cts.Cancel();
                    }

                    return ValueTask.CompletedTask;
                },
                cts.Token);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        finally
        {
            writer?.Complete();
            writer?.Dispose();
        }

        var seconds = firstFrame is { } start ? (clock.Elapsed - start).TotalSeconds : 0;
        var fps = frames > 1 && seconds > 0 ? (frames - 1) / seconds : 0;
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"| {cam} | {profile} | {variant} | {headerFourCc} | {string.Join(",", frameFourCcs)} | {headerSize} | {string.Join(",", sizes)} | {frames} | {marked} | {keys} | {fps:F1} | {(frames > 0 ? bytes / 1024.0 / frames : 0):F1} |"));
    }

    /// <summary>
    /// Start commands of a variant, separated by '+': <c>size:WxH</c> asks for a size before the start,
    /// <c>after:WxH</c> after it, <c>no3e</c> leaves out the channel 2 setup, <c>3e:HEX</c> replaces it,
    /// <c>cam:HEX</c> replaces the camera selection (the camera byte stays), <c>no60</c> leaves out 60 00.
    /// </summary>
    private static List<RemoteLiveClient.StartCommand> Commands(int camera, RemoteLiveStreamProfile profile, string variant)
    {
        var commands = RemoteLiveClient.StartCommands(camera, profile);
        foreach (var part in variant.Split('+', StringSplitOptions.RemoveEmptyEntries))
        {
            var (name, value) = part.IndexOf(':') is var i and >= 0 ? (part[..i], part[(i + 1)..]) : (part, "");
            int StartIndex() => commands.FindIndex(c => c.Channel == 1 && c.Data is [0x01, 0x00]);
            switch (name)
            {
                case "size":
                {
                    commands.RemoveAll(c => c.Data[0] == 0x5C);
                    commands.Insert(commands.FindIndex(c => c.Data is [0x60, 0x00]), new(1, Size(value)));
                    break;
                }
                case "after":
                {
                    var start = StartIndex();
                    commands[start] = commands[start] with { DelayAfterMs = 500 };
                    commands.Insert(start + 1, new(1, Size(value)));
                    break;
                }
                case "no3e":
                    commands.RemoveAll(c => c.Channel == 2 && c.Data[0] == 0x3E);
                    break;
                case "3e":
                    commands[commands.FindIndex(c => c.Channel == 2 && c.Data[0] == 0x3E)] = new(2, Convert.FromHexString(value));
                    break;
                case "cam":
                {
                    var data = Convert.FromHexString(value);
                    data[1] = (byte)camera;
                    commands[commands.FindIndex(c => c.Data[0] == 0x0A)] = new(1, data);
                    break;
                }
                case "no60":
                    commands.RemoveAll(c => c.Data is [0x60, 0x00]);
                    break;
                default:
                    throw new ArgumentException($"Unknown variant part '{part}'.");
            }
        }

        return commands;
    }

    private static byte[] Size(string value)
    {
        var parts = value.Split('x');
        return RemoteLiveClient.SizeCommand(int.Parse(parts[0], CultureInfo.InvariantCulture), int.Parse(parts[1], CultureInfo.InvariantCulture));
    }
}
