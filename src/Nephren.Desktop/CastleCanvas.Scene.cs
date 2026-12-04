using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Nephren.Core;

namespace Nephren.Desktop;

public sealed partial class CastleCanvas
{
    private sealed record SceneDrawing(DrawingGroup Drawing,Point Center,double Zoom,Size Size,double Dpi,HashSet<int> Selection,int? Marker,HashSet<int> Markers,SceneLayers Layers);
    private sealed class SceneLayers
    {
        internal readonly DrawingGroup FutureTiles=new(),FutureSteps=new(),BuiltTiles=new(),BuiltSteps=new();
        internal int Phase;
        internal Dictionary<CastleCell,int>? Built,Future;
    }
    private SceneLayers? recordingLayers;
    private sealed record TileDrawing(DrawingGroup Drawing,Point Center,double Zoom,Size Size,double Dpi,Dictionary<CastleCell,int> Tiles,Dictionary<CastleCell,int>? Adjoining,double Opacity);
    private sealed record TextDrawing(DrawingGroup Drawing,double Width,double Height);
    private readonly List<SceneDrawing> sceneDrawings = [];
    private readonly List<TileDrawing> tileDrawings = [];
    private readonly Dictionary<(string Text,double Size,Brush Brush,double Dpi,string Culture),TextDrawing> labelDrawings = [];
    private readonly Dictionary<(int Index,bool Future,bool Selected),DrawingGroup> stepDrawings=[];
    private (Point Center,double Zoom,Size Size,double Dpi)? stepDrawingView;
    private Rect? recordingViewport;
    private Rect SceneViewport => recordingViewport ?? new Rect(RenderSize);
    internal int SceneBuildCount { get; private set; }
    internal int TileBuildCount { get; private set; }
    private void InvalidateScene()
    {
        sceneDrawings.Clear();
        stepDrawings.Clear(); stepDrawingView=null;
    }

    private DrawingGroup SceneStep(int index,bool future)
    {
        double dpi=VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if(stepDrawingView is not {} view || view.Zoom!=cellSize || view.Size!=RenderSize || view.Dpi!=dpi || view.Center!=center)
        { stepDrawings.Clear(); stepDrawingView=(center,cellSize,RenderSize,dpi); }
        var key=(index,future,selected.Contains(index));
        if(!stepDrawings.TryGetValue(key,out var group))
        {
            group=new DrawingGroup(); using(var context=group.Open()) DrawStep(context,steps[index],future?Future:null,key.Item3);
            group.Freeze();
            if(stepDrawings.Count>=4096) stepDrawings.Clear();
            stepDrawings[key]=group;
        }
        return group;
    }
    private bool HasStepDrawing(int index) => !IsTileLayerType(steps[index].Type) || selected.Contains(index);

