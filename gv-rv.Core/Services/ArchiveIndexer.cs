using System.Diagnostics;
using GvRv.Core.Models;

namespace GvRv.Core.Services;

/// <summary>
/// Scans a GeoVision archive directory without opening video files and builds a sorted segment index.
/// </summary>
public sealed class ArchiveIndexer
{
    public static readonly TimeSpan DefaultSegmentDuration = TimeSpan.FromMinutes(3);

    private readonly TimeSpan _defaultSegmentDuration;

    public ArchiveIndexer(TimeSpan? defaultSegmentDuration = null)
    {
        var duration = defaultSegmentDuration ?? DefaultSegmentDuration;
        if (duration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(defaultSegmentDuration), "Segment duration must be positive.");
        }

        _defaultSegmentDuration = duration;
    }

    public Task<ArchiveIndexResult> IndexAsync(string rootDirectory, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory))
        {
            throw new ArgumentException("Archive root directory must not be empty.", nameof(rootDirectory));
        }

        return Task.Run(() => IndexInternal(rootDirectory, cancellationToken), cancellationToken);
    }

    private ArchiveIndexResult IndexInternal(string rootDirectory, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(rootDirectory))
        {
            throw new DirectoryNotFoundException($"Archive directory not found: {rootDirectory}");
        }

        var sw = Stopwatch.StartNew();
        var rawSegments = new List<(int CameraId, DateTime StartTime, string FilePath, long SizeBytes)>();
        var skippedFiles = new List<string>();

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.System | FileAttributes.Hidden
        };

        var rootInfo = new DirectoryInfo(rootDirectory);
        foreach (var file in rootInfo.EnumerateFiles("*.avi", options))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (file.Length <= 0)
            {
                skippedFiles.Add(file.FullName);
                continue;
            }

            if (!GeoVisionFileNameParser.TryParse(file.FullName, out var parsed) || parsed is null)
            {
                skippedFiles.Add(file.FullName);
                continue;
            }

            rawSegments.Add((parsed.CameraId, parsed.StartTime, file.FullName, file.Length));
        }

        rawSegments.Sort(static (a, b) =>
        {
            var camCmp = a.CameraId.CompareTo(b.CameraId);
            if (camCmp != 0)
            {
                return camCmp;
            }

            var timeCmp = a.StartTime.CompareTo(b.StartTime);
            return timeCmp != 0 ? timeCmp : string.Compare(a.FilePath, b.FilePath, StringComparison.OrdinalIgnoreCase);
        });

        var segments = new List<ArchiveSegment>(rawSegments.Count);
        for (var i = 0; i < rawSegments.Count; i++)
        {
            var current = rawSegments[i];
            var endTime = current.StartTime.Add(_defaultSegmentDuration);

            if (i + 1 < rawSegments.Count && rawSegments[i + 1].CameraId == current.CameraId)
            {
                var nextStart = rawSegments[i + 1].StartTime;
                if (nextStart > current.StartTime && nextStart < endTime)
                {
                    endTime = nextStart;
                }
            }

            segments.Add(new ArchiveSegment(
                current.CameraId,
                current.StartTime,
                endTime,
                current.FilePath,
                current.SizeBytes));
        }

        sw.Stop();
        return new ArchiveIndexResult(segments, skippedFiles, sw.Elapsed);
    }
}
