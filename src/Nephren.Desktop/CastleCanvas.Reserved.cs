using System.Windows;
using System.Windows.Media;
using Nephren.Core;

namespace Nephren.Desktop;

public sealed partial class CastleCanvas
{
    private static readonly Brush RallyGround = MakeBrush("#354B4C");
    private static readonly Brush CampGround = MakeBrush("#47473B");
    private static readonly Brush CampFlame = MakeBrush("#E9A258");
    private static readonly Brush AreaLabel = MakeBrush("#D0D9D3");

    private void DrawReservedAreas(DrawingContext drawing, CastleCell anchor, int type, Rect viewport, bool future)
    {
        foreach (var area in CastleCatalog.ReservedAreas(type))
        {
            var origin = new CastleCell(anchor.X + area.Column, anchor.Y - area.Row);
            var bounds = new Rect(CellRect(origin).TopLeft, new Size(area.Width * cellSize, area.Height * cellSize));
            if (!bounds.IntersectsWith(viewport))
                continue;
            if (future)
                drawing.PushOpacity(0.36);
            Brush fill = area.Kind switch { CastleReservedKind.Rally => RallyGround, CastleReservedKind.Campfire => CampGround, _ => Reserved };
            drawing.DrawRectangle(fill, Outline, bounds);
            drawing.DrawRectangle(WorldFootprintHatch, null, bounds);
            if (showGrid && cellSize >= 5)
            {
                for (int column = 1; column < area.Width; column++)
                {
                    double x = bounds.X + column * cellSize;
                    drawing.DrawLine(FineGrid, new Point(x, bounds.Top), new Point(x, bounds.Bottom));
                }
                for (int row = 1; row < area.Height; row++)
                {
                    double y = bounds.Y + row * cellSize;
                    drawing.DrawLine(FineGrid, new Point(bounds.Left, y), new Point(bounds.Right, y));
                }
            }

            if (area.Kind == CastleReservedKind.Stockpile && showArtwork && artwork?.Get(CastleToolKind.Building, 52) is { } stockpile)
            {
                var picture = new Rect(bounds.X, bounds.Y, bounds.Width, bounds.Height - (showLabels && bounds.Height >= 48 ? 16 : 0));
                DrawArtwork(drawing, stockpile, picture);
            }
            else if (area.Kind is CastleReservedKind.Campfire or CastleReservedKind.Rally)
                DrawAreaSymbol(drawing, bounds, area.Kind == CastleReservedKind.Campfire);

            string label = area.Kind switch
            {
                CastleReservedKind.Stockpile => "初始仓库", CastleReservedKind.Campfire => "营火",
                CastleReservedKind.Rally => "聚集地", _ => ""
            };
            if (showLabels && label.Length > 0 && bounds.Width >= 45 && bounds.Height >= 38)
            {
                var caption = new Rect(bounds.Left, bounds.Bottom - 16, bounds.Width, 16);
                drawing.DrawRectangle(Outside, null, caption);
                DrawText(drawing, label, caption, AreaLabel, 10);
            }
            if (future)
                drawing.Pop();
        }
    }

    private static void DrawAreaSymbol(DrawingContext drawing, Rect bounds, bool campfire)
    {
        if (bounds.Width < 23 || bounds.Height < 21)
            return;
        double scale = Math.Min(bounds.Height, bounds.Width) / 5;
        scale = Math.Clamp(scale, 6, 18);
        var center = new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height * 0.43);
        if (campfire)
        {
            drawing.DrawEllipse(Outside, null, center + new Vector(0, scale * 0.45), scale * 0.72, scale * 0.24);
            var flame = new StreamGeometry();
            using (var path = flame.Open())
            {
                path.BeginFigure(center + new Vector(-scale * 0.40, scale * 0.22), true, true);
                path.QuadraticBezierTo(center + new Vector(-scale * 0.49, -scale * 0.12), center - new Vector(0, scale * 0.70), false, false);
                path.QuadraticBezierTo(center + new Vector(scale * 0.04, -scale * 0.14), center + new Vector(scale * 0.32, -scale * 0.18), false, false);
                path.QuadraticBezierTo(center + new Vector(scale * 0.67, scale * 0.45), center + new Vector(-scale * 0.40, scale * 0.22), false, false);
            }
            drawing.DrawGeometry(CampFlame, null, flame);
        }
        else
        {
            drawing.DrawEllipse(AreaLabel, null, center - new Vector(0, scale * 0.40), scale * 0.18, scale * 0.18);
            drawing.DrawEllipse(AreaLabel, null, center + new Vector(-scale * 0.40, scale * 0.16), scale * 0.18, scale * 0.18);
            drawing.DrawEllipse(AreaLabel, null, center + new Vector(scale * 0.40, scale * 0.16), scale * 0.18, scale * 0.18);
        }
    }
}
