using System.Windows;
using System.Windows.Media;

namespace Nephren.Desktop;

public sealed partial class CastleCanvas
{
    private readonly DrawingVisual backgroundVisual=new(), numbersVisual=new(), interactionVisual=new();
    private VisualCollection drawingLayers=null!;
    private DrawingGroup? displayedScene, displayedNumbers;
    private (Point Center,double Zoom,Size Size) backgroundView, numbersView;
    private bool numbersEnabled;
    private void InitializeDrawingLayers() => drawingLayers=new VisualCollection(this) { backgroundVisual,comparisonVisual,guidesVisual,numbersVisual,interactionVisual };
    protected override int VisualChildrenCount => drawingLayers?.Count ?? 0;
    protected override Visual GetVisualChild(int index) => drawingLayers[index];

    internal void UpdateDrawingLayers()
    {
        var view=(center,cellSize,RenderSize); var scene=GetSceneDrawing();
        var map=new Rect(Project(Nephren.Core.CastleCell.First,Nephren.Core.CastleCell.Last+1),Project(Nephren.Core.CastleCell.Last+1,Nephren.Core.CastleCell.First));
        UpdateComparisonLayer(map);
        UpdateGuideLayer(map);
        if(!ReferenceEquals(displayedScene,scene.Drawing) || backgroundView!=view)
        {
            using var context=backgroundVisual.RenderOpen();
            context.DrawRectangle(Outside,null,new Rect(RenderSize));
            context.PushClip(new RectangleGeometry(map)); DrawCachedScene(context); context.Pop();
            context.DrawRectangle(null,MajorGrid,map); displayedScene=scene.Drawing; backgroundView=view;
        }
        // Preparing the stable layer does not depend on the hovered or selected step.
        using(var preparation=new DrawingGroup().Open()) DrawStepNumbers(preparation);
        if(!ReferenceEquals(displayedNumbers,numberLayer) || numbersView!=view || numbersEnabled!=displayOptions.ShowStepNumbers)
        {
            using var context=numbersVisual.RenderOpen();
            context.PushClip(new RectangleGeometry(map)); DrawStepNumbers(context); context.Pop();
            displayedNumbers=numberLayer; numbersView=view; numbersEnabled=displayOptions.ShowStepNumbers;
        }
        using(var context=interactionVisual.RenderOpen())
        {
            context.PushClip(new RectangleGeometry(map)); DrawImportantNumbers(context); DrawPreview(context); DrawSnapHint(context);
            foreach(var area in mergeAreas)
            {
                var bounds=CellRect(new(area.Left,area.Bottom)); bounds.Union(CellRect(new(area.Right,area.Top)));
                context.DrawRectangle(null,CursorOutline,bounds);
            }
            foreach(int offset in mergePreview) context.DrawRectangle(SelectionFill,SelectionOutline,CellRect(Nephren.Core.CastleCell.FromOffset(offset)));
            DrawPartialCells(context); DrawOrderTarget(context); DrawEditingIndicators(context); context.Pop();
        }
    }
    private int? orderTarget;
    internal void SetOrderTarget(int? index) { orderTarget=index; InvalidateVisual(); }
    private void DrawOrderTarget(DrawingContext drawing)
    {
        if(orderTarget is not int index || index<0 || index>=steps.Count) return;
        foreach(int offset in steps[index].Offsets)
        {
            var rect=CellRect(Nephren.Core.CastleCell.FromOffset(offset));
            int size=Nephren.Core.CastleCatalog.Find(steps[index].Type)?.Size ?? 1;
            rect.Size=new Size(size*cellSize,size*cellSize); drawing.DrawRectangle(null,CursorOutline,rect);
        }
    }
}
