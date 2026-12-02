using System.Windows;
using System.Windows.Media;
using Nephren.Core;

namespace Nephren.Desktop;

public sealed partial class CastleCanvas
{
    private BlueprintDisplayOptions displayOptions = new();
    internal void SetDisplayOptions(BlueprintDisplayOptions options)
    {
        options.Validate(); displayOptions = options; ClearMarkerHover(); InvalidateVisual();
    }

    private static Brush CreateFootprintHatch()
    {
        var drawing = new DrawingGroup { ClipGeometry = new RectangleGeometry(new Rect(0, 0, 9, 9)) };
        using (var context = drawing.Open())
        {
            var pen = MakePen("#30ADC6B9", 1);
            context.DrawLine(pen, new Point(-1, 1), new Point(1, -1));
            context.DrawLine(pen, new Point(-1, 10), new Point(10, -1));
            context.DrawLine(pen, new Point(8, 10), new Point(10, 8));
        }
        drawing.Freeze();
        var brush = new DrawingBrush(drawing) { TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute, ViewboxUnits = BrushMappingMode.Absolute,
            Viewport = new Rect(0, 0, 9, 9), Viewbox = new Rect(0, 0, 9, 9), Stretch = Stretch.None };
        brush.Freeze(); return brush;
    }

    private Rect MarkerBounds(CastleMarker marker)
    {
        Rect cell = CellRect(CastleCell.FromOffset(marker.Offset));
        bool sprite = showArtwork && cellSize >= 8 && artwork?.Get(CastleToolKind.Marker, marker.Type) is not null;
        double width = (sprite ? Math.Clamp(cellSize, 14, 34) : 2 * Math.Clamp(cellSize * 0.52, 2.5, 10)) * displayOptions.MarkerScale;
        return new Rect(cell.X + (cell.Width - width) / 2, cell.Y + (cell.Height - width) / 2, width, width);
    }

}