    private SceneDrawing GetSceneDrawing()
    {
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var cached = sceneDrawings.LastOrDefault(item => Math.Abs(item.Zoom-cellSize)<1e-7 && item.Size==RenderSize && item.Dpi==dpi && item.Selection.SetEquals(selected) &&
            item.Marker==selectedMarker && item.Markers.SetEquals(selectedMarkers) && Math.Abs(item.Center.X-center.X)*cellSize <= 32 && Math.Abs(item.Center.Y-center.Y)*cellSize <= 32);
        if (cached is null)
        {
            // Record beyond the visible edge so a nearby pan can translate this scene.
            var viewport = new Rect(-64,-64,ActualWidth+128,ActualHeight+128);
            var scene = new DrawingGroup { ClipGeometry = new RectangleGeometry(viewport) };
            recordingViewport = viewport;
            recordingLayers=new();
            try { using var context = scene.Open(); DrawSceneContent(context); }
            finally { recordingViewport = null; }
            cached = new(scene,center,cellSize,RenderSize,dpi,selected.ToHashSet(),selectedMarker,selectedMarkers.ToHashSet(),recordingLayers);
            recordingLayers=null;
            sceneDrawings.Add(cached); if (sceneDrawings.Count>4) sceneDrawings.RemoveAt(0); SceneBuildCount++;
        }
        else UpdateScenePhase(cached);
        return cached;
    }
    private void UpdateScenePhase(SceneDrawing cached)
    {
        var layers=cached.Layers;
        if(layers.Phase==stepIndex && ReferenceEquals(layers.Built,builtTiles) && ReferenceEquals(layers.Future,futureTiles)) return;
        Point actualCenter=center; center=cached.Center;
        recordingViewport=new Rect(-64,-64,ActualWidth+128,ActualHeight+128);
        try
        {
            int next=Math.Clamp(stepIndex,-1,steps.Count-1);
            while(layers.Phase<next)
            {
                int index=++layers.Phase;
                if (!HasStepDrawing(index)) continue;
                if(showFuture) layers.FutureSteps.Children.RemoveAt(layers.FutureSteps.Children.Count-1);
                layers.BuiltSteps.Children.Add(SceneStep(index,false));
            }
            while(layers.Phase>next)
            {
                int index=layers.Phase--;
                if (!HasStepDrawing(index)) continue;
                layers.BuiltSteps.Children.RemoveAt(layers.BuiltSteps.Children.Count-1);
                if(showFuture) layers.FutureSteps.Children.Add(SceneStep(index,true));
            }
            if(!ReferenceEquals(layers.Built,builtTiles) || !ReferenceEquals(layers.Future,futureTiles))
            {
                using(var context=layers.BuiltTiles.Open()) DrawTileLayer(context,builtTiles);
                using(var context=layers.FutureTiles.Open()) if(showFuture) DrawTileLayer(context,futureTiles,0.32,builtTiles);
                layers.Built=builtTiles; layers.Future=futureTiles;
            }
        }
        finally { center=actualCenter; recordingViewport=null; }
    }
    private void DrawCachedScene(DrawingContext drawing)
    {
        var cached=GetSceneDrawing();
        drawing.PushTransform(new TranslateTransform((cached.Center.X-center.X)*cellSize,(center.Y-cached.Center.Y)*cellSize));
        drawing.DrawDrawing(cached.Drawing); drawing.Pop();
    }

    private void DrawCachedTiles(DrawingContext drawing,Dictionary<CastleCell,int> tiles,double opacity,Dictionary<CastleCell,int>? adjoining)
    {
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var cached = tileDrawings.LastOrDefault(item => ReferenceEquals(item.Tiles,tiles) && ReferenceEquals(item.Adjoining,adjoining) && item.Opacity==opacity && Math.Abs(item.Zoom-cellSize)<1e-7 && item.Size==RenderSize && item.Dpi==dpi &&
            Math.Abs(item.Center.X-center.X)*cellSize<=16 && Math.Abs(item.Center.Y-center.Y)*cellSize<=16);
        if (cached is null)
        {
            var group = new DrawingGroup();
            var viewport=SceneViewport; viewport.Inflate(16,16);
            using (var context=group.Open()) DrawTileGeometry(context,tiles,opacity,adjoining,viewport);
            if (group.CanFreeze) group.Freeze(); cached = new(group,center,cellSize,RenderSize,dpi,tiles,adjoining,opacity);
            tileDrawings.Add(cached); if (tileDrawings.Count>8) tileDrawings.RemoveAt(0); TileBuildCount++;
        }
        drawing.PushTransform(new TranslateTransform((cached.Center.X-center.X)*cellSize,(center.Y-cached.Center.Y)*cellSize)); drawing.DrawDrawing(cached.Drawing); drawing.Pop();
    }

    private void DrawCachedText(DrawingContext drawing,string text,Rect rect,Brush brush,double size)
    {
        var key = (text,size,brush,VisualTreeHelper.GetDpi(this).PixelsPerDip,CultureInfo.CurrentCulture.Name);
        if (!labelDrawings.TryGetValue(key,out var cached))
        {
            var formatted = new FormattedText(text,CultureInfo.CurrentCulture,FlowDirection.LeftToRight,Labels,size,brush,key.Item4);
            var group = new DrawingGroup(); using(var context=group.Open()) context.DrawText(formatted,new Point());
            if(group.CanFreeze) group.Freeze(); cached = new(group,formatted.Width,formatted.Height);
            if(labelDrawings.Count>=256) labelDrawings.Clear(); labelDrawings[key]=cached;
        }
        if(cached.Width>rect.Width || cached.Height>rect.Height) return;
        drawing.PushTransform(new TranslateTransform(rect.X+(rect.Width-cached.Width)/2,rect.Y+(rect.Height-cached.Height)/2)); drawing.DrawDrawing(cached.Drawing); drawing.Pop();
    }
}
