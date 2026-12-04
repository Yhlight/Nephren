using System.IO;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Nephren.Core;
using Nephren.Desktop;

internal static partial class DesktopRegression
{
    private static void ReviewLayout(Window window)
    { Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); window.UpdateLayout(); }
    private static IEnumerable<DependencyObject> ReviewVisuals(DependencyObject root)
    {
        yield return root;
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            foreach (var child in ReviewVisuals(VisualTreeHelper.GetChild(root, index))) yield return child;
    }
    private static void BlueprintReviewLayout(MainWindow window, LordWorkspaceSession session, string root)
    {
        var editor = CopyEditor(window); window.Width = 1100; window.Height = 780; ShowReview(window, editor);
        var width = (ColumnDefinition)Field(editor, "ToolsColumn")!;
        var local = (CheckBox)Field(editor, "LocalCells")!; var scope = (ComboBox)Field(editor, "SelectionScopeBox")!;
        void Check(Window host)
        {
            foreach (double dpi in new[] { 1, 1.25, 1.5, 2 })
                foreach (double size in new[] { 122d, 150d, 157d, 300d })
                {
                    width.Width = new GridLength(size); VisualTreeHelper.SetRootDpi(host, new(dpi, dpi)); ReviewLayout(host);
                    Assert(local.IsVisible && local.ActualHeight > 20 && double.IsNaN(local.Width), "Local checkbox still has a clipped fixed width.");
                    foreach (int selected in new[] { 0, 1, 2, 3 })
                    {
                        scope.SelectedIndex = selected; ReviewLayout(host);
                        string content = ((ComboBoxItem)scope.SelectedItem).Content.ToString()!;
                        var presenters = ReviewVisuals(scope).OfType<ContentPresenter>().Where(item => item.IsVisible && ReferenceEquals(item.TemplatedParent, scope)).ToArray();
                        var text = new FormattedText(content, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(scope.FontFamily, scope.FontStyle, scope.FontWeight, scope.FontStretch), scope.FontSize, Brushes.White, dpi);
                        Assert(presenters.Any(item => item.ActualWidth >= text.Width - 1), $"Selected scope is clipped at {dpi}, width {size}: {content}.");
                    }
                    var label = new FormattedText(local.Content.ToString()!, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(local.FontFamily, local.FontStyle, local.FontWeight, local.FontStretch), local.FontSize, Brushes.White, dpi);
                    Assert(ReviewVisuals(local).OfType<ContentPresenter>().Any(item => item.IsVisible && item.ActualWidth >= label.Width - 1), $"Local wall label is clipped at {dpi}/{size}.");
                    bool stacked = ((FrameworkElement)Field(editor, "SelectionPanel")!).ActualWidth < 240;
                    Assert(Grid.GetRow(local) == (stacked ? 1 : 0), "Selection layout uses window height rather than available width.");
                }
            VisualTreeHelper.SetRootDpi(host, new(1, 1));
        }
        Check(window); Call(window, "DetachCastle", false); var detached = (Window)Field(window, "blueprintWindow")!;
        detached.Width = 760; detached.Height = 460; detached.Show(); ReviewLayout(detached); Check(detached);
        width.Width = new GridLength(150); ReviewLayout(detached);
        SaveVisual(editor, 760, 460, Path.Combine(DisplayEvidence(), "review-palette-compact.png")); detached.Close();
    }
    private static void BlueprintReviewComparison(MainWindow window, LordWorkspaceSession session, string root)
    {
        var doc = CopyDocument(window); doc.InsertSteps(1, [new(54, [2020], false), new(25, [4040, 4041, 4042], false), new(110, [7070], false)]);
        Assert((bool)Call(window, "SaveWorkspace")!, "Comparison fixture could not be saved.");
        var editor = CopyEditor(window); doc = CopyDocument(window); ShowReview(window, editor);
        var toggle = (CheckBox)Field(editor, "CompareSaved")!; var rows = (ListBox)Field(editor, "ComparisonList")!;
        Assert(toggle.IsEnabled && toggle.IsChecked != true, "Saved comparison is unavailable or starts enabled.");
        doc.EditSelection(doc.CaptureSelection(new HashSet<int> { 1 }, new Dictionary<int, IReadOnlySet<int>>(), new HashSet<int>()), CastleSelectionEdit.Move, 5, 3);
        Call(editor, "SelectSteps", new[] { 2 }, 2, Array.Empty<int>()); Call(editor, "ReviewTo", 0);
        string source = doc.ToJson(); var selected = ((HashSet<int>)Field(editor, "selection")!).ToArray(); int preview = (int)Field(editor, "previewIndex")!, insertion = (int)Field(editor, "insertionAnchor")!;
        toggle.IsChecked = true; Call(editor, "ComparisonToggled", toggle, new RoutedEventArgs());
        Assert(rows.Items.Cast<CastleChangeItem>().Any(item => item.Kind == CastleChangeKind.Moved), "Comparison did not find a moved building.");
        ((ComboBox)Field(editor, "ComparisonFilter")!).SelectedIndex = 3; rows.SelectedIndex = 0; ReviewLayout(window);
        Assert(rows.Items.Cast<CastleChangeItem>().All(item => item.Kind == CastleChangeKind.Moved), "Comparison filter ignored the selected category.");
        Assert(doc.ToJson() == source && ((HashSet<int>)Field(editor, "selection")!).SetEquals(selected) && preview == (int)Field(editor, "previewIndex")! && insertion == (int)Field(editor, "insertionAnchor")!, "Read-only comparison changed selection, preview, insertion or data.");
        rows.Focus(); Assert((bool)Call(editor, "HandleInteractionKey", Key.Delete, ModifierKeys.None, rows)! && doc.ToJson() == source, "Comparison row keyboard deletion reached real blueprint objects.");
        int builds = (int)Field(editor, "comparisonBuildCount")!; var map = (CastleCanvas)Field(editor, "Map")!;
        for (int index = 0; index < 15; index++) RenderMap(map);
        Assert((int)Field(editor, "comparisonBuildCount")! == builds, "Canvas painting recalculated blueprint differences.");
        SaveVisual(editor, (int)Math.Ceiling(editor.ActualWidth), (int)Math.Ceiling(editor.ActualHeight), Path.Combine(DisplayEvidence(), "review-comparison.png"));
        Assert((bool)Call(window, "SaveWorkspace")!, "Saving with comparison enabled failed.");
        Assert(((TextBlock)Field(editor, "ComparisonSummary")!).Text.Contains("一致") && rows.Items.Count == 0, "Saving did not reset the baseline.");
        doc = CopyDocument(window); doc.Undo(); Assert(((CastleComparisonResult)Field(editor, "comparisonResult")!).Changes.Count > 0, "Undo did not refresh comparison.");
        doc.Redo(); Assert(((CastleComparisonResult)Field(editor, "comparisonResult")!).Changes.Count == 0, "Redo did not restore comparison.");
        var snapshot = (CastleComparisonSnapshot)Field(editor, "comparisonBaseline")!;
        doc.AddBookmark("测试书签", 1); Assert(((CastleComparisonResult)Field(editor, "comparisonResult")!).Changes.Any(item => item.Kind == CastleChangeKind.Settings), "Annotation edits bypassed comparison cache.");
        toggle.IsChecked = false; Call(editor, "ComparisonToggled", toggle, new RoutedEventArgs());
        Assert(Field(map, "comparison") is null, "Disabling comparison retained its overlay.");
    }
    private static void BlueprintReviewTimelineFollow(MainWindow window, LordWorkspaceSession session, string root)
    {
        var doc = CopyDocument(window); var editor = CopyEditor(window);
        doc.InsertSteps(1, Enumerable.Range(1, 499).Select(index => new CastleStep(110, [1020 + index % 20 * 3 + index / 20 * 300], false)).ToArray());
        doc.AddStage("前半", 0, 249); doc.AddStage("后半", 250, 499);
        window.Width = 1100; window.Height = 780; ShowReview(window, editor);
        var timeline = (ListBox)Field(editor, "Timeline")!; string before = doc.ToJson();
        try
        {
            void Check(int cursor)
            {
                ReviewLayout(window);
                var rows = ReviewVisuals(timeline).OfType<ListBoxItem>().ToArray();
                var row = rows.FirstOrDefault(item => item.Content?.GetType().GetProperty("Index")?.GetValue(item.Content) is int index && index == cursor);
                Assert(row is not null && row.TranslatePoint(new Point(), timeline).Y >= -1 && row.TranslatePoint(new Point(0, row.ActualHeight), timeline).Y <= timeline.ActualHeight + 1, $"Playback cursor {cursor} scrolled outside the grouped viewport: row={row?.TranslatePoint(new Point(), timeline).Y}/{row?.ActualHeight}, viewport={timeline.ActualHeight}, preview={Field(editor, "previewIndex")}, realized={rows.Length}.");
                Assert(rows.Length < 80, "Grouped playback realized the complete 500-step timeline.");
            }
            Call(editor, "ReviewTo", 0); ReviewLayout(window); StartReview(editor);
            for (int index = 1; index <= 40; index++) { Call(editor, "PlaybackTick"); Check(index); }
            Call(editor, "ReviewTo", 490); Check(490); Call(editor, "ReviewTo", 491); Check(491);
            Assert(doc.ToJson() == before && (int)Field(editor, "previewIndex")! == 491, "Automatic timeline following changed document content or the preview cursor.");
        }
        finally { Call(editor, "StopPlayback"); }
    }
    private static void BlueprintReviewCostDetails(MainWindow window, LordWorkspaceSession session, string root)
    {
        var doc = CastleDocument.Create(100, [new(61, [8050], false), new(25, [3030], false), new(46, [4040], false), new(342, [6060], false), new(9999, [2020], false)], []);
        var result = new CastleStatistics(doc).Range(0, 4);
        var type = typeof(MainWindow).Assembly.GetType("Nephren.Desktop.CastleCostWindow")!;
        var dialog = (Window)Activator.CreateInstance(type, Hidden, null, [result, CastleCostProfile.Bundled, "当前选区"], null)!;
        try
        {
            dialog.Show(); dialog.UpdateLayout(); var resources = (ComboBox)Field(dialog, "resource")!; var rows = (DataGrid)Field(dialog, "rows")!;
            Assert(rows.IsReadOnly && rows.Items.Count == 5, "Cost detail grid is incomplete or editable.");
            resources.SelectedIndex = 1;
            var wall = rows.Items.Cast<object>().Single(item => (int)item.GetType().GetProperty("Type")!.GetValue(item)! == 25);
            Assert((string)wall.GetType().GetProperty("Unit")!.GetValue(wall)! == "每 2 格" && decimal.Parse((string)wall.GetType().GetProperty("Subtotal")!.GetValue(wall)!, CultureInfo.CurrentCulture) == 0.5m, "Stone detail rounded fractional wall subtotals.");
            var unknown = rows.Items.Cast<object>().Single(item => (int)item.GetType().GetProperty("Type")!.GetValue(item)! == 9999);
            Assert((string)unknown.GetType().GetProperty("Price")!.GetValue(unknown)! == "待定价", "Unknown cost appears as free.");
            resources.SelectedIndex = 4;
            var water = rows.Items.Cast<object>().Single(item => (int)item.GetType().GetProperty("Type")!.GetValue(item)! == 342);
            Assert((string)water.GetType().GetProperty("Price")!.GetValue(water)! == "60", "Waterpot gold cost did not follow the resource filter.");
            foreach (double width in new[] { 860d, 640d })
            {
                dialog.Width = width; dialog.Height = width == 640 ? 420 : 650; ReviewLayout(dialog);
                Assert(rows.ActualHeight > 100 && rows.Columns.Sum(column => column.ActualWidth) <= rows.ActualWidth + 1, "Compact cost detail columns overflow.");
                SaveVisual((Visual)dialog.Content, (int)width, (int)dialog.Height, Path.Combine(DisplayEvidence(), $"review-costs-{width}.png"));
            }
        }
        finally { dialog.Close(); }
        var editor = CopyEditor(window); var live = CopyDocument(window);
        live.InsertSteps(1, [new(342, [6060], false), new(9999, [3030], false)]); ShowReview(window, editor);
        ((TabControl)Field(editor, "InspectorTabs")!).SelectedIndex = 3;
        ((ComboBox)Field(editor, "StatisticsScope")!).SelectedIndex = 1;
        foreach (int cursor in new[] { 0, 1, 2, 0 })
        {
            Call(editor, "ReviewTo", cursor); ReviewLayout(window);
            var expected = new CastleStatistics(live).Range(0, cursor);
            var report = ((StackPanel)Field(editor, "StatisticsLines")!).Children.OfType<TextBlock>().Select(row => row.Text).ToArray();
            Assert(report.Contains($"金币  {expected.Materials[4]:N0}") && report.Any(line => line.StartsWith("待定价")) == (expected.UnknownTypes.Count > 0), "Incremental statistics retained stale costs or unknown types after progress changed.");
        }
        var guideType = typeof(MainWindow).Assembly.GetType("Nephren.Desktop.FeatureGuide")!;
        var articles = (Array)guideType.GetField("Articles", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        Assert(articles.Cast<object>().All(item => item.GetType().GetProperty("Scope") is null) && articles.Length >= 22, "Guide retains a generic defensive footer or omits comparison instructions.");
    }
}
