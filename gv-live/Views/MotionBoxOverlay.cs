using System.Windows;
using System.Windows.Media;
using GvRv.Imaging;

namespace GvRv.Wpf;

/// <summary>
/// Shared by both WPF applications (gv-live owns the file, gv-rv links it).
/// Draws the boxes of moving objects over a video <see cref="System.Windows.Controls.Image"/> with
/// <c>Stretch="Uniform"</c> that fills the same cell: frame pixels are mapped to the centred, uniformly scaled picture.
/// Each box is an amber line with a dark edge, as in the Avalonia applications, so it stays visible on snow and on a
/// night picture.
/// </summary>
public sealed class MotionBoxOverlay : FrameworkElement
{
    private static readonly Pen EdgePen = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(0xB0, 0, 0, 0)), 4));
    private static readonly Pen LinePen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0xFF, 0xC8, 0x00)), 2));

    private IReadOnlyList<MotionBox> _boxes = [];
    private int _frameWidth;
    private int _frameHeight;

    public MotionBoxOverlay()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = true;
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

    /// <summary>Box rectangles in element coordinates for the given size.</summary>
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

    protected override void OnRender(DrawingContext drawingContext)
    {
        foreach (var rect in Layout(_boxes, _frameWidth, _frameHeight, RenderSize))
        {
            if (rect.Width <= 4 || rect.Height <= 4)
            {
                continue;
            }

            var inner = new Rect(rect.X + 2, rect.Y + 2, rect.Width - 4, rect.Height - 4);
            drawingContext.DrawRectangle(null, EdgePen, inner);
            drawingContext.DrawRectangle(null, LinePen, inner);
        }
    }

    private static Pen Freeze(Pen pen)
    {
        pen.Freeze();
        return pen;
    }
}
