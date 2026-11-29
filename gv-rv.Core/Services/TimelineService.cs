using GvRv.Core.Models;

namespace GvRv.Core.Services;

/// <summary>
/// Provides O(log N) timeline lookup, day filtering, and seamless next/previous segment navigation.
/// </summary>
public sealed class TimelineService
{
    private readonly Dictionary<int, ArchiveSegment[]> _segmentsByCamera = new();
    private readonly Dictionary<int, DateOnly[]> _datesByCamera = new();
    private readonly DateOnly[] _allDates;
    private readonly int[] _cameraIds;

    public TimelineService(IEnumerable<ArchiveSegment> segments)
    {
        ArgumentNullException.ThrowIfNull(segments);

        var allDates = new SortedSet<DateOnly>();
        foreach (var group in segments.GroupBy(static s => s.CameraId))
        {
            var sorted = group
                .OrderBy(static s => s.StartTime)
                .ThenBy(static s => s.FilePath, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            _segmentsByCamera[group.Key] = sorted;

            var camDates = new SortedSet<DateOnly>();
            AddDatesForSegments(sorted, camDates);
            _datesByCamera[group.Key] = camDates.ToArray();
            foreach (var d in camDates)
            {
                allDates.Add(d);
            }
        }

        _allDates = allDates.ToArray();
        _cameraIds = _segmentsByCamera.Keys.Order().ToArray();
    }

    public IReadOnlyList<int> GetAvailableCameras() => _cameraIds;

    public IReadOnlyList<DateOnly> GetAvailableDates(int? cameraId = null)
    {
        if (cameraId.HasValue)
        {
            return _datesByCamera.TryGetValue(cameraId.Value, out var camDates)
                ? camDates
                : Array.Empty<DateOnly>();
        }

        return _allDates;
    }

    public IReadOnlyList<ArchiveSegment> GetSegmentsForDay(int cameraId, DateOnly date)
    {
        if (!_segmentsByCamera.TryGetValue(cameraId, out var camSegments) || camSegments.Length == 0)
        {
            return Array.Empty<ArchiveSegment>();
        }

        var dayStart = date.ToDateTime(TimeOnly.MinValue);
        var dayEnd = dayStart.AddDays(1);

        var startIdx = FindCandidateIndex(camSegments, dayStart);
        if (startIdx < 0)
        {
            startIdx = 0;
        }
        else
        {
            while (startIdx > 0 && camSegments[startIdx - 1].EndTime > dayStart)
            {
                startIdx--;
            }
        }

        List<ArchiveSegment>? result = null;
        for (var i = startIdx; i < camSegments.Length; i++)
        {
            var seg = camSegments[i];
            if (seg.StartTime >= dayEnd)
            {
                break;
            }

            if (seg.EndTime > dayStart)
            {
                result ??= new List<ArchiveSegment>();
                result.Add(seg);
            }
        }

        return result is null ? Array.Empty<ArchiveSegment>() : result;
    }

    public TimelinePosition? FindPositionAt(int cameraId, DateTime targetTime)
    {
        if (!_segmentsByCamera.TryGetValue(cameraId, out var camSegments) || camSegments.Length == 0)
        {
            return null;
        }

        var index = FindCandidateIndex(camSegments, targetTime);
        if (index < 0)
        {
            return null;
        }

        var segment = camSegments[index];
        if (targetTime >= segment.StartTime && targetTime < segment.EndTime)
        {
            return new TimelinePosition(segment, targetTime - segment.StartTime);
        }

        return null;
    }

    public TimelinePosition? FindNearestOrNextPosition(int cameraId, DateTime targetTime)
    {
        if (!_segmentsByCamera.TryGetValue(cameraId, out var camSegments) || camSegments.Length == 0)
        {
            return null;
        }

        var exact = FindPositionAt(cameraId, targetTime);
        if (exact is not null)
        {
            return exact;
        }

        var candidate = FindCandidateIndex(camSegments, targetTime);
        var nextIndex = candidate + 1;
        if (nextIndex < camSegments.Length)
        {
            return new TimelinePosition(camSegments[nextIndex], TimeSpan.Zero);
        }

        return null;
    }

    public ArchiveSegment? GetNextSegment(ArchiveSegment currentSegment)
    {
        ArgumentNullException.ThrowIfNull(currentSegment);

        if (!_segmentsByCamera.TryGetValue(currentSegment.CameraId, out var camSegments))
        {
            return null;
        }

        var idx = FindExactSegmentIndex(camSegments, currentSegment);
        if (idx >= 0 && idx + 1 < camSegments.Length)
        {
            return camSegments[idx + 1];
        }

        return null;
    }

    public ArchiveSegment? GetPreviousSegment(ArchiveSegment currentSegment)
    {
        ArgumentNullException.ThrowIfNull(currentSegment);

        if (!_segmentsByCamera.TryGetValue(currentSegment.CameraId, out var camSegments))
        {
            return null;
        }

        var idx = FindExactSegmentIndex(camSegments, currentSegment);
        if (idx > 0)
        {
            return camSegments[idx - 1];
        }

        return null;
    }

    private static int FindCandidateIndex(ArchiveSegment[] segments, DateTime targetTime)
    {
        var lo = 0;
        var hi = segments.Length - 1;
        var best = -1;

        while (lo <= hi)
        {
            var mid = lo + ((hi - lo) / 2);
            if (segments[mid].StartTime <= targetTime)
            {
                best = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return best;
    }

    private static int FindExactSegmentIndex(ArchiveSegment[] segments, ArchiveSegment target)
    {
        var idx = FindCandidateIndex(segments, target.StartTime);
        if (idx < 0)
        {
            return -1;
        }

        for (var i = idx; i >= 0 && segments[i].StartTime == target.StartTime; i--)
        {
            if (string.Equals(segments[i].FilePath, target.FilePath, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    private static void AddDatesForSegments(ArchiveSegment[] segments, SortedSet<DateOnly> dates)
    {
        foreach (var seg in segments)
        {
            dates.Add(DateOnly.FromDateTime(seg.StartTime));
            if (seg.EndTime > seg.StartTime)
            {
                var endDate = DateOnly.FromDateTime(seg.EndTime.AddTicks(-1));
                dates.Add(endDate);
            }
        }
    }
}
