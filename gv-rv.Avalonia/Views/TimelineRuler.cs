using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using GvRv.Core.Models;
using GvRv.Core.Services;
using static GvRv.Core.Services.DailyTimelineHelper;

namespace GvRv.Avalonia.Views;

/// <summary>
/// Daily timeline of the primary camera: recordings as bars on a 24-hour track, the scale under it, the shown
/// frame and the cursor. Wheel zooms around the cursor; horizontal scrolling or right-drag moves a zoomed view; a click
/// opens that moment.
/// </summary>
public sealed class TimelineRuler : Control
{
    public const double TrackHeight = 16;
    private const double ScaleHeight = 18;
    private const double PlayheadOverhang = 3;
    private const double ScrollStepPixels = 50;

    private readonly TimelineView _view = new();
    private IReadOnlyList<ArchiveSegment> _segments = [];
    private IReadOnlyList<MotionInterval> _motion = [];
    private DateOnly? _date;
    private DateTime? _playhead;
    private double? _hoverX;
    private bool _panning;
    private double _panStartX;
    private (double Start, double End) _panStartView;

    public TimelineRuler()
    {
        Height = PlayheadOverhang + TrackHeight + PlayheadOverhang + ScaleHeight;
        Cursor = new Cursor(StandardCursorType.Hand);
        ClipToBounds = false;
        Focusable = false;
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
        // The reset button appears when zoomed and narrows the timeline: the legend follows.
        SizeChanged += (_, _) =>
        {
            if (_hoverX is { } x)
            {
                _hoverX = ClampX(x);
                UpdateHover();
            }
        };
    }

    /// <summary>A click asks to open this moment.</summary>
    public event EventHandler<DateTime>? SeekRequested;

    /// <summary>The cursor moved over the timeline (null: it left).</summary>
    public event EventHandler<TimelineHoverInfo?>? HoverChanged;

    /// <summary>Zoom or position of the view changed.</summary>
    public event EventHandler? ViewChanged;

    public TimelineView View => _view;

    /// <summary>Duration of a recording when it is known better than from the index (inspected local file).</summary>
    public Func<ArchiveSegment, TimeSpan?>? DurationOverride { get; set; }

    /// <summary>Shows the recordings of a day; a new day starts with the whole day in view.</summary>
    public void SetDay(DateOnly? date, IReadOnlyList<ArchiveSegment> segments)
    {
        if (date != _date)
        {
            _view.Reset();
            ViewChanged?.Invoke(this, EventArgs.Empty);
        }

        _date = date;
        _segments = date is null ? [] : segments;
        InvalidateVisual();
    }

    /// <summary>Motion found in the recordings of the shown day.</summary>
    public void SetMotion(IReadOnlyList<MotionInterval> intervals)
    {
        _motion = intervals;
        InvalidateVisual();
    }

    /// <summary>Durations of some recordings became known.</summary>
    public void Refresh() => InvalidateVisual();

    public void SetPlayhead(DateTime? time)
    {
        if (time != _playhead)
        {
            _playhead = time;
            InvalidateVisual();
        }
    }

    public void ResetZoom()
    {
        _view.Reset();
        ViewChanged?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
        UpdateHover();
    }

    public override void Render(DrawingContext context)
    {
        var width = Bounds.Width;
        if (width <= 0)
        {
            return;
        }

        // Transparent fill: the scale under the track takes the pointer too, a 40 px tall target instead of 16 px.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        var top = PlayheadOverhang;
        var track = new Rect(0, top, width, TrackHeight);
        context.FillRectangle(Brush("TimelineTrackBrush"), track, 3);

        var projected = _date is { } date
            ? ProjectSegments(_segments, date, _view.StartSec, _view.EndSec, width, DurationOverride)
            : [];
        var segmentBrush = Brush("TimelineSegmentBrush");
        using (context.PushClip(new RoundedRect(track, 3)))
        {
            foreach (var (startX, endX) in TimelineView.MergeSpans(projected))
            {
                context.FillRectangle(segmentBrush, new Rect(startX, top, Math.Max(1, endX - startX), TrackHeight));
            }

            if (_date is { } day && _motion.Count > 0)
            {
                // Motion: upper part of the bar in the motion colour, set off from the recording by a surface-coloured edge.
                var motionBrush = Brush("MotionBrush");
                var edge = Brush("SurfaceBgBrush");
                var motionHeight = Math.Round(TrackHeight * 0.55);
                foreach (var (startX, endX) in ProjectMotionIntervals(_motion, day, _view.StartSec, _view.EndSec, width))
                {
                    var barWidth = Math.Max(2, endX - startX);
                    context.FillRectangle(edge, new Rect(startX - 1, top, barWidth + 2, motionHeight + 1));
                    context.FillRectangle(motionBrush, new Rect(startX, top, barWidth, motionHeight));
                }
            }
        }

        DrawScale(context, width, top + TrackHeight + PlayheadOverhang);

        if (_hoverX is { } hoverX && _date is not null)
        {
            var pen = new Pen(Brush("TextPrimaryBrush"), 1);
            context.DrawLine(pen, new Point(Math.Round(hoverX) + 0.5, top), new Point(Math.Round(hoverX) + 0.5, top + TrackHeight));
        }

        if (PlayheadX(width) is { } x)
        {
            // The shown frame: a line through the track with a small mark above it.
            // A 1 px edge in the surface colour keeps the line visible on a recording bar of similar brightness.
            var accent = Brush("AccentBrush");
            context.FillRectangle(Brush("SurfaceBgBrush"), new Rect(x - 2, top, 4, TrackHeight));
            context.FillRectangle(accent, new Rect(x - 1, 0, 2, TrackHeight + 2 * PlayheadOverhang));
            var mark = new StreamGeometry();
            using (var g = mark.Open())
            {
                g.BeginFigure(new Point(x - 4, 0), true);
                g.LineTo(new Point(x + 4, 0));
                g.LineTo(new Point(x, 5));
                g.EndFigure(true);
            }

            context.DrawGeometry(accent, null, mark);
        }
    }

