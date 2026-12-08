using System.Globalization;

namespace GvLive.Avalonia;

/// <summary>Short OSD texts of a tile: camera number, resolution, short date and time.</summary>
public static class LiveOsd
{
    public static string CameraNumber(int zeroBasedIndex) => (zeroBasedIndex + 1).ToString(CultureInfo.InvariantCulture);

    public static string Resolution(int width, int height) =>
        string.Create(CultureInfo.InvariantCulture, $"{width}×{height}");

    /// <summary><c>08.12 10:23:57</c>; a narrow tile shows the time only.</summary>
    public static string Timestamp(DateTime time, bool narrow) =>
        time.ToString(narrow ? "HH:mm:ss" : "dd.MM HH:mm:ss", CultureInfo.InvariantCulture);
}
