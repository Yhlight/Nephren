using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Nephren.Core;

namespace Nephren.Desktop;

public partial class CastleEditor
{
    private void MapContextOpening(object sender, ContextMenuEventArgs e)
    {
        if (document is not { } active || Map.IsDragging)
        {
            e.Handled = true;
            return;
        }
        var menu = Map.ContextMenu;
        menu.Items.Clear();
        int preferredMergeType = 0;
        CastleCell? hit = e.CursorLeft >= 0 ? Map.GetCell(Mouse.GetPosition(Map)) : hover;
        if (hit is { IsInterior: true } cell)
        {
            if (TryGetShownStep(cell, out int index))
            {
                if (!HasPlacementDraft && !selection.Contains(index)) { markerIndex = null; SelectSteps([index], index); }
                preferredMergeType = steps[index].Type;
                ContextActions.Add(menu, "定位此施工步骤", (_, _) => FocusStep(index));
                ContextActions.Add(menu, CastleCatalog.IsTileGroup(steps[index].Type) || steps[index].Type == 98 ? "删除这一格" : "删除此建筑",
                    (_, _) => Run(() => active.DeleteSteps(new HashSet<int> { index }, new HashSet<int> { cell.Offset })));
            }
            int marker = ShowMarkers.IsChecked == true ? FindMarker(cell) : -1;
            if (marker >= 0)
            {
                if (!HasPlacementDraft && !selectedMarkers.Contains(marker)) { markerIndex = marker; SelectSteps([], stepIndex); }
                ContextActions.Add(menu, "删除此标记", (_, _) => Run(() => active.DeleteMarker(marker)));
            }
        }
        if (menu.Items.Count > 0)
            menu.Items.Add(new Separator());
        AddCopyActions(menu);
        menu.Items.Add(new Separator());
        if (MergeButton.IsEnabled && (preferredMergeType == 0 || CastleCatalog.IsTileGroup(preferredMergeType)))
            ContextActions.Add(menu, "快捷合并…", (_, _) => Run(() => QuickMerge(preferredMergeType)));
        ContextActions.Add(menu, "适应画布", FitClick);
        ContextActions.Add(menu, "定位主堡", KeepClick);
    }

    private void TimelineRightDown(object sender, MouseButtonEventArgs e) => ContextActions.SelectRow(Timeline, e);
    private void MarkerRightDown(object sender, MouseButtonEventArgs e) => ContextActions.SelectRow(MarkerList, e);
    private void MarkerContextOpening(object sender, ContextMenuEventArgs e)
    {
        var menu = MarkerList.ContextMenu;
        menu.Items.Clear();
        if (document is null) return;
        AddCopyActions(menu);
        menu.Items.Add(new Separator());
        ContextActions.Add(menu, "删除所选步骤与标记", DeleteSelectionClick, selection.Count + selectedMarkers.Count > 0);
    }

    private void TimelineContextOpening(object sender, ContextMenuEventArgs e)
    {
        var menu = Timeline.ContextMenu;
        menu.Items.Clear();
        if (document is { } active && Timeline.SelectedItem is StepRow row)
        {
            ContextActions.Add(menu, "在画布上定位", (_, _) => FocusStep(row.Index));
            bool pause = steps[row.Index].Pause;
            string? pauseBlock = pause ? null : PauseAdditionBlock(row.Index);
            ContextActions.Add(menu, pause ? "取消此步暂停" : pauseBlock ?? "在此步暂停",
                (_, _) => Run(() => active.SetPause(row.Index, !pause)), selection.Count <= 1 && pauseBlock is null);
            ContextActions.Add(menu, "删除所选步骤", DeleteSelectionClick, selection.Count > 0);
            menu.Items.Add(new Separator());
            AddCopyActions(menu);
            if (MergeButton.IsEnabled && selection.Any(index => CastleCatalog.IsTileGroup(steps[index].Type)))
            {
                menu.Items.Add(new Separator());
                ContextActions.Add(menu, "快捷合并…", QuickMergeClick);
            }
        }
    }
}
