using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FastPopup.App.Views;

/// <summary>
/// The black shape the popup lives in, and the clip that keeps its contents inside.
///
/// Attached, it hangs from the top of the screen like a notch: the two top corners curve outwards
/// into the screen edge and the bottom ones are rounded. Detached, it is a plain rounded card. The
/// contents are always laid out at full width and only revealed by the shape, so nothing inside
/// reflows while it moves.
/// </summary>
public sealed class NotchSurface : Decorator
{
    private static readonly Brush Black = Brushes.Black;

    private double _width;
    private double _height;
    private double _shoulder;
    private double _corner;
    private bool _attached = true;

    /// <summary>Raised when the contents need a different height.</summary>
    public event EventHandler? ContentHeightChanged;

    public double ExpandedWidth { get; set; } = 460;

    public double ContentHeight { get; private set; }

    /// <summary>Distance from the top of this element to the top of the shape.</summary>
    public double TopInset { get; set; }

    public void SetShape(double width, double height, double shoulder, double corner, bool attached)
    {
        _width = Math.Max(0, width);
        _height = Math.Max(0, height);
        _shoulder = Math.Clamp(shoulder, 0, _height);
        _corner = Math.Clamp(corner, 0, Math.Min(_width / 2, attached ? _height - _shoulder : _height / 2));
        _attached = attached;
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size constraint)
    {
        if (Child is null) return default;

        Child.Measure(new Size(ExpandedWidth, double.PositiveInfinity));

        if (Math.Abs(Child.DesiredSize.Height - ContentHeight) > 0.1)
        {
            ContentHeight = Child.DesiredSize.Height;
            ContentHeightChanged?.Invoke(this, EventArgs.Empty);
        }

        return new Size(
            double.IsInfinity(constraint.Width) ? ExpandedWidth : constraint.Width,
            double.IsInfinity(constraint.Height) ? ContentHeight + TopInset : constraint.Height);
    }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        Child?.Arrange(new Rect((arrangeSize.Width - ExpandedWidth) / 2, TopInset, ExpandedWidth, ContentHeight));
        return arrangeSize;
    }

    protected override void OnRender(DrawingContext drawing)
    {
        if (_width < 1 || _height < 0.5)
        {
            if (Child is not null) Child.Clip = Geometry.Empty;
            return;
        }

        var left = (RenderSize.Width - _width) / 2;
        var shape = _attached ? Notch(left, 0) : Card(left, TopInset);
        shape.Freeze();
        drawing.DrawGeometry(Black, null, shape);

        if (Child is null) return;

        // The same outline in the child's own coordinates.
        var clip = shape.Clone();
        clip.Transform = new TranslateTransform(-(RenderSize.Width - ExpandedWidth) / 2, -TopInset);
        clip.Freeze();
        Child.Clip = clip;
    }

    private Geometry Notch(double x, double y)
    {
        double right = x + _width, bottom = y + _height, s = _shoulder;
        var geometry = new StreamGeometry();

        using (var g = geometry.Open())
        {
            g.BeginFigure(new Point(x - s, y), isFilled: true, isClosed: true);
            Corner(g, new Point(x - s, y), new Point(x, y), new Point(x, y + s));
            BottomCorners(g, x, right, bottom);
            g.LineTo(new Point(right, y + s), true, false);
            Corner(g, new Point(right, y + s), new Point(right, y), new Point(right + s, y));
        }

        return geometry;
    }

    private Geometry Card(double x, double y)
    {
        double right = x + _width, bottom = y + _height, c = Extent(_corner, y, bottom);
        var geometry = new StreamGeometry();

        using (var g = geometry.Open())
        {
            g.BeginFigure(new Point(x + c, y), isFilled: true, isClosed: true);
            Corner(g, new Point(x + c, y), new Point(x, y), new Point(x, y + c));
            BottomCorners(g, x, right, bottom);
            g.LineTo(new Point(right, y + c), true, false);
            Corner(g, new Point(right, y + c), new Point(right, y), new Point(right - c, y));
        }

        return geometry;
    }

    private void BottomCorners(StreamGeometryContext g, double x, double right, double bottom)
    {
        var c = Extent(_corner, bottom - _height + (_attached ? _shoulder : 0), bottom);

        g.LineTo(new Point(x, bottom - c), true, false);
        Corner(g, new Point(x, bottom - c), new Point(x, bottom), new Point(x + c, bottom));
        g.LineTo(new Point(right - c, bottom), true, false);
        Corner(g, new Point(right - c, bottom), new Point(right, bottom), new Point(right, bottom - c));
    }

    /// <summary>
    /// How far along each edge a corner starts. Slightly more than the radius, which eases the
    /// curve into the straight edge instead of switching abruptly the way a plain arc does.
    /// </summary>
    private double Extent(double radius, double top, double bottom) =>
        Math.Min(radius * 1.3, Math.Min(_width / 2, _attached ? bottom - top : (bottom - top) / 2));

    /// <summary>One eased corner from <paramref name="from"/> to <paramref name="to"/> around <paramref name="vertex"/>.</summary>
    private static void Corner(StreamGeometryContext g, Point from, Point vertex, Point to)
    {
        // Passes through the same middle point as an arc of the nominal radius.
        const double pull = 0.268;
        g.BezierTo(vertex + (from - vertex) * pull, vertex + (to - vertex) * pull, to, true, false);
    }
}
