namespace GvRv.Core.Models;

/// <summary>
/// Represents a single recorded AVI segment in a local or remote GeoVision archive.
/// </summary>
public sealed record ArchiveSegment(
    int CameraId,
    DateTime StartTime,
    DateTime EndTime,
    string FilePath,
    long FileSizeBytes,
    bool IsRemote = false,
    string? RemoteRecordId = null,
    bool IsDamaged = false)
{
    public TimeSpan Duration => EndTime > StartTime ? EndTime - StartTime : TimeSpan.Zero;
}
