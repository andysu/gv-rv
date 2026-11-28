namespace GvRv.Core.Models;

/// <summary>
/// Represents a single recorded AVI segment in a GeoVision archive.
/// </summary>
public sealed record ArchiveSegment(
    int CameraId,
    DateTime StartTime,
    DateTime EndTime,
    string FilePath,
    long FileSizeBytes)
{
    public TimeSpan Duration => EndTime > StartTime ? EndTime - StartTime : TimeSpan.Zero;
}
