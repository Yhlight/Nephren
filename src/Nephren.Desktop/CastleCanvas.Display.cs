using System.Windows;
using System.Windows.Media;
using Nephren.Core;

namespace Nephren.Desktop;

public sealed partial class CastleCanvas
{
    internal ImageSource CreateThumbnail(Size size)
    {
        Measure(size); Arrange(new Rect(size));
        var cells = steps.SelectMany(step => step.Offsets.SelectMany(offset => CastleCatalog.Footprint(step.Type, CastleCell.FromOffset(offset)).Select(tile => tile.Cell)))
            .Concat(markers.Select(marker => CastleCell.FromOffset(marker.Offset))).Where(cell => cell.IsInterior).ToArray();
        if (cells.Length > 0)
        {
            int left = cells.Min(cell => cell.X), right = cells.Max(cell => cell.X), bottom = cells.Min(cell => cell.Y), top = cells.Max(cell => cell.Y);
            center = new((left + right + 1) / 2d, (bottom + top + 1) / 2d);
            cellSize = Math.Clamp(Math.Min((size.Width - 12) / (right - left + 3), (size.Height - 12) / (top - bottom + 3)), 1, 40);
        }
        var drawing = new DrawingGroup { ClipGeometry = new RectangleGeometry(new Rect(size)) };
        using (var context = drawing.Open()) DrawSnapshot(context);
        var image = new DrawingImage((DrawingGroup)drawing.GetCurrentValueAsFrozen()); image.Freeze(); return image;
    }
    private BlueprintDisplayOptions displayOptions = new();
    private DrawingBrush? worldHatch;
    private Point worldHatchOrigin;
    private DrawingBrush WorldFootprintHatch
    {
        get
        {
            // A map anchor keeps the stripe phase identical when a retained scene moves.
            var origin=Project(0,0);
            if(worldHatch is null || worldHatchOrigin!=origin)
            {
                worldHatchOrigin=origin; worldHatch=(DrawingBrush)FootprintHatch.Clone(); worldHatch.Viewport=new Rect(origin,new Size(9,9)); worldHatch.Freeze();
            }
            return worldHatch;
        }
    }
    internal void SetDisplayOptions(BlueprintDisplayOptions options)
    {
        if (options.MarkerScale != displayOptions.MarkerScale) InvalidateScene();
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
