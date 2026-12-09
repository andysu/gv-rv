using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using GvRv.Core.Services;
using GvRv.Imaging;
using GvRv.Media.FFmpeg;

namespace GvRv.Probe;

/// <summary>
/// Runs consecutive frames of a recording through the picture filters (<see cref="RealtimeVideoFilter"/>) with each
/// setting separately and with the night preset, prints measurements per setting and saves one frame of each as BMP.
/// Item 81: every change of the filters is checked on real frames.
/// </summary>
internal static class FilterCompare
{
    internal static readonly (string Name, VideoAdjustOptions Options)[] Settings =
    [
        ("off", VideoAdjustOptions.Default),
        ("night", VideoAdjustOptions.NightPreset),
        ("deint", new VideoAdjustOptions(Deinterlace: true)),
        ("dnr055", new VideoAdjustOptions(TemporalDnr: 0.55)),
        ("clahe065", new VideoAdjustOptions(LocalContrast: 0.65)),
        ("sharp060", new VideoAdjustOptions(Sharpness: 0.60)),
        ("shadow035", new VideoAdjustOptions(Shadows: 0.35)),
    ];

    public const string Header =
        "file;setting;frames;ms/frame;meanY;stdY;flicker;flatNoise;edges;rowStripes;combRatio;colourNoise";

    public static int Run(string path, int frameCount, string outputDirectory, int savedFrame)
    {
        var video = AviVideoReader.Read(path);
        using var decoder = FfmpegFrameDecoder.TryCreate(video.BitmapInfoHeader, out var error);
        if (decoder is null)
        {
            Console.WriteLine($"Decoder not created: {error}");
            return 1;
        }

        int width = decoder.Width, height = decoder.Height, stride = decoder.OutputStride;
        var frames = new List<byte[]>();
        var buffer = new byte[decoder.OutputSize];
        var tried = 0;
        foreach (var compressed in video.Frames)
        {
            tried++;
            if (decoder.TryDecode(compressed, buffer))
            {
                frames.Add((byte[])buffer.Clone());
                if (frames.Count >= frameCount)
                {
                    break;
                }
            }
        }

        if (frames.Count < 2)
        {
            Console.WriteLine($"{Path.GetFileName(path)}: only {frames.Count} decoded frames");
            return 2;
        }

        Directory.CreateDirectory(outputDirectory);
        var name = Path.GetFileNameWithoutExtension(path);
        var keep = Math.Clamp(savedFrame, 0, frames.Count - 1);
        Console.Error.WriteLine($"{name}: {width}x{height}, decoded {frames.Count} of the first {tried} frames");
        var lines = new List<string>();
        foreach (var (setting, options) in Settings)
        {
            var filter = new RealtimeVideoFilter();
            var output = new byte[width * height * 4];
            var measure = new Measurements(width, height);
            var elapsed = 0.0;
            var stopwatch = new Stopwatch();
            for (var i = 0; i < frames.Count; i++)
            {
                stopwatch.Restart();
                filter.Process(frames[i], stride, output, width * 4, width, height, options);
                stopwatch.Stop();
                elapsed += stopwatch.Elapsed.TotalMilliseconds;
                measure.Add(frames[i], stride, output);
                if (i == keep)
                {
                    File.WriteAllBytes(Path.Combine(outputDirectory, $"{name}-{setting}.bmp"), BgraToBmp(output, width, height));
                }
            }

            var line = string.Create(CultureInfo.InvariantCulture,
                $"{name};{setting};{frames.Count};{elapsed / frames.Count:F2};{measure.Report()}");
            lines.Add(line);
            Console.WriteLine(line);
        }

        var csv = Path.Combine(outputDirectory, $"{name}-filters.csv");
        File.WriteAllLines(csv, [Header, .. lines]);
        Console.Error.WriteLine($"Saved {Settings.Length} BMP and {csv}");
        return 0;
    }

