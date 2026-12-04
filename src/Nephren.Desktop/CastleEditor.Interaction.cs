using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Nephren.Core;

namespace Nephren.Desktop;

public partial class CastleEditor
{
    private HashSet<int>? orderSelection;
    private int? orderTargetIndex;
    private bool orderBefore;
    private CastleStepMovePreview? orderPreview;
    private int previewIndex=-1, insertionAnchor=-1;
    private bool suppressFollowSelection;
    internal bool HasActiveInteraction => HasToolPaletteGesture || orderSelection is not null || HasPlacementDraft || Map.IsDragging;
    private Window? interactionWindow;
    private bool suppressCanvasRightMenu;
    private bool CancelCanvasAction()
    {
        if (document is null || OperationWindow.IsBusy || !WorkspaceMessageBox.CanInteractWith(Window.GetWindow(this))) return false;
        // Explicit previews own their context menus; only drawing gestures/tools use right-click cancellation.
        if (pasteDraft is not null || transformDraft is not null || spatialDraft is not null || orderSelection is not null) return false;
        if (Map.Tool?.Kind == CastleToolKind.Select && !HasActiveInteraction) return false;
        StopPlayback(); CancelOrderTarget(); CancelPlacement(); Map.CancelGesture();
        SelectDefaultTool(); Map.Focus(); return true;
    }
    private void StopInteractionOnDeactivate(object? sender,EventArgs e) { StopPlayback(); CancelOrderTarget(); CancelTimelinePointer(); CancelToolPaletteGesture(); Map.CancelGesture(); Map.EndSpacePan(); }
    private void InitializeInteraction()
    {
        Map.PreviewMouseRightButtonDown += (_, e) =>
        {
            suppressCanvasRightMenu = CancelCanvasAction();
            if (suppressCanvasRightMenu) e.Handled = true;
        };
        Map.PreviewMouseRightButtonUp += (_, e) =>
        {
            if (!suppressCanvasRightMenu) return;
            e.Handled = true;
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle, new Action(() => suppressCanvasRightMenu = false));
        };
        Loaded+=(_,_)=> { interactionWindow=Window.GetWindow(this); if(interactionWindow is not null) interactionWindow.Deactivated+=StopInteractionOnDeactivate; };
        PreviewKeyUp+=(_,e)=> { if(e.Key==Key.Space) Map.EndSpacePan(); if(orderSelection is not null && e.Key is Key.LeftShift or Key.RightShift) UpdateOrderTargetIndex(orderTargetIndex,false); };
        Unloaded+=(_,_)=> { if(interactionWindow is not null) interactionWindow.Deactivated-=StopInteractionOnDeactivate; interactionWindow=null; CancelOrderTarget(); CancelTimelinePointer(); CancelToolPaletteGesture(); Map.CancelGesture(); Map.EndSpacePan(); };
        Timeline.MouseMove+=(_,e)=>
        {
            if(orderSelection is null) return;
            TrackTimelineOrderPointer(e.GetPosition(Timeline));
            UpdateOrderTargetIndex(TimelineRow(e.OriginalSource),Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        };
        Timeline.MouseLeave+=(_,_)=> { orderTimelinePointer=null; timelineSelectionPointer=null; };
        Timeline.PreviewMouseLeftButtonUp+=(_,e)=>
        {
            if(orderSelection is not null)
            {
                FinishTimelineOrderPointer(e.GetPosition(Timeline),TimelineRow(e.OriginalSource),Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
                e.Handled=true;
            }
            else if(timelineSelectionPointer is not null)
            {
                if(Keyboard.Modifiers==ModifierKeys.None) FinishTimelineSelectionPointer(e.GetPosition(Timeline),TimelineRow(e.OriginalSource));
                timelineSelectionPointer=null; timelineDrag=null;
                e.Handled=true;
            }
        };
    }
    private bool IsSelectedAt(CastleHit hit) => hit.Marker >= 0 ? selectedMarkers.Contains(hit.Marker) && document?.LockedMarkers.Contains(hit.Marker) != true : selection.Contains(hit.Step) && (!partialCells.TryGetValue(hit.Step, out var cells) || cells.Contains(hit.Cell.Offset)) && document?.LockedSteps.Contains(hit.Step) != true;
    private CastleHit GestureHit(CastleGesture gesture) => gesture.StartHit ?? (Map.Tool?.Kind==CastleToolKind.Select ? Map.SelectionHitCell(gesture.Start) : Map.HitTestCell(gesture.Start));
    internal bool HandleInteractionKey(Key key,ModifierKeys modifiers,DependencyObject? source)
    {
        if (HasToolPaletteGesture) { if (key == Key.Escape) CancelToolPaletteGesture(); return true; }
        if (HandleBlueprintCommandKey(key, modifiers, source)) return true;
        if(document is null) return false;
        if (ComparisonList.IsKeyboardFocusWithin)
        {
            if (key == Key.Enter && ComparisonList.SelectedItem is CastleChangeItem item) { Map.CenterOnBounds(item.BeforeCells.Concat(item.AfterCells)); return true; }
            return key is Key.Delete or Key.Back or Key.M or Key.C or Key.V or Key.X or Key.Z or Key.Y or Key.Space or Key.P || modifiers.HasFlag(ModifierKeys.Alt);
        }
        if(modifiers==(ModifierKeys.Control|ModifierKeys.Shift) && key==Key.E) { ExportPreviewClick(this,new RoutedEventArgs()); return true; }
        if(key==Key.Escape && playing) { StopPlayback(); return true; }
        if(key==Key.Escape && orderSelection is not null) { CancelOrderTarget(); return true; }
        if(modifiers==ModifierKeys.Control && key==Key.F) { FocusToolSearch(); return true; }
        if(NavigationInputBlocked(source ?? Keyboard.FocusedElement as DependencyObject,false)) return false;
        if(key==Key.Escape)
        {
            if(orderSelection is not null) { CancelOrderTarget(); return true; }
            bool canceledGesture=Map.CancelGesture();
            if(HasPlacementDraft) { CancelPlacement(); return true; }
            if(canceledGesture) return true;
            if(focusMode) { ToggleFocusMode(); return true; }
        }
        if(orderSelection is not null)
        {
            if(key==Key.Enter) { CommitCurrentOrderTarget(); return true; }
            if(key is Key.LeftShift or Key.RightShift) { UpdateOrderTargetIndex(orderTargetIndex,true); return true; }
            if(key==Key.Delete) return true;
        }
        if(modifiers==ModifierKeys.Control && key==Key.M) { Run(BeginOrderTarget); return true; }
        if(modifiers==ModifierKeys.None && Map.IsKeyboardFocusWithin)
        {
            if(key==Key.P) { TogglePlayback(); return true; }
            if(key==Key.Space) { Map.BeginSpacePan(); return true; }
            if(key==Key.F) { FocusSelection(); return true; }
            if(key==Key.Tab) { ToggleFocusMode(); return true; }
        }
        return false;
    }
    private void FocusSelection()
    {
        var cells=selection.SelectMany(index=>steps[index].Offsets.Where(offset=>offset is >=0 and <=9999)
                .SelectMany(offset=>CastleCatalog.Footprint(steps[index].Type,CastleCell.FromOffset(offset)))
                .Where(tile=>!tile.Reserved).Select(tile=>tile.Cell))
            .Concat(selectedMarkers.Select(index=>CastleCell.FromOffset(markers[index].Offset)));
        Map.CenterOnBounds(cells);
    }
    private void BeginOrderTarget()
    {
        StopPlayback();
        if(document is null || selection.Count==0 || !ResolveBrushDraft()) return;
        CancelOrderTarget(); orderSelection=selection.ToHashSet(); orderTargetIndex=null;
        timelineDrag=null;
        PlacementBar.Visibility=Visibility.Visible; TransformActions.Visibility=Visibility.Collapsed;
        PlacementCommit.Content="调整顺序"; PlacementCommit.IsEnabled=false;
        PlacementStatus.Text=$"已锁定 {orderSelection.Count} 个施工步骤。点击目标插到之后；Shift 点击插到之前。";
        PlacementProblem.Visibility=Visibility.Collapsed; Map.SetPasteMode(true);
    }
    private void UpdateOrderTarget(CastleCell? cell,bool before) => UpdateOrderTargetIndex(cell is {} here && Map.HitTestCell(here).Step is >=0 and var index ? index : null,before);
    private void UpdateOrderTargetIndex(int? index,bool before)
    {
        if(orderSelection is null || document is null || orderTargetIndex==index && orderBefore==before && orderPreview is not null) return;
        orderTargetIndex=index; orderBefore=before;
        orderPreview=index is int target ? document.PreviewMoveSteps(orderSelection,target,!before) : null;
        Map.SetOrderTarget(index);
        PlacementStatus.Text=index is int value ? $"将所选 {orderSelection.Count} 个步骤移到第 {value+1} 步{(before?"之前":"之后")}" : "指向画布建筑或时间轴步骤，选择插入目标。";
        PlacementCommit.IsEnabled=orderPreview?.CanMove==true;
        PlacementProblem.Text=orderPreview?.Problem ?? "";
        PlacementProblem.Foreground=(System.Windows.Media.Brush)FindResource("Error");
        PlacementProblem.Visibility=orderPreview?.Problem is not null ? Visibility.Visible : Visibility.Collapsed;
    }
    private void CommitOrderTarget(CastleCell cell,bool before) { UpdateOrderTarget(cell,before); CommitCurrentOrderTarget(); }
    private void CommitCurrentOrderTarget()
    {
        if(orderSelection is not {} chosen || orderTargetIndex is not int target || orderPreview?.CanMove!=true) return;
        bool after=!orderBefore; CancelOrderTarget(); Run(()=>MoveSelectedSteps(chosen,target,after));
    }
    private void CancelOrderTarget()
    {
        if(orderSelection is null) return;
        orderSelection=null; orderTargetIndex=null; orderPreview=null;
        orderTimelinePointer=null;
        Map.SetOrderTarget(null); Map.SetPasteMode(false); PlacementBar.Visibility=Visibility.Collapsed;
    }
    private bool AddOrderTargetActions(ContextMenu menu)
    {
        if(orderSelection is null) return false;
        ContextActions.Add(menu,"确认调整顺序",(_,_)=>CommitCurrentOrderTarget(),orderPreview?.CanMove==true);
        ContextActions.Add(menu,"取消调整顺序",(_,_)=>CancelOrderTarget()); return true;
    }
}

public sealed partial class CastleCanvas
{
    internal void BeginSpacePan() { spacePan=true; ClearMarkerHover(); Cursor=Cursors.Hand; }
    internal void EndSpacePan() { spacePan=false; if(panStart is not null) ReleaseMouseCapture(); Cursor=Cursors.Cross; }
}
