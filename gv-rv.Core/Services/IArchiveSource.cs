using GvRv.Core.Models;

namespace GvRv.Core.Services;

/// <summary>
/// Abstraction over an archive source (local/SMB folder or Remote ViewLog server).
/// </summary>
public interface IArchiveSource
{
    ArchiveSourceKind Kind { get; }

    string DisplayName { get; }

    Task<ArchiveIndexResult> LoadIndexAsync(CancellationToken cancellationToken = default);

    Task<string> MaterializeSegmentAsync(ArchiveSegment segment, CancellationToken cancellationToken = default);
}
