using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Nephren.Core;

namespace Nephren.Desktop;

public sealed partial class CastleCanvas
{
    private sealed record TileStyle(double HalfWidth, Brush Face, Brush? Light = null, Brush? Shade = null);

    private static readonly Brush TileEdge = MakeBrush("#39423D");
    private static readonly Brush TileShadow = MakeBrush("#73101817");
    private static readonly Brush HighCrenel = MakeBrush("#E0CCA3");
    private static readonly Brush LowCrenel = MakeBrush("#BCAA86");
    private static readonly Brush StairFill = MakeBrush("#695D85");
    private static readonly Brush StairText = MakeBrush("#FFF8EF");
    private static readonly Pen StairBorder = MakePen("#3A334A", 1);
    private static readonly Typeface StairTypeface = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    private static readonly Dictionary<int, TileStyle> TileStyles = new()
    {
        [25] = new(0.42, MakeBrush("#BCC7CD")),
        [46] = new(0.36, MakeBrush("#A78B65")),
        [99] = new(0.44, MakeBrush("#302D31"), MakeBrush("#5C504B"), MakeBrush("#242429")),
        [106] = new(0.44, MakeBrush("#376F78"), MakeBrush("#639BA0"), MakeBrush("#2A555E"))
    };

    private static readonly Dictionary<int, DrawingImage> TileToolPreviews =
        new[] { 25, 46, 26, 35, 36, 99, 106 }.ToDictionary(type => type, DrawToolPreview);

    private static readonly (int X, int Y)[] TileDirections =
        [(1, 0), (0, 1), (-1, 0), (0, -1), (1, 1), (-1, 1), (-1, -1), (1, -1)];

    private Dictionary<CastleCell, int> builtTiles = [];
    private Dictionary<CastleCell, int> futureTiles = [];
    private bool hasTileSteps;

    private static bool IsSolidWall(int type) => type is 25 or 46;
    private static bool IsCrenel(int type) => type is 26 or 35;
    private static bool IsStair(int type) => type is >= 181 and <= 186;
    private static bool IsTileLayerType(int type) => TileStyles.ContainsKey(type) || IsCrenel(type) || IsStair(type);
    private static bool IsWallSupport(int type) => type is >= 110 and <= 114 or >= 144 and <= 147;

    internal static DrawingImage? TileToolPreview(int id) => TileToolPreviews.GetValueOrDefault(id is >= 106 and <= 109 ? 106 : id);

