using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using GvRv.Imaging;

namespace GvRv.UI;

/// <summary>
/// Draws the boxes of moving objects (item 79) over a video <see cref="Image"/> with <c>Stretch="Uniform"</c> that
/// fills the same cell: frame pixels are mapped to the centred, uniformly scaled picture. Each box is an amber line
/// with a dark edge, so it stays visible on snow and on a night picture.
/// </summary>
public sealed class MotionBoxOverlay : Control
{
    private static readonly IPen EdgePen = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromArgb(0xB0, 0, 0, 0)), 4);
    private static readonly IPen LinePen = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromRgb(0xFF, 0xC8, 0x00)), 2);

    private IReadOnlyList<MotionBox> _boxes = [];
    private int _frameWidth;
    private int _frameHeight;

    public MotionBoxOverlay()
    {
        IsHitTestVisible = false;
    }

    /// <summary>Boxes in pixels of a frame of <paramref name="frameWidth"/> × <paramref name="frameHeight"/>.</summary>
    public void SetBoxes(IReadOnlyList<MotionBox> boxes, int frameWidth, int frameHeight)
    {
        if (boxes.Count == 0 && _boxes.Count == 0)
        {
            return;
        }

        _boxes = boxes;
        _frameWidth = frameWidth;
        _frameHeight = frameHeight;
        InvalidateVisual();
    }

    public void Clear() => SetBoxes([], 0, 0);

    /// <summary>Boxes shown now, in pixels of a frame of <see cref="FrameWidth"/> × <see cref="FrameHeight"/>.</summary>
    public IReadOnlyList<MotionBox> Boxes => _boxes;

    public int FrameWidth => _frameWidth;

    public int FrameHeight => _frameHeight;

    /// <summary>Box rectangles in control coordinates for the current size (also used by tests).</summary>
    public static IEnumerable<Rect> Layout(IReadOnlyList<MotionBox> boxes, int frameWidth, int frameHeight, Size size)
    {
        if (boxes.Count == 0 || frameWidth <= 0 || frameHeight <= 0 || size.Width <= 0 || size.Height <= 0)
        {
            yield break;
        }

        var scale = Math.Min(size.Width / frameWidth, size.Height / frameHeight);
        var left = (size.Width - frameWidth * scale) / 2;
        var top = (size.Height - frameHeight * scale) / 2;
        foreach (var box in boxes)
        {
            yield return new Rect(left + box.X * scale, top + box.Y * scale, box.Width * scale, box.Height * scale);
        }
    }

    public override void Render(DrawingContext context) => Draw(context, Layout(_boxes, _frameWidth, _frameHeight, Bounds.Size));

    /// <summary>Draws box rectangles as on screen; also used to save the shown frame.</summary>
    public static void Draw(DrawingContext context, IEnumerable<Rect> rects)
    {
        foreach (var rect in rects)
        {
            var inner = rect.Deflate(2);
            if (inner.Width <= 0 || inner.Height <= 0)
            {
                continue;
            }

            context.DrawRectangle(null, EdgePen, inner);
            context.DrawRectangle(null, LinePen, inner);
        }
    }
}
