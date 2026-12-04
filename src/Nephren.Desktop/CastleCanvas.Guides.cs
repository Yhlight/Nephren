using System.Windows;
using System.Windows.Media;
using Nephren.Core;

namespace Nephren.Desktop;

public sealed partial class CastleCanvas
{
    private readonly DrawingVisual guidesVisual = new();
    private CastleGuide[] guideLines = [];
    private StreamGeometry regularGuides = new(), symmetryGuides = new();
    private bool guidesVisible = true;
    private int guideGeneration;
    private (int Generation, Point Center, double Zoom, Size Size) guideView = (-1, default, -1, default);
    private double? snapGuideX, snapGuideY;
    internal void SetGuides(IReadOnlyList<CastleGuide> lines, bool visible)
    {
        if (guideLines.SequenceEqual(lines) && guidesVisible == visible) return;
        guideLines = lines.ToArray(); guidesVisible = visible; guideGeneration++;
        StreamGeometry Build(bool symmetry)
        {
            var geometry = new StreamGeometry();
            using (var context = geometry.Open()) foreach (var line in guideLines.Where(line => line.Symmetry == symmetry))
            {
                context.BeginFigure(line.Axis == CastleGuideAxis.Vertical ? new(line.Coordinate, 1) : new Point(1, line.Coordinate), false, false);
                context.LineTo(line.Axis == CastleGuideAxis.Vertical ? new(line.Coordinate, 99) : new Point(99, line.Coordinate), true, false);
            }
            geometry.Freeze(); return geometry;
        }
        regularGuides = Build(false); symmetryGuides = Build(true); InvalidateVisual();
    }
    internal void SetSnapHint(double? x, double? y)
    { if (snapGuideX == x && snapGuideY == y) return; snapGuideX = x; snapGuideY = y; InvalidateVisual(); }
    private void DrawGuides(DrawingContext drawing)
    {
        if (!guidesVisible || guideLines.Length == 0) return;
        var origin = Project(0, 0); drawing.PushTransform(new MatrixTransform(cellSize, 0, 0, -cellSize, origin.X, origin.Y));
        var regular = new Pen(MakeBrush("#76AFC8"), 1 / cellSize) { DashStyle = DashStyles.Dash };
        var symmetry = new Pen(MakeBrush("#D5AF6D"), 1.5 / cellSize) { DashStyle = DashStyles.DashDot };
        regular.Freeze(); symmetry.Freeze(); drawing.DrawGeometry(null, regular, regularGuides); drawing.DrawGeometry(null, symmetry, symmetryGuides); drawing.Pop();
    }
    private void UpdateGuideLayer(Rect clip)
    {
        var key = (guideGeneration, center, cellSize, RenderSize); if (guideView == key) return;
        using var drawing = guidesVisual.RenderOpen(); drawing.PushClip(new RectangleGeometry(clip)); DrawGuides(drawing); drawing.Pop(); guideView = key;
    }
    private void DrawSnapHint(DrawingContext drawing)
    {
        var pen = new Pen(MakeBrush("#E8D58F"), 1) { DashStyle = DashStyles.Dot }; pen.Freeze();
        if (snapGuideX is { } x) drawing.DrawLine(pen, Project(x, 1), Project(x, 99));
        if (snapGuideY is { } y) drawing.DrawLine(pen, Project(1, y), Project(99, y));
    }
}
