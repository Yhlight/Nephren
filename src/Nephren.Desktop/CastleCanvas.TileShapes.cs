using System.Windows;
using System.Windows.Media;
using Nephren.Core;

namespace Nephren.Desktop;

public sealed partial class CastleCanvas
{
    private sealed record TileShape(StreamGeometry Rim,StreamGeometry Face,StreamGeometry Light,StreamGeometry Shade,ulong Pattern);
    private sealed record PlacedTileShape(Geometry? Rim,Geometry? Face,Geometry? Light,Geometry? Shade);
    private readonly Dictionary<(int Type,ulong Pattern),TileShape> tileShapes=[];
    private readonly Dictionary<(CastleCell Cell,int Type,ulong Pattern),PlacedTileShape> placedTileShapes=[];
    private (Point Center,double Zoom,Size Size)? placedTileView;
    private void DrawTileGeometry(DrawingContext drawing,Dictionary<CastleCell,int> tiles,double opacity,Dictionary<CastleCell,int>? adjoining,Rect viewport,CastleCellBounds? chunkArea=null)
    {
        viewport.Inflate(cellSize,cellSize);
        var visible=TilesInArea(tiles,chunkArea).Where(pair=>viewport.IntersectsWith(CellRect(pair.Key))).ToArray();
        var surfaces=new List<(TileStyle Style,Geometry Face,Geometry Light,Geometry Shade)>();
        if(opacity<1) drawing.PushOpacity(opacity);
        foreach(var group in visible.Where(pair=>TileStyles.ContainsKey(pair.Value)).GroupBy(pair=>pair.Value))
        {
            var rim=new GeometryGroup {FillRule=FillRule.Nonzero}; var face=new GeometryGroup {FillRule=FillRule.Nonzero};
            var light=new GeometryGroup {FillRule=FillRule.Nonzero}; var shade=new GeometryGroup {FillRule=FillRule.Nonzero};
            foreach(var (cell,type) in group)
            {
                var shape=TileShapeFor(cell,type,tiles,adjoining);
                var placed=PlaceTileShape(cell,type,shape);
                if(placed.Rim is {} edge) rim.Children.Add(edge); if(placed.Face is {} surface) face.Children.Add(surface);
                if(placed.Light is {} highlight) light.Children.Add(highlight); if(placed.Shade is {} shadow) shade.Children.Add(shadow);
            }
            rim.Freeze(); face.Freeze(); light.Freeze(); shade.Freeze();
            drawing.PushTransform(new TranslateTransform(0,cellSize*(group.Key==25?0.17:0.10))); drawing.DrawGeometry(TileShadow,null,rim); drawing.Pop();
            drawing.DrawGeometry(TileEdge,null,rim); surfaces.Add((TileStyles[group.Key],face,light,shade));
        }
        foreach(var (style,face,light,shade) in surfaces)
        {
            drawing.DrawGeometry(style.Face,null,face);
            if(style.Shade is {} shadow) drawing.DrawGeometry(shadow,null,shade);
            if(style.Light is {} highlight) drawing.DrawGeometry(highlight,null,light);
        }
        double dpi=VisualTreeHelper.GetDpi(this).PixelsPerDip;
        foreach(var (cell,type) in visible)
            if(IsCrenel(type)) DrawCrenel(drawing,CellRect(cell),type);
            else if(IsStair(type)) DrawStairBadge(drawing,CellRect(cell),type-180,dpi);
        if(opacity<1) drawing.Pop();
    }
    private PlacedTileShape PlaceTileShape(CastleCell cell,int type,TileShape shape)
    {
        var view=(center,cellSize,RenderSize); if(placedTileView!=view) { placedTileShapes.Clear(); placedTileView=view; }
        var key=(cell,type,shape.Pattern); if(placedTileShapes.TryGetValue(key,out var cached)) return cached;
        Point midpoint=Project(cell.X+0.5,cell.Y+0.5);
        var transform=new MatrixTransform(cellSize,0,0,cellSize,midpoint.X,midpoint.Y); transform.Freeze();
        Geometry? Place(StreamGeometry geometry)
        {
            if(geometry.IsEmpty()) return null;
            var placed=new GeometryGroup {Transform=transform,FillRule=FillRule.Nonzero}; placed.Children.Add(geometry); placed.Freeze(); return placed;
        }
        cached=new(Place(shape.Rim),Place(shape.Face),Place(shape.Light),Place(shape.Shade));
        if(placedTileShapes.Count>=8192) placedTileShapes.Clear(); placedTileShapes[key]=cached; return cached;
    }
    private TileShape TileShapeFor(CastleCell cell,int type,Dictionary<CastleCell,int> tiles,Dictionary<CastleCell,int>? adjoining)
    {
        bool water=type is 99 or 106;
        ulong pattern=0;
        for(int index=0;index<TileDirections.Length;index++)
        {
            var (x,y)=TileDirections[index]; var neighbor=new CastleCell(cell.X+x,cell.Y+y);
            bool onLayer=tiles.TryGetValue(neighbor,out int adjacent);
            if(!onLayer && adjoining is not null) adjoining.TryGetValue(neighbor,out adjacent);
            int kind=water ? adjacent==type?(onLayer?1:2):0 : IsSolidWall(adjacent)?(onLayer?1:2):IsWallSupport(adjacent)?(onLayer?3:4):0;
            pattern|=(ulong)kind<<(index*3);
        }
        if(water) pattern|=(ulong)((cell.X%3+1)+((cell.X+cell.Y)%3==0?4:0)+(cellSize>=9?8:0))<<24;
        if(tileShapes.TryGetValue((type,pattern),out var cached)) return cached;
        var style=TileStyles[type]; var rim=new StreamGeometry {FillRule=FillRule.Nonzero}; var face=new StreamGeometry {FillRule=FillRule.Nonzero};
        var light=new StreamGeometry {FillRule=FillRule.Nonzero}; var shade=new StreamGeometry {FillRule=FillRule.Nonzero};
        using(var edges=rim.Open()) using(var faces=face.Open()) using(var highlights=light.Open()) using(var shadows=shade.Open())
        {
            double width=style.HalfWidth;
            if(water)
            {
                double Extent(int x,int y)
                {
                    var neighbor=new CastleCell(cell.X+x,cell.Y+y);
                    if(tiles.TryGetValue(neighbor,out int adjacent)) return adjacent==type?0.52:width;
                    return adjoining?.GetValueOrDefault(neighbor)==type?0.60:width;
                }
                var area=new Rect(new Point(-Extent(-1,0),-Extent(0,1)),new Point(Extent(1,0),Extent(0,-1)));
                AddRectangle(faces,area);
                if(cellSize>=9 && (cell.X+cell.Y)%3!=0)
                {
                    var center=new Point(0,(cell.X%3-1)*0.12); var along=new Vector(1,0);
                    AddBand(highlights,center,along,0.08,0.14,0.022);
                    if(type==106) AddBand(shadows,center+new Vector(0.11,0.12),along,0.04,0.12,0.02);
                }
                area.Inflate(0.045,0.045); AddRectangle(edges,area);
            }
            else
            {
                double outer=style.HalfWidth+0.065;
                AddBand(edges,new(),new(1,0),outer,outer,outer); AddBand(faces,new(),new(1,0),width,width,width);
                for(int direction=0;direction<TileDirections.Length;direction++)
                {
                    var (x,y)=TileDirections[direction]; var neighbor=new CastleCell(cell.X+x,cell.Y+y);
                    bool onLayer=tiles.TryGetValue(neighbor,out int adjacent); if(!onLayer && adjoining is not null) adjoining.TryGetValue(neighbor,out adjacent);
                    bool diagonal=direction>=4; if(!IsSolidWall(adjacent) && (diagonal || !IsWallSupport(adjacent))) continue;
                    if(diagonal)
                    {
                        bool eastWest=IsSolidWall(tiles.GetValueOrDefault(new(cell.X+x,cell.Y))),northSouth=IsSolidWall(tiles.GetValueOrDefault(new(cell.X,cell.Y+y)));
                        if(eastWest && northSouth) { var corner=new Rect(new Point(),new Point(x*0.52,-y*0.52)); AddRectangle(faces,corner); AddRectangle(edges,corner); }
                        if(eastWest || northSouth) continue;
                    }
                    var along=new Vector(x,-y); double length=along.Length*(onLayer?0.52:0.70); along.Normalize();
                    AddBand(edges,new(),along,0,length,outer); AddBand(faces,new(),along,0,length,width);
                }
            }
        }
        rim.Freeze(); face.Freeze(); light.Freeze(); shade.Freeze(); cached=new(rim,face,light,shade,pattern);
        if(tileShapes.Count>=2048) tileShapes.Clear(); tileShapes[(type,pattern)]=cached; return cached;
    }
}
