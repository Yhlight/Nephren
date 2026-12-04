using System.Windows;
using System.Windows.Media;
using Nephren.Core;

namespace Nephren.Desktop;

public sealed partial class CastleCanvas
{
    private CastleComparisonResult? comparison;
    private CastleChangeItem[] comparisonRows = [];
    private IReadOnlyList<CastleCell> comparisonFocus = [];
    private int comparisonGeneration;
    private (int Generation, double Zoom) comparisonDrawingKey = (-1, -1);
    private DrawingGroup? comparisonDrawing;
    private readonly Dictionary<IReadOnlyList<CastleCell>, Geometry> comparisonGeometries = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<double, DrawingGroup> comparisonZoomDrawings = [];
    internal int ComparisonGeometryBuildCount { get; private set; }
    private readonly DrawingVisual comparisonVisual = new();
    private (int Generation, Point Center, double Zoom, Size Size) comparisonView = (-1, default, -1, default);
    internal void SetComparison(CastleComparisonResult? result, IEnumerable<CastleChangeItem>? rows = null)
    {
        var next = rows?.ToArray() ?? result?.Changes.ToArray() ?? [];
        if (ReferenceEquals(comparison, result) && comparisonRows.SequenceEqual(next) && (result is not null || comparisonFocus.Count == 0)) return;
        comparison = result; comparisonRows = next; comparisonFocus = []; comparisonGeometries.Clear(); comparisonZoomDrawings.Clear(); comparisonGeneration++; InvalidateVisual();
    }
    internal void SetComparisonFocus(IReadOnlyList<CastleCell> cells)
    { comparisonGeometries.Remove(comparisonFocus); comparisonFocus = cells.ToArray(); comparisonZoomDrawings.Clear(); comparisonGeneration++; InvalidateVisual(); }
    private void DrawComparison(DrawingContext context)
    {
        if (comparisonDrawingKey != (comparisonGeneration, cellSize))
        {
            if (comparisonZoomDrawings.TryGetValue(cellSize, out var cached))
            { comparisonDrawing = cached; comparisonDrawingKey = (comparisonGeneration, cellSize); }
            else
            {
            var group = new DrawingGroup();
            Geometry GeometryFor(IReadOnlyList<CastleCell> cells)
            {
                if (comparisonGeometries.TryGetValue(cells, out var cachedGeometry)) return cachedGeometry;
                var geometry = new StreamGeometry(); var occupied = cells.Where(cell => cell.IsInterior).ToHashSet();
                using (var outline = geometry.Open())
                    foreach (var cell in occupied)
                    {
                        void Edge(CastleCell neighbor, Point a, Point b) { if (occupied.Contains(neighbor)) return; outline.BeginFigure(a, false, false); outline.LineTo(b, true, false); }
                        Edge(new(cell.X - 1, cell.Y), new(cell.X, cell.Y), new(cell.X, cell.Y + 1));
                        Edge(new(cell.X + 1, cell.Y), new(cell.X + 1, cell.Y), new(cell.X + 1, cell.Y + 1));
                        Edge(new(cell.X, cell.Y - 1), new(cell.X, cell.Y), new(cell.X + 1, cell.Y));
                        Edge(new(cell.X, cell.Y + 1), new(cell.X, cell.Y + 1), new(cell.X + 1, cell.Y + 1));
                    }
                geometry.Freeze(); comparisonGeometries[cells] = geometry; ComparisonGeometryBuildCount++; return geometry;
            }
            Pen PenFor(string color, bool dashed = false, double width = 1.8)
            {
                var pen = new Pen(MakeBrush(color), width / cellSize);
                if (dashed) pen.DashStyle = DashStyles.Dash;
                pen.Freeze(); return pen;
            }
            using (var drawing = group.Open())
            {
                foreach (var row in comparisonRows)
                {
                    string color = row.Kind switch { CastleChangeKind.Added => "#83D9A1", CastleChangeKind.Removed => "#F09494", CastleChangeKind.Moved => "#E4BD71", CastleChangeKind.Order => "#81B8F1", CastleChangeKind.WallGroup => "#C9A3F1", _ => "#BDCFD6" };
                    if (row.BeforeCells.Count > 0) drawing.DrawGeometry(null, PenFor(row.Kind == CastleChangeKind.Moved ? "#F09494" : color, true), GeometryFor(row.BeforeCells));
                    if (row.AfterCells.Count > 0) drawing.DrawGeometry(null, PenFor(color), GeometryFor(row.AfterCells));
                    if (row.Kind == CastleChangeKind.Moved && row.BeforeCells.Count > 0 && row.AfterCells.Count > 0)
                    {
                        Point Center(IReadOnlyList<CastleCell> cells) => new((cells.Min(cell => cell.X) + cells.Max(cell => cell.X) + 1) / 2d, (cells.Min(cell => cell.Y) + cells.Max(cell => cell.Y) + 1) / 2d);
                        drawing.DrawLine(PenFor(color), Center(row.BeforeCells), Center(row.AfterCells));
                    }
                }
                if (comparisonFocus.Count > 0) drawing.DrawGeometry(null, PenFor("#FFF2B3", width: 3), GeometryFor(comparisonFocus));
            }
            group.Freeze(); comparisonDrawing = group; comparisonDrawingKey = (comparisonGeneration, cellSize);
            if (comparisonZoomDrawings.Count >= 8) comparisonZoomDrawings.Remove(comparisonZoomDrawings.Keys.First());
            comparisonZoomDrawings[cellSize] = group;
            }
        }
        var origin = Project(0, 0);
        context.PushTransform(new MatrixTransform(cellSize, 0, 0, -cellSize, origin.X, origin.Y));
        context.DrawDrawing(comparisonDrawing); context.Pop();
    }
    private void UpdateComparisonLayer(Rect clip)
    {
        var key = (comparisonGeneration, center, cellSize, RenderSize);
        if (comparisonView == key) return;
        using var context = comparisonVisual.RenderOpen(); context.PushClip(new RectangleGeometry(clip)); DrawComparison(context); context.Pop(); comparisonView = key;
    }
}
