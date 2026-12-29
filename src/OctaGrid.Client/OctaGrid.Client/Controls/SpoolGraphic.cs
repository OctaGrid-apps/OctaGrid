using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace OctaGrid.Client.Controls;

/// <summary>
/// A spool seen from a little to the side: the filament wound between two flanges, the front one spoked so that the
/// colour shows through, and the loose end of the filament. An empty slot is the dashed outline of a spool.
/// </summary>
public sealed partial class SpoolGraphic : Control
{
    private const int Spokes = 6;
    private const double SpokeGap = 14;

    // The spool's own materials, the same in every theme.
    private static readonly IBrush Flange = new SolidColorBrush(Color.Parse("#3C4046"));
    private static readonly IBrush Hole = new SolidColorBrush(Color.Parse("#141518"));
    private static readonly IPen Rim = new Pen(new SolidColorBrush(Color.Parse("#737880")), 1.5);
    private static readonly Color UnsetColor = Color.Parse("#808080");

    // Lines of the winding, and an edge that keeps a filament as dark or as light as the background visible.
    private static readonly IPen Winding = new Pen(new SolidColorBrush(Color.FromArgb(55, 128, 128, 128)), 1);
    private static readonly IPen Edge = new Pen(new SolidColorBrush(Color.FromArgb(110, 128, 128, 128)), 1);

    // Darkens the top and bottom of the winding, so that it reads as a cylinder.
    private static readonly IBrush Shade = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops =
        {
            new GradientStop(Color.FromArgb(90, 0, 0, 0), 0),
            new GradientStop(Colors.Transparent, 0.35),
            new GradientStop(Colors.Transparent, 0.65),
            new GradientStop(Color.FromArgb(90, 0, 0, 0), 1),
        },
    };

    static SpoolGraphic()
    {
        AffectsRender<SpoolGraphic>(FilamentColorProperty, HasSpoolProperty, OutlineBrushProperty);
    }

    /// <summary>The filament's colour as six hex digits without "#", or null when none is set.</summary>
    [GeneratedStyledProperty]
    public partial string? FilamentColor { get; set; }

    [GeneratedStyledProperty]
    public partial bool HasSpool { get; set; }

    /// <summary>The colour of an empty slot's dashed spool.</summary>
    [GeneratedStyledProperty]
    public partial IBrush? OutlineBrush { get; set; }

    public override void Render(DrawingContext context)
    {
        var middle = Bounds.Height / 2;
        var radiusY = middle - 1;
        var radiusX = radiusY * 0.28;
        var back = new Point(radiusX + 8, middle);
        var front = new Point(Bounds.Width - radiusX - 2, middle);

        if (!HasSpool)
        {
            var dashed = new Pen(OutlineBrush, 1, new DashStyle([4, 3], 0));
            context.DrawEllipse(null, dashed, back, radiusX, radiusY);
            context.DrawEllipse(null, dashed, front, radiusX, radiusY);
            context.DrawEllipse(null, dashed, front, radiusX * 0.3, radiusY * 0.3);
            context.DrawLine(dashed, new Point(back.X, middle - radiusY), new Point(front.X, middle - radiusY));
            context.DrawLine(dashed, new Point(back.X, middle + radiusY), new Point(front.X, middle + radiusY));
            return;
        }

        var color = Color.TryParse($"#{FilamentColor}", out var parsed) ? parsed : UnsetColor;
        var filament = new SolidColorBrush(color);
        context.DrawEllipse(Flange, Rim, back, radiusX, radiusY);
        DrawWinding(context, filament, back.X, front.X, middle, radiusX * 0.84, radiusY * 0.84);
        DrawLooseEnd(context, color, back.X, middle + radiusY * 0.6);
        DrawFrontFlange(context, filament, front, radiusX, radiusY);
    }

    private static void DrawWinding(
        DrawingContext context, IBrush filament, double left, double right, double middle, double radiusX, double radiusY)
    {
        var shape = new StreamGeometry();
        using (var path = shape.Open())
        {
            path.BeginFigure(new Point(left, middle - radiusY), isFilled: true);
            path.LineTo(new Point(right, middle - radiusY));
            path.LineTo(new Point(right, middle + radiusY));
            path.LineTo(new Point(left, middle + radiusY));

            // The far end of a cylinder seen from the right bulges away from the viewer.
            path.ArcTo(new Point(left, middle - radiusY), new Size(radiusX, radiusY), 0, false, SweepDirection.Clockwise);
            path.EndFigure(isClosed: true);
        }

        context.DrawGeometry(filament, Edge, shape);
        using (context.PushGeometryClip(shape))
        {
            for (var x = left + 4; x < right + radiusX; x += 4)
            {
                var turn = new StreamGeometry();
                using (var path = turn.Open())
                {
                    path.BeginFigure(new Point(x, middle - radiusY), isFilled: false);
                    path.ArcTo(new Point(x, middle + radiusY), new Size(radiusX, radiusY), 0, false, SweepDirection.CounterClockwise);
                    path.EndFigure(isClosed: false);
                }

                context.DrawGeometry(null, Winding, turn);
            }
        }

        context.DrawGeometry(Shade, null, shape);
    }

    private static void DrawLooseEnd(DrawingContext context, Color color, double x, double y)
    {
        var end = new StreamGeometry();
        using (var path = end.Open())
        {
            path.BeginFigure(new Point(x + 6, y), isFilled: false);
            path.CubicBezierTo(new Point(x - 2, y + 12), new Point(x - 10, y + 10), new Point(2, y + 13));
            path.EndFigure(isClosed: false);
        }

        context.DrawGeometry(null, new Pen(new SolidColorBrush(color), 1.5, lineCap: PenLineCap.Round), end);
    }

    private static void DrawFrontFlange(DrawingContext context, IBrush filament, Point centre, double radiusX, double radiusY)
    {
        context.DrawEllipse(Flange, Rim, centre, radiusX, radiusY);

        for (var spoke = 0; spoke < Spokes; spoke++)
        {
            var from = spoke * 360d / Spokes + SpokeGap / 2;
            var to = from + 360d / Spokes - SpokeGap;
            var window = new StreamGeometry();
            using (var path = window.Open())
            {
                Point At(double degrees, double share)
                {
                    var (sin, cos) = Math.SinCos(degrees * Math.PI / 180);
                    return new Point(centre.X + radiusX * share * cos, centre.Y + radiusY * share * sin);
                }

                const double outer = 0.8;
                const double inner = 0.42;
                path.BeginFigure(At(from, outer), isFilled: true);
                path.ArcTo(At(to, outer), new Size(radiusX * outer, radiusY * outer), 0, false, SweepDirection.Clockwise);
                path.LineTo(At(to, inner));
                path.ArcTo(At(from, inner), new Size(radiusX * inner, radiusY * inner), 0, false, SweepDirection.CounterClockwise);
                path.EndFigure(isClosed: true);
            }

            context.DrawGeometry(filament, Edge, window);
        }

        context.DrawEllipse(Hole, Rim, centre, radiusX * 0.22, radiusY * 0.22);
    }
}
