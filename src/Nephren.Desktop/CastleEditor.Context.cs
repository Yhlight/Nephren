using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Nephren.Core;

namespace Nephren.Desktop;

public partial class CastleEditor
{
    private void MapContextOpening(object sender, ContextMenuEventArgs e)
    {
        StopPlayback();
        if (suppressCanvasRightMenu && (e.CursorLeft >= 0 || e.CursorTop >= 0)) { e.Handled = true; return; }
        if (document is null || Map.IsDragging || OperationWindow.IsBusy || !WorkspaceMessageBox.CanInteractWith(Window.GetWindow(this)))
        {
            e.Handled = true;
            return;
        }
        bool keyboard = e.CursorLeft < 0 && e.CursorTop < 0;
        BuildMapContextMenu(keyboard ? null : Mouse.GetPosition(Map), keyboard);
    }

    private void BuildMapContextMenu(Point? point, bool keyboard)
    {
        if (IsReadOnly) { BuildReadOnlyContext(Map.ContextMenu); return; }
        var menu = Map.ContextMenu; menu.Items.Clear();
        if (document is null || AddOrderTargetActions(menu) || AddPlacementActions(menu)) return;
        bool objectContext = keyboard && selection.Count + selectedMarkers.Count > 0;
        if (point is { } location && Map.GetCell(location).IsInterior)
        {
            var candidates = Map.CandidatesAt(location, true).ToArray();
            if (candidates.Length > 1) ContextActions.Add(menu, "选择此处对象…", (_, _) => ChooseCandidate(candidates), tooltip: "查看此处重叠的建筑、墙体和标记；包含锁定对象。Ctrl 点击增减选择。");
            var content = Map.HitTestSelection(location, true);
            objectContext = content.Step >= 0 || content.Marker >= 0;
            if (content.Step is >= 0 and var index)
            {
                if (!IsSelectedAt(content))
                {
                    partialCells.Clear();
                    if (localCells && CastleCatalog.IsTileGroup(steps[index].Type)) partialCells[index] = new HashSet<int> { content.Cell.Offset };
                    markerIndex = null; SelectSteps([index], index);
                }
                ContextActions.Add(menu,"使用此工具",(_,_)=>SampleTool(index),CastleCatalog.Find(steps[index].Type is >=181 and <=186 ? 36 : steps[index].Type) is not null);
                ContextActions.Add(menu, "定位此施工步骤", (_, _) => FocusStep(index));
            }
            if (content.Marker is >= 0 and var marker && !IsSelectedAt(content))
            {
                partialCells.Clear(); markerIndex = null; SelectSteps([], stepIndex, [marker]);
            }
        }
        if (objectContext)
        {
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            AddCopyActions(menu, includePaste: false);
            if (selection.Count > 0 && partialCells.Count == 0) AddOrderMenu(menu);
            AddSelectionMenu(menu);
            AddLayoutMenu(menu);
            AddCreationActions(menu, true);
            AddSelectedMergeAction(menu);
            AddDeleteSelectionAction(menu);
            return;
        }
        // Empty canvas commands never act on a selection retained somewhere else.
        ContextActions.Add(menu, "粘贴选区…", PasteSelectionClick, tooltip: "将剪贴板蓝图片段放入画布，Enter 确认、Esc 取消。").InputGestureText = "Ctrl+V";
        AddLibraryMenu(menu);
        AddCreationActions(menu, false);
        AddSelectionMenu(menu, global: true);
        menu.Items.Add(new Separator());
        ContextActions.Add(menu, "导出蓝图预览图…", ExportPreviewClick, !exportingPreview,
            "导出完整蓝图或当前画面为 PNG，沿用画布显示设置。").InputGestureText = "Ctrl+Shift+E";
        ContextActions.Add(menu, "适应画布", FitClick);
        ContextActions.Add(menu, "定位主堡", KeepClick);
        ContextActions.Add(menu, "平移整座城堡…", TranslateClick, tooltip: "按格子移动所有建筑、驻军和器械标记，可整次撤销。");
    }

    private void AddSelectedMergeAction(ContextMenu menu)
    {
        if (!canMerge || !selection.Where(index => CastleCatalog.IsTileGroup(steps[index].Type)).GroupBy(index => steps[index].Type).Any(group => group.Count() > 1)) return;
        ContextActions.Add(menu, MergeLabel, QuickMergeClick, tooltip: "默认仅合并当前选中的同类墙体与地面步骤；确认窗口中查看范围与结果。");
    }

    private void AddDeleteSelectionAction(ContextMenu menu)
    {
        if (selection.Count + selectedMarkers.Count == 0) return;
        string label = partialCells.Count > 0 ? "删除所选局部格子与对象…" : selection.Count == 0 ? "删除所选标记" : selectedMarkers.Count == 0 ? "删除所选步骤" : "删除所选步骤与标记";
        string? problem = LockedSelectionProblem(selection, selectedMarkers);
        ContextActions.Add(menu, label, DeleteSelectionClick, problem is null, problem ?? "只删除当前选区；局部格子先预览，Enter 应用、Esc 取消。Ctrl+Z 撤销。").InputGestureText = "Delete";
    }

