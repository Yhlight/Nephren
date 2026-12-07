using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Nephren.Core;

namespace Nephren.Desktop;

public partial class CastleEditor
{
    private Guid? filteredStage;
    private readonly Dictionary<string, OptionSection> stageSections = [];
    private sealed record StageRow(Guid Id, string Label);
    private sealed record BookmarkRow(Guid Id, string Label);
    private void RefreshStages()
    {
        if (document is null) return;
        if (filteredStage is not null && !document.Stages.Any(stage => stage.Id == filteredStage)) filteredStage = null;
        var selected = (StatisticsStage.SelectedItem as StageRow)?.Id;
        var rows = document.Stages.Select(stage => new StageRow(stage.Id, $"{stage.Name} · {stage.First + 1}–{stage.Last + 1}")).ToArray();
        StageList.ItemsSource = rows; StatisticsStage.ItemsSource = rows;
        StatisticsStage.SelectedItem = rows.FirstOrDefault(row => row.Id == selected) ?? rows.FirstOrDefault();
        BookmarkList.ItemsSource = document.Bookmarks.Select(item => new BookmarkRow(item.Id, $"{item.Name} · 第 {document.FindStep(item.StepId) + 1} 步")).ToArray();
        AnnotationStatus.Text = document.AnnotationProblem ?? (filteredStage is { } id ? "时间轴筛选：" + document.Stages.First(stage => stage.Id == id).Name : "连续区间管理施工阶段；书签跟随原步骤。");
        ResetAnnotations.Visibility = document.AnnotationProblem is null ? Visibility.Collapsed : Visibility.Visible;
    }
    private OptionSection TimelineStage(int index)
    {
        var stage = document!.Stages.FirstOrDefault(stage => index >= stage.First && index <= stage.Last);
        int first = stage?.First ?? document.Stages.Where(stage => stage.Last < index).Select(stage => stage.Last + 1).DefaultIfEmpty(0).Max();
        string key = stage?.Id.ToString() ?? "unassigned-" + first;
        string name = stage is null ? "未归类" : $"{stage.Name} · {stage.First + 1}–{stage.Last + 1}";
        if (!stageSections.TryGetValue(key, out var section) || section.Title != name) stageSections[key] = section = new(name, true);
        return section;
    }
    private void AddStagesMenu(ContextMenu menu, bool selectionOnly = false)
    {
        if (document is null) return;
        var root = new MenuItem { Header = "施工阶段与书签" }; menu.Items.Add(root);
        bool contiguous = selection.Count > 0 && partialCells.Count == 0 && selection.Max() - selection.Min() + 1 == selection.Count;
        void Add(string name, Action action, bool enabled = true, string? tip = null)
        {
            var item = new MenuItem { Header = name, IsEnabled = enabled, ToolTip = tip };
            ToolTipService.SetShowOnDisabled(item, true); item.Click += (_, _) => Run(action); root.Items.Add(item);
        }
        Add("将所选区间设为阶段…", CreateStage, contiguous && document.AnnotationProblem is null, "选择连续的完整施工步骤后创建；阶段区间不能重叠。");
        if (selectionOnly)
        {
            if (selection.Count == 1) { int index = selection.Single(); Add($"为第 {index + 1} 步添加书签…", () => CreateBookmarkAt(index), document.AnnotationProblem is null); }
            return;
        }
        Add("为当前预览步添加书签…", CreateBookmark, previewIndex >= 0 && document.AnnotationProblem is null, "书签随目标步骤重排；跳转只改变预览，不改变插入位置。");
        Add("管理阶段与书签", () => { InspectorTabs.SelectedIndex = 2; inspectorPane.SetExpanded(true); });
        Add("显示全部施工步骤", ClearStageFilter, filteredStage is not null);
        Add("导出全部阶段预览图…", () => ExportStagesClick(this, new RoutedEventArgs()), document.Stages.Count > 0 && !exportingPreview);
    }
    private void CreateStage()
    {
        if (document is null || !ResolveBrushDraft()) return;
        if (selection.Count == 0 || partialCells.Count > 0 || selection.Max() - selection.Min() + 1 != selection.Count) return;
        int first = selection.Min(), last = selection.Max();
        new FragmentNameWindow("新建施工阶段", "新阶段", name => document.AddStage(name, first, last), "阶段名称") { Owner = Window.GetWindow(this) }.ShowDialog();
    }
    private void CreateBookmark() => CreateBookmarkAt(previewIndex);
    private void CreateBookmarkAt(int index)
    {
        if (document is null || index < 0 || index >= steps.Count || !ResolveBrushDraft()) return;
        new FragmentNameWindow("添加施工书签", CastleCatalog.Name(steps[index].Type) + " " + (index + 1), name => document.AddBookmark(name, index), "书签名称") { Owner = Window.GetWindow(this) }.ShowDialog();
    }
    private void StageActionsClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu(); AddStagesMenu(menu);
        menu.PlacementTarget = (UIElement)sender; menu.IsOpen = true;
    }
    private void StageContextOpening(object sender, ContextMenuEventArgs e)
    {
        if (IsReadOnly) { e.Handled = true; return; }
        var menu = StageList.ContextMenu; menu.Items.Clear();
        if (!CanOpenListContext(StageList, e)) return;
        if (AddOrderTargetActions(menu) || AddPlacementActions(menu)) return;
        if (ContextActions.HasRowContext(StageList, e) && StageList.SelectedItem is StageRow row && document!.Stages.FirstOrDefault(stage => stage.Id == row.Id) is { } stage)
        {
            ContextActions.Add(menu, "跳到阶段末", (_, _) => ReviewTo(stage.Last));
            ContextActions.Add(menu, "仅显示此阶段", (_, _) => SetStageFilter(stage.Id));
            ContextActions.Add(menu, "阶段改名…", (_, _) => new FragmentNameWindow("阶段改名", stage.Name, name => document.RenameStage(stage.Id, name), "阶段名称") { Owner = Window.GetWindow(this) }.ShowDialog());
            ContextActions.Add(menu, "移除阶段划分", (_, _) => Run(() => document.RemoveStage(stage.Id)), tooltip: "保留所有施工步骤，可撤销。");
        }
        else
        {
            if (filteredStage is not null) ContextActions.Add(menu, "显示全部施工步骤", (_, _) => ClearStageFilter());
            if (document!.Stages.Count > 0) ContextActions.Add(menu, "导出全部阶段预览图…", ExportStagesClick, !exportingPreview);
        }
        if (menu.Items.Count == 0) e.Handled = true;
    }
    private void BookmarkContextOpening(object sender, ContextMenuEventArgs e)
    {
        if (IsReadOnly) { e.Handled = true; return; }
        var menu = BookmarkList.ContextMenu; menu.Items.Clear();
        if (!CanOpenListContext(BookmarkList, e)) return;
        if (AddOrderTargetActions(menu) || AddPlacementActions(menu)) return;
        if (ContextActions.HasRowContext(BookmarkList, e) && BookmarkList.SelectedItem is BookmarkRow row && document!.Bookmarks.FirstOrDefault(item => item.Id == row.Id) is { } bookmark)
        {
            ContextActions.Add(menu, "跳转并定位", (_, _) => JumpBookmark(bookmark));
            ContextActions.Add(menu, "书签改名…", (_, _) => new FragmentNameWindow("书签改名", bookmark.Name, name => document.RenameBookmark(bookmark.Id, name), "书签名称") { Owner = Window.GetWindow(this) }.ShowDialog());
            ContextActions.Add(menu, "移除书签", (_, _) => Run(() => document.RemoveBookmark(bookmark.Id)));
        }
        else if (previewIndex >= 0) ContextActions.Add(menu, "为当前预览步添加书签…", (_, _) => CreateBookmark(), document!.AnnotationProblem is null);
        if (menu.Items.Count == 0) e.Handled = true;
    }
    private void StageRightDown(object sender, MouseButtonEventArgs e) => ContextActions.SelectRow((ListBox)sender, e);
    private void StageDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (document is not null && StageList.SelectedItem is StageRow row && document.Stages.FirstOrDefault(stage => stage.Id == row.Id) is { } stage) ReviewTo(stage.Last);
    }
    private void BookmarkDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (document is not null && BookmarkList.SelectedItem is BookmarkRow row && document.Bookmarks.FirstOrDefault(item => item.Id == row.Id) is { } bookmark) JumpBookmark(bookmark);
    }
    private void JumpBookmark(CastleBookmark bookmark)
    {
        if (document is null) return;
        int index = document.FindStep(bookmark.StepId); if (index < 0) return;
        StopPlayback(); ReviewTo(index);
        Map.CenterOnBounds(steps[index].Offsets.SelectMany(offset => CastleCatalog.Footprint(steps[index].Type, CastleCell.FromOffset(offset))).Where(tile => !tile.Reserved).Select(tile => tile.Cell));
    }
    private void SetStageFilter(Guid? id)
    {
        StopPlayback(); filteredStage = id;
        bool before = updating; updating = true;
        try
        {
            RefreshTimeline();
            foreach (var row in Timeline.Items.OfType<StepRow>().Where(row => selection.Contains(row.Index))) Timeline.SelectedItems.Add(row);
            RefreshStages(); UpdateDetails();
        }
        finally { updating = before; }
    }
    private void ClearStageFilter() => SetStageFilter(null);
    private void ClearStageFilterClick(object sender, RoutedEventArgs e) => ClearStageFilter();
    private void ResetAnnotationsClick(object sender, RoutedEventArgs e) => Run(() => document?.ResetAnnotations());
}
