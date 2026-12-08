using System.Globalization;
using System.Text;
using GvRv.Core.Models;
using GvRv.Core.Services;
using GvRv.Media.FFmpeg;

namespace GvRv.Probe;

/// <summary>
/// Plays live video of one camera for a while and writes, per frame, the picture change against the previous frame
/// (<see cref="MotionDetector"/>) next to the frame header, plus what arrives on the other connections — to see
/// whether the server tells about motion itself (item 70). Also saves every 25th frame as BMP to look at.
/// </summary>
internal static class LiveMotion
{
    public static async Task RunAsync(string host, string username, string password, int cam, int seconds, bool hi, string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);
        var options = new RemoteLiveConnectionOptions { Host = host, Username = username, Password = password };
        var profile = hi ? RemoteLiveStreamProfile.Stream1 : RemoteLiveStreamProfile.Stream2;
        var detect = new MotionDetectionOptions();
        using var csv = new StreamWriter(Path.Combine(outputDirectory, $"cam{cam:00}-frames.csv"));
        using var side = new StreamWriter(Path.Combine(outputDirectory, $"cam{cam:00}-other.txt"));
        csv.WriteLine("index,elapsed_ms,frame_time,payload,score,header_hex");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var sideLock = new object();
        FfmpegFrameDecoder? decoder = null;
        byte[]? output = null;
        byte[]? previous = null;
        var index = 0;
        var otherBytes = 0L;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        try
        {
            await new RemoteLiveClient().StreamCameraAsync(
                options,
                RemoteLiveClient.StartCommands(cam - 1, profile),
                onStreamHeader: bmi =>
                {
                    decoder?.Dispose();
                    decoder = FfmpegFrameDecoder.TryCreate(bmi, out var error) ?? throw new InvalidOperationException(error);
                    output = new byte[decoder.OutputSize];
                    return ValueTask.CompletedTask;
                },
                onFrame: frame =>
                {
                    var score = double.NaN;
                    if (decoder is not null && output is not null && decoder.TryDecode(frame.Payload, output))
                    {
                        var grid = MotionDetector.DownsampleBgr24ToLumaGrid(output, decoder.Width, decoder.Height, decoder.OutputStride, detect.GridCols, detect.GridRows);
                        if (previous is not null)
                        {
                            score = MotionDetector.ComputeMotionScore(previous, grid, detect.GridCols, detect.GridRows, detect.BlockDeltaThreshold, detect.IgnoreTopRows, detect.IgnoreBottomRows);
                        }

                        previous = grid;
                        if (index % 25 == 0)
                        {
                            File.WriteAllBytes(Path.Combine(outputDirectory, $"cam{cam:00}-{index:00000}.bmp"),
                                DecodeAvi.ToBmp(output, decoder.Width, decoder.Height, decoder.OutputStride));
                        }
                    }

                    csv.WriteLine(string.Create(CultureInfo.InvariantCulture,
                        $"{index},{clock.ElapsedMilliseconds},{frame.Timestamp:HH:mm:ss.fff},{frame.Payload.Length},{score:F4},{Convert.ToHexString(frame.Header)}"));
                    index++;
                    return ValueTask.CompletedTask;
                },
                cts.Token,
                onOtherChannelData: (channel, data) =>
                {
                    lock (sideLock)
                    {
                        otherBytes += data.Length;
                        side.WriteLine($"{clock.ElapsedMilliseconds} ch{channel} {data.Length} {Convert.ToHexString(data)}");
                    }
                });
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        finally
        {
            decoder?.Dispose();
        }

        Console.WriteLine($"cam {cam} {(hi ? "HI" : "LOW")}: {index} frames, other connections {otherBytes} bytes -> {Path.GetFullPath(outputDirectory)}");
    }
}
