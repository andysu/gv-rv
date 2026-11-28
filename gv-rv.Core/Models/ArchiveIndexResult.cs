using GvRv.Core.Models;

namespace GvRv.Core.Models;

/// <summary>
/// Result of indexing a GeoVision archive directory.
/// </summary>
public sealed record ArchiveIndexResult(
    IReadOnlyList<ArchiveSegment> Segments,
    IReadOnlyList<string> SkippedFiles,
    TimeSpan Elapsed);
