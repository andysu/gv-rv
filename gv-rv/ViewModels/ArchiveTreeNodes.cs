using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using GvRv.Core.Models;
using GvRv.Localization;

namespace GvRv.ViewModels;

/// <summary>
/// Represents a single recording segment leaf node inside the camera recordings tree.
/// </summary>
public sealed class SegmentTreeNode : INotifyPropertyChanged
{
    public static readonly SegmentTreeNode Placeholder = new();

    private readonly string _fileNameOnly;
    private TimeSpan? _actualDuration;
    private bool _isSelected;
    private bool _isDamaged;
    private bool _hasMotion;
    private bool _isInspected;
    private bool _isMotionPending;

    private SegmentTreeNode()
    {
        Segment = null!;
        Date = default;
        _fileNameOnly = string.Empty;
    }

    public SegmentTreeNode(DateOnly date, ArchiveSegment segment)
    {
        Date = date;
        Segment = segment;
        _isDamaged = segment.IsDamaged;
        _fileNameOnly = Path.GetFileName(segment.FilePath);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ArchiveSegment Segment { get; }

    public DateOnly Date { get; }

    public TimeSpan? ActualDuration
    {
        get => _actualDuration;
        set
        {
            if (_actualDuration == value)
            {
                return;
            }

            _actualDuration = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ActualDuration)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayText)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ToolTipText)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanSelect)));
        }
    }

    public bool IsInspected
    {
        get => _isInspected;
        set
        {
            if (_isInspected == value)
            {
                return;
            }

            _isInspected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsInspected)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanSelect)));
        }
    }

    public bool IsMotionPending
    {
        get => _isMotionPending;
        set
        {
            if (_isMotionPending == value)
            {
                return;
            }

            _isMotionPending = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsMotionPending)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanSelect)));
        }
    }

    public bool CanSelect =>
        !IsPlaceholder &&
        IsInspected &&
        !_isMotionPending &&
        ActualDuration.HasValue &&
        ActualDuration.Value > TimeSpan.Zero;

    public void ApplyInspectionResult(bool isDamaged, TimeSpan? duration)
    {
        IsDamaged = isDamaged;
        ActualDuration = duration;
        IsInspected = true;
    }

    public string DisplayText
    {
        get
        {
            if (Segment is null)
            {
                return string.Empty;
            }

            return $"{Segment.StartTime:HH:mm:ss}  ({FormatDurationText(_actualDuration)})";
        }
    }

    public bool HasMotion
    {
        get => _hasMotion;
        set
        {
            if (_hasMotion == value)
            {
                return;
            }

            _hasMotion = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasMotion)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayText)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ToolTipText)));
        }
    }

    public bool IsDamaged
    {
        get => _isDamaged;
        set
        {
            if (_isDamaged == value)
            {
                return;
            }

            _isDamaged = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsDamaged)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ToolTipText)));
        }
    }

    public string ToolTipText
    {
        get
        {
            if (Segment is null)
            {
                return string.Empty;
            }

            var baseText = $"{_fileNameOnly} | {Segment.StartTime:yyyy-MM-dd HH:mm:ss} | {FormatDurationText(_actualDuration)}";
            if (HasMotion)
            {
                baseText = $"{baseText} | ● {Loc.Instance["MotionDetectedSuffix"]}";
            }
            return IsDamaged
                ? $"{baseText} | ! {Loc.Instance["InvalidAvi"]}"
                : baseText;
        }
    }

    private static string FormatDurationText(TimeSpan? duration)
    {
        if (!duration.HasValue || duration.Value <= TimeSpan.Zero)
        {
            return "?";
        }

        var rounded = TimeSpan.FromSeconds(Math.Max(1, Math.Round(duration.Value.TotalSeconds)));
        return rounded.TotalHours >= 1
            ? rounded.ToString(@"hh\:mm\:ss")
            : rounded.ToString(@"mm\:ss");
    }

    public bool IsPlaceholder => Segment is null;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value)
            {
                return;
            }

            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }
}

/// <summary>
/// Represents a date folder node in the camera recordings tree with lazy child creation.
/// </summary>
public sealed class DateTreeNode : INotifyPropertyChanged
{
    private readonly IReadOnlyList<ArchiveSegment> _segments;
    private bool _childrenLoaded;
    private bool _isExpanded;
    private bool _isSelected;

    public DateTreeNode(DateOnly date, IReadOnlyList<ArchiveSegment> segments, bool expandInitially)
    {
        Date = date;
        _segments = segments;
        DisplayText = $"{date:yyyy-MM-dd}  ({segments.Count})";
        Children = new ObservableCollection<SegmentTreeNode>();

        if (expandInitially)
        {
            LoadChildren();
            _isExpanded = true;
        }
        else if (segments.Count > 0)
        {
            Children.Add(SegmentTreeNode.Placeholder);
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public DateOnly Date { get; }

    public string DisplayText { get; }

    public bool CanSelect => true;

    public ObservableCollection<SegmentTreeNode> Children { get; }

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value)
            {
                return;
            }

            _isExpanded = value;
            if (_isExpanded)
            {
                LoadChildren();
            }

            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value)
            {
                return;
            }

            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    public SegmentTreeNode? FindSegmentNode(ArchiveSegment segment)
    {
        LoadChildren();
        foreach (var child in Children)
        {
            if (!child.IsPlaceholder && ReferenceEquals(child.Segment, segment))
            {
                return child;
            }
        }

        foreach (var child in Children)
        {
            if (!child.IsPlaceholder &&
                child.Segment.StartTime == segment.StartTime &&
                string.Equals(child.Segment.FilePath, segment.FilePath, StringComparison.OrdinalIgnoreCase))
            {
                return child;
            }
        }

        return null;
    }

    private void LoadChildren()
    {
        if (_childrenLoaded)
        {
            return;
        }

        _childrenLoaded = true;
        Children.Clear();
        foreach (var seg in _segments)
        {
            Children.Add(new SegmentTreeNode(Date, seg));
        }
    }
}
