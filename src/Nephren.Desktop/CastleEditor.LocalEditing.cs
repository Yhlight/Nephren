using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Nephren.Core;

namespace Nephren.Desktop;

public partial class CastleEditor
{
    private readonly Dictionary<int, IReadOnlySet<int>> partialCells = [];
    private CastleSelection? selectionIdentities;
    private bool localCells;
    private sealed record SpatialDraft(string Source, int[] Full, Dictionary<int, int[]> Cells, int[] Markers,
        CastleSelectionEdit Operation, int Dx = 0, int Dy = 0, CastleAlignment? Layout = null);
    private SpatialDraft? spatialDraft;
    private CastleSelection CurrentSelection() => document!.CaptureSelection(selection.Where(index => !partialCells.ContainsKey(index)).ToHashSet(), partialCells, selectedMarkers);
    private string SelectionDimensions()
    {
        var cells = selection.SelectMany(index => partialCells.TryGetValue(index, out var part) ? part.Select(CastleCell.FromOffset) :
            steps[index].Offsets.Where(offset => offset is >= 0 and <= 9999).SelectMany(offset => CastleCatalog.Footprint(steps[index].Type, CastleCell.FromOffset(offset))).Where(tile => !tile.Reserved).Select(tile => tile.Cell))
            .Concat(selectedMarkers.Select(index => CastleCell.FromOffset(markers[index].Offset))).ToArray();
        return cells.Length == 0 ? "" : $" · {cells.Max(cell => cell.X) - cells.Min(cell => cell.X) + 1} × {cells.Max(cell => cell.Y) - cells.Min(cell => cell.Y) + 1} 格";
    }
    private void LocalCellsChanged(object sender, RoutedEventArgs e)
    {
        if (!ResolveBrushDraft()) { LocalCells.IsChecked = localCells; return; }
        localCells = LocalCells.IsChecked == true;
        if (!localCells) partialCells.Clear();
        if (document is not null) UpdateDetails();
    }
    private void RememberSelection()
    {
        foreach (int index in partialCells.Keys.Where(index => !selection.Contains(index)).ToArray()) partialCells.Remove(index);
        selectionIdentities = document is null || selection.Count + selectedMarkers.Count == 0 ? null : CurrentSelection();
    }
    private void RemapSelection()
    {
        if (document is null || selectionIdentities is not { } saved) return;
        selection.Clear(); partialCells.Clear(); selectedMarkers.Clear();
        foreach (Guid id in saved.Steps) if (document.FindStep(id) is >= 0 and var index) selection.Add(index);
        var current = document.Steps;
        foreach (var (id, offsets) in saved.Cells)
            if (document.FindStep(id) is >= 0 and var index)
            {
                var remaining = offsets.Intersect(current[index].Offsets).ToHashSet();
                if (remaining.Count == 0) continue;
                selection.Add(index); if (remaining.Count < current[index].Offsets.Count) partialCells[index] = remaining;
            }
        foreach (Guid id in saved.Markers) if (document.FindMarker(id) is >= 0 and var index) selectedMarkers.Add(index);
    }
    private bool SelectLocal(CastleGesture gesture)
    {
        if (!localCells || document is null) return false;
        var hit = GestureHit(gesture); bool control = gesture.Modifiers.HasFlag(ModifierKeys.Control);
        if (gesture.Kind == CastleGestureKind.Move && gesture.Start != gesture.End)
        {
            BeginSpatial(CastleSelectionEdit.Move, gesture.End.X - gesture.Start.X, gesture.End.Y - gesture.Start.Y); return true;
        }
        bool marquee = gesture.Kind == CastleGestureKind.Marquee;
        if (!marquee && (hit.Step < 0 || !CastleCatalog.IsTileGroup(steps[hit.Step].Type)))
        {
            if (!control) partialCells.Clear(); return false;
        }
        var chosen = control ? selection.ToHashSet() : new HashSet<int>();
        var parts = control ? partialCells.ToDictionary(pair => pair.Key, pair => pair.Value) : new Dictionary<int, IReadOnlySet<int>>();
        var chosenMarkers = control ? selectedMarkers.ToHashSet() : new HashSet<int>();
        var area = new CastleCellBounds(Math.Min(gesture.Start.X, gesture.End.X), Math.Min(gesture.Start.Y, gesture.End.Y), Math.Max(gesture.Start.X, gesture.End.X), Math.Max(gesture.Start.Y, gesture.End.Y));
        foreach (var (step, index) in steps.Select((step, index) => (step, index)))
        {
            if (!IsStepShown(index) || !Map.AllowsStep(index) || !marquee && index != hit.Step) continue;
            if (CastleCatalog.IsTileGroup(step.Type))
            {
                var cells = step.Offsets.Where(offset => marquee ? area.Contains(CastleCell.FromOffset(offset)) : offset == hit.Cell.Offset).ToHashSet();
                if (cells.Count == 0) continue;
                if (control && !marquee)
                {
                    var old = parts.TryGetValue(index, out var part) ? part.ToHashSet() : chosen.Contains(index) ? step.Offsets.ToHashSet() : [];
                    foreach (int offset in cells) if (!old.Add(offset)) old.Remove(offset);
                    cells = old;
                }
                else if (chosen.Contains(index)) cells.UnionWith(parts.TryGetValue(index, out var part) ? part : step.Offsets);
                if (cells.Count == 0) { chosen.Remove(index); parts.Remove(index); continue; }
                chosen.Add(index);
                if (cells.Count == step.Offsets.Count) parts.Remove(index); else parts[index] = cells;
            }
            else if (marquee && step.Offsets.SelectMany(offset => CastleCatalog.Footprint(step.Type, CastleCell.FromOffset(offset))).Any(tile => !tile.Reserved && area.Contains(tile.Cell))) chosen.Add(index);
        }
        if (marquee && ShowMarkers.IsChecked == true)
            chosenMarkers.UnionWith(markers.Select((marker, index) => (marker, index)).Where(item => Map.AllowsMarker(item.index) && area.Contains(CastleCell.FromOffset(item.marker.Offset))).Select(item => item.index));
        partialCells.Clear(); foreach (var pair in parts) partialCells[pair.Key] = pair.Value;
        markerIndex = null; SelectSteps(chosen, chosen.Count > 0 ? chosen.Max() : stepIndex, chosenMarkers);
        return true;
    }
    private void BeginSpatial(CastleSelectionEdit operation, int dx = 0, int dy = 0, CastleAlignment? layout = null)
    {
        if (document is null || !ResolveBrushDraft()) return;
        spatialDraft = new(document.ToJson(), selection.Where(index => !partialCells.ContainsKey(index)).Order().ToArray(),
            partialCells.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray()), selectedMarkers.Order().ToArray(), operation, dx, dy, layout);
        Map.SetPasteMode(true); ShowSpatialDraft(); Map.Focus();
    }
    private CastleSelection SpatialSelection(SpatialDraft draft) => document!.CaptureSelection(draft.Full.ToHashSet(), draft.Cells.ToDictionary(pair => pair.Key, pair => (IReadOnlySet<int>)pair.Value.ToHashSet()), draft.Markers.ToHashSet());
    private void ShowSpatialDraft()
    {
        if (document is null || spatialDraft is not { } draft) return;
        CastlePastePreview preview; int delta = 0;
        if (document.ToJson() != draft.Source) preview = new([], [], [], [new("来源蓝图已变化，请取消后重新选择。", [])], 0, false);
        else
        {
            var selected = SpatialSelection(draft);
            if (draft.Layout is { } layout) preview = document.PreviewLayout(selected, layout).Placement;
            else { var plan = document.PreviewSelectionEdit(selected, draft.Operation, draft.Dx, draft.Dy); preview = plan.Placement; delta = plan.StepDelta; }
        }
        string label = draft.Layout is not null ? "排列选区" : draft.Operation switch { CastleSelectionEdit.Split => "拆分局部墙组", CastleSelectionEdit.Delete => "删除选区", _ => "移动选区" };
        PlacementStatus.Text = $"{label} · 步骤 {delta:+0;-0;不变}";
        PlacementProblem.Text = preview.Problem ?? "Enter 应用 · Esc 取消";
        PlacementProblem.Foreground = (System.Windows.Media.Brush)FindResource(preview.CanPaste ? "Muted" : "Error");
        PlacementProblem.Visibility = PlacementBar.Visibility = Visibility.Visible;
        TransformActions.Visibility = Visibility.Collapsed;
        PlacementCommit.Content = "应用"; PlacementCommit.IsEnabled = preview.CanPaste;
        Map.SetStagedPlacement(new(label, preview.Cells, preview.CanPaste ? [] : preview.Cells, preview.Problem, preview.Steps, Markers: preview.Markers));
        PendingChanged?.Invoke(this, EventArgs.Empty);
    }
    private void CommitSpatialDraft()
    {
        if (document is null || spatialDraft is not { } draft) return;
        if (document.ToJson() != draft.Source) throw new InvalidDataException("来源蓝图已变化，请取消后重新选择。");
        var selected = SpatialSelection(draft);
        if (draft.Layout is { } layout)
        {
            var preview = document.PreviewLayout(selected, layout);
            if (!preview.Placement.CanPaste) throw new InvalidDataException(preview.Placement.Problem);
            document.ApplyLayout(preview.Moves);
        }
        else document.EditSelection(selected, draft.Operation, draft.Dx, draft.Dy);
        CancelPlacement(); partialCells.Clear();
        var surviving = selected.Steps.Concat(selected.Cells.Keys).Select(document.FindStep).Where(index => index >= 0).ToArray();
        SelectSteps(surviving, surviving.LastOrDefault(stepIndex), selected.Markers.Select(document.FindMarker).Where(index => index >= 0));
    }
    private void AddLayoutMenu(ContextMenu menu)
    {
        bool layout = selection.Count >= 2 && partialCells.Count == 0 && selectedMarkers.Count == 0;
        if (partialCells.Count == 0 && !layout) return;
        var root = new MenuItem { Header = "布局与局部编辑" }; menu.Items.Add(root);
        if (partialCells.Count > 0)
        {
            string? problem = LockedSelectionProblem(selection, selectedMarkers);
            var split = new MenuItem { Header = "将局部格子拆分为独立步骤…", IsEnabled = problem is null, ToolTip = problem ?? "将选中的格子从原墙组取出，保留剩余格子和施工暂停；Enter 确认预览。" };
            ToolTipService.SetShowOnDisabled(split, true);
            split.Click += (_, _) => Run(() => BeginSpatial(CastleSelectionEdit.Split)); root.Items.Add(split);
        }
        if (!layout) return;
        foreach (var (name, operation) in new[] { ("左对齐", CastleAlignment.Left), ("右对齐", CastleAlignment.Right), ("顶端对齐", CastleAlignment.Top), ("底端对齐", CastleAlignment.Bottom),
            ("水平居中", CastleAlignment.HorizontalCenter), ("垂直居中", CastleAlignment.VerticalCenter), ("水平等距", CastleAlignment.HorizontalSpacing), ("垂直等距", CastleAlignment.VerticalSpacing) })
        {
            if (selection.Count < 3 && operation is CastleAlignment.HorizontalSpacing or CastleAlignment.VerticalSpacing) continue;
            string? problem = LockedSelectionProblem(selection, selectedMarkers);
            var item = new MenuItem { Header = name + "…", IsEnabled = problem is null,
                ToolTip = problem ?? "完整步骤按占地外框排列；等距需要至少三个步骤并固定两端。Enter 应用，Esc 取消。" };
            ToolTipService.SetShowOnDisabled(item, true);
            item.Click += (_, _) => Run(() => BeginSpatial(CastleSelectionEdit.Move, layout: operation)); root.Items.Add(item);
        }
    }
}
