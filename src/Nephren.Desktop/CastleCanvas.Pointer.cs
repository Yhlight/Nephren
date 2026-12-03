using System.Windows;
using System.Windows.Input;
using Nephren.Core;
namespace Nephren.Desktop;
public sealed partial class CastleCanvas
{
    internal bool HasPointerGesture => dragStart is not null;
    internal void BeginPointerGesture(Point point,ModifierKeys modifiers)
    {
        pointerStart=point; passedDragThreshold=false; dragStart=CellAt(point); dragModifiers=modifiers;
        pointerHit=Tool?.Kind==CastleToolKind.Select ? HitTestSelection(point) : HitTestContent(point);
        pointerKind=Tool?.Kind==CastleToolKind.Select && modifiers==ModifierKeys.Alt && !pasteMode ? CastleGestureKind.Measure : Tool?.Kind!=CastleToolKind.Select ? CastleGestureKind.Draw :
            modifiers.HasFlag(ModifierKeys.Shift) || IsSelectionAt?.Invoke(pointerHit)!=true ? CastleGestureKind.Marquee : CastleGestureKind.Move;
        dragCells.Clear(); dragCells.Add(dragStart.Value);
    }
    internal void TrackPointerGesture(Point point)
    {
        if(dragStart is null) return;
        var distance=point-pointerStart;
        passedDragThreshold|=Math.Abs(distance.X)>=SystemParameters.MinimumHorizontalDragDistance || Math.Abs(distance.Y)>=SystemParameters.MinimumVerticalDragDistance;
        var cell=CellAt(point);
        if(dragCells[^1]!=cell && (pointerKind==CastleGestureKind.Draw || passedDragThreshold)) dragCells.Add(cell);
    }
    internal CastleGesture FinishPointerGesture(Point point)
    {
        TrackPointerGesture(point);
        return new(dragStart!.Value,dragCells.ToArray(),dragModifiers,
            pointerKind is CastleGestureKind.Draw or CastleGestureKind.Measure ? pointerKind : passedDragThreshold ? pointerKind : CastleGestureKind.Click) { StartHit = pointerHit };
    }
}
