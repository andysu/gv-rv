namespace GvRv.Core.Services;

/// <summary>
/// Single video frame received from GeoVision VLSvr /rpb stream.
/// </summary>
public readonly record struct RemoteVideoFrame(byte[] Data, bool IsKeyFrame, DateTime Timestamp);

/// <summary>
/// Writes raw GeoVision video frames and a 40-byte BITMAPINFOHEADER into a playable RIFF/AVI file.
/// </summary>
public static class AviMuxer
{
    public static void WriteAvi(
        string outputPath,
        ReadOnlySpan<byte> bitmapInfoHeader40,
        IReadOnlyList<RemoteVideoFrame> frames,
        double fps = 15.0)
    {
        if (bitmapInfoHeader40.Length < 40)
        {
            throw new ArgumentException("BITMAPINFOHEADER must be at least 40 bytes.", nameof(bitmapInfoHeader40));
        }

        if (frames.Count == 0)
        {
            throw new ArgumentException("At least one video frame is required.", nameof(frames));
        }

        using var writer = ProgressiveAviWriter.Create(outputPath, bitmapInfoHeader40, fps);
        foreach (var frame in frames)
        {
            writer.WriteFrame(frame.Data, frame.IsKeyFrame);
        }

        writer.Complete();
    }
}
