using System.Collections;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Nephren.Core;
using Nephren.Desktop;

internal static partial class DesktopRegression
{
    private static void BlueprintLocalEditing(MainWindow window, LordWorkspaceSession session, string root)
    {
        var editor = CopyEditor(window); var doc = CopyDocument(window);
        doc.InsertSteps(1, [new(25, [6010, 6011, 6012, 6013], true)]);
        var toggle = (CheckBox)Field(editor, "LocalCells")!; toggle.IsChecked = true;
        Call(editor, "LocalCellsChanged", toggle, new RoutedEventArgs());
        Call(editor, "SelectOnMap", new CastleGesture(new(11, 60), [new(11, 60), new(12, 60)], ModifierKeys.None, CastleGestureKind.Marquee));
        var partial = (IDictionary)Field(editor, "partialCells")!;
        Assert(partial.Count == 1 && ((IReadOnlySet<int>)partial[1]!).SetEquals([6011, 6012]), "Local marquee selected whole group or missed cells.");
        string original = doc.ToJson();
        Call(editor, "BeginSpatial", CastleSelectionEdit.Move, 0, 5, null);
        Assert(((Button)Field(editor, "PlacementCommit")!).IsEnabled && doc.ToJson() == original, "Local preview edited source before confirmation.");
        string draft = (string)Call(editor, "CaptureDraft")!;
        Call(editor, "CancelPlacement"); Call(editor, "RestoreDraft", draft);
        Assert((string)Call(editor, "CaptureDraft")! == draft, "Local edit draft did not survive recovery.");
        Call(window, "DetachCastle", false); Call(editor, "CommitSpatialDraft");
        Assert(doc.Steps[1].Offsets.SequenceEqual(new[] { 6010, 6013 }) && doc.Steps[2].Offsets.SequenceEqual(new[] { 6511, 6512 }) && doc.Steps[2].Pause, "Detached local move moved outside cells or lost pause.");
        doc.Undo(); Assert(doc.ToJson() == original, "Local move was not one undo.");
        ((Window)Field(window, "blueprintWindow")!).Close();
        var map = (CastleCanvas)Field(editor, "Map")!;
        Call(map, "BeginPointerGesture", new Point(100, 100), ModifierKeys.Alt);
        var measure = (CastleGesture)Call(map, "FinishPointerGesture", new Point(170, 135))!;
        Assert(measure.Kind == CastleGestureKind.Measure, "Alt drag entered a mutating gesture.");
        Call(editor, "CanvasGesture", map, measure);
        Assert(doc.ToJson() == original, "Measurement modified blueprint."); Call(map, "CancelGesture");
    }
    private static void BlueprintStageInteraction(MainWindow window, LordWorkspaceSession session, string root)
    {
        var editor = CopyEditor(window); var doc = CopyDocument(window);
        doc.InsertSteps(1, [new(25, [6010, 6011, 6012], false), new(54, [3030], false), new(110, [4040], false)]);
        Guid stage = doc.AddStage("外围", 1, 2); doc.AddBookmark("塔台", 3);
        ((ComboBox)Field(editor, "StatisticsScope")!).SelectedIndex = 0;
        int statisticBuilds = (int)Field(editor, "statisticsBuildCount")!;
        Call(editor, "ReviewTo", 0); Call(editor, "ReviewTo", 1);
        Assert((int)Field(editor, "statisticsBuildCount")! == statisticBuilds, "Playback recalculated unchanged whole-blueprint statistics.");
        Call(editor, "SelectSteps", new[] { 3 }, 3, Array.Empty<int>());
        Call(editor, "ReviewTo", 1); object? retainedSteps = Field(editor, "steps"), retainedStats = Field(editor, "statistics");
        doc.RenameStage(stage, "外围阶段");
        Assert((int)Field(editor, "previewIndex")! == 1 && (int)Field(editor, "insertionAnchor")! == 3 &&
            ReferenceEquals(retainedSteps, Field(editor, "steps")) && ReferenceEquals(retainedStats, Field(editor, "statistics")), "Metadata-only edit reset review anchors or rebuilt content/statistics.");
        int preview = (int)Field(editor, "previewIndex")!, anchor = (int)Field(editor, "insertionAnchor")!;
        Call(editor, "SetStageFilter", stage);
        var timeline = (ListBox)Field(editor, "Timeline")!;
        Assert(timeline.Items.Count == 2 && ((HashSet<int>)Field(editor, "selection")!).SetEquals([3]), "Stage filter changed hidden selection or included wrong steps.");
        Assert((int)Field(editor, "previewIndex")! == preview && (int)Field(editor, "insertionAnchor")! == anchor, "Stage filter moved preview or insertion anchor.");
        Assert(((TextBlock)Field(editor, "SelectionLabel")!).Text.Contains("列表外"), "Hidden selection not disclosed.");
        Call(editor, "ReviewTo", 2);
        Assert((int)Field(editor, "insertionAnchor")! == anchor, "Stage review shifted editing anchor.");
        Assert(VirtualizingPanel.GetIsVirtualizingWhenGrouping(timeline), "Grouped timeline disabled virtualization.");
        ((ComboBox)Field(editor, "StatisticsScope")!).SelectedIndex = 3;
        Assert(((TextBlock)Field(editor, "StatisticsText")!).Text.Contains("2 个施工步骤"), "Phase statistics counted hidden/other phase content.");
        ((ComboBox)Field(editor, "StatisticsScope")!).SelectedIndex = 2;
        Assert(((TextBlock)Field(editor, "StatisticsText")!).Text.Contains("1 个施工步骤"), "Selection statistics ignored hidden selection.");
        Call(editor, "ClearStageFilter");
        Call(editor, "JumpBookmark", doc.Bookmarks[0]);
        Assert((int)Field(editor, "previewIndex")! == 3 && (int)Field(editor, "insertionAnchor")! == anchor, "Bookmark jump failed or moved insertion anchor.");
    }
    private static void BlueprintStageImages(MainWindow window, LordWorkspaceSession session, string root)
    {
        var editor = CopyEditor(window); var doc = CopyDocument(window); var map = (CastleCanvas)Field(editor, "Map")!;
        doc.InsertSteps(1, [new(25, [3030, 3031, 3032], false), new(110, [4040], false), new(54, [6060], false)]);
        doc.AddStage("围墙", 0, 1); doc.AddStage("塔台", 2, 3);
        RenderMap(map); map.CenterOn(new(20, 20));
        var center = Field(map, "center"); double zoom = map.Zoom; string source = doc.ToJson();
        int preview = (int)Field(editor, "previewIndex")!, anchor = (int)Field(editor, "insertionAnchor")!;
        var early = (BitmapSource)Call(map, "CreateStagePreviewImage", 1, 1024, "阶段")!;
        var late = (BitmapSource)Call(map, "CreateStagePreviewImage", 3, 1024, "阶段")!;
        Assert(early.IsFrozen && early.PixelWidth == 1024 && late.PixelHeight == 1024 && !PreviewPixels(early).SequenceEqual(PreviewPixels(late)), "Stage rendering included later work or changed resolution.");
        Assert(Equals(center, Field(map, "center")) && map.Zoom == zoom && doc.ToJson() == source && (int)Field(editor, "previewIndex")! == preview && (int)Field(editor, "insertionAnchor")! == anchor, "Stage export changed editor state.");
        SavePreview(early, Path.Combine(root, "stage-first.png")); SavePreview(late, Path.Combine(root, "stage-last.png"));
        void AwaitExport(string destination, Action<string, int, int> progress, Func<bool> cancel)
        {
            var task = (Task)Call(editor, "ExportStageImagesAsync", destination, 1024, progress, cancel)!;
            if (!task.IsCompleted)
            {
                var frame = new DispatcherFrame();
                _ = task.ContinueWith(_ => editor.Dispatcher.BeginInvoke(new Action(() => frame.Continue = false)));
                Dispatcher.PushFrame(frame);
            }
            task.GetAwaiter().GetResult();
        }
        string successful = Path.Combine(root, "stage-sequence");
        AwaitExport(successful, (_, _, _) => { }, () => false);
        Assert(Directory.EnumerateFiles(successful, "*.png").Count() == 2, "Batch export did not publish the complete sequence.");
        bool cancelled = false; string cancelledOutput = Path.Combine(root, "cancelled-stages");
        try { AwaitExport(cancelledOutput, (_, index, _) => { if (index == 1) cancelled = true; }, () => cancelled); }
        catch (OperationCanceledException) { }
        Assert(!Directory.Exists(cancelledOutput) && !Directory.EnumerateDirectories(root, ".nephren-stage-images-*").Any(), "Cancelled export left partial output or staging files.");
        string failedOutput = Path.Combine(root, "failed-stages");
        try { AwaitExport(failedOutput, (_, index, _) => { if (index == 1) throw new IOException("injected export failure"); }, () => false); }
        catch (IOException) { }
        Assert(!Directory.Exists(failedOutput) && !Directory.EnumerateDirectories(root, ".nephren-stage-images-*").Any(), "Failed export published an incomplete sequence.");
        var tabs = (TabControl)Field(editor, "InspectorTabs")!;
        foreach (int tab in new[] { 2, 3 })
        {
            tabs.SelectedIndex = tab; Rc3Layout(editor); SaveVisual(editor, 1000, 760, Path.Combine(DisplayEvidence(), $"preview9-inspector-{tab}.png"));
            editor.Measure(new Size(760, 460)); editor.Arrange(new Rect(0, 0, 760, 460)); editor.UpdateLayout();
            Assert(((CheckBox)Field(editor, "LocalCells")!).ActualWidth >= 44 && ((ComboBox)Field(editor, "SelectionScopeBox")!).ActualWidth >= 50 && tabs.ActualWidth > 0, "New controls squeezed out the scope selector in compact layout.");
        }
        SaveVisual(editor, 760, 460, Path.Combine(DisplayEvidence(), "preview9-compact.png"));
    }
}
