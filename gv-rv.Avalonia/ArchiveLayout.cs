using GvRv.Core.Models;

namespace GvRv.Avalonia;

public static class ArchiveLayout
{
    public const int MaxTiles = 8;

    /// <summary>Rows and columns of the grid, as in the WPF gv-rv: 1 = 1x1, 4 = 2x2, 8 = 2x4.</summary>
    public static (int Rows, int Columns) Shape(GridLayoutMode mode) => mode switch
    {
        GridLayoutMode.Quad => (2, 2),
        GridLayoutMode.Octa => (2, 4),
        _ => (1, 1)
    };

    /// <summary>Short name of the source for the toolbar: the folder name of a local archive, host:port of a server.</summary>
    public static string SourceTitle(ArchiveSourceKind kind, string displayName) =>
        kind == ArchiveSourceKind.LocalDirectory ? ShortFolderName(displayName) : displayName;

    public static string ShortFolderName(string path)
    {
        var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var name = Path.GetFileName(trimmed);
        return string.IsNullOrEmpty(name) ? path : name;
    }
}

