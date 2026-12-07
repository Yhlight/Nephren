using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Nephren.Core;

namespace Nephren.Desktop;

internal sealed record CastlePlacement(string Label, IReadOnlyList<CastleCell> Cells, IReadOnlyList<CastleCell> Conflicts,
    string? Problem = null, IReadOnlyList<CastleStep>? Steps = null, IReadOnlySet<int>? Replaced = null, IReadOnlyList<CastleMarker>? Markers = null);

public partial class CastleEditor
{
    private const string ToolDragFormat = "NephrenCastlePlacementTool";
    private sealed record BrushDraft(int Type, IReadOnlyList<CastleStep> Steps);
    private BrushDraft? brushDraft;
    private ToolItem? draggedTool;
    private Point toolDragStart;

    private CastlePlacement? PreviewPlacement(CastleTool tool, CastleGesture gesture)
    {
        var placement = PlanPlacement(tool, gesture);
        return brushDraft is { } draft && draft.Type == CastleCatalog.BrushType(tool.Id) && placement is not null
            ? BrushPreview(MergeBrush(draft, placement), placement.Conflicts, placement.Problem)
            : placement;
    }

    private CastlePlacement? PlanPlacement(CastleTool tool, CastleGesture gesture)
    {
        gesture = SnapCreationGesture(gesture, tool);
        if (!gesture.Start.IsInterior)
            return null;
        string name = CastleCatalog.Name(tool.Id, mosques);
        if (tool.Kind == CastleToolKind.Building && tool.Id != 98)
            return PlanBuilding(tool, gesture, name);
        if (tool.Kind == CastleToolKind.Marker)
        {
            var used = markers.Where(marker => marker.Type == tool.Id).Select(marker => marker.Number).ToHashSet();
            bool full = Enumerable.Range(0, CastleCatalog.MarkerLimit(tool.Id)).All(used.Contains);
            string? problem = !gesture.End.IsInterior ? "标记超出可编辑区域。" : full ? "已达到此类标记的上限。" : null;
            return new(name, [gesture.End], problem is null ? [] : [gesture.End], problem);
        }
        if (tool.Kind is not (CastleToolKind.Tiles or CastleToolKind.Stairs) && tool.Id != 98)
            return null;

        if (!gesture.End.IsInterior)
            return new(name, [gesture.End], [gesture.End], "终点超出可编辑区域。");
        if (CastleCatalog.IsWall(tool.Id))
            return PlanWall(tool, gesture, name);

        var stagedStairs = brushDraft is { Type: 36 } stairs
            ? stairs.Steps.SelectMany(step => step.Offsets).ToHashSet() : null;
        var tiles = CastleGeometry.PlanTileStroke(tool, gesture.Cells,
            cell => occupancy.ContainsKey(cell) || stagedStairs?.Contains(cell.Offset) == true);
        if (tiles.Count == 0)
            return new(name, [gesture.End], [gesture.End], "这些位置无法放置。");
        var cells = tiles.SelectMany(step => step.Offsets).Select(CastleCell.FromOffset).ToArray();
        return new($"{name} · {cells.Length} 格", cells, [], Steps: tiles);
    }

    private CastlePlacement PlanWall(CastleTool tool, CastleGesture gesture, string name)
    {
        bool Passable(CastleCell cell) => !occupancy.TryGetValue(cell, out int index) ||
            (index <= stepIndex && steps[index].Type == tool.Id);

        var path = CastleGeometry.FindPath(gesture.Start, gesture.End, Passable, diagonal: true);
        if (path.Count == 0)
        {
            var conflicts = CastleGeometry.Segment(gesture.Start, gesture.End).Where(cell => !Passable(cell)).ToArray();
            return new(name, [], conflicts, "这一段墙与已有占地冲突，未加入。");
        }

        var cells = path.Where(cell => !occupancy.ContainsKey(cell)).ToArray();
        IReadOnlyList<CastleStep> proposal = cells.Length == 0 ? [] : [new(tool.Id, cells.Select(cell => cell.Offset).ToArray(), false)];
        return new(name, cells, [], Steps: proposal);
    }

