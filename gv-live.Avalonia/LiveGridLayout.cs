namespace GvLive.Avalonia;

/// <summary>Tile count and grid shape, the same rules as the WPF gv-live.</summary>
public static class LiveGridLayout
{
    public const int MaxTiles = 8;

    /// <summary><paramref name="gridMode"/> 0 = Auto (one tile per camera, 4 without cameras), otherwise 1/4/6/8.</summary>
    public static int VisibleTileCount(int gridMode, int cameraCount) =>
        gridMode > 0 ? Math.Min(gridMode, MaxTiles) : cameraCount > 0 ? Math.Clamp(cameraCount, 1, MaxTiles) : 4;

    public static (int Rows, int Columns) Shape(int visibleTiles) => visibleTiles switch
    {
        <= 1 => (1, 1),
        2 => (1, 2),
        <= 4 => (2, 2),
        <= 6 => (2, 3),
        _ => (2, 4)
    };
}
