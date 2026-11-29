using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;

namespace GvRv.Core.Services;

/// <summary>
/// Parses camera ID and recording start timestamp from GeoVision archive paths and filenames.
/// </summary>
public static partial class GeoVisionFileNameParser
{
    private static readonly char[] PathSeparators = { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar };

    public sealed record ParsedSegmentInfo(int CameraId, DateTime StartTime);

    internal readonly record struct DirectoryMetadata(int CameraId, DateTime? Date);

    public static bool TryParse(string filePath, out ParsedSegmentInfo? info) =>
        TryParse(filePath, directoryCache: null, out info);

    internal static bool TryParse(
        string filePath,
        ConcurrentDictionary<string, DirectoryMetadata>? directoryCache,
        out ParsedSegmentInfo? info)
    {
        info = null;
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return false;
        }

        if (!filePath.EndsWith(".avi", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var fileName = Path.GetFileNameWithoutExtension(filePath);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return false;
        }

        var directory = Path.GetDirectoryName(filePath);
        if (!TryExtractCameraId(fileName, directory, directoryCache, out var cameraId))
        {
            return false;
        }

        if (!TryExtractStartTime(fileName, directory, directoryCache, out var startTime))
        {
            return false;
        }

        info = new ParsedSegmentInfo(cameraId, startTime);
        return true;
    }

    private static DirectoryMetadata GetDirectoryMetadata(
        string? directory,
        ConcurrentDictionary<string, DirectoryMetadata>? directoryCache)
    {
        if (string.IsNullOrEmpty(directory))
        {
            return default;
        }

        if (directoryCache is not null && directoryCache.TryGetValue(directory, out var cached))
        {
            return cached;
        }

        var camId = 0;
        DateTime? date = null;
        var segments = directory.Split(PathSeparators, StringSplitOptions.RemoveEmptyEntries);
        for (var i = segments.Length - 1; i >= 0; i--)
        {
            if (camId == 0)
            {
                var dirMatch = CameraExactRegex().Match(segments[i]);
                if (dirMatch.Success &&
                    int.TryParse(dirMatch.Groups[1].ValueSpan, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedCam) &&
                    parsedCam > 0)
                {
                    camId = parsedCam;
                }
            }

            if (!date.HasValue)
            {
                var sepMatch = DateSeparatedRegex().Match(segments[i]);
                if (sepMatch.Success && TryBuildDate(sepMatch.Groups[1].ValueSpan, sepMatch.Groups[2].ValueSpan, sepMatch.Groups[3].ValueSpan, out var d1))
                {
                    date = d1;
                }
                else
                {
                    var compactMatch = DateCompactRegex().Match(segments[i]);
                    if (compactMatch.Success && TryBuildDate(compactMatch.Groups[1].ValueSpan, compactMatch.Groups[2].ValueSpan, compactMatch.Groups[3].ValueSpan, out var d2))
                    {
                        date = d2;
                    }
                }
            }

            if (camId > 0 && date.HasValue)
            {
                break;
            }
        }

        var meta = new DirectoryMetadata(camId, date);
        directoryCache?.TryAdd(directory, meta);
        return meta;
    }

    private static bool TryExtractCameraId(
        string fileName,
        string? directory,
        ConcurrentDictionary<string, DirectoryMetadata>? directoryCache,
        out int cameraId)
    {
        cameraId = 0;

        var fileMatch = CameraRegex().Match(fileName);
        if (fileMatch.Success && int.TryParse(fileMatch.Groups[1].ValueSpan, NumberStyles.Integer, CultureInfo.InvariantCulture, out cameraId) && cameraId > 0)
        {
            return true;
        }

        var dirCam = GetDirectoryMetadata(directory, directoryCache).CameraId;
        if (dirCam > 0)
        {
            cameraId = dirCam;
            return true;
        }

        return false;
    }

    private static bool TryExtractStartTime(
        string fileName,
        string? directory,
        ConcurrentDictionary<string, DirectoryMetadata>? directoryCache,
        out DateTime startTime)
    {
        startTime = default;

        // 1. Full date+time in filename with separators: 2026-11-28_14-22-40 or 2026_11_28_14_22_40
        var sepMatch = FullDateTimeSeparatedRegex().Match(fileName);
        if (sepMatch.Success && TryBuildDateTime(
                sepMatch.Groups[1].ValueSpan, sepMatch.Groups[2].ValueSpan, sepMatch.Groups[3].ValueSpan,
                sepMatch.Groups[4].ValueSpan, sepMatch.Groups[5].ValueSpan, sepMatch.Groups[6].ValueSpan,
                out startTime))
        {
            return true;
        }

        // 2. Compact date+time in filename: 20261128_142240 or 20261128142240 (with optional trailing digits)
        var compactMatch = FullDateTimeCompactRegex().Match(fileName);
        if (compactMatch.Success && TryBuildDateTime(
                compactMatch.Groups[1].ValueSpan, compactMatch.Groups[2].ValueSpan, compactMatch.Groups[3].ValueSpan,
                compactMatch.Groups[4].ValueSpan, compactMatch.Groups[5].ValueSpan, compactMatch.Groups[6].ValueSpan,
                out startTime))
        {
            return true;
        }

        // 3. Date from parent directory + time from filename
        var dirDate = GetDirectoryMetadata(directory, directoryCache).Date;
        if (dirDate.HasValue && TryExtractTimeFromFileName(fileName, out var time))
        {
            startTime = dirDate.Value.Add(time);
            return true;
        }

        return false;
    }