    private static DrawingImage DrawToolPreview(int type)
    {
        var group = new DrawingGroup();
        using (DrawingContext drawing = group.Open())
        {
            drawing.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 32, 24));
            if (type == 36)
                DrawStairBadge(drawing, new Rect(7, 3, 18, 18), 1, 1);
            else if (IsCrenel(type))
            {
                for (int index = 0; index < 3; index++)
                    DrawCrenel(drawing, new Rect(2 + 9 * index, 7.5, 9, 9), type);
            }
            else
            {
                var style = TileStyles[type];
                double height = style.HalfWidth * 24;
                var face = new Rect(3, 12 - height / 2, 26, height);
                drawing.DrawRectangle(TileShadow, null, new Rect(face.X, face.Y + 2, face.Width, face.Height));
                drawing.DrawRectangle(style.Face, null, face);
                if (style.Light is { } light)
                    drawing.DrawRectangle(light, null, new Rect(6, face.Y + 2, 20, 1.2));
            }
        }
        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }

    private static Dictionary<CastleCell, int> CollectTiles(IEnumerable<CastleStep> layer)
    {
        var tiles = new Dictionary<CastleCell, int>();
        foreach (var step in layer)
        {
            if (!IsTileLayerType(step.Type) && !IsWallSupport(step.Type))
                continue;
            foreach (int offset in step.Offsets.Where(offset => offset is >= 0 and <= 9999))
            {
                var cell = CastleCell.FromOffset(offset);
                if (IsWallSupport(step.Type))
                {
                    foreach (var tile in CastleCatalog.Footprint(step.Type, cell))
                        if (!tile.Reserved && tile.Cell.IsInterior)
                            tiles[tile.Cell] = step.Type;
                }
                else
                    tiles[cell] = step.Type;
            }
        }
        return tiles;
    }

    private void DrawTileLayer(DrawingContext drawing, Dictionary<CastleCell, int> tiles, double opacity = 1,
        Dictionary<CastleCell, int>? adjoining = null)
    {
        if ((ReferenceEquals(tiles,builtTiles) || ReferenceEquals(tiles,futureTiles)) && tiles.Count > 0)
            DrawCachedTiles(drawing,tiles,opacity,adjoining);
        else DrawTileGeometry(drawing,tiles,opacity,adjoining,SceneViewport);
    }

    // Original path retained for pixel regression against cached unit geometry.
    private void DrawTileGeometryReference(DrawingContext drawing, Dictionary<CastleCell, int> tiles, double opacity,
        Dictionary<CastleCell, int>? adjoining, Rect viewport,CastleCellBounds? chunkArea=null)
    {
        viewport.Inflate(cellSize, cellSize);
        var visible = TilesInArea(tiles,chunkArea).Where(pair => viewport.IntersectsWith(CellRect(pair.Key))).ToArray();
        var groups = visible.Where(pair => TileStyles.ContainsKey(pair.Value)).GroupBy(pair => pair.Value);
        var surfaces = new List<(TileStyle Style, StreamGeometry Face, StreamGeometry Light, StreamGeometry Shade)>();
        if (opacity < 1)
            drawing.PushOpacity(opacity);
        foreach (var group in groups)
        {
            var style = TileStyles[group.Key];
            var rim = new StreamGeometry { FillRule = FillRule.Nonzero };
            var face = new StreamGeometry { FillRule = FillRule.Nonzero };
            var light = new StreamGeometry { FillRule = FillRule.Nonzero };
            var shade = new StreamGeometry { FillRule = FillRule.Nonzero };
            using (var edges = rim.Open())
            using (var faces = face.Open())
            using (var highlights = light.Open())
            using (var shadows = shade.Open())
            {
                foreach (var (cell, type) in group)
                {
                    Point midpoint = Project(cell.X + 0.5, cell.Y + 0.5);
                    double width = style.HalfWidth * cellSize;
                    if (type is 99 or 106)
                    {
                        double Extent(int x, int y)
                        {
                            var neighbor = new CastleCell(cell.X + x, cell.Y + y);
                            if (tiles.TryGetValue(neighbor, out int adjacent))
                                return adjacent == type ? 0.52 * cellSize : width;
                            return adjoining?.GetValueOrDefault(neighbor) == type ? 0.60 * cellSize : width;
                        }
                        var area = new Rect(new Point(midpoint.X - Extent(-1, 0), midpoint.Y - Extent(0, 1)),
                            new Point(midpoint.X + Extent(1, 0), midpoint.Y + Extent(0, -1)));
                        AddRectangle(faces, area);
                        if (cellSize >= 9 && (cell.X + cell.Y) % 3 != 0)
                        {
                            double shift = (cell.X % 3 - 1) * cellSize * 0.12;
                            var center = midpoint + new Vector(0, shift);
                            var along = new Vector(1, 0);
                            AddBand(highlights, center, along, cellSize * 0.08, cellSize * 0.14, cellSize * 0.022);
                            if (type == 106)
                                AddBand(shadows, center + new Vector(cellSize * 0.11, cellSize * 0.12), along,
                                    cellSize * 0.04, cellSize * 0.12, cellSize * 0.02);
                        }
                        area.Inflate(0.045 * cellSize, 0.045 * cellSize);
                        AddRectangle(edges, area);
                        continue;
                    }
                    double outer = (style.HalfWidth + 0.065) * cellSize;
                    var right = new Vector(1, 0);
                    AddBand(edges, midpoint, right, outer, outer, outer);
                    AddBand(faces, midpoint, right, width, width, width);
                    for (int direction = 0; direction < TileDirections.Length; direction++)
                    {
                        var (x, y) = TileDirections[direction];
                        var neighbor = new CastleCell(cell.X + x, cell.Y + y);
                        bool onLayer = tiles.TryGetValue(neighbor, out int adjacent);
                        if (!onLayer && adjoining is not null)
                            adjoining.TryGetValue(neighbor, out adjacent);
                        bool diagonal = direction >= 4;
                        if (!IsSolidWall(adjacent) && (diagonal || !IsWallSupport(adjacent)))
                            continue;
                        if (diagonal)
                        {
                            bool eastWest = IsSolidWall(tiles.GetValueOrDefault(new CastleCell(cell.X + x, cell.Y)));
                            bool northSouth = IsSolidWall(tiles.GetValueOrDefault(new CastleCell(cell.X, cell.Y + y)));
                            if (eastWest && northSouth)
                            {
                                // Four occupied corners form one solid platform with no opening at the intersection.
                                var corner = new Rect(midpoint, midpoint + new Vector(x, -y) * (0.52 * cellSize));
                                AddRectangle(faces, corner);
                                AddRectangle(edges, corner);
                            }
                            if (eastWest || northSouth)
                                continue;
                        }
                        var along = new Vector(x, -y);
                        double length = along.Length * cellSize * (onLayer ? 0.52 : 0.70);
                        along.Normalize();
                        AddBand(edges, midpoint, along, 0, length, outer);
                        AddBand(faces, midpoint, along, 0, length, width);
                    }
                }
            }
            drawing.PushTransform(new TranslateTransform(0, cellSize * (group.Key == 25 ? 0.17 : 0.10)));
            drawing.DrawGeometry(TileShadow, null, rim);
            drawing.Pop();
            drawing.DrawGeometry(TileEdge, null, rim);
            surfaces.Add((style, face, light, shade));
        }

        foreach (var (style, face, light, shade) in surfaces)
        {
            drawing.DrawGeometry(style.Face, null, face);
            if (style.Shade is { } shadow)
                drawing.DrawGeometry(shadow, null, shade);
            if (style.Light is { } highlight)
                drawing.DrawGeometry(highlight, null, light);
        }

        double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        foreach (var (cell, type) in visible)
        {
            if (IsCrenel(type))
                DrawCrenel(drawing, CellRect(cell), type);
            else if (IsStair(type))
                DrawStairBadge(drawing, CellRect(cell), type - 180, pixelsPerDip);
        }
        if (opacity < 1)
            drawing.Pop();
    }

    private static IEnumerable<KeyValuePair<CastleCell,int>> TilesInArea(Dictionary<CastleCell,int> tiles,CastleCellBounds? area)
    {
        if(area is not {} bounds) { foreach(var pair in tiles) yield return pair; yield break; }
        for(int x=bounds.Left;x<=bounds.Right;x++) for(int y=bounds.Bottom;y<=bounds.Top;y++)
        {
            var cell=new CastleCell(x,y); if(tiles.TryGetValue(cell,out int type)) yield return new(cell,type);
        }
    }

    private static void DrawCrenel(DrawingContext drawing, Rect cell, int type)
    {
        double inset = cell.Width * (type == 26 ? 0.23 : 0.30);
        cell.Inflate(-inset, -inset);
        drawing.DrawRectangle(type == 26 ? HighCrenel : LowCrenel, null, cell);
    }

    private static void DrawStairBadge(DrawingContext drawing, Rect cell, int level, double pixelsPerDip)
    {
        double cellWidth = cell.Width;
        cell.Inflate(-cellWidth * 0.11, -cellWidth * 0.11);
        drawing.DrawRectangle(StairFill, cellWidth >= 7 ? StairBorder : null, cell);
        if (cellWidth < 7)
            return;

        var number = new FormattedText(level.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight, StairTypeface, Math.Min(19, cellWidth * 0.62), StairText, pixelsPerDip);
        drawing.DrawText(number, new Point(cell.Left + (cell.Width - number.Width) / 2,
            cell.Top + (cell.Height - number.Height) / 2));
    }

    private static void AddBand(StreamGeometryContext path, Point center, Vector along, double back, double forward, double width)
    {
        Vector across = new(-along.Y * width, along.X * width);
        Point start = center - along * back;
        Point end = center + along * forward;
        path.BeginFigure(start - across, isFilled: true, isClosed: true);
        path.LineTo(end - across, isStroked: false, isSmoothJoin: false);
        path.LineTo(end + across, isStroked: false, isSmoothJoin: false);
        path.LineTo(start + across, isStroked: false, isSmoothJoin: false);
    }

    private static void AddRectangle(StreamGeometryContext path, Rect bounds)
    {
        var center = new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        AddBand(path, center, new Vector(1, 0), bounds.Width / 2, bounds.Width / 2, bounds.Height / 2);
    }
}
