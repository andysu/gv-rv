namespace GvRv.Core.Services;

/// <summary>
/// Kind of GeoVision frame wrapping, recognised by the 5-byte marker at the start of the frame.
/// </summary>
public enum GeoVisionFrameVariant
{
    /// <summary>No GeoVision marker: the frame is used as it is.</summary>
    None,

    /// <summary>Archive and port 5552 <c>GMP4</c>: marker <c>5F 60 61 62 63</c>, 16 bytes XOR <c>0xA7</c>.</summary>
    Mpeg4,

    /// <summary>
    /// Live 4550/5550 <c>GAVC</c>: marker <c>14 15 16 17 18</c>, 384 bytes XOR <c>0xA7</c>, then a 12-byte trailer
    /// <c>00 00 00 01 xx xx xx 00 xx xx xx 00</c> at the end of the frame.
    /// </summary>
    H264
}

/// <summary>
/// Turns a GeoVision frame into a plain MPEG-4 Part 2 or H.264 Annex B frame that a standard decoder (FFmpeg) accepts:
/// removes the marker, the XOR mask over the start of the bitstream and, for live H.264, the trailer.
/// Frames without a marker are returned as they are. The VFW GeoCodec expects the wrapped form, so frames for it must
/// not be normalized. See <c>docs/archive-format.md</c> (section 4) and <c>docs/remote-live-protocol.md</c> (section 3.1).
/// </summary>
public static class GeoVisionFrameNormalizer
{
    public const int MarkerLength = 5;

    public const int Mpeg4MaskedLength = 16;

    public const int H264MaskedLength = 384;

    public const int H264TrailerLength = 12;

    public const byte MaskKey = 0xA7;

    public static ReadOnlySpan<byte> Mpeg4Marker => [0x5F, 0x60, 0x61, 0x62, 0x63];

    public static ReadOnlySpan<byte> H264Marker => [0x14, 0x15, 0x16, 0x17, 0x18];

    private static ReadOnlySpan<byte> TrailerStart => [0x00, 0x00, 0x00, 0x01];

    public static GeoVisionFrameVariant Detect(ReadOnlySpan<byte> frame)
    {
        if (frame.StartsWith(Mpeg4Marker))
        {
            return GeoVisionFrameVariant.Mpeg4;
        }

        return frame.StartsWith(H264Marker) ? GeoVisionFrameVariant.H264 : GeoVisionFrameVariant.None;
    }

    public static bool HasMarker(ReadOnlySpan<byte> frame) => Detect(frame) != GeoVisionFrameVariant.None;

    /// <summary>Length of the frame after normalization.</summary>
    public static int NormalizedLength(ReadOnlySpan<byte> frame) => Layout(frame).Length;

    /// <summary>Writes the normalized frame to <paramref name="destination"/> and returns the number of bytes written.</summary>
    public static int Normalize(ReadOnlySpan<byte> frame, Span<byte> destination)
    {
        var (variant, length) = Layout(frame);
        if (destination.Length < length)
        {
            throw new ArgumentException($"Destination holds {destination.Length} bytes, {length} needed.", nameof(destination));
        }

        if (variant == GeoVisionFrameVariant.None)
        {
            frame.CopyTo(destination);
            return length;
        }

        frame.Slice(MarkerLength, length).CopyTo(destination);
        Unmask(destination[..length], variant);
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
        var (variant, length) = Layout(frame);
        if (variant == GeoVisionFrameVariant.None)
        {
            return frame;
        }

        var body = frame.Slice(MarkerLength, length);
        Unmask(body, variant);
        return body;
    }

    /// <summary>Variant and length of the bitstream that follows the marker (without the H.264 trailer).</summary>
    private static (GeoVisionFrameVariant Variant, int Length) Layout(ReadOnlySpan<byte> frame)
    {
        var variant = Detect(frame);
        if (variant == GeoVisionFrameVariant.None)
        {
            return (variant, frame.Length);
        }

        var length = frame.Length - MarkerLength;
        if (variant == GeoVisionFrameVariant.H264 &&
            length >= H264TrailerLength &&
            frame[^H264TrailerLength..].StartsWith(TrailerStart))
        {
            length -= H264TrailerLength;
        }

        return (variant, length);
    }

    private static void Unmask(Span<byte> body, GeoVisionFrameVariant variant)
    {
        var masked = Math.Min(variant == GeoVisionFrameVariant.H264 ? H264MaskedLength : Mpeg4MaskedLength, body.Length);
        for (var i = 0; i < masked; i++)
        {
            body[i] ^= MaskKey;
        }
    }
}
