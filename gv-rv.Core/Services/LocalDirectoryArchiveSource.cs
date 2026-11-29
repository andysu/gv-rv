using GvRv.Core.Models;

namespace GvRv.Core.Services;

/// <summary>
/// Archive source backed by a local disk or SMB directory scanned via <see cref="ArchiveIndexer"/>.
/// </summary>
public sealed class LocalDirectoryArchiveSource : IArchiveSource
{
    private readonly string _rootDirectory;
    private readonly ArchiveIndexer _indexer;
    private readonly AviRepairService _repairService;

    public LocalDirectoryArchiveSource(
        string rootDirectory,
        ArchiveIndexer? indexer = null,
        AviRepairService? repairService = null)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory))
        {
            throw new ArgumentException("Archive root directory must not be empty.", nameof(rootDirectory));
        }

        _rootDirectory = rootDirectory;
        _indexer = indexer ?? new ArchiveIndexer();
        _repairService = repairService ?? new AviRepairService();
    }

    public ArchiveSourceKind Kind => ArchiveSourceKind.LocalDirectory;

    public string DisplayName => _rootDirectory;

    public Task<ArchiveIndexResult> LoadIndexAsync(CancellationToken cancellationToken = default)
    {
        return _indexer.IndexAsync(_rootDirectory, cancellationToken);
    }

    public Task<string> MaterializeSegmentAsync(ArchiveSegment segment, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(segment);
        return _repairService.EnsurePlayablePathAsync(segment.FilePath, cancellationToken);
    }
}
