using System.Buffers;

namespace GvRv.Core.Services;

/// <summary>
/// Picture coding type of a compressed video frame.
/// </summary>
public enum VideoFrameKind
{
    Unknown,
    Intra,
    Predicted,
    Bidirectional,
    Sprite
}

/// <summary>
/// Detects key (intra) frames directly from the compressed bitstream, without relying on container flags.
/// Supports MPEG-4 Part 2 (GeoVision <c>GMP4</c>: VOP start code <c>00 00 01 B6</c>, <c>vop_coding_type</c>)
/// and H.264 Annex B (IDR slice, NAL type 5). GeoVision marked frames are normalized first.
/// </summary>
public static class VideoKeyFrameDetector
{
    private static readonly HashSet<string> H264FourCcs = new(StringComparer.OrdinalIgnoreCase)
    {
        "G264", "GAVC", "H264", "AVC1", "X264"
    };

    public static bool IsH264FourCc(string? fourCc) =>
        !string.IsNullOrWhiteSpace(fourCc) && H264FourCcs.Contains(fourCc.Trim());

    /// <summary>
    /// Classifies a frame. When <paramref name="fourCc"/> is not a known H.264 code, MPEG-4 Part 2 is tried first
    /// and H.264 is used as a fallback if no VOP start code is present.
    /// </summary>
    public static VideoFrameKind Classify(ReadOnlySpan<byte> frame, string? fourCc = null)
    {
        if (GeoVisionFrameNormalizer.HasMarker(frame))
        {
            return ClassifyMarked(frame, fourCc);
        }

        return ClassifyPlain(frame, fourCc);
    }

    /// <summary>
    /// A GeoVision marked frame hides its start codes under a XOR mask (<see cref="GeoVisionFrameNormalizer"/>):
    /// classify a normalized copy, so dependent frames are recognised and masked bytes cannot pass for a VOP.
    /// </summary>
    private static VideoFrameKind ClassifyMarked(ReadOnlySpan<byte> frame, string? fourCc)
    {
        var length = GeoVisionFrameNormalizer.NormalizedLength(frame);
        var buffer = ArrayPool<byte>.Shared.Rent(Math.Max(length, 1));
        try
        {
            GeoVisionFrameNormalizer.Normalize(frame, buffer);
            // The live H.264 wrapping says the codec, whatever FourCC the caller passed.
            var codec = GeoVisionFrameNormalizer.Detect(frame) == GeoVisionFrameVariant.H264 ? "H264" : fourCc;
            return ClassifyPlain(buffer.AsSpan(0, length), codec);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static VideoFrameKind ClassifyPlain(ReadOnlySpan<byte> frame, string? fourCc)
    {
        if (frame.Length < 5)
        {
            return VideoFrameKind.Unknown;
        }

        if (IsH264FourCc(fourCc))
        {
            return ClassifyH264(frame);
        }

        var mpeg4 = ClassifyMpeg4(frame);
        return mpeg4 != VideoFrameKind.Unknown ? mpeg4 : ClassifyH264(frame);
    }

    public static bool IsKeyFrame(ReadOnlySpan<byte> frame, string? fourCc = null) =>
        Classify(frame, fourCc) == VideoFrameKind.Intra;

    /// <summary>
    /// MPEG-4 Part 2: the first VOP start code <c>00 00 01 B6</c>; the next two bits are <c>vop_coding_type</c>
    /// (0 = I, 1 = P, 2 = B, 3 = S). VOS/VO/VOL/GOV headers before it are skipped.
    /// </summary>
    public static VideoFrameKind ClassifyMpeg4(ReadOnlySpan<byte> frame)
    {
        for (var i = 0; i + 4 < frame.Length; i++)
        {
            if (frame[i] == 0x00 && frame[i + 1] == 0x00 && frame[i + 2] == 0x01 && frame[i + 3] == 0xB6)
            {
                return (frame[i + 4] >> 6) switch
                {
                    0 => VideoFrameKind.Intra,
                    1 => VideoFrameKind.Predicted,
                    2 => VideoFrameKind.Bidirectional,
                    _ => VideoFrameKind.Sprite
                };
            }
        }

        return VideoFrameKind.Unknown;
    }

    /// <summary>
    /// H.264 Annex B: an IDR slice (NAL type 5) marks a key frame; a non-IDR slice (type 1) a dependent frame.
    /// SPS/PPS/SEI units before the slice are skipped.
    /// </summary>
    public static VideoFrameKind ClassifyH264(ReadOnlySpan<byte> frame)
    {
        var sawNonIdrSlice = false;
        for (var i = 0; i + 3 < frame.Length; i++)
        {
            if (frame[i] != 0x00 || frame[i + 1] != 0x00 || frame[i + 2] != 0x01)
            {
                continue;
            }

            var header = frame[i + 3];
            if ((header & 0x80) != 0)
            {
                continue; // forbidden_zero_bit set: not a valid NAL header
            }

            var nalType = header & 0x1F;
            if (nalType == 5)
            {
                return VideoFrameKind.Intra;
            }

            if (nalType == 1)
            {
                sawNonIdrSlice = true;
            }

            i += 3;
        }

        return sawNonIdrSlice ? VideoFrameKind.Predicted : VideoFrameKind.Unknown;
    }
}