    internal static byte[] BgraToBmp(byte[] bgra, int width, int height)
    {
        const int headerSize = 54;
        var rowBytes = (width * 3 + 3) & ~3;
        var bmp = new byte[headerSize + rowBytes * height];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(2), bmp.Length);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(10), headerSize);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(18), width);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(22), height);
        BinaryPrimitives.WriteInt16LittleEndian(bmp.AsSpan(26), 1);
        BinaryPrimitives.WriteInt16LittleEndian(bmp.AsSpan(28), 24);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(34), rowBytes * height);
        for (var y = 0; y < height; y++)
        {
            var row = headerSize + (height - 1 - y) * rowBytes;
            for (var x = 0; x < width; x++)
            {
                var s = (y * width + x) * 4;
                bmp[row + x * 3] = bgra[s];
                bmp[row + x * 3 + 1] = bgra[s + 1];
                bmp[row + x * 3 + 2] = bgra[s + 2];
            }
        }

        return bmp;
    }

    /// <summary>
    /// Measurements of the filtered frames (luma 0–255), averaged over the frames:
    /// <list type="bullet">
    /// <item>flicker — median over the pixels of the mean |change| from the previous filtered frame (moving objects
    /// cover a minority of pixels, so the median is the change of the still picture: noise and flicker);</item>
    /// <item>flatNoise — mean |Laplacian| where the source is flat (gradient &lt; 6);</item>
    /// <item>edges — mean gradient;</item>
    /// <item>rowStripes — RMS of the row means minus their 21-row moving average;</item>
    /// <item>combRatio — vertical / horizontal second difference (above 1 — line-to-line stripes);</item>
    /// <item>colourNoise — mean change of R−G between horizontal neighbours where the source is flat.</item>
    /// </list>
    /// </summary>
    internal sealed class Measurements(int width, int height)
    {
        private byte[]? _previous;
        private int[]? _changeSum;
        private double _mean, _std, _flat, _edges, _stripes, _comb, _colour;
        private int _frames, _flickerFrames;

        public static byte[] Luma(byte[] pixels, int width, int height, int bytesPerPixel, int stride)
        {
            var luma = new byte[width * height];
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var s = y * stride + x * bytesPerPixel;
                    luma[y * width + x] = (byte)((29 * pixels[s] + 150 * pixels[s + 1] + 77 * pixels[s + 2] + 128) >> 8);
                }
            }

            return luma;
        }

        public void Add(byte[] source, int sourceStride, byte[] bgra)
        {
            var y = Luma(bgra, width, height, 4, width * 4);
            var s = Luma(source, width, height, 3, sourceStride);
            _frames++;

            double sum = 0, sum2 = 0;
            foreach (var v in y)
            {
                sum += v;
                sum2 += v * v;
            }

            var mean = sum / y.Length;
            _mean += mean;
            _std += Math.Sqrt(Math.Max(0, sum2 / y.Length - mean * mean));

            if (_previous is not null)
            {
                _changeSum ??= new int[y.Length];
                for (var i = 0; i < y.Length; i++)
                {
                    _changeSum[i] += Math.Abs(y[i] - _previous[i]);
                }

                _flickerFrames++;
            }

            double flat = 0, edges = 0, vertical = 0, horizontal = 0;
            int flatCount = 0, edgeCount = 0;
            for (var r = 1; r < height - 1; r++)
            {
                for (var x = 1; x < width - 1; x++)
                {
                    var i = r * width + x;
                    int c = y[i];
                    edges += Math.Abs(y[i + 1] - y[i - 1]) + Math.Abs(y[i + width] - y[i - width]);
                    edgeCount++;
                    if (Math.Abs(s[i + 1] - s[i - 1]) + Math.Abs(s[i + width] - s[i - width]) < 6)
                    {
                        flat += Math.Abs(4 * c - y[i - 1] - y[i + 1] - y[i - width] - y[i + width]);
                        flatCount++;
                    }

                    vertical += Math.Abs(2 * c - y[i - width] - y[i + width]);
                    horizontal += Math.Abs(2 * c - y[i - 1] - y[i + 1]);
                }
            }

            _flat += flatCount > 0 ? flat / flatCount : 0;
            _edges += edges / edgeCount;
            _comb += vertical / Math.Max(1, horizontal);

            var rows = new double[height];
            for (var r = 0; r < height; r++)
            {
                double a = 0;
                for (var x = 0; x < width; x++)
                {
                    a += y[r * width + x];
                }

                rows[r] = a / width;
            }

            double stripes = 0;
            for (var r = 0; r < height; r++)
            {
                int r0 = Math.Max(0, r - 10), r1 = Math.Min(height - 1, r + 10);
                double m = 0;
                for (var q = r0; q <= r1; q++)
                {
                    m += rows[q];
                }

                m /= r1 - r0 + 1;
                stripes += (rows[r] - m) * (rows[r] - m);
            }

            _stripes += Math.Sqrt(stripes / height);

            double colour = 0;
            var colourCount = 0;
            for (var r = 0; r < height; r++)
            {
                for (var x = 0; x < width - 1; x++)
                {
                    var i = r * width + x;
                    if (Math.Abs(s[i + 1] - s[i]) < 3)
                    {
                        var a = i * 4;
                        var b = a + 4;
                        colour += Math.Abs(bgra[a + 2] - bgra[a + 1] - (bgra[b + 2] - bgra[b + 1]));
                        colourCount++;
                    }
                }
            }

            _colour += colourCount > 0 ? colour / colourCount : 0;
            _previous = y;
        }

        private double Flicker()
        {
            if (_changeSum is null || _flickerFrames == 0)
            {
                return 0;
            }

            // Median of the per-pixel mean change, in steps of 0.01.
            var histogram = new int[25601];
            foreach (var sum in _changeSum)
            {
                histogram[Math.Min(25600, (int)Math.Round(sum * 100.0 / _flickerFrames))]++;
            }

            var half = _changeSum.Length / 2;
            var acc = 0;
            for (var v = 0; v < histogram.Length; v++)
            {
                acc += histogram[v];
                if (acc > half)
                {
                    return v / 100.0;
                }
            }

            return 0;
        }

        public string Report() => string.Create(CultureInfo.InvariantCulture,
            $"{_mean / _frames:F1};{_std / _frames:F1};{Flicker():F2};{_flat / _frames:F2};{_edges / _frames:F2};{_stripes / _frames:F2};{_comb / _frames:F2};{_colour / _frames:F2}");
    }
}
