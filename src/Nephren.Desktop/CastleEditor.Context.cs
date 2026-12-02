using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Nephren.Core;

namespace Nephren.Desktop;

public partial class CastleEditor
{
    private void MapContextOpening(object sender, ContextMenuEventArgs e)
    {
        if (document is not { } active || Map.IsDragging || OperationWindow.IsBusy || !WorkspaceMessageBox.CanInteractWith(Window.GetWindow(this)))
        {
            e.Handled = true;
            return;
        }
        var menu = Map.ContextMenu;
        menu.Items.Clear();
        if(AddOrderTargetActions(menu)) return;
        if (AddPlacementActions(menu)) { AddLibraryMenu(menu); return; }
        int preferredMergeType = 0;
        CastleCell? hit = e.CursorLeft >= 0 ? Map.GetCell(Mouse.GetPosition(Map)) : hover;
        if (hit is { IsInterior: true } cell)
        {
            if (TryGetShownStep(cell, out int index))
            {
                if (!selection.Contains(index) && !selectedMarkers.Contains(FindMarker(cell))) { markerIndex = null; SelectSteps([index], index); }
                preferredMergeType = steps[index].Type;
                ContextActions.Add(menu,"使用此工具",(_,_)=>SampleTool(index),CastleCatalog.Find(steps[index].Type is >=181 and <=186 ? 36 : steps[index].Type) is not null);
                ContextActions.Add(menu, "定位此施工步骤", (_, _) => FocusStep(index));
                ContextActions.Add(menu, CastleCatalog.IsTileGroup(steps[index].Type) || steps[index].Type == 98 ? "删除这一格" : "删除此建筑",
                    (_, _) => Run(() => active.DeleteSteps(new HashSet<int> { index }, new HashSet<int> { cell.Offset })));
            }
            int marker = ShowMarkers.IsChecked == true ? FindMarker(cell) : -1;
            if (marker >= 0)
            {
                if (!selectedMarkers.Contains(marker) && !selection.Any(index => steps[index].Offsets.Any(offset => CastleCatalog.Footprint(steps[index].Type, CastleCell.FromOffset(offset)).Any(tile => tile.Cell == cell))))
                { markerIndex = marker; SelectSteps([], stepIndex); }
                ContextActions.Add(menu, "删除此标记", (_, _) => Run(() => active.DeleteMarker(marker)));
            }
        }
        if (menu.Items.Count > 0)
            menu.Items.Add(new Separator());
        AddCopyActions(menu);
        AddOrderMenu(menu);
        ContextActions.Add(menu,"删除所选步骤与标记",DeleteSelectionClick,selection.Count+selectedMarkers.Count>0, "删除整个选区；可用 Ctrl+Z 撤销。").InputGestureText = "Delete";
        menu.Items.Add(new Separator());
        if (canMerge && (preferredMergeType == 0 || CastleCatalog.IsTileGroup(preferredMergeType)))
            ContextActions.Add(menu, MergeLabel, (_, _) => Run(() => QuickMerge(preferredMergeType)), tooltip: "将同类墙、垛口、护城河或沥青的多个施工步骤合为一步。");
        AddLibraryMenu(menu);
        menu.Items.Add(new Separator());
        ContextActions.Add(menu, "适应画布", FitClick);
        ContextActions.Add(menu, "定位主堡", KeepClick);
        ContextActions.Add(menu, "平移整座城堡…", TranslateClick, tooltip: "按格子移动所有建筑、驻军和器械标记，可整次撤销。");
    }

    private void TimelineRightDown(object sender, MouseButtonEventArgs e) { if(orderSelection is null) ContextActions.SelectRow(Timeline,e); }
    private void MarkerRightDown(object sender, MouseButtonEventArgs e) { if(orderSelection is null) ContextActions.SelectRow(MarkerList,e); }
    private void MarkerContextOpening(object sender, ContextMenuEventArgs e)
    {
        var menu = MarkerList.ContextMenu;
        menu.Items.Clear();
        if (document is null) return;
        if(AddOrderTargetActions(menu)) return;
        if (AddPlacementActions(menu)) { AddLibraryMenu(menu); return; }
        AddCopyActions(menu);
        AddLibraryMenu(menu);
        menu.Items.Add(new Separator());
        ContextActions.Add(menu, "删除所选步骤与标记", DeleteSelectionClick, selection.Count + selectedMarkers.Count > 0);
    }

