namespace GvRv.UI;

public readonly record struct VideoAdjustOptions(double Brightness = 0.0, double Contrast = 1.0, double Smoothness = 0.0)
{
    public static VideoAdjustOptions Default => new(0.0, 1.0, 0.0);

    public bool IsIdentity =>
        Math.Abs(Brightness) < 1e-4 &&
        Math.Abs(Contrast - 1.0) < 1e-4 &&
        Smoothness <= 1e-4;
}

public static class FramePixels
{
    /// <summary>Top-down BGR24 rows to opaque BGRA8888 rows (the <c>WriteableBitmap</c> format).</summary>
    public static void Bgr24ToBgra(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            return;
        }

        ValidateBuffers(source, sourceStride, destination, destinationStride, width, height);

        for (var y = 0; y < height; y++)
        {
            var src = source.Slice(y * sourceStride, width * 3);
            var dst = destination.Slice(y * destinationStride, width * 4);
            for (int x = 0, s = 0, d = 0; x < width; x++, s += 3, d += 4)
            {
                dst[d] = src[s];
                dst[d + 1] = src[s + 1];
                dst[d + 2] = src[s + 2];
                dst[d + 3] = 0xFF;
            }
        }
    }

    /// <summary>Top-down BGR24 rows to BGRA8888 with brightness, contrast, and smoothing matching <c>VideoAdjust.hlsl</c>.</summary>
    public static void Bgr24ToBgra(
        ReadOnlySpan<byte> source,
        int sourceStride,
        Span<byte> destination,
        int destinationStride,
        int width,
        int height,
        VideoAdjustOptions adjust)
    {
        if (adjust.IsIdentity)
        {
            Bgr24ToBgra(source, sourceStride, destination, destinationStride, width, height);
            return;
        }

        if (width <= 0 || height <= 0)
        {
            return;
        }

        ValidateBuffers(source, sourceStride, destination, destinationStride, width, height);

        var contrast = Math.Clamp(adjust.Contrast, 0.5, 2.0);
        var brightness = Math.Clamp(adjust.Brightness, -0.5, 0.5);
        var smoothness = Math.Clamp(adjust.Smoothness, 0.0, 1.0);

        Span<byte> lut = stackalloc byte[256];
        for (var i = 0; i < 256; i++)
        {
            var normalized = ((i / 255.0) - 0.5) * contrast + 0.5 + brightness;
            lut[i] = (byte)Math.Clamp(Math.Round(normalized * 255.0), 0, 255);
        }

        if (smoothness <= 1e-4)
        {
            for (var y = 0; y < height; y++)
            {
                var src = source.Slice(y * sourceStride, width * 3);
                var dst = destination.Slice(y * destinationStride, width * 4);
                for (int x = 0, s = 0, d = 0; x < width; x++, s += 3, d += 4)
                {
                    dst[d] = lut[src[s]];
                    dst[d + 1] = lut[src[s + 1]];
                    dst[d + 2] = lut[src[s + 2]];
                    dst[d + 3] = 0xFF;
                }
            }

            return;
        }

        var wCenter = 1.0 - 0.60 * smoothness;
        var wNeighbor = 0.15 * smoothness;

        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * sourceStride;
            var upOffset = (y > 0 ? y - 1 : 0) * sourceStride;
            var downOffset = (y + 1 < height ? y + 1 : height - 1) * sourceStride;
            var dst = destination.Slice(y * destinationStride, width * 4);

            for (int x = 0, d = 0; x < width; x++, d += 4)
            {
                var cIdx = rowOffset + x * 3;
                var lIdx = rowOffset + (x > 0 ? x - 1 : 0) * 3;
                var rIdx = rowOffset + (x + 1 < width ? x + 1 : width - 1) * 3;
                var uIdx = upOffset + x * 3;
                var dIdx = downOffset + x * 3;

                for (var ch = 0; ch < 3; ch++)
                {
                    var blended = source[cIdx + ch] * wCenter +
                                  (source[lIdx + ch] + source[rIdx + ch] + source[uIdx + ch] + source[dIdx + ch]) * wNeighbor;
                    var index = (int)Math.Clamp(Math.Round(blended), 0, 255);
                    dst[d + ch] = lut[index];
                }

                dst[d + 3] = 0xFF;
            }
        }
    }

    private static void ValidateBuffers(
        ReadOnlySpan<byte> source,
        int sourceStride,
        Span<byte> destination,
        int destinationStride,
        int width,
        int height)
    {
        if (sourceStride < width * 3 || destinationStride < width * 4 ||
            source.Length < sourceStride * (height - 1) + width * 3 ||
            destination.Length < destinationStride * (height - 1) + width * 4)
        {
            throw new ArgumentException("Buffer is too small for the frame size.");
        }
    }
}