    private void TimelineRightDown(object sender, MouseButtonEventArgs e) { if(orderSelection is null) ContextActions.SelectRow(Timeline,e); }
    private void MarkerRightDown(object sender, MouseButtonEventArgs e) { if(orderSelection is null) ContextActions.SelectRow(MarkerList,e); }
    private void MarkerContextOpening(object sender, ContextMenuEventArgs e)
    {
        if (IsReadOnly) { BuildReadOnlyContext(MarkerList.ContextMenu); return; }
        StopPlayback();
        var menu = MarkerList.ContextMenu;
        menu.Items.Clear();
        if (!CanOpenListContext(MarkerList, e)) return;
        if(AddOrderTargetActions(menu)) return;
        if (AddPlacementActions(menu)) return;
        if (!ContextActions.HasRowContext(MarkerList, e)) { e.Handled = true; return; }
        var chosen = MarkerList.SelectedItems.OfType<MarkerRow>().Select(row => row.Index).ToArray();
        partialCells.Clear(); markerIndex = null; SelectSteps([], stepIndex, chosen);
        AddCopyActions(menu, includePaste: false, includeTransform: false);
        AddCreationActions(menu, true);
        AddSelectionMenu(menu);
        menu.Items.Add(new Separator());
        AddDeleteSelectionAction(menu);
    }

    private void TimelineContextOpening(object sender, ContextMenuEventArgs e)
    {
        if (IsReadOnly) { BuildReadOnlyContext(Timeline.ContextMenu); return; }
        StopPlayback();
        var menu = Timeline.ContextMenu;
        menu.Items.Clear();
        if (!CanOpenListContext(Timeline, e)) return;
        if(AddOrderTargetActions(menu)) return;
        if (AddPlacementActions(menu)) return;
        bool hasRow = ContextActions.HasRowContext(Timeline, e);
        if (!hasRow)
        {
            ContextActions.Add(menu, "粘贴选区…", PasteSelectionClick, tooltip: "在当前施工插入位置加入剪贴板蓝图片段。").InputGestureText = "Ctrl+V";
            return;
        }
        var selected = Timeline.SelectedItems.OfType<StepRow>().Select(row => row.Index).ToArray();
        partialCells.Clear(); markerIndex = null; SelectSteps(selected, stepIndex, []);
        if (document is { } active && Timeline.SelectedItem is StepRow row)
        {
            ContextActions.Add(menu, "在画布上定位", (_, _) => FocusStep(row.Index));
            AddPauseActions(menu, active);
            menu.Items.Add(new Separator());
        }
        AddCopyActions(menu, includeTransform: false);
        AddCreationActions(menu, true);
        AddOrderMenu(menu);
        AddSelectionMenu(menu);
        AddSelectedMergeAction(menu);
        AddStagesMenu(menu, selectionOnly: true);
        AddDeleteSelectionAction(menu);
    }

    private bool CanOpenListContext(ListBox list, ContextMenuEventArgs? e)
    {
        bool allowed = document is not null && !OperationWindow.IsBusy && WorkspaceMessageBox.CanInteractWith(Window.GetWindow(list));
        if (!allowed && e is not null) e.Handled = true;
        return allowed;
    }

    private void AddPauseActions(ContextMenu menu, CastleDocument active)
    {
        foreach (bool value in new[] { true, false })
        {
            var plan = active.PreviewSetPauses(selection, value);
            ContextActions.Add(menu, value ? "所选步骤设置暂停" : "所选步骤取消暂停", (_, _) => Run(() => active.SetPauses(selection, value)),
                plan.CanApply && plan.ChangedSteps > 0, plan.Problem ?? $"修改 {plan.ChangedSteps} 个步骤；标记不参与。所有暂停共用全局时长。");
        }
    }

    private void AddTransformMenu(ContextMenu menu)
    {
        string? problem = HasPlacementDraft ? null : LockedSelectionProblem(selection, selectedMarkers);
        var transform = new MenuItem { Header = "旋转 / 镜像", IsEnabled = problem is null && (HasPlacementDraft || selection.Count + selectedMarkers.Count > 0),
            ToolTip = problem ?? "变换选区后预览位置，Enter 确认、Esc 取消。门楼转换方向，固定朝向建筑按游戏规则检查预留区。" };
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
        if (pasteDraft is not null)
        {
            var repeat = new MenuItem { Header = "连续放置副本", IsCheckable = true, IsChecked = editorPreferences.RepeatPaste, ToolTip = "每次确认后继续放置同一片段；Esc 结束，每次放置可分别撤销。" };
            repeat.Click += (_, _) => editorPreferences = editorPreferences with { RepeatPaste = repeat.IsChecked }; menu.Items.Add(repeat);
        }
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