    private static bool TryExtractTimeFromFileName(string fileName, out TimeSpan time)
    {
        time = default;

        var sepMatch = TimeSeparatedRegex().Match(fileName);
        if (sepMatch.Success && TryBuildTime(sepMatch.Groups[1].ValueSpan, sepMatch.Groups[2].ValueSpan, sepMatch.Groups[3].ValueSpan, out time))
        {
            return true;
        }

        var compactMatch = TimeCompactRegex().Match(fileName);
        if (compactMatch.Success && TryBuildTime(compactMatch.Groups[1].ValueSpan, compactMatch.Groups[2].ValueSpan, compactMatch.Groups[3].ValueSpan, out time))
        {
            return true;
        }

        return false;
    }

    private static bool TryBuildDate(ReadOnlySpan<char> yearStr, ReadOnlySpan<char> monthStr, ReadOnlySpan<char> dayStr, out DateTime date)
    {
        date = default;
        if (!int.TryParse(yearStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var year) ||
            !int.TryParse(monthStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var month) ||
            !int.TryParse(dayStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var day))
        {
            return false;
        }

        if (year < 1995 || year > 2100 || month < 1 || month > 12 || day < 1 || day > DateTime.DaysInMonth(year, month))
        {
            return false;
        }

        date = new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Local);
        return true;
    }

    private static bool TryBuildTime(ReadOnlySpan<char> hourStr, ReadOnlySpan<char> minStr, ReadOnlySpan<char> secStr, out TimeSpan time)
    {
        time = default;
        if (!int.TryParse(hourStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var hour) ||
            !int.TryParse(minStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var minute) ||
            !int.TryParse(secStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var second))
        {
            return false;
        }

        if (hour < 0 || hour > 23 || minute < 0 || minute > 59 || second < 0 || second > 59)
        {
            return false;
        }

        time = new TimeSpan(hour, minute, second);
        return true;
    }

    private static bool TryBuildDateTime(
        ReadOnlySpan<char> yearStr, ReadOnlySpan<char> monthStr, ReadOnlySpan<char> dayStr,
        ReadOnlySpan<char> hourStr, ReadOnlySpan<char> minStr, ReadOnlySpan<char> secStr,
        out DateTime dateTime)
    {
        dateTime = default;
        if (!TryBuildDate(yearStr, monthStr, dayStr, out var date) || !TryBuildTime(hourStr, minStr, secStr, out var time))
        {
            return false;
        }

        dateTime = date.Add(time);
        return true;
    }

    [GeneratedRegex(@"(?:^|[_\-\s])(?:Cam|CH)0*(\d{1,2})(?=[_\-\s]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex CameraRegex();

    [GeneratedRegex(@"^(?:Cam|CH)0*(\d{1,2})$", RegexOptions.IgnoreCase)]
    private static partial Regex CameraExactRegex();

    [GeneratedRegex(@"(20\d{2})[-_](\d{2})[-_](\d{2})[-_T\s](\d{2})[-_:](\d{2})[-_:](\d{2})")]
    private static partial Regex FullDateTimeSeparatedRegex();

    [GeneratedRegex(@"(20\d{2})(\d{2})(\d{2})[-_]?(\d{2})(\d{2})(\d{2})")]
    private static partial Regex FullDateTimeCompactRegex();

    [GeneratedRegex(@"(20\d{2})[-_](\d{2})[-_](\d{2})")]
    private static partial Regex DateSeparatedRegex();

    [GeneratedRegex(@"(20\d{2})(\d{2})(\d{2})")]
    private static partial Regex DateCompactRegex();

    [GeneratedRegex(@"(?:^|[^\d])(\d{2})[-_](\d{2})[-_](\d{2})(?:$|[^\d])")]
    private static partial Regex TimeSeparatedRegex();

    [GeneratedRegex(@"(?:^|[^\d])(\d{2})(\d{2})(\d{2})(?:$|[^\d])")]
    private static partial Regex TimeCompactRegex();
}
