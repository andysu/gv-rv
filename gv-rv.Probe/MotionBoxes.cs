using System.Diagnostics;
using System.Globalization;
using GvRv.Core.Services;
using GvRv.Imaging;
using GvRv.Media.FFmpeg;

namespace GvRv.Probe;

/// <summary>
/// Item 79: runs a recording through <see cref="MotionObjectDetector"/>, prints how many frames have boxes, how often a
/// new box appears (a box that does not overlap any box of the previous frame), the largest number of boxes and the
/// time per frame, and saves every N-th frame with its boxes as BMP.
/// </summary>
internal static class MotionBoxes
{
    public const string Header = "file;frames;withBoxes;meanBoxes;maxBoxes;appearances;ms/frame";

    public static int Run(string path, int frameCount, string outputDirectory, int every)
    {
        var video = AviVideoReader.Read(path);
        using var decoder = FfmpegFrameDecoder.TryCreate(video.BitmapInfoHeader, out var error);
        if (decoder is null)
        {
            Console.WriteLine($"Decoder not created: {error}");
            return 1;
        }

        int width = decoder.Width, height = decoder.Height, stride = decoder.OutputStride;
        var name = Path.GetFileNameWithoutExtension(path);
        Directory.CreateDirectory(outputDirectory);
        var detector = new MotionObjectDetector();
        var buffer = new byte[decoder.OutputSize];
        var stopwatch = new Stopwatch();
        var previous = new List<MotionBox>();
        int frames = 0, withBoxes = 0, total = 0, max = 0, appearances = 0;
        var elapsed = 0.0;
        foreach (var compressed in video.Frames)
        {
            if (frames >= frameCount)
            {
                break;
            }

            if (!decoder.TryDecode(compressed, buffer))
            {
                continue;
            }

            stopwatch.Restart();
            var boxes = detector.Process(buffer, stride, width, height).ToList();
            stopwatch.Stop();
            elapsed += stopwatch.Elapsed.TotalMilliseconds;
            frames++;
            if (boxes.Count > 0)
            {
                withBoxes++;
            }

            total += boxes.Count;
            max = Math.Max(max, boxes.Count);
            appearances += boxes.Count(b => !previous.Any(p => Touches(p, b)));
            previous = boxes;
            if (every > 0 && frames % every == 0)
            {
                var bgra = new byte[width * height * 4];
                for (var y = 0; y < height; y++)
                {
                    for (var x = 0; x < width; x++)
                    {
                        var s = y * stride + x * 3;
                        var d = (y * width + x) * 4;
                        bgra[d] = buffer[s];
                        bgra[d + 1] = buffer[s + 1];
                        bgra[d + 2] = buffer[s + 2];
                    }
                }

                foreach (var box in boxes)
                {
                    Draw(bgra, width, height, box);
                }

                File.WriteAllBytes(Path.Combine(outputDirectory, $"{name}-{frames:D4}.bmp"), FilterCompare.BgraToBmp(bgra, width, height));
            }
        }

        var line = string.Create(CultureInfo.InvariantCulture,
            $"{name};{frames};{withBoxes};{(frames > 0 ? (double)total / frames : 0):F2};{max};{appearances};{(frames > 0 ? elapsed / frames : 0):F2}");
        Console.WriteLine(line);
        return 0;
    }

    private static bool Touches(MotionBox a, MotionBox b) =>
        a.X < b.X + b.Width && b.X < a.X + a.Width && a.Y < b.Y + b.Height && b.Y < a.Y + a.Height;

    private static void Draw(byte[] bgra, int width, int height, MotionBox box)
    {
        void Put(int x, int y)
        {
            if (x < 0 || y < 0 || x >= width || y >= height)
            {
                return;
            }

            var d = (y * width + x) * 4;
            bgra[d] = 0;
            bgra[d + 1] = 255;
            bgra[d + 2] = 255;
        }

        for (var t = 0; t < 2; t++)
        {
            for (var x = box.X; x < box.X + box.Width; x++)
            {
                Put(x, box.Y + t);
                Put(x, box.Y + box.Height - 1 - t);
            }

            for (var y = box.Y; y < box.Y + box.Height; y++)
            {
                Put(box.X + t, y);
                Put(box.X + box.Width - 1 - t, y);
            }
        }
    }
}
