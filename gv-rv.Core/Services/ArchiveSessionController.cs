using GvRv.Core.Models;

namespace GvRv.Core.Services;

/// <summary>
/// Coordinates active cameras, layout mode, playback speed, and timeline seeking without UI dependencies.
/// </summary>
public sealed class ArchiveSessionController
{
    public static readonly double[] SupportedSpeeds = { 0.5, 1.0, 2.0, 4.0, 8.0 };

    private TimelineService? _timeline;

    public GridLayoutMode LayoutMode { get; private set; } = GridLayoutMode.Quad;

    public double SpeedRatio { get; private set; } = 1.0;

    public int PrimaryCameraId { get; private set; } = 1;

    public DateOnly? SelectedDate { get; private set; }

    public IReadOnlyList<int> AvailableCameras => _timeline?.GetAvailableCameras() ?? Array.Empty<int>();

    public IReadOnlyList<DateOnly> AvailableDates =>
        _timeline is null ? Array.Empty<DateOnly>() : _timeline.GetAvailableDates();

    public void LoadIndex(ArchiveIndexResult indexResult)
    {
        ArgumentNullException.ThrowIfNull(indexResult);

        _timeline = new TimelineService(indexResult.Segments);
        var cameras = _timeline.GetAvailableCameras();
        PrimaryCameraId = cameras.Count > 0 ? cameras[0] : 1;

        var dates = _timeline.GetAvailableDates();
        SelectedDate = dates.Count > 0 ? dates[^1] : null;
    }

    /// <summary>
    /// Updates the timeline index while preserving the currently selected camera and date when still available.
    /// </summary>
    public void UpdateIndexPreservingSelection(ArchiveIndexResult indexResult)
    {
        ArgumentNullException.ThrowIfNull(indexResult);

        var previousCamera = PrimaryCameraId;
        var previousDate = SelectedDate;

        _timeline = new TimelineService(indexResult.Segments);
        var cameras = _timeline.GetAvailableCameras();
        PrimaryCameraId = cameras.Contains(previousCamera)
            ? previousCamera
            : (cameras.Count > 0 ? cameras[0] : 1);

        var cameraDates = _timeline.GetAvailableDates(PrimaryCameraId);
        SelectedDate = previousDate.HasValue && cameraDates.Contains(previousDate.Value)
            ? previousDate
            : (cameraDates.Count > 0 ? cameraDates[^1] : null);
    }

    public void SetLayoutMode(GridLayoutMode mode)
    {
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        LayoutMode = mode;
    }

    public void SetSpeedRatio(double speedRatio)
    {
        if (speedRatio <= 0 || double.IsNaN(speedRatio) || double.IsInfinity(speedRatio))
        {
            throw new ArgumentOutOfRangeException(nameof(speedRatio));
        }

        SpeedRatio = speedRatio;
    }

    public void SelectPrimaryCamera(int cameraId)
    {
        if (cameraId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(cameraId));
        }

        PrimaryCameraId = cameraId;
    }

    public void SelectDate(DateOnly date)
    {
        SelectedDate = date;
    }

    public IReadOnlyList<int> GetVisibleCameraIds()
    {
        var count = (int)LayoutMode;
        if (LayoutMode == GridLayoutMode.Single)
        {
            return new[] { PrimaryCameraId };
        }

        var available = AvailableCameras;
        if (available.Count == 0)
        {
            return Enumerable.Range(1, count).ToArray();
        }

        var result = new List<int>(count) { PrimaryCameraId };
        foreach (var cam in available)
        {
            if (result.Count >= count)
            {
                break;
            }

            if (cam != PrimaryCameraId)
            {
                result.Add(cam);
            }
        }

        return result;
    }

    public IReadOnlyList<DateOnly> GetAvailableDatesForPrimaryCamera()
    {
        return _timeline is null
            ? Array.Empty<DateOnly>()
            : _timeline.GetAvailableDates(PrimaryCameraId);
    }

    public IReadOnlyList<ArchiveSegment> GetSegmentsForPrimaryCameraOnDate(DateOnly date)
    {
        return _timeline is null
            ? Array.Empty<ArchiveSegment>()
            : _timeline.GetSegmentsForDay(PrimaryCameraId, date);
    }

    public IReadOnlyList<ArchiveSegment> GetPrimaryDaySegments()
    {
        if (_timeline is null || SelectedDate is null)
        {
            return Array.Empty<ArchiveSegment>();
        }

        return _timeline.GetSegmentsForDay(PrimaryCameraId, SelectedDate.Value);
    }

    public IReadOnlyDictionary<int, TimelinePosition?> ResolvePositionsAt(DateTime targetTime)
    {
        var visible = GetVisibleCameraIds();
        var result = new Dictionary<int, TimelinePosition?>(visible.Count);
        foreach (var camId in visible)
        {
            result[camId] = _timeline?.FindNearestOrNextPosition(camId, targetTime);
        }

        return result;
    }

    public ArchiveSegment? GetNextSegment(ArchiveSegment currentSegment)
    {
        return _timeline?.GetNextSegment(currentSegment);
    }

    public ArchiveSegment? GetNextSegmentInDay(ArchiveSegment currentSegment, DateOnly date)
    {
        var next = _timeline?.GetNextSegment(currentSegment);
        if (next is null)
        {
            return null;
        }

        var dayEnd = date.AddDays(1).ToDateTime(TimeOnly.MinValue);
        return next.StartTime < dayEnd ? next : null;
    }
}
