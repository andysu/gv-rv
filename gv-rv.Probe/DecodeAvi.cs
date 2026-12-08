using System.Buffers.Binary;
using GvRv.Core.Services;
using GvRv.Media.FFmpeg;

namespace GvRv.Probe;

/// <summary>
/// Decodes an AVI file with <see cref="FfmpegFrameDecoder"/> and saves every N-th decoded frame as BMP. Prints how many
/// frames decoded. Item 61.
/// </summary>
internal static class DecodeAvi
{
    public static int Run(string path, string outputDirectory, int every)
    {
        var video = AviVideoReader.Read(path);
        using var decoder = FfmpegFrameDecoder.TryCreate(video.BitmapInfoHeader, out var error);
        if (decoder is null)
        {
            Console.WriteLine($"Decoder not created: {error}");
            return 1;
        }

        Directory.CreateDirectory(outputDirectory);
        var output = new byte[decoder.OutputSize];
        var decoded = 0;
        var saved = 0;
        for (var i = 0; i < video.Frames.Count; i++)
        {
            if (!decoder.TryDecode(video.Frames[i], output))
            {
                continue;
            }

            decoded++;
            if (every > 0 && i % every == 0)
            {
                var file = Path.Combine(outputDirectory, $"{Path.GetFileNameWithoutExtension(path)}-{i:00000}.bmp");
                File.WriteAllBytes(file, ToBmp(output, decoder.Width, decoder.Height, decoder.OutputStride));
                saved++;
            }
        }

        Console.WriteLine($"{Path.GetFileName(path)}: {decoder.CodecName} {decoder.Width}x{decoder.Height}, decoded {decoded}/{video.Frames.Count}, saved {saved} BMP to {Path.GetFullPath(outputDirectory)} (FFmpeg from '{FfmpegLibraries.LoadedFrom}')");
        return decoded == video.Frames.Count ? 0 : 2;
    }

    /// <summary>24-bit BMP from top-down BGR24 rows (BMP stores rows bottom-up).</summary>
    internal static byte[] ToBmp(byte[] bgr, int width, int height, int stride)
    {
        const int headerSize = 54;
        var bmp = new byte[headerSize + stride * height];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(2), bmp.Length);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(10), headerSize);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(18), width);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(22), height);
        BinaryPrimitives.WriteInt16LittleEndian(bmp.AsSpan(26), 1);
        BinaryPrimitives.WriteInt16LittleEndian(bmp.AsSpan(28), 24);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(34), stride * height);
        for (var y = 0; y < height; y++)
        {
            bgr.AsSpan(y * stride, stride).CopyTo(bmp.AsSpan(headerSize + (height - 1 - y) * stride));
        }

        return bmp;
    }
}
