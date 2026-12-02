using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Nephren.Core;

namespace Nephren.Desktop;

public sealed partial class CastleCanvas
{
    private sealed record SceneDrawing(DrawingGroup Drawing,Point Center,double Zoom,Size Size,double Dpi,HashSet<int> Selection,int? Marker,HashSet<int> Markers);
    private sealed record TileDrawing(DrawingGroup Drawing,Point Center,double Zoom,Size Size,double Dpi,Dictionary<CastleCell,int> Tiles,Dictionary<CastleCell,int>? Adjoining,double Opacity);
    private sealed record TextDrawing(DrawingGroup Drawing,double Width,double Height);
    private readonly List<SceneDrawing> sceneDrawings = [];
    private readonly List<TileDrawing> tileDrawings = [];
    private readonly Dictionary<(string Text,double Size,Brush Brush,double Dpi,string Culture),TextDrawing> labelDrawings = [];
    private Rect? recordingViewport;
    private Rect SceneViewport => recordingViewport ?? new Rect(RenderSize);
    internal int SceneBuildCount { get; private set; }
    internal int TileBuildCount { get; private set; }
    private void InvalidateScene() { sceneDrawings.Clear(); }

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
            try { using var context = scene.Open(); DrawSceneContent(context); }
            finally { recordingViewport = null; }
            if (scene.CanFreeze) scene.Freeze();
            cached = new(scene,center,cellSize,RenderSize,dpi,selected.ToHashSet(),selectedMarker,selectedMarkers.ToHashSet());
            sceneDrawings.Add(cached); if (sceneDrawings.Count>4) sceneDrawings.RemoveAt(0); SceneBuildCount++;
        }
        return cached;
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