    private CastlePlacement PlanBuilding(CastleTool tool, CastleGesture gesture, string name)
    {
        var footprint = CastleCatalog.Footprint(tool.Id, gesture.End).Select(tile => tile.Cell).ToArray();
        var replacement = new HashSet<int>();
        var conflicts = new List<CastleCell>();
        bool mayReplace = gesture.Modifiers.HasFlag(ModifierKeys.Shift);
        foreach (CastleCell cell in footprint)
        {
            if (!cell.IsInterior)
                conflicts.Add(cell);
            else if (occupancy.TryGetValue(cell, out int index))
            {
                if (mayReplace && IsStepShown(index) && CastleCatalog.IsWall(steps[index].Type))
                    replacement.Add(cell.Offset);
                else
                    conflicts.Add(cell);
            }
        }
        string? problem = conflicts.Count > 0 ? $"有 {conflicts.Count} 格越界或与已有占地重叠。" : null;
        if (problem is null && CastleCatalog.IsSingleBuilding(tool.Id) && steps.Any(step => step.Type == tool.Id))
            problem = $"{name}最多放置一座。";
        if (problem is null && tool.Id is 52 or 80 or 81 && steps.Any(step => step.Type == tool.Id))
        {
            bool touches = footprint.SelectMany(cell => CastleGeometry.Neighbors(cell, diagonal: false))
                .Any(cell => occupancy.TryGetValue(cell, out int index) && index <= stepIndex && steps[index].Type == tool.Id);
            if (!touches)
                problem = $"{name}需要与当前施工步骤中已有的同类建筑共边。";
        }
        string label = replacement.Count == 0 ? name : $"{name} · 替换 {replacement.Count} 格墙体";
        return new(label, footprint, conflicts, problem, [new(tool.Id, [gesture.End.Offset], false)], replacement);
    }

    private static BrushDraft MergeBrush(BrushDraft draft, CastlePlacement placement)
    {
        if (placement.Steps is not { Count: > 0 } added)
            return draft;
        if (draft.Type == 36)
            return draft with { Steps = [.. draft.Steps, .. added] };
        if (draft.Type == 98)
            return draft with { Steps = draft.Steps.Concat(added).DistinctBy(step => step.Offsets[0]).ToArray() };
        var first = draft.Steps[0];
        var merged = first with { Offsets = first.Offsets.Concat(added[0].Offsets).Distinct().ToArray() };
        return draft with { Steps = [merged] };
    }

    private static CastlePlacement BrushPreview(BrushDraft draft, IReadOnlyList<CastleCell> conflicts, string? problem) =>
        new(CastleCatalog.Name(draft.Type), draft.Steps.SelectMany(step => step.Offsets).Select(CastleCell.FromOffset).ToArray(),
            conflicts, problem, draft.Steps);

    private void ShowBrushDraft(IReadOnlyList<CastleCell> conflicts, string? problem)
    {
        var draft = brushDraft!;
        var preview = BrushPreview(draft, conflicts, problem);
        PlacementStatus.Text = $"{preview.Label} · 已暂存 {preview.Cells.Count} 格 · {InsertionDescription} · 可继续绘制";
        PlacementProblem.Text = problem ?? "";
        PlacementProblem.Foreground = (System.Windows.Media.Brush)FindResource("Error");
        PlacementProblem.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;
        PlacementCommit.Content = "提交草稿";
        PlacementCommit.IsEnabled = true;
        PlacementBar.Visibility = Visibility.Visible;
        Map.SetStagedPlacement(preview);
        PendingChanged?.Invoke(this, EventArgs.Empty);
    }

    internal bool HasBrushDraft => brushDraft is not null;

