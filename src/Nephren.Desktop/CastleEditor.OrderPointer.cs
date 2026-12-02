using System.Windows;

namespace Nephren.Desktop;

public partial class CastleEditor
{
    private (Point Start, int? Target)? orderTimelinePointer;
    private bool orderTimelineDragged;
    private (Point Start, int Index)? timelineSelectionPointer;

    private void CancelTimelinePointer()
    {
        timelineSelectionPointer=null;
        timelineDrag=null;
        orderTimelinePointer=null;
    }

    private void BeginTimelineSelectionPointer(Point point, int index) => timelineSelectionPointer=(point,index);

    private void FinishTimelineSelectionPointer(Point point, int? index)
    {
        var pointer=timelineSelectionPointer;
        timelineSelectionPointer=null;
        if(pointer is null || index!=pointer.Value.Index) return;
        var distance=point-pointer.Value.Start;
        if(Math.Abs(distance.X)>=SystemParameters.MinimumHorizontalDragDistance || Math.Abs(distance.Y)>=SystemParameters.MinimumVerticalDragDistance) return;
        ClearMergeAreas();
        markerIndex=null;
        SelectSteps([pointer.Value.Index],pointer.Value.Index,[]);
        var row=Timeline.Items.OfType<StepRow>().FirstOrDefault(row=>row.Index==pointer.Value.Index);
        if(row is not null && Timeline.ItemContainerGenerator.ContainerFromItem(row) is System.Windows.Controls.ListBoxItem item) item.Focus();
    }

    private void BeginTimelineOrderPointer(Point point, int? target)
    {
        orderTimelinePointer=(point,target);
        orderTimelineDragged=false;
    }

    private void TrackTimelineOrderPointer(Point point)
    {
        if(orderTimelinePointer is not {} pointer) return;
        var distance=point-pointer.Start;
        orderTimelineDragged|=Math.Abs(distance.X)>=SystemParameters.MinimumHorizontalDragDistance ||
            Math.Abs(distance.Y)>=SystemParameters.MinimumVerticalDragDistance;
    }

    private void FinishTimelineOrderPointer(Point point, int? target, bool before)
    {
        TrackTimelineOrderPointer(point);
        var pointer=orderTimelinePointer;
        orderTimelinePointer=null;
        if(pointer is null || orderTimelineDragged || target is null || pointer.Value.Target!=target) return;
        UpdateOrderTargetIndex(target,before);
        CommitCurrentOrderTarget();
    }
}