    private void TimelineContextOpening(object sender, ContextMenuEventArgs e)
    {
        var menu = Timeline.ContextMenu;
        menu.Items.Clear();
        if (document is null) return;
        if(AddOrderTargetActions(menu)) return;
        if (AddPlacementActions(menu)) { AddLibraryMenu(menu); return; }
        if (document is { } active && Timeline.SelectedItem is StepRow row)
        {
            ContextActions.Add(menu, "在画布上定位", (_, _) => FocusStep(row.Index));
            bool pause = steps[row.Index].Pause;
            string? pauseBlock = pause ? null : PauseAdditionBlock(row.Index);
            ContextActions.Add(menu, pause ? "取消此步暂停" : pauseBlock ?? "在此步暂停",
                (_, _) => Run(() => active.SetPause(row.Index, !pause)), selection.Count <= 1 && pauseBlock is null);
            ContextActions.Add(menu, "删除所选步骤", DeleteSelectionClick, selection.Count > 0);
            menu.Items.Add(new Separator());
            if (canMerge && selection.Any(index => CastleCatalog.IsTileGroup(steps[index].Type)))
            {
                ContextActions.Add(menu, "快捷合并…", QuickMergeClick);
            }
        }
        AddCopyActions(menu);
        AddOrderMenu(menu);
        AddLibraryMenu(menu);
    }

    private void AddTransformMenu(ContextMenu menu)
    {
        var transform = new MenuItem { Header = "旋转 / 镜像", IsEnabled = HasPlacementDraft || selection.Count + selectedMarkers.Count > 0,
            ToolTip = "变换选区后预览位置，Enter 确认、Esc 取消。门楼转换方向，固定朝向建筑按游戏规则检查预留区。" };
        ToolTipService.SetShowOnDisabled(transform,true);
        foreach (var (label, operation) in new[] { ("左转 90°",CastleTransform.RotateLeft),("右转 90°",CastleTransform.RotateRight),("左右镜像",CastleTransform.MirrorHorizontal),("上下镜像",CastleTransform.MirrorVertical) })
        {
            var item = new MenuItem { Header = label };
            item.Click += (_,_)=>Run(()=> { if (!HasPlacementDraft) BeginTransform(); if (pasteDraft is not null || transformDraft is not null) TransformPreview(operation); });
            transform.Items.Add(item);
        }
        menu.Items.Add(transform);
    }
    private void AddOrderMenu(ContextMenu menu)
    {
        var order = new MenuItem { Header = "施工顺序", IsEnabled = selection.Count > 0, ToolTip = "整体调整所选步骤，保持它们之间的先后顺序；布局位置保持不变。" };
        ToolTipService.SetShowOnDisabled(order,true);
        Add("上移一位",MoveStepEarlierClick,selection.Count > 0 && selection.Min() > (steps.FirstOrDefault()?.Type == 61 ? 1 : 0));
        Add("下移一位",MoveStepLaterClick,selection.Count > 0 && selection.Max() < steps.Count - 1 && (!selection.Contains(0) || steps[0].Type != 61));
        Add("移动到指定步号…",MoveSelectionClick,selection.Count > 0);
        var pick=new MenuItem { Header="点选目标调整顺序…",InputGestureText="Ctrl+M" }; pick.Click+=(_,_)=>Run(BeginOrderTarget); order.Items.Add(pick);
        menu.Items.Add(order);
        void Add(string text,RoutedEventHandler action,bool enabled)
        { var item = new MenuItem { Header = text, IsEnabled = enabled }; item.Click += action; order.Items.Add(item); }
    }
    private bool AddPlacementActions(ContextMenu menu)
    {
        if (!HasPlacementDraft) return false;
        ContextActions.Add(menu,transformDraft is not null ? "应用变换" : "确认放置",ConfirmPlacementClick,PlacementCommit.IsEnabled, "Enter 确认当前预览。标红的冲突解决后才能放置。");
        ContextActions.Add(menu,"取消预览",CancelPlacementClick,tooltip:"Esc 取消；蓝图保持变换或粘贴前的状态。");
        if (pasteDraft is not null || transformDraft is not null) AddTransformMenu(menu);
        return true;
    }
    private void AddLibraryMenu(ContextMenu menu)
    {
        if (transformDraft is null)
        {
            var placement = new MenuItem { Header = "新内容插入位置", ToolTip = InsertionMode.ToolTip };
            for (int index = 0; index < InsertionMode.Items.Count; index++)
            {
                int choice = index; var source = (ComboBoxItem)InsertionMode.Items[index];
                var item = new MenuItem { Header = source.Content, IsCheckable = true, IsChecked = InsertionMode.SelectedIndex == index, ToolTip = source.ToolTip };
                item.Click += (_,_)=>InsertionMode.SelectedIndex = choice; placement.Items.Add(item);
            }
            menu.Items.Add(placement);
        }
        ContextActions.Add(menu,"片段库…",FragmentLibraryClick,tooltip:"浏览、插入和分享已保存的蓝图片段。");
    }
}