    private void CancelPlacement()
    {
        if (!HasPlacementDraft)
            return;
        brushDraft = null;
        spatialDraft = null;
        pasteDraft = null;
        pasteFragment = null;
        pastePreview = null;
        transformDraft = null;
        transformPreview = null;
        TransformActions.Visibility = Visibility.Collapsed;
        Map.SetPasteMode(false);
        PlacementBar.Visibility = Visibility.Collapsed;
        Map.SetStagedPlacement(null);
        PendingChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ConfirmPlacement()
    {
        if (!HasPlacementDraft || Map.IsDragging)
            return;
        Run(CommitBrushDraft);
    }

    private void ConfirmPlacementClick(object sender, RoutedEventArgs e)
    {
        if(orderSelection is not null) CommitCurrentOrderTarget(); else ConfirmPlacement();
        Map.Focus();
    }

    private void CancelPlacementClick(object sender, RoutedEventArgs e)
    {
        if(orderSelection is not null) CancelOrderTarget(); else CancelPlacement();
        Map.Focus();
    }

    private void ConfirmBrushDisabled(object sender, RoutedEventArgs e)
    {
        if (!HasPlacementDraft)
            return;
        if (!ResolveBrushDraft()) ConfirmBrush.IsChecked = true;
    }

    private void PlaceNew(CastleTool tool, CastleGesture gesture)
    {
        if (PlanPlacement(tool, gesture) is not { } placement)
            return;
        int type = CastleCatalog.BrushType(tool.Id);
        if (brushDraft is { } draft && draft.Type == type)
        {
            brushDraft = MergeBrush(draft, placement);
            ShowBrushDraft(placement.Conflicts, placement.Problem);
        }
        else if (placement.Problem is { } problem)
            Message?.Invoke(this, problem);
        else if (ConfirmBrush.IsChecked == true && SupportsBrushDraft(tool) &&
            placement.Steps is { Count: > 0 } painted && placement.Cells.Count > 1 &&
            (gesture.Start != gesture.End || gesture.Cells.Count > 1))
        {
            brushDraft = new(type, painted);
            ShowBrushDraft([], null);
        }
        else if (tool.Kind == CastleToolKind.Marker)
        {
            document!.InsertMarker(tool.Id, gesture.End.Offset);
            markerIndex = markers.Count - 1;
            SelectSteps([], stepIndex);
        }
        else if (placement.Steps is { Count: > 0 } stepsToPlace)
            Navigate(document!.InsertSteps(InsertIndex, stepsToPlace, placement.Replaced));
    }

    private static bool SupportsBrushDraft(CastleTool tool) =>
        CastleCatalog.IsTileGroup(CastleCatalog.BrushType(tool.Id)) || tool.Id == 98 || tool.Kind == CastleToolKind.Stairs;

    private CastlePlacement? PlanMove(CastleGesture gesture)
    {
        gesture = SnapCreationGesture(gesture, Map.Tool, true);
        if (partialCells.Count > 0 && document is not null)
        {
            var plan = document.PreviewSelectionEdit(CurrentSelection(), CastleSelectionEdit.Move, gesture.End.X - gesture.Start.X, gesture.End.Y - gesture.Start.Y);
            var p = plan.Placement;
            return new("移动局部选区", p.Cells, p.CanPaste ? [] : p.Cells, p.Problem, p.Steps, Markers: p.Markers);
        }
        var hit = GestureHit(gesture);
        if (hit.Marker is >= 0 and var marker)
        {
            var chosen = selectedMarkers.Contains(marker) ? selectedMarkers.ToHashSet() : new HashSet<int> { marker };
            return PlanStepMove(gesture.End.X - gesture.Start.X, gesture.End.Y - gesture.Start.Y,
                selectedMarkers.Contains(marker) ? selection.ToHashSet() : new HashSet<int>(), chosen);
        }
        int index = hit.Step;
        if (index < 0)
            return null;
        var selected = SelectionForDrag(index, gesture.Modifiers.HasFlag(ModifierKeys.Control));
        return selected.Count == 0 ? null : PlanStepMove(gesture.End.X - gesture.Start.X, gesture.End.Y - gesture.Start.Y, selected,
            selection.Contains(index) ? selectedMarkers.ToHashSet() : null);
    }

    private HashSet<int> SelectionForDrag(int index, bool control, bool click = false)
    {
        var selected = control || selection.Contains(index) ? selection.ToHashSet() : [];
        if (!selected.Add(index) && control && click)
            selected.Remove(index);
        return selected;
    }

    private CastlePlacement PlanStepMove(int dx, int dy, IReadOnlySet<int> indexes, IReadOnlySet<int>? markerIndexes = null)
    {
        var stationary = OccupiedOutside(indexes);
        var footprint = indexes.SelectMany(index => MoveFootprint(steps[index], dx, dy)).Distinct().ToArray();
        var markerCells = (markerIndexes ?? new HashSet<int>()).Select(index => (Marker: markers[index], Cell: CastleCell.FromOffset(markers[index].Offset)))
            .Select(item => (item.Marker, Cell: new CastleCell(item.Cell.X + dx, item.Cell.Y + dy))).ToArray();
        var preview = footprint.Concat(markerCells.Select(item => item.Cell)).Distinct().ToArray();
        var conflicts = footprint.Where(cell => !cell.IsInterior || stationary.Contains(cell)).Concat(markerCells.Where(item => !item.Cell.IsInterior ||
            markers.Where((_, index) => markerIndexes?.Contains(index) != true).Any(marker => marker.Type == item.Marker.Type && marker.Offset == item.Cell.Offset)).Select(item => item.Cell)).Distinct().ToArray();
        var moved = indexes.Select(index =>
        {
            var step = steps[index];
            var anchors = step.Offsets.Where(offset => offset is >= 0 and <= 9999).Select(CastleCell.FromOffset)
                .Select(cell => new CastleCell(cell.X + dx, cell.Y + dy)).Where(cell => cell.IsInterior).Select(cell => cell.Offset).ToArray();
            return new CastleStep(step.Type, anchors, step.Pause);
        }).ToArray();
        return new($"移动 {indexes.Count} 个步骤 · X {dx:+0;-0;0} / Y {dy:+0;-0;0}", preview, conflicts,
            LockedSelectionProblem(indexes, markerIndexes) ?? (conflicts.Length > 0 ? $"移动会使 {conflicts.Length} 格越界或与现有占地重叠。" : null), moved,
            Markers: markerCells.Where(item => item.Cell.IsInterior).Select(item => item.Marker with { Offset = item.Cell.Offset }).ToArray());
    }

    private HashSet<CastleCell> OccupiedOutside(IReadOnlySet<int> selected) =>
        steps.Select((step, index) => (step, index)).Where(item => !selected.Contains(item.index))
            .SelectMany(item => MoveFootprint(item.step, 0, 0)).ToHashSet();

    private static IEnumerable<CastleCell> MoveFootprint(CastleStep step, int dx, int dy) =>
        step.Offsets.Where(offset => offset is >= 0 and <= 9999).Select(CastleCell.FromOffset)
            .SelectMany(cell => CastleCatalog.Footprint(step.Type, new CastleCell(cell.X + dx, cell.Y + dy))).Select(tile => tile.Cell);

    private void ToolDragMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBox list || HasToolPaletteGesture) return;
        toolDragStart = e.GetPosition(list);
        draggedTool = e.OriginalSource is DependencyObject node && ItemsControl.ContainerFromElement(list, node) is
            ListBoxItem { Content: ToolItem { Tool.Kind: CastleToolKind.Building or CastleToolKind.Marker } item } ? item : null;
        if (draggedTool is not null) CancelOrderTarget();
    }

    private void ToolDragMouseMove(object sender, MouseEventArgs e)
    {
        if (sender is not ListBox list || HasToolPaletteGesture || e.LeftButton != MouseButtonState.Pressed || draggedTool is not { } item)
            return;
        Vector delta = e.GetPosition(list) - toolDragStart;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;
        draggedTool = null;
        if (!ResolveBrushDraft()) return;
        list.SelectedItem = item;
        try { DragDrop.DoDragDrop(list, new DataObject(ToolDragFormat, item.Tool.Id), DragDropEffects.Copy); }
        finally { Map.SetDropPlacement(null); }
    }

    private CastleTool? PaletteDropTool(DragEventArgs e) => e.Data.GetData(ToolDragFormat) is int id &&
        CastleCatalog.Find(id) is { Kind: CastleToolKind.Building or CastleToolKind.Marker } tool ? tool : null;

    private void MapDragOver(object sender, DragEventArgs e)
    {
        if (IsReadOnly) { e.Effects = DragDropEffects.None; e.Handled = true; return; }
        CastleCell cell = Map.GetCell(e.GetPosition(Map));
        var tool = PaletteDropTool(e);
        Map.SetDropPlacement(tool is not null ? PlanPlacement(tool, new CastleGesture(cell, [cell], Keyboard.Modifiers)) : null);
        e.Effects = tool is not null && cell.IsInterior ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void MapDragLeave(object sender, DragEventArgs e) => Map.SetDropPlacement(null);

    private void MapDrop(object sender, DragEventArgs e)
    {
        if (IsReadOnly) { e.Handled = true; return; }
        Map.SetDropPlacement(null);
        if (document is not null && PaletteDropTool(e) is { } tool)
        {
            CastleCell cell = Map.GetCell(e.GetPosition(Map));
            Run(() => PlaceNew(tool, new CastleGesture(cell, [cell], Keyboard.Modifiers)));
            Map.Focus();
        }
        e.Handled = true;
    }
}
