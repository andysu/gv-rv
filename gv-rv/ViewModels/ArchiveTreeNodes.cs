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

    private readonly string _baseToolTipText;
    private bool _isSelected;
    private bool _isDamaged;

    private SegmentTreeNode()
    {
        Segment = null!;
        Date = default;
        DisplayText = string.Empty;
        _baseToolTipText = string.Empty;
    }

    public SegmentTreeNode(DateOnly date, ArchiveSegment segment)
    {
        Date = date;
        Segment = segment;
        _isDamaged = segment.IsDamaged;
        var dur = segment.Duration;
        var durText = dur.TotalHours >= 1
            ? dur.ToString(@"hh\:mm\:ss")
            : dur.ToString(@"mm\:ss");
        DisplayText = $"{segment.StartTime:HH:mm:ss}  ({durText})";
        _baseToolTipText = $"{Path.GetFileName(segment.FilePath)} | {segment.StartTime:yyyy-MM-dd HH:mm:ss} | {durText}";
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ArchiveSegment Segment { get; }

    public DateOnly Date { get; }

    public string DisplayText { get; }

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

    public string ToolTipText => IsDamaged
        ? $"{_baseToolTipText} | ! {Loc.Instance["InvalidAvi"]}"
        : _baseToolTipText;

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
