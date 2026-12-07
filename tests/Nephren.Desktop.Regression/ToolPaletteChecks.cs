using System.Collections;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Nephren.Core;
using Nephren.Desktop;

internal static partial class DesktopRegression
{
    private static BlueprintEditorPreferences PalettePreferences(CastleEditor editor) => (BlueprintEditorPreferences)Call(editor, "get_EditorPreferences")!;
    private static T PalettePart<T>(CastleEditor editor, string category, string part) =>
        (T)((IDictionary)Field(editor, "toolPalettes")!)[category]!.GetType().GetProperty(part)!.GetValue(((IDictionary)Field(editor, "toolPalettes")!)[category])!;
    private static void MovePalette(CastleEditor editor, string category, BlueprintToolDock dock, bool collapsed = false) =>
        Call(editor, "SetToolPalettePlacement", new BlueprintToolPalettePlacement(category, dock, .85, .8, 190, 260, collapsed));

    private static void RetiredArrangement(MainWindow window, LordWorkspaceSession session, string root)
    {
        var editor = CopyEditor(window); var doc = CopyDocument(window); ShowReview(window, editor);
        var stage = doc.AddStage("城堡", 0, 0); var bookmark = doc.AddBookmark("主堡", 0);
        string content = doc.ToJson(), companion = doc.ExportCompanion()!;
        var old = JsonSerializer.Deserialize<BlueprintEditorPreferences>("""
            {"Arrangement":true,"TimelineHeight":241,"Shortcuts":{"arrange":"Ctrl+Shift+T","split-stage":"Ctrl+Shift+K","snap":"Ctrl+Alt+B"}}
            """)!;
        old.Validate(); Call(editor, "SetEditorPreferences", old); ReviewLayout(window);
        string legacyPath = Path.Combine(root, "arrangement-settings.json");
        File.WriteAllText(legacyPath, """{"WorkOffline":true,"BlueprintEditor":{"Arrangement":true,"Shortcuts":{"arrange":"Ctrl+Shift+T","split-stage":"Ctrl+Shift+K"}}}""");
        var legacy = ConfiguredWindow(legacyPath);
        try
        {
            Assert(((ConfigurationState)Field(legacy, "configurationState")!).CanWrite, "Legacy arrangement settings triggered configuration protection.");
            Call(legacy, "SaveSettings", null, session.DataDirectory, Field(legacy, "artworkBindings"), null, true);
            string saved = new ConfigurationStore(legacyPath).Load().Values!["BlueprintEditor"]!.ToJsonString();
            Assert(!saved.Contains("Arrangement") && !saved.Contains("split-stage"), "Saving settings retained the removed feature.");
        }
        finally { legacy.Close(); }
        Assert(((ListBox)Field(editor, "Timeline")!).IsVisible && editor.FindName("ArrangementPane") is null, "Retired horizontal view survived migration.");
        Assert(PalettePreferences(editor).Shortcuts!.Count == 1 && PalettePreferences(editor).Shortcuts!["snap"] == "Ctrl+Alt+B", "Retired bindings invalidated or replaced other shortcuts.");
        Assert(!JsonSerializer.Serialize(PalettePreferences(editor)).Contains("Arrangement"), "Retired preference is still written.");
        var actions = ((IEnumerable)typeof(CastleEditor).Assembly.GetType("Nephren.Desktop.BlueprintActionCatalog")!.GetField("Actions", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!).Cast<object>().ToArray();
        Assert(actions.All(action => action.GetType().GetProperty("Id")!.GetValue(action)?.ToString() is not ("arrange" or "split-stage")), "Removed commands remain discoverable.");
        Assert(typeof(CastleDocument).GetMethod("SplitStage") is null && typeof(CastleDocument).GetMethod("MoveStageBlocks") is null, "Retired arrangement editing APIs remain.");
        Assert(doc.ToJson() == content && doc.ExportCompanion() == companion && doc.Stages.Single().Id == stage && doc.Bookmarks.Single().Id == bookmark, "Preference migration discarded stage or bookmark data.");
        try { new BlueprintEditorPreferences(Shortcuts: new() { ["not-an-action"] = "L" }).Validate(); throw new InvalidOperationException("Unknown action accepted."); } catch (InvalidDataException) { }
    }

    private static void ToolPaletteInteractions(MainWindow window, LordWorkspaceSession session, string root)
    {
        var editor = CopyEditor(window); var doc = CopyDocument(window); ShowReview(window, editor); ReviewLayout(window);
        var map = (CastleCanvas)Field(editor, "Map")!; var workspace = (Grid)Field(editor, "CanvasWorkspace")!;
        var home = (ListBox)Field(editor, "ToolList")!;
        string category = CastleCatalog.Find(54)!.Group;
        Call(editor, "ExecuteBlueprintAction", "tool.54"); int? active = map.Tool?.Id;
        string content = doc.ToJson(); bool dirty = doc.IsDirty, undo = doc.CanUndo;
        var start = new Point(workspace.ActualWidth / 2, 30);
        Call(editor, "BeginToolPaletteDrag", category, start);
        Call(editor, "PreviewToolPaletteDrag", new Point(4, 40));
        Assert(((Canvas)Field(editor, "ToolPaletteOverlay")!).Children.Count == 1 && (PalettePreferences(editor).ToolPalettes?.Length ?? 0) == 0, "Drag preview mutated stored layout or has no snap hint.");
        Call(editor, "HandleInteractionKey", Key.Escape, ModifierKeys.None, map);
        Assert(((Canvas)Field(editor, "ToolPaletteOverlay")!).Children.Count == 0 && (PalettePreferences(editor).ToolPalettes?.Length ?? 0) == 0, "Escape did not cancel palette dragging.");
        Call(editor, "BeginToolPaletteDrag", category, start); Call(editor, "PreviewToolPaletteDrag", new Point(4, 40)); Call(editor, "CompleteToolPaletteDrag", false); ReviewLayout(window);
        Assert(PalettePreferences(editor).ToolPalettes!.Single().Dock == BlueprintToolDock.Left, "Left-edge drop did not dock the category.");
        Assert(!home.Items.Cast<object>().Any(item => (CastleTool)item.GetType().GetProperty("Tool")!.GetValue(item)! is { } tool && tool.Group == category), "Docked tools remain duplicated in the original toolbox.");
        var list = PalettePart<ListBox>(editor, category, "List");
        Assert(list.SelectedItem is not null && map.Tool?.Id == active, "Moving a toolbar changed or lost the active tool.");
        list.RaiseEvent(MenuArgs(list));
        var positionMenu = list.ContextMenu.Items.OfType<MenuItem>().Single(item => item.Header.ToString()!.StartsWith("工具栏位置"));
        Assert(positionMenu.Items.Count == 4 && positionMenu.Items.OfType<MenuItem>().Single(item => item.IsChecked).Header.ToString() == "吸附画布左侧", "Tool row menu omitted the current category's layout controls.");
        list.SelectedIndex = list.Items.Count - 1;
        Assert(map.Tool?.Id == ((CastleTool)list.SelectedItem!.GetType().GetProperty("Tool")!.GetValue(list.SelectedItem)!).Id, "Docked tool selection did not activate its brush.");
        var query = (TextBox)Field(editor, "ToolSearch")!; query.Text = "no-matching-tool";
        Assert(list.Items.Count == 0 && map.Tool is not null && PalettePart<TextBlock>(editor, category, "Empty").IsVisible, "Filtering an external toolbar clears the brush or leaves stale rows.");
        query.Clear(); Call(editor, "SetEditorPreferences", PalettePreferences(editor) with { Favorites = [54], ToolPage = 1 });
        Assert(list.Items.Count == 1 && ((ComboBox)Field(editor, "ToolPage")!).SelectedIndex == 1, "Favorite filter did not reach the docked toolbar.");
        Call(editor, "SetEditorPreferences", PalettePreferences(editor) with { ToolPage = 0 });
        using var clipboard = new BlueprintClipboardScope { Text = CopyWall() };
        Call(editor, "BeginPaste"); var draft = Field(editor, "pasteDraft");
        MovePalette(editor, category, BlueprintToolDock.Floating); ReviewLayout(window);
        var movedDraft = Field(editor, "pasteDraft");
        // Resizing the canvas may move the cell under the real pointer and update Target.
        Assert(draft is not null && movedDraft is not null && Equals(Field(draft,"Fragment"),Field(movedDraft,"Fragment")) &&
            Equals(Field(draft,"InsertIndex"),Field(movedDraft,"InsertIndex")) && doc.ToJson() == content,
            "Toolbar layout change lost, applied or replaced the pending paste content.");
        var frame = PalettePart<Border>(editor, category, "Frame");
        Assert(frame.Parent == Field(editor, "FloatingToolPalettes"), "Floating panel is outside the canvas workspace.");
        var resize = PalettePart<Thumb>(editor, category, "Resize");
        var original = PalettePreferences(editor).ToolPalettes!.Single();
        resize.RaiseEvent(new DragStartedEventArgs(0, 0));
        var resizeStart = (Point)Field(editor, "paletteResizePointer")!;
        Call(editor, "UpdateToolPaletteResize", resizeStart + new Vector(30, 25));
        Assert(PalettePreferences(editor).ToolPalettes!.Single().Width > original.Width, "Floating toolbar could not be resized.");
        resize.RaiseEvent(new DragCompletedEventArgs(30, 25, true));
        Assert(PalettePreferences(editor).ToolPalettes!.Single() == original, "Canceled resize changed the saved layout.");
        Call(editor, "CancelPlacement");
        var homePoint = home.TranslatePoint(new Point(15, 15), workspace);
        Call(editor, "BeginToolPaletteDrag", category, start); Call(editor, "PreviewToolPaletteDrag", homePoint); Call(editor, "CompleteToolPaletteDrag", false); ReviewLayout(window);
        Assert((PalettePreferences(editor).ToolPalettes?.Length ?? 0) == 0 && ((IDictionary)Field(editor, "toolPalettes")!).Count == 0, "Dragging a category home left an orphan panel.");
        Assert(doc.ToJson() == content && doc.IsDirty == dirty && doc.CanUndo == undo, "Layout operations changed document history.");
    }

    private static void ToolPaletteLayout(MainWindow window, LordWorkspaceSession session, string root)
    {
        var editor = CopyEditor(window); ShowReview(window, editor);
        var workspace = (Grid)Field(editor, "CanvasWorkspace")!; var map = (CastleCanvas)Field(editor, "Map")!;
        string left = CastleCatalog.Find(54)!.Group, right = CastleCatalog.Find(25)!.Group, floating = "编辑";
        MovePalette(editor, left, BlueprintToolDock.Left); MovePalette(editor, right, BlueprintToolDock.Right);
        MovePalette(editor, floating, BlueprintToolDock.Floating);
        var stored = PalettePreferences(editor);
        var restored = JsonSerializer.Deserialize<BlueprintEditorPreferences>(JsonSerializer.Serialize(stored))!;
        restored.Validate(); Call(editor, "SetEditorPreferences", restored);
        Call(window, "SaveSettings", null, session.DataDirectory, Field(window, "artworkBindings"), null, true);
        // Two concurrently open hosts use independent copies of the same saved configuration.
        // This exercises restart restoration without intentionally triggering the store's concurrent-write guard.
        string restartPath = Path.Combine(root, "palette-restart-settings.json");
        File.Copy(Path.Combine(root, "settings.json"), restartPath);
        var restarted = ConfiguredWindow(restartPath);
        try { Assert(PalettePreferences((CastleEditor)Field(restarted, "CastlePane")!).ToolPalettes!.SequenceEqual(restored.ToolPalettes!), "Restart did not restore persisted tool positions."); }
        finally { restarted.Close(); }
        void Check(Window host)
        {
            ReviewLayout(host);
            var headings = ReviewVisuals(editor).OfType<Thumb>().Where(thumb => thumb.Tag is string).ToArray();
            Assert(headings.Length > 3, "Toolbox and external toolbar headings are missing.");
            foreach (var heading in headings)
            {
                var label = ReviewVisuals(heading).OfType<TextBlock>().Single(text => text.Text == heading.Tag.ToString());
                var expected = ((SolidColorBrush)editor.FindResource("Text")).Color;
                Assert(label.Foreground is SolidColorBrush color && color.Color == expected,
                    $"Toolbar title '{label.Text}' uses {label.Foreground} instead of the theme text color in {host.GetType().Name}.");
            }
            foreach (var category in new[] { left, right, floating })
            {
                var frame = PalettePart<Border>(editor, category, "Frame");
                Assert(frame.IsVisible && frame.ActualWidth > 35 && frame.ActualHeight >= 32, "Toolbar disappeared in a resized host.");
                var point = frame.TranslatePoint(new(0, 0), workspace);
                Assert(point.X >= -1 && point.Y >= -1 && point.X + frame.ActualWidth <= workspace.ActualWidth + 1 && point.Y + frame.ActualHeight <= workspace.ActualHeight - 32, "Toolbar extends outside the canvas workspace.");
                if (category == floating)
                {
                    var leftDock = (ScrollViewer)Field(editor, "LeftToolDock")!; var rightDock = (ScrollViewer)Field(editor, "RightToolDock")!;
                    Assert(point.X >= leftDock.ActualWidth - 1 && point.X + frame.ActualWidth <= workspace.ActualWidth - rightDock.ActualWidth + 1, "Floating toolbar covers the docked toolbars.");
                }
            }
            Assert(map.ActualWidth >= workspace.ActualWidth * .4, "Docked toolbars consume the central canvas.");
        }
        foreach (double scale in new[] { 1d, 1.25, 1.5, 2 })
        {
            VisualTreeHelper.SetRootDpi(window, new(scale, scale)); window.Width = 1100; window.Height = 720; Check(window);
        }
        VisualTreeHelper.SetRootDpi(window, new(1, 1));
        SaveVisual(editor, (int)editor.ActualWidth, (int)editor.ActualHeight, Path.Combine(DisplayEvidence(), "tool-palettes-main.png"));
        Call(window, "DetachCastle", false); var detached = (Window)Field(window, "blueprintWindow")!;
        detached.Width = 800; detached.Height = 520; detached.Show(); Check(detached);
        Assert(ReferenceEquals(editor, ((ContentControl)Field(detached, "EditorHost")!).Content) && restored.ToolPalettes!.SequenceEqual(PalettePreferences(editor).ToolPalettes!), "Detaching rebuilt the editor or changed stored palette positions.");
        Call(editor, "ToggleFocusMode"); ReviewLayout(detached);
        Assert(!((Canvas)Field(editor, "FloatingToolPalettes")!).IsVisible && !((ScrollViewer)Field(editor, "LeftToolDock")!).IsVisible, "Focus mode left toolbars covering the canvas.");
        Call(editor, "ToggleFocusMode"); Check(detached);
        MovePalette(editor, left, BlueprintToolDock.Left, true); ReviewLayout(detached);
        Assert(PalettePart<Border>(editor, left, "Frame").ActualHeight <= 40, "Collapsed toolbar still consumes its expanded height.");
        MovePalette(editor, left, BlueprintToolDock.Left); Check(detached);
        SaveVisual(editor, (int)editor.ActualWidth, (int)editor.ActualHeight, Path.Combine(DisplayEvidence(), "tool-palettes-detached.png"));
        detached.Close(); ReviewLayout(window);
        Call(editor, "ResetToolPaletteLayout");
        Assert(PalettePreferences(editor).ToolPalettes!.Length == 0 && ((IDictionary)Field(editor, "toolPalettes")!).Count == 0, "Reset did not restore the original toolbox.");
        foreach (var invalid in new[] {
            new BlueprintToolPalettePlacement("not-a-category", BlueprintToolDock.Left),
            new BlueprintToolPalettePlacement(left, (BlueprintToolDock)99),
            new BlueprintToolPalettePlacement(left, BlueprintToolDock.Floating, double.NaN),
            new BlueprintToolPalettePlacement(left, BlueprintToolDock.Floating, Width: 1) })
        {
            try { new BlueprintEditorPreferences(ToolPalettes: [invalid]).Validate(); throw new InvalidOperationException("Invalid toolbar settings accepted."); } catch (InvalidDataException) { }
        }
    }

    private static void ToolPaletteResizeTracking(MainWindow window, LordWorkspaceSession session, string root)
    {
        var editor = CopyEditor(window); var doc = CopyDocument(window); ShowReview(window, editor);
        window.Width = 1280; window.Height = 850;
        foreach (string pane in new[] { "toolsPane", "inspectorPane", "timelinePane" }) Call(Field(editor, pane)!, "SetExpanded", false);
        string content = doc.ToJson(); bool dirty = doc.IsDirty, undo = doc.CanUndo;
        var workspace = (Grid)Field(editor, "CanvasWorkspace")!;
        const string category = "编辑";
        void Check(Window host, double dpi)
        {
            VisualTreeHelper.SetRootDpi(host, new(dpi, dpi));
            // SetRootDpi simulates scale without a native WM_DPICHANGED layout pass.
            foreach (var element in ReviewVisuals(host).OfType<FrameworkElement>()) element.InvalidateMeasure();
            ReviewLayout(host);
            Call(editor, "SetToolPalettePlacement", new BlueprintToolPalettePlacement(category, BlueprintToolDock.Floating, .2, .2, 160, 120));
            ReviewLayout(host);
            var frame = PalettePart<Border>(editor, category, "Frame");
            var corner = PalettePart<Thumb>(editor, category, "Resize"); var bottom = PalettePart<Thumb>(editor, category, "HeightResize");
            Assert(corner.Cursor == Cursors.SizeNWSE && bottom.Cursor == Cursors.SizeNS && corner.ActualWidth <= 16, "Resize handles do not distinguish height from width-and-height.");
            var original = PalettePreferences(editor).ToolPalettes!.Single(); var origin = frame.TranslatePoint(new(), workspace);
            corner.RaiseEvent(new DragStartedEventArgs(0, 0));
            Point pointer = (Point)Field(editor, "paletteResizePointer")!;
            foreach (var delta in new[] { new Vector(10, 5), new Vector(25, 15), new Vector(25, 15), new Vector(15, 10), new Vector(0, 0) })
            {
                Call(editor, "UpdateToolPaletteResize", pointer + delta); ReviewLayout(host);
                var value = PalettePreferences(editor).ToolPalettes!.Single();
                Assert(Math.Abs(value.Width - (160 + delta.X)) < .01 && Math.Abs(value.Height - (120 + delta.Y)) < .01, "Resizing accumulates previous samples instead of following the total pointer displacement.");
                Assert((frame.TranslatePoint(new(), workspace) - origin).Length < 1.1, "Resizing moved the toolbar's top-left corner.");
            }
            Call(editor, "UpdateToolPaletteResize", pointer + new Vector(10000, 10000)); ReviewLayout(host);
            var position = frame.TranslatePoint(new(), workspace);
            Assert(position.X + frame.ActualWidth <= workspace.ActualWidth && position.Y + frame.ActualHeight <= workspace.ActualHeight - 33, "Resize escaped the canvas bounds.");
            Call(editor, "UpdateToolPaletteResize", pointer + new Vector(15, 10)); ReviewLayout(host);
            Assert(PalettePreferences(editor).ToolPalettes!.Single().Width == 175, "Reversing the pointer after reaching a boundary leaves a stuck or oversized toolbar: " + PalettePreferences(editor).ToolPalettes!.Single().Width.ToString("R") + " DPI=" + dpi);
            corner.RaiseEvent(new DragCompletedEventArgs(15, 10, true));
            Assert(PalettePreferences(editor).ToolPalettes!.Single() == original, "Canceled corner resize did not restore size and position.");
            bottom.RaiseEvent(new DragStartedEventArgs(0, 0)); pointer = (Point)Field(editor, "paletteResizePointer")!;
            Call(editor, "UpdateToolPaletteResize", pointer + new Vector(100, 20)); ReviewLayout(host);
            Assert(PalettePreferences(editor).ToolPalettes!.Single().Width == 160 && PalettePreferences(editor).ToolPalettes!.Single().Height == 140, "The bottom grip changed the toolbar width.");
            Assert((frame.TranslatePoint(new(), workspace) - origin).Length < 1.1, "Height-only resize moved the toolbar.");
            bottom.RaiseEvent(new DragCompletedEventArgs(100, 20, false));
            var saved = JsonSerializer.Deserialize<BlueprintEditorPreferences>(JsonSerializer.Serialize(PalettePreferences(editor)))!;
            saved.Validate(); Call(editor, "SetEditorPreferences", saved); ReviewLayout(host);
            Assert(PalettePreferences(editor).ToolPalettes!.Single().Height == 140 && saved.ToolPalettes!.SequenceEqual(PalettePreferences(editor).ToolPalettes!), "Restoring preferences changed the resized toolbar's stored position or size.");
            corner.RaiseEvent(new DragStartedEventArgs(0, 0)); pointer = (Point)Field(editor, "paletteResizePointer")!;
            var beforeCancel = PalettePreferences(editor).ToolPalettes!.Single();
            Call(editor, "UpdateToolPaletteResize", pointer + new Vector(10, 10));
            Call(editor, "HandleInteractionKey", Key.Escape, ModifierKeys.None, workspace);
            Assert(PalettePreferences(editor).ToolPalettes!.Single() == beforeCancel && Field(editor, "paletteResizeOriginal") is null, "Escape left an active or changed resize.");
            corner.RaiseEvent(new DragStartedEventArgs(0, 0));
            host.Width -= 50; ReviewLayout(host);
            Assert(Field(editor, "paletteResizeOriginal") is null && PalettePreferences(editor).ToolPalettes!.Single() == beforeCancel, "Host resize retained a stale toolbar resize gesture.");
            host.Width += 50; ReviewLayout(host);
        }
        foreach (double dpi in new[] { 1d, 1.25, 1.5, 2 }) Check(window, dpi);
        VisualTreeHelper.SetRootDpi(window, new(1, 1));
        Call(window, "DetachCastle", false); var detached = (Window)Field(window, "blueprintWindow")!;
        detached.Width = 1000; detached.Height = 700; detached.Show();
        foreach (double dpi in new[] { 1d, 1.25, 1.5, 2 }) Check(detached, dpi);
        VisualTreeHelper.SetRootDpi(detached, new(1, 1)); ReviewLayout(detached);
        SaveVisual(editor, (int)editor.ActualWidth, (int)editor.ActualHeight, Path.Combine(DisplayEvidence(), "toolbar-theme-resize-fixed.png"));
        MovePalette(editor, category, BlueprintToolDock.Left); ReviewLayout(detached);
        Assert(!PalettePart<Grid>(editor, category, "ResizeArea").IsVisible, "Docked toolbar exposes floating resize grips.");
        detached.Close();
        Assert(doc.ToJson() == content && doc.IsDirty == dirty && doc.CanUndo == undo, "Toolbar resizing changed blueprint contents or history.");
    }

    private static void ToolPaletteReturnAtSmallSizes(MainWindow window, LordWorkspaceSession session, string root)
    {
        var editor = CopyEditor(window); var doc = CopyDocument(window); ShowReview(window, editor);
        string source = doc.ToJson(); bool dirty = doc.IsDirty, undo = doc.CanUndo;
        const string category = "编辑";
        void Check(Window host)
        {
            foreach (double dpi in new[] { 1d, 1.25, 1.5, 2 })
            {
                VisualTreeHelper.SetRootDpi(host, new(dpi, dpi));
                foreach (double width in new[] { 120d, 140d, 149d, 150d, 190d })
                    foreach (bool collapsed in new[] { false, true })
                    {
                        Call(editor, "SetToolPalettePlacement", new BlueprintToolPalettePlacement(category, BlueprintToolDock.Floating, .5, .5, width, 180, collapsed));
                        ReviewLayout(host);
                        var frame = PalettePart<Border>(editor, category, "Frame");
                        var home = PalettePart<Button>(editor, category, "Home"); var collapse = PalettePart<Button>(editor, category, "Collapse");
                        Assert(home.IsVisible && home.IsEnabled && home.ActualWidth >= 22 && home.ActualHeight >= 22,
                            $"Return button is unavailable at {width} DIPs/{dpi} scale, collapsed={collapsed}, host={host.GetType().Name}.");
                        var homeBounds = new Rect(home.TranslatePoint(new(), frame), home.RenderSize);
                        var collapseBounds = new Rect(collapse.TranslatePoint(new(), frame), collapse.RenderSize);
                        var overlap = Rect.Intersect(homeBounds, collapseBounds);
                        Assert(new Rect(frame.RenderSize).Contains(homeBounds) && new Rect(frame.RenderSize).Contains(collapseBounds) &&
                            (overlap.IsEmpty || overlap.Width < .01 || overlap.Height < .01), "Narrow toolbar clips or overlaps its return and collapse buttons.");
                        home.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); ReviewLayout(host);
                        Assert((PalettePreferences(editor).ToolPalettes?.Length ?? 0) == 0 && ((IDictionary)Field(editor, "toolPalettes")!).Count == 0,
                            "Return button did not restore the tool category to the toolbox.");
                    }
            }
            VisualTreeHelper.SetRootDpi(host, new(1, 1));
        }
        Check(window); Call(window, "DetachCastle", false);
        var detached = (Window)Field(window, "blueprintWindow")!; detached.Width = 800; detached.Height = 520; detached.Show(); Check(detached);
        Call(editor, "SetToolPalettePlacement", new BlueprintToolPalettePlacement(category, BlueprintToolDock.Floating, .5, .5, 120, 180));
        ReviewLayout(detached);
        SaveVisual(editor, (int)editor.ActualWidth, (int)editor.ActualHeight, Path.Combine(DisplayEvidence(), "toolbar-small-return.png"));
        Call(editor, "ResetToolPaletteLayout"); detached.Close();
        Assert(doc.ToJson() == source && doc.IsDirty == dirty && doc.CanUndo == undo, "Returning a toolbar changed blueprint contents or history.");
    }
}
