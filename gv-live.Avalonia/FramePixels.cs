namespace GvLive.Avalonia;

public static class FramePixels
{
    /// <summary>Top-down BGR24 rows to opaque BGRA8888 rows (the <c>WriteableBitmap</c> format).</summary>
    public static void Bgr24ToBgra(ReadOnlySpan<byte> source, int sourceStride, Span<byte> destination, int destinationStride, int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            return;
        }

        if (sourceStride < width * 3 || destinationStride < width * 4 ||
            source.Length < sourceStride * (height - 1) + width * 3 ||
            destination.Length < destinationStride * (height - 1) + width * 4)
        {
            throw new ArgumentException("Buffer is too small for the frame size.");
        }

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
}
