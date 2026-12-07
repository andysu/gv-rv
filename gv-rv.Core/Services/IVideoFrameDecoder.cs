namespace GvRv.Core.Services;

/// <summary>
/// Decodes compressed video frames of one stream into top-down BGR24 pixels.
/// Implemented by <see cref="VfwFrameDecoder"/>; tests use fakes.
/// </summary>
public interface IVideoFrameDecoder : IDisposable
{
    int Width { get; }

    int Height { get; }

    /// <summary>Bytes per output row (BGR24, 4-byte aligned).</summary>
    int OutputStride { get; }

    /// <summary>Size of the output buffer required by <see cref="TryDecode"/>.</summary>
    int OutputSize { get; }

    /// <summary>Decodes one frame into <paramref name="output"/> (top-down BGR24). Returns false when the frame cannot be decoded.</summary>
    bool TryDecode(ReadOnlySpan<byte> compressedFrame, Span<byte> output);
}
