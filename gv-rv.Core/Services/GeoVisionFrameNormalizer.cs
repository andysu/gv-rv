namespace GvRv.Core.Services;

/// <summary>
/// Turns a GeoVision <c>GMP4</c> archive frame into a plain MPEG-4 Part 2 frame that a standard decoder (FFmpeg
/// <c>mpeg4</c>) accepts. A marked frame is the 5-byte marker <c>5F 60 61 62 63</c>, then 16 bytes XOR <c>0xA7</c>
/// (the start of the VO/VOL/VOP headers), then the rest of the bitstream unchanged. Frames without the marker are
/// returned as they are. The VFW GeoCodec expects the marked form, so frames for it must not be normalized.
/// See <c>docs/archive-format.md</c>, section 4.
/// </summary>
public static class GeoVisionFrameNormalizer
{
    public const int MarkerLength = 5;

    public const int MaskedLength = 16;

    public const byte MaskKey = 0xA7;

    public static ReadOnlySpan<byte> Marker => [0x5F, 0x60, 0x61, 0x62, 0x63];

    public static bool HasMarker(ReadOnlySpan<byte> frame) => frame.StartsWith(Marker);

    /// <summary>Length of the frame after normalization.</summary>
    public static int NormalizedLength(ReadOnlySpan<byte> frame) =>
        HasMarker(frame) ? frame.Length - MarkerLength : frame.Length;

    /// <summary>Writes the normalized frame to <paramref name="destination"/> and returns the number of bytes written.</summary>
    public static int Normalize(ReadOnlySpan<byte> frame, Span<byte> destination)
    {
        var length = NormalizedLength(frame);
        if (destination.Length < length)
        {
            throw new ArgumentException($"Destination holds {destination.Length} bytes, {length} needed.", nameof(destination));
        }

        if (!HasMarker(frame))
        {
            frame.CopyTo(destination);
            return length;
        }

        frame[MarkerLength..].CopyTo(destination);
        Unmask(destination[..length]);
        return length;
    }

    public static byte[] Normalize(ReadOnlySpan<byte> frame)
    {
        var result = new byte[NormalizedLength(frame)];
        Normalize(frame, result);
        return result;
    }

    /// <summary>Normalizes the frame in its own buffer and returns the slice that holds the result.</summary>
    public static Span<byte> NormalizeInPlace(Span<byte> frame)
    {
        if (!HasMarker(frame))
        {
            return frame;
        }

        var body = frame[MarkerLength..];
        Unmask(body);
        return body;
    }

    private static void Unmask(Span<byte> body)
    {
        var masked = Math.Min(MaskedLength, body.Length);
        for (var i = 0; i < masked; i++)
        {
            body[i] ^= MaskKey;
        }
    }
}
