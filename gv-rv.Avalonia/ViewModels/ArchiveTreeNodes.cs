using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using GvRv.Core.Models;

namespace GvRv.Avalonia.ViewModels;

/// <summary>Node of the recordings tree: a date (with segments as children) or a segment.</summary>
public abstract class ArchiveTreeNode : INotifyPropertyChanged
{
    private bool _isExpanded;

    public event PropertyChangedEventHandler? PropertyChanged;

    public abstract string DisplayText { get; }

    public virtual string ToolTipText => DisplayText;

    public ObservableCollection<ArchiveTreeNode> Children { get; } = new();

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
            if (value)
            {
                OnExpanded();
            }

            OnPropertyChanged();
        }
    }

    protected virtual void OnExpanded()
    {
    }

    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>A recording segment. Selectable once its file is inspected and has a duration (as in the WPF tree).</summary>
public sealed class SegmentTreeNode : ArchiveTreeNode
{
    private TimeSpan? _duration;
    private bool _isInspected;
    private bool _isDamaged;
    private bool _hasMotion;
    private bool _isMotionPending;

    public SegmentTreeNode(DateOnly date, ArchiveSegment segment)
    {
        Date = date;
        Segment = segment;
        _isDamaged = segment.IsDamaged;
    }

    public DateOnly Date { get; }

    public ArchiveSegment Segment { get; }

    public TimeSpan? Duration => _duration;

    public bool IsInspected => _isInspected;

    public bool IsDamaged => _isDamaged;

    public bool HasMotion
    {
        get => _hasMotion;
        set
        {
            if (_hasMotion != value)
            {
                _hasMotion = value;
                OnPropertyChanged();
                Changed();
            }
        }
    }

    /// <summary>Waiting for the motion search (shown dimmed until its result arrives, as in WPF).</summary>
    public bool IsMotionPending
    {
        get => _isMotionPending;
        set
        {
            if (_isMotionPending != value)
            {
                _isMotionPending = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsDimmed));
            }
        }
    }

    public bool CanPlay => _isInspected && _duration is { } d && d > TimeSpan.Zero;

    /// <summary>Not playable yet, or waiting for the motion search.</summary>
    public bool IsDimmed => !CanPlay || _isMotionPending;

    public override string DisplayText => SegmentText.Display(Segment.StartTime, _duration);

    public override string ToolTipText
    {
        get
        {
            var parts = new List<string>
            {
                Path.GetFileName(Segment.FilePath),
                Segment.StartTime.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture),
                SegmentText.FormatDuration(_duration)
            };
            if (_hasMotion)
            {
                parts.Add(Loc.Instance["MotionDetectedSuffix"]);
            }

            if (_isDamaged)
            {
                parts.Add(Loc.Instance["InvalidAvi"]);
            }

            return string.Join(" | ", parts);
        }
    }

    public void ApplyInspectionResult(bool isDamaged, TimeSpan? duration)
    {
        _isDamaged = isDamaged;
        _duration = duration;
        _isInspected = true;
        Changed();
    }

    private void Changed()
    {
        OnPropertyChanged(nameof(DisplayText));
        OnPropertyChanged(nameof(ToolTipText));
        OnPropertyChanged(nameof(IsDamaged));
        OnPropertyChanged(nameof(CanPlay));
        OnPropertyChanged(nameof(IsDimmed));
    }
}

/// <summary>A date with its segments; the segment nodes are created when the date is first expanded.</summary>
public sealed class DateTreeNode : ArchiveTreeNode
{
    private readonly IReadOnlyList<ArchiveSegment> _segments;
    private bool _childrenLoaded;

    public DateTreeNode(DateOnly date, IReadOnlyList<ArchiveSegment> segments)
    {
        Date = date;
        _segments = segments;
        if (segments.Count > 0)
        {
            // Placeholder so that the expander is shown before the children exist.
            Children.Add(new PlaceholderTreeNode());
        }
    }

    /// <summary>Raised after the segment nodes are created (first expansion).</summary>
    public event EventHandler? ChildrenLoaded;

    public DateOnly Date { get; }

    public int SegmentCount => _segments.Count;

    public override string DisplayText =>
        $"{Date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)}  ({_segments.Count})";

    public IEnumerable<SegmentTreeNode> Segments => Children.OfType<SegmentTreeNode>();

    public void EnsureChildren()
    {
        if (_childrenLoaded)
        {
            return;
        }

        _childrenLoaded = true;
        Children.Clear();
        foreach (var segment in _segments)
        {
            Children.Add(new SegmentTreeNode(Date, segment));
        }

        ChildrenLoaded?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnExpanded() => EnsureChildren();
}

public sealed class PlaceholderTreeNode : ArchiveTreeNode
{
    public override string DisplayText => string.Empty;
}

/// <summary>Texts of the recordings tree.</summary>
public static class SegmentText
{
    /// <summary>"10:23:57  (01:05)"; "?" while the duration is unknown. Motion and damage are badges in the view.</summary>
    public static string Display(DateTime start, TimeSpan? duration) =>
        $"{start.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)}  ({FormatDuration(duration)})";

    public static string FormatDuration(TimeSpan? duration)
    {
        if (duration is not { } value || value <= TimeSpan.Zero)
        {
            return "?";
        }

        var rounded = TimeSpan.FromSeconds(Math.Max(1, Math.Round(value.TotalSeconds)));
        return rounded.TotalHours >= 1 ? rounded.ToString(@"hh\:mm\:ss") : rounded.ToString(@"mm\:ss");
    }
}
