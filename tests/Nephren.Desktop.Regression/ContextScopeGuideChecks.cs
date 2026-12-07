using System.Collections;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Nephren.Core;
using Nephren.Desktop;

internal static partial class DesktopRegression
{
    private static ContextMenuEventArgs MenuArgs(object source, bool keyboard = true) =>
        (ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs), Hidden, null,
            [source, true, keyboard ? -1d : 10d, keyboard ? -1d : 10d], null)!;
    private static string[] MenuLabels(ItemsControl control) => control.Items.OfType<MenuItem>()
        .SelectMany(item => new[] { item.Header?.ToString() ?? "" }.Concat(MenuLabels(item))).ToArray();

    private static void ContextScopeCanvas(MainWindow window, LordWorkspaceSession session, string root)
    {
        var editor = CopyEditor(window); var doc = CopyDocument(window);
        doc.InsertSteps(1, [new(110, [2020], false), new(25, [4040, 4041, 4042, 4043], false), new(25, [4540], false)]);
        doc.InsertMarker(6, 3030); ShowReview(window, editor); Call(editor, "ReviewTo", doc.Steps.Count - 1);
        var map = (CastleCanvas)Field(editor, "Map")!; RenderMap(map);
        void At(CastleCell cell)
        {
            var rect = (Rect)Call(map, "CellRect", cell)!;
            Call(editor, "BuildMapContextMenu", new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2), false);
        }
        string[] Labels() => MenuLabels(map.ContextMenu);
        Call(editor, "SelectSteps", new[] { 1, 2 }, 2, Array.Empty<int>());
        At(new(20, 20));
        Assert(((HashSet<int>)Field(editor, "selection")!).SetEquals([1, 2]), "Object right-click discarded a multi-selection containing the target.");
        Assert(Labels().Contains("复制选区") && Labels().Contains("施工顺序") && Labels().Contains("布局与局部编辑"), "Object context lost applicable commands.");
        Assert(!Labels().Intersect(new[] { "片段库…", "平移整座城堡…", "施工阶段与书签", "选择范围", "新内容插入位置" }).Any(), "Object context includes whole-canvas or timeline commands.");
        At(new(85, 85));
        Assert(!Labels().Any(label => label.StartsWith("删除所选") || label is "复制选区" or "施工顺序" or "布局与局部编辑" or "锁定所选"), "Empty canvas exposed commands targeting a retained selection.");
        Assert(Labels().Contains("适应画布") && Labels().Contains("粘贴选区…") && ((HashSet<int>)Field(editor, "selection")!).SetEquals([1, 2]), "Empty canvas cleared selection or lost canvas commands.");
        At(new(30, 30));
        Assert(((HashSet<int>)Field(editor, "selection")!).Count == 0 && ((HashSet<int>)Field(editor, "selectedMarkers")!).SetEquals([0]), "Marker right-click retained unrelated construction steps.");
        Assert(Labels().Contains("删除所选标记") && !Labels().Contains("施工顺序") && !Labels().Contains("布局与局部编辑"), "Marker menu includes construction edits.");
        doc.SetLayoutLocks(new HashSet<int>(), new HashSet<int> { 0 }, true); At(new(30, 30));
        Assert(Labels().Contains("解锁所选") && !map.ContextMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "删除所选标记")).IsEnabled, "Locked marker context offers deletion or omits unlocking.");
        doc.ClearLayoutLocks();
        var local = (CheckBox)Field(editor, "LocalCells")!; local.IsChecked = true; Call(editor, "LocalCellsChanged", local, new RoutedEventArgs());
        At(new(41, 40));
        Assert(Labels().Contains("将局部格子拆分为独立步骤…") && !Labels().Contains("旋转 / 镜像") && !Labels().Contains("施工顺序") && !Labels().Contains("左对齐…") && !Labels().Contains("锁定所选"), "Partial-cell menu includes whole-step transforms, locks or ordering.");
        string original = doc.ToJson(); Call(editor, "BeginPasteFragment", CastleFragment.Parse(CopyWall())); At(new(85, 85));
        Assert(Labels().Contains("取消预览") && !Labels().Contains("片段库…") && !Labels().Any(label => label.StartsWith("删除所选")), "Placement menu exposes unrelated source edits.");
        Call(editor, "CancelPlacement"); Assert(doc.ToJson() == original, "Opening scoped context menus modified the blueprint.");
    }

    private static void ContextScopeLists(MainWindow window, LordWorkspaceSession session, string root)
    {
        var editor = CopyEditor(window); var doc = CopyDocument(window);
        doc.InsertSteps(1, [new(25, [4040, 4041], false), new(110, [2020], false)]); doc.InsertMarker(6, 3030);
        var stageId = doc.AddStage("外墙", 1, 2); doc.AddBookmark("塔楼", 2);
        ShowReview(window, editor);
        var timeline = (ListBox)Field(editor, "Timeline")!; var markers = (ListBox)Field(editor, "MarkerList")!;
        Call(editor, "SelectSteps", new[] { 1 }, 1, new[] { 0 });
        Call(editor, "TimelineContextOpening", timeline, MenuArgs(timeline));
        Assert(((HashSet<int>)Field(editor, "selectedMarkers")!).Count == 0, "Timeline context retained marker targets.");
        var labels = MenuLabels(timeline.ContextMenu);
        Assert(labels.Contains("施工顺序") && labels.Contains("所选步骤设置暂停") && labels.Contains("施工阶段与书签"), "Timeline context omitted step commands.");
        Assert(!labels.Intersect(new[] { "布局与局部编辑", "旋转 / 镜像", "选择范围", "施工审阅", "片段库…" }).Any(), "Timeline menu includes canvas-wide actions.");
        Call(editor, "TimelineContextOpening", timeline, MenuArgs(timeline, false));
        Assert(MenuLabels(timeline.ContextMenu).SequenceEqual(new[] { "粘贴选区…" }), "Timeline blank area reused the old row menu.");
        Call(editor, "SelectSteps", new[] { 1 }, 1, new[] { 0 });
        Call(editor, "MarkerContextOpening", markers, MenuArgs(markers));
        Assert(((HashSet<int>)Field(editor, "selection")!).Count == 0 && MenuLabels(markers.ContextMenu).Contains("删除所选标记"), "Marker list context acts on mixed selection.");
        var blankMarkers = MenuArgs(markers, false); Call(editor, "MarkerContextOpening", markers, blankMarkers);
        Assert(blankMarkers.Handled && markers.ContextMenu.Items.Count == 0, "Marker list blank area exposes the last selected marker.");
        foreach (string name in new[] { "StageList", "BookmarkList" })
        {
            var list = (ListBox)Field(editor, name)!; list.SelectedIndex = 0;
            Call(editor, name == "StageList" ? "StageContextOpening" : "BookmarkContextOpening", list, MenuArgs(list));
            labels = MenuLabels(list.ContextMenu);
            Assert(!labels.Contains("施工阶段与书签") && !labels.Contains("导出全部阶段预览图…"), "Stage or bookmark row menu includes unrelated global commands.");
            Call(editor, name == "StageList" ? "StageContextOpening" : "BookmarkContextOpening", list, MenuArgs(list, false));
            Assert(!MenuLabels(list.ContextMenu).Any(label => label.Contains("改名") || label.StartsWith("移除")), "Stage or bookmark blank area reused a stale target.");
        }
        Call(editor, "BeginPasteFragment", CastleFragment.Parse(CopyWall()));
        foreach (string name in new[] { "StageList", "BookmarkList" })
        {
            var list = (ListBox)Field(editor, name)!;
            Call(editor, name == "StageList" ? "StageContextOpening" : "BookmarkContextOpening", list, MenuArgs(list));
            labels = MenuLabels(list.ContextMenu);
            Assert(labels.Contains("取消预览") && !labels.Any(label => label.Contains("改名") || label.StartsWith("移除")), "Annotation menu modified the source during a placement preview.");
        }
        Call(editor, "CancelPlacement");
        // Shared row targeting also covers the library and overview file lists.
        var contextType = typeof(MainWindow).Assembly.GetType("Nephren.Desktop.ContextActions")!;
        var sharedList = new ListBox { SelectionMode = SelectionMode.Extended }; var row = new ListBoxItem { Content = "row" }; sharedList.Items.Add(row); sharedList.SelectedItem = row;
        var listHost = new Window { Content = sharedList, Width = 300, Height = 180, ShowInTaskbar = false }; listHost.Show(); listHost.UpdateLayout();
        try
        {
        var mouse = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right) { RoutedEvent = Mouse.PreviewMouseDownEvent, Source = row };
        contextType.GetMethod("SelectRow")!.Invoke(null, [sharedList, mouse]);
        Assert((bool)contextType.GetMethod("HasRowContext")!.Invoke(null, [sharedList, MenuArgs(sharedList, false)])!, "Pointer row was not recognized.");
        mouse = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right) { RoutedEvent = Mouse.PreviewMouseDownEvent, Source = sharedList };
        contextType.GetMethod("SelectRow")!.Invoke(null, [sharedList, mouse]);
        Assert(!(bool)contextType.GetMethod("HasRowContext")!.Invoke(null, [sharedList, MenuArgs(sharedList, false)])! &&
            (bool)contextType.GetMethod("HasRowContext")!.Invoke(null, [sharedList, MenuArgs(sharedList)])!, "Blank pointer and keyboard selection contexts were not distinguished.");
        }
        finally { listHost.Close(); }
    }

    private static void FeatureGuideInteraction(MainWindow window, LordWorkspaceSession session, string root)
    {
        var type = typeof(MainWindow).Assembly.GetType("Nephren.Desktop.FeatureGuideWindow")!;
        var dialog = (Window)Activator.CreateInstance(type, Hidden, null, ["blueprint"], null)!;
        try
        {
            dialog.Show(); dialog.UpdateLayout();
            var view = StorageChildren(dialog).OfType<UserControl>().Single(item => item.GetType().Name == "FeatureGuideView");
            var category = (ComboBox)Field(view, "category")!; var search = (TextBox)Field(view, "search")!; var topics = (ListBox)Field(view, "topics")!;
            Assert(topics.Items.Count >= 15, "Blueprint feature catalogue is incomplete.");
            search.Text = "合计 保持一致";
            Assert(topics.Items.Count == 1 && StorageChildren(view).OfType<TextBlock>().Any(text => text.Text.Contains("材料合计保持一致")), "Guide full-text search cannot find budget examples.");
            search.Text = "局部 墙组";
            Assert(topics.Items.Count > 0, "Guide multiword search failed.");
            search.Text = "no-such-feature-fixture";
            Assert(topics.Items.Count == 0 && ((TextBlock)Field(view, "count")!).Text.Contains("没有匹配"), "Guide empty search retained a stale article.");
            search.Clear(); category.SelectedIndex = 0; int total = topics.Items.Count;
            Assert(total >= 21, "Guide omitted workspace or behavior features.");
            category.SelectedItem = category.Items.Cast<object>().Single(item => item.GetType().GetProperty("Id")!.GetValue(item)?.ToString() == "behavior");
            search.Text = "批量记录";
            Assert(topics.Items.Count == 1 && topics.SelectedItem.GetType().GetProperty("Id")!.GetValue(topics.SelectedItem)?.ToString() == "behavior-batch", "Batch recovery cannot be discovered from the behavior category.");
            Assert(StorageChildren(view).OfType<TextBlock>().Any(text => text.Text.Contains("完整原版本")), "Batch instructions omit the full-file restoration scope.");
            search.Text = "导入预设";
            Assert(topics.Items.Count == 1 && topics.SelectedItem.GetType().GetProperty("Id")!.GetValue(topics.SelectedItem)?.ToString() == "behavior-presets", "Preset import cannot be found through guide search.");
            search.Text = "no-such-feature-fixture"; Call(view, "SelectArticle", "behavior-batch");
            Assert(search.Text.Length == 0 && topics.SelectedItem.GetType().GetProperty("Id")!.GetValue(topics.SelectedItem)?.ToString() == "behavior-batch", "Direct guide navigation retained a stale search or selected the wrong article.");
            category.SelectedIndex = 0;
            string evidence = DisplayEvidence();
            foreach (double width in new[] { 930d, 540d })
            {
                dialog.Width = width; dialog.Height = width == 540 ? 480 : 740;
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); dialog.UpdateLayout();
                topics.SelectedIndex = 2; dialog.UpdateLayout();
                var scroll = (ScrollViewer)Field(view, "scroll")!;
                Assert(search.ActualWidth >= 200 && topics.ActualHeight >= 90 && scroll.ActualHeight > 100 && scroll.ActualWidth > 240, "Compact guide lost its search, directory or readable article area.");
                scroll.ScrollToBottom(); Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); dialog.UpdateLayout();
                Assert(scroll.ScrollableHeight == 0 || scroll.VerticalOffset > 0, "Long feature instructions cannot be scrolled.");
                if (width == 540) Assert(scroll.ScrollableHeight > 0, "Compact guide did not measure the full article.");
                scroll.ScrollToTop(); dialog.UpdateLayout();
                SaveVisual((System.Windows.Media.Visual)dialog.Content, (int)width, (int)dialog.Height, Path.Combine(evidence, $"feature-guide-{width}.png"));
            }
            var help = PublicHelp(window, "features");
            try
            {
                var tabs = (TabControl)Field(help, "tabs")!;
                Assert(Equals(((TabItem)tabs.SelectedItem).Tag, "features") && ((TabItem)tabs.SelectedItem).Content.GetType().Name == "FeatureGuideView", "Help does not expose the feature guide page.");
            }
            finally { help.Close(); }
            Assert(((Button)Field(window, "FeatureGuideButton")!).ToolTip is not null, "Main workspace has no feature-guide entry.");
            var detached = new BlueprintWindow();
            try { Assert(((Button)Field(detached, "FeatureGuideButton")!).ToolTip is not null, "Detached blueprint has no feature-guide entry."); }
            finally { detached.Close(); }
        }
        finally { dialog.Close(); }
    }

    private static void ContextScopeFiles(MainWindow window, LordWorkspaceSession session, string root)
    {
        var library = (ListBox)Field(window, "LibraryList")!; library.SelectedIndex = 0;
        Call(window, "LibraryContextOpening", library, MenuArgs(library));
        Assert(MenuLabels(library.ContextMenu).Contains("打开领主") && !MenuLabels(library.ContextMenu).Contains("新建领主…"), "Lord row menu includes library-wide creation commands.");
        Call(window, "LibraryContextOpening", library, MenuArgs(library, false));
        Assert(MenuLabels(library.ContextMenu).Contains("新建领主…") && !MenuLabels(library.ContextMenu).Contains("删除领主…"), "Library blank area reused an existing lord target.");
        var overview = new WorkspaceOverview(); Call(overview, "ShowWorkspace", session, false, null, null);
        var files = (ListBox)Field(overview, "Files")!; files.SelectedIndex = 0; Call(overview, "BuildFileContextMenu");
        var blank = MenuArgs(files, false); files.RaiseEvent(blank);
        Assert(blank.Handled && files.ContextMenu.Items.Count == 0, "Overview blank area exposed actions for the old selected file.");
        var baseline = session.Baseline.Where(file => file.Path.EndsWith(".lordjson") || file.Path.EndsWith(".aivjson")).ToArray();
        Assert(baseline.Length >= 2, "Recovery scope fixture is incomplete.");
        foreach (var file in baseline) session.RemoveFile(session.Resolve(file.Path));
        var all = (Array)Call(window, "WorkspaceRecoveryChoices", (object?)null)!;
        Assert(all.Length >= 2, "Recovery fixture did not preserve the removed files.");
        var choices = (Array)Call(window, "WorkspaceRecoveryChoices", baseline[0].Path)!;
        Assert(choices.Length == 1 && ((WorkspaceFile)choices.GetValue(0)!.GetType().GetProperty("Value")!.GetValue(choices.GetValue(0))!).Path == baseline[0].Path,
            "Single-file recovery includes another file outside the selected target.");
    }
}
