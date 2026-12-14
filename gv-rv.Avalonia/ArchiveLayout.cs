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

    /// <summary>Speed as in the WPF buttons: 1/2x, 1x, 2x, 4x, 8x.</summary>
    public static string SpeedText(double speed) => speed == 0.5
        ? "1/2x"
        : speed.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + "x";

    /// <summary>Suggested name of a saved recording: camera and start time, as in the Windows application.</summary>
    public static string ClipFileName(int cameraId, DateTime start) => $"Cam{cameraId:D2}_{start:yyyy-MM-dd_HH-mm-ss}.avi";

    /// <summary>Suggested name of a saved frame: camera and the time of the frame.</summary>
    public static string FrameFileName(int cameraId, DateTime frameTime) => $"Cam{cameraId:D2}_{frameTime:yyyy-MM-dd_HH-mm-ss}.png";

    /// <summary>Position in a segment: mm:ss, or h:mm:ss from one hour.</summary>
    public static string ClipTime(TimeSpan time)
    {
        var seconds = TimeSpan.FromSeconds(Math.Floor(Math.Max(0, time.TotalSeconds)));
        return seconds.TotalHours >= 1 ? seconds.ToString(@"h\:mm\:ss") : seconds.ToString(@"mm\:ss");
    }
}
