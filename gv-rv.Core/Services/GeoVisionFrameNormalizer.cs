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
    /// Live 4550/5550 <c>GAVC</c>: marker <c>14 15 16 17 18</c>, 384 bytes XOR <c>0xA7</c>, a 12-byte trailer after
    /// the slice. The picture is stored bottom-up.
    /// </summary>
    H264Live,

    /// <summary>
    /// Archive and port 5552 <c>GAVC</c>: marker <c>AF B0 B1 B2 B3</c>, 384 bytes XOR <c>0xA7</c>, a trailer of
    /// varying length after the slice (24 bytes, 56 in key frames). The picture is stored top-down.
    /// </summary>
    H264Archive
}

/// <summary>
/// Turns a GeoVision frame into a plain MPEG-4 Part 2 or H.264 Annex B frame that a standard decoder (FFmpeg) accepts:
/// removes the marker, the XOR mask over the start of the bitstream and, for H.264, the trailer. An H.264 frame holds
/// exactly one slice; everything from the next start code after it is GeoVision data (a NAL unit cannot contain a
/// start code, so the boundary is exact). An H.264 frame whose slice is shorter than the masked length (small
/// predicted frames of a dark, still picture) comes without the mask: such a frame already starts with a start code
/// and is not unmasked (item 77). Frames without a marker are returned as they are. The VFW GeoCodec expects
/// the wrapped form, so frames for it must not be normalized. See <c>docs/archive-format.md</c> (section 4) and
/// <c>docs/remote-live-protocol.md</c> (section 3.1).
/// </summary>
public static class GeoVisionFrameNormalizer
{
    public const int MarkerLength = 5;

    public const int Mpeg4MaskedLength = 16;

    public const int H264MaskedLength = 384;

    public const byte MaskKey = 0xA7;

    public static ReadOnlySpan<byte> Mpeg4Marker => [0x5F, 0x60, 0x61, 0x62, 0x63];

    public static ReadOnlySpan<byte> H264LiveMarker => [0x14, 0x15, 0x16, 0x17, 0x18];

    public static ReadOnlySpan<byte> H264ArchiveMarker => [0xAF, 0xB0, 0xB1, 0xB2, 0xB3];

    private static ReadOnlySpan<byte> StartCode => [0x00, 0x00, 0x01];

    public static GeoVisionFrameVariant Detect(ReadOnlySpan<byte> frame)
    {
        if (frame.StartsWith(Mpeg4Marker))
        {
            return GeoVisionFrameVariant.Mpeg4;
        }

        if (frame.StartsWith(H264LiveMarker))
        {
            return GeoVisionFrameVariant.H264Live;
        }

        return frame.StartsWith(H264ArchiveMarker) ? GeoVisionFrameVariant.H264Archive : GeoVisionFrameVariant.None;
    }

    public static bool HasMarker(ReadOnlySpan<byte> frame) => Detect(frame) != GeoVisionFrameVariant.None;

    public static bool IsH264(GeoVisionFrameVariant variant) =>
        variant is GeoVisionFrameVariant.H264Live or GeoVisionFrameVariant.H264Archive;

    /// <summary>
    /// Buffer size enough for the normalized frame. The exact length (an H.264 trailer is found only after unmasking)
    /// is returned by <see cref="Normalize(ReadOnlySpan{byte}, Span{byte})"/>.
    /// </summary>
    public static int MaxNormalizedLength(ReadOnlySpan<byte> frame) =>
        HasMarker(frame) ? frame.Length - MarkerLength : frame.Length;

    /// <summary>Writes the normalized frame to <paramref name="destination"/> and returns the number of bytes written.</summary>
    public static int Normalize(ReadOnlySpan<byte> frame, Span<byte> destination)
    {
        var variant = Detect(frame);
        var length = MaxNormalizedLength(frame);
        if (destination.Length < length)
        {
            throw new ArgumentException($"Destination holds {destination.Length} bytes, {length} needed.", nameof(destination));
        }

        if (variant == GeoVisionFrameVariant.None)
        {
            frame.CopyTo(destination);
            return length;
        }

        var body = destination[..length];
        frame[MarkerLength..].CopyTo(body);
        return Unwrap(body, variant);
    }

    public static byte[] Normalize(ReadOnlySpan<byte> frame)
    {
        var buffer = new byte[MaxNormalizedLength(frame)];
        var length = Normalize(frame, buffer);
        return length == buffer.Length ? buffer : buffer[..length];
    }

    /// <summary>Normalizes the frame in its own buffer and returns the slice that holds the result.</summary>
    public static Span<byte> NormalizeInPlace(Span<byte> frame)
    {
        var variant = Detect(frame);
        if (variant == GeoVisionFrameVariant.None)
        {
            return frame;
        }

        var body = frame[MarkerLength..];
        return body[..Unwrap(body, variant)];
    }

    /// <summary>Unmasks the bitstream after the marker and returns its length without the H.264 trailer.</summary>
    private static int Unwrap(Span<byte> body, GeoVisionFrameVariant variant)
    {
        // A masked bitstream starts with a masked start code; a bitstream that starts with a plain one has no mask.
        var masked = StartsWithStartCode(body) ? 0 : Math.Min(IsH264(variant) ? H264MaskedLength : Mpeg4MaskedLength, body.Length);
        for (var i = 0; i < masked; i++)
        {
            body[i] ^= MaskKey;
        }

        return IsH264(variant) ? LengthThroughFirstSlice(body) : body.Length;
    }

    private static bool StartsWithStartCode(ReadOnlySpan<byte> body) =>
        body.StartsWith(StartCode) || (body.Length > StartCode.Length && body[0] == 0 && body[1..].StartsWith(StartCode));

    /// <summary>
    /// Length of an H.264 Annex B stream up to the end of its first slice (NAL type 1 or 5): the next start code and the
    /// zero bytes before it begin the GeoVision trailer. Without a slice, or without anything after it, the whole stream.
    /// </summary>
    private static int LengthThroughFirstSlice(ReadOnlySpan<byte> stream)
    {
        var position = 0;
        var inSlice = false;
        while (true)
        {
            var found = stream[position..].IndexOf(StartCode);
            if (found < 0)
            {
                return stream.Length;
            }

            var startCode = position + found;
            if (inSlice)
            {
                var end = startCode;
                while (end > 0 && stream[end - 1] == 0)
                {
                    end--;
                }

                return end;
            }

            var header = startCode + StartCode.Length;
            if (header >= stream.Length)
            {
                return stream.Length;
            }

            var nal = stream[header];
            var type = nal & 0x1F;
            inSlice = (nal & 0x80) == 0 && type is 1 or 5;
            position = header;
        }
    }
}