    private double? PlayheadX(double width)
    {
        if (_playhead is not { } time || _date is not { } date || DateOnly.FromDateTime(time) != date)
        {
            return null;
        }

        var seconds = time.TimeOfDay.TotalSeconds;
        if (seconds < _view.StartSec || seconds > _view.EndSec)
        {
            return null;
        }

        return (seconds - _view.StartSec) / (_view.EndSec - _view.StartSec) * width;
    }

    private void DrawScale(DrawingContext context, double width, double top)
    {
        var secondary = Brush("TextSecondaryBrush");
        var majorPen = new Pen(secondary, 1);
        var minorPen = new Pen(secondary, 1);
        var typeface = new Typeface(TextElement.GetFontFamily(this));
        var lastLabelRight = double.NegativeInfinity;
        foreach (var tick in BuildTicks(_view.StartSec, _view.EndSec, width))
        {
            var x = Math.Round(tick.X) + 0.5;
            if (tick.IsMajor)
            {
                context.DrawLine(majorPen, new Point(x, top), new Point(x, top + 5));
            }
            else
            {
                using (context.PushOpacity(0.5))
                {
                    context.DrawLine(minorPen, new Point(x, top), new Point(x, top + 3));
                }
            }

            if (!tick.IsMajor || string.IsNullOrEmpty(tick.Label))
            {
                continue;
            }

            var label = new FormattedText(tick.Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 11, secondary);
            var left = Math.Clamp(tick.X - label.Width / 2, 0, Math.Max(0, width - label.Width));
            if (left < lastLabelRight + 6)
            {
                continue;
            }

            context.DrawText(label, new Point(left, top + 4));
            lastLabelRight = left + label.Width;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var x = ClampX(e.GetPosition(this).X);
        if (_panning)
        {
            _view.PanFrom(_panStartView.Start, _panStartView.End, x - _panStartX, Bounds.Width);
            ViewChanged?.Invoke(this, EventArgs.Empty);
        }

        _hoverX = x;
        UpdateHover();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (!_panning)
        {
            _hoverX = null;
            UpdateHover();
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetCurrentPoint(this);
        var x = ClampX(point.Position.X);
        if (point.Properties.IsRightButtonPressed)
        {
            if (_view.IsZoomed)
            {
                _panning = true;
                _panStartX = x;
                _panStartView = (_view.StartSec, _view.EndSec);
                e.Pointer.Capture(this);
                Cursor = new Cursor(StandardCursorType.SizeWestEast);
                e.Handled = true;
            }

            return;
        }

        if (!point.Properties.IsLeftButtonPressed || _date is null)
        {
            return;
        }

        e.Handled = true;
        if (e.ClickCount >= 2 && _view.IsZoomed)
        {
            ResetZoom();
            return;
        }

        _hoverX = x;
        if (UpdateHover() is { } hit)
        {
            SeekRequested?.Invoke(this, TimelineView.SeekTime(hit));
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_panning || e.InitialPressMouseButton != MouseButton.Right)
        {
            return;
        }

        _panning = false;
        e.Pointer.Capture(null);
        Cursor = new Cursor(StandardCursorType.Hand);
        var position = e.GetPosition(this);
        _hoverX = new Rect(Bounds.Size).Contains(position) ? ClampX(position.X) : null;
        UpdateHover();
        e.Handled = true;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (_date is null || Bounds.Width <= 0 || e.Delta == default)
        {
            return;
        }

        var x = ClampX(e.GetPosition(this).X);
        // Horizontal scrolling (touchpad, or Shift with the wheel) moves the view, the wheel zooms.
        var horizontal = Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y) ? e.Delta.X
            : e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? e.Delta.Y
            : 0;
        if (horizontal != 0)
        {
            _view.PanFrom(_view.StartSec, _view.EndSec, horizontal * ScrollStepPixels, Bounds.Width);
        }
        else
        {
            _view.Zoom(x / Bounds.Width, zoomIn: e.Delta.Y > 0);
        }

        ViewChanged?.Invoke(this, EventArgs.Empty);
        _hoverX = x;
        UpdateHover();
        e.Handled = true;
    }

    /// <summary>Recomputes what is under the cursor, redraws and tells the legend.</summary>
    private TimelineHoverInfo? UpdateHover()
    {
        InvalidateVisual();
        TimelineHoverInfo? hit = null;
        if (_hoverX is { } x && _date is { } date && Bounds.Width > 0)
        {
            var projected = ProjectSegments(_segments, date, _view.StartSec, _view.EndSec, Bounds.Width, DurationOverride);
            hit = HitTest(projected, date, _view.StartSec, _view.EndSec, x, Bounds.Width);
        }

        HoverChanged?.Invoke(this, hit);
        return hit;
    }

    private double ClampX(double x) => Math.Clamp(x, 0, Math.Max(0, Bounds.Width));

    private IBrush Brush(string key) =>
        this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush ? brush : Brushes.Gray;
}
