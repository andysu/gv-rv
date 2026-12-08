namespace GvRv.UI;

public readonly record struct VideoAdjustOptions(
    double Brightness = 0.0,
    double Contrast = 1.0,
    double Smoothness = 0.0,
    bool Enabled = true,
    bool Deinterlace = false,
    double Sharpness = 0.0,
    double Shadows = 0.0,
    double TemporalDnr = 0.0,
    double LocalContrast = 0.0)
{
    public static VideoAdjustOptions Default => new();

    public static VideoAdjustOptions NightPreset => new(
        Brightness: 0.04,
        Contrast: 1.18,
        Smoothness: 0.0,
        Enabled: true,
        Deinterlace: true,
        Sharpness: 0.60,
        Shadows: 0.35,
        TemporalDnr: 0.55,
        LocalContrast: 0.65);

    public bool IsIdentity =>
        !Enabled ||
        (Math.Abs(Brightness) < 1e-4 &&
         Math.Abs(Contrast - 1.0) < 1e-4 &&
         Smoothness <= 1e-4 &&
         !Deinterlace &&
         Sharpness <= 1e-4 &&
         Shadows <= 1e-4 &&
         TemporalDnr <= 1e-4 &&
         LocalContrast <= 1e-4);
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

    /// <summary>
    /// Top-down BGR24 rows to BGRA8888 with optional realtime filtering:
    /// adaptive deinterlacing, edge-aware contour sharpening, smoothing, shadow lift, brightness, and contrast.
    /// </summary>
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
        var sharpness = Math.Clamp(adjust.Sharpness, 0.0, 1.0);
        var shadows = Math.Clamp(adjust.Shadows, 0.0, 1.0);

        Span<byte> lut = stackalloc byte[256];
        var gamma = 1.0 / (1.0 + shadows * 1.35);
        for (var i = 0; i < 256; i++)
        {
            var v = i / 255.0;
            if (shadows > 1e-4 && v > 0.0)
            {
                v = Math.Pow(v, gamma);
            }

            var normalized = (v - 0.5) * contrast + 0.5 + brightness;
            lut[i] = (byte)Math.Clamp(Math.Round(normalized * 255.0), 0, 255);
        }

        var useSpatial = adjust.Deinterlace || smoothness > 1e-4 || sharpness > 1e-4;
        if (!useSpatial)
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

        // Fixed-point (Q8) weights for fast integer realtime filtering.
        var applySmooth = smoothness > 1e-4;
        var applySharp = sharpness > 1e-4;
        var wCenter = (int)Math.Round((1.0 - 0.60 * smoothness) * 256.0);
        var wNeighbor = 256 - wCenter; // divided across 4 neighbors via >> 2
        var sharpGain = (int)Math.Round(sharpness * 140.0); // ~0.55 max Laplacian boost
        const int SharpNoiseDeadzone = 12;
        const int DeinterlaceCombingThreshold = 14;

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
                    int c = source[cIdx + ch];
                    int u = source[uIdx + ch];
                    int dn = source[dIdx + ch];

                    if (adjust.Deinterlace)
                    {
                        var avgV = (u + dn + 1) >> 1;
                        var diffCenter = Math.Abs(c - avgV);
                        var diffVert = Math.Abs(u - dn);
                        if (diffCenter > DeinterlaceCombingThreshold && diffCenter > diffVert)
                        {
                            c = avgV;
                        }
                    }

                    int val = c;
                    if (applySmooth)
                    {
                        var avg4 = (source[lIdx + ch] + source[rIdx + ch] + u + dn + 2) >> 2;
                        val = (c * wCenter + avg4 * wNeighbor + 128) >> 8;
                    }

                    if (applySharp)
                    {
                        var lap = (c << 2) - (source[lIdx + ch] + source[rIdx + ch] + u + dn);
                        var absLap = Math.Abs(lap);
                        if (absLap > SharpNoiseDeadzone)
                        {
                            var excess = lap > 0 ? absLap - SharpNoiseDeadzone : -(absLap - SharpNoiseDeadzone);
                            val += (excess * sharpGain) >> 8;
                        }
                    }

                    if ((uint)val > 255u)
                    {
                        val = val < 0 ? 0 : 255;
                    }

                    dst[d + ch] = lut[val];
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
