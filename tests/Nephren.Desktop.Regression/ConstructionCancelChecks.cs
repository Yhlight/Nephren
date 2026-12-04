using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Nephren.Core;
using Nephren.Desktop;

internal static partial class DesktopRegression
{
    private static void ConstructionRightCancel(MainWindow window, LordWorkspaceSession session, string root)
    {
        var editor = CopyEditor(window); var doc = CopyDocument(window); ShowReview(window, editor);
        var map = (CastleCanvas)Field(editor, "Map")!; string before = doc.ToJson();
        foreach (int id in new[] { 54, 25, 36, 6, -1 })
        {
            var tool = CastleCatalog.Find(id); if (tool is null) continue;
            var sections = (System.Collections.IDictionary)Field(editor, "toolSections")!;
            var itemType = typeof(CastleEditor).Assembly.GetType("Nephren.Desktop.CastleEditor+ToolItem")!;
            var item = Activator.CreateInstance(itemType, Hidden, null, [tool, sections[tool.Group], null, false], null)!;
            Call(editor, "UpdateSelectedTool", item);
            var down = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right) { RoutedEvent = UIElement.PreviewMouseRightButtonDownEvent };
            map.RaiseEvent(down);
            Assert(down.Handled && map.Tool?.Kind == CastleToolKind.Select && doc.ToJson() == before, "Right-click did not leave the drawing tool without changing committed buildings.");
        }
        using var clipboard = new BlueprintClipboardScope { Text = CopyWall() };
        CopyKey(editor, Key.V, ModifierKeys.Control); PasteTarget(editor, 20, 70);
        var paste = Field(editor, "pasteDraft");
        RightPreview();
        Assert(ReferenceEquals(Field(editor, "pasteDraft"), paste) && doc.ToJson() == before, "Right-click canceled or changed a paste preview.");
        var repeat = map.ContextMenu.Items.OfType<MenuItem>().Single(item => item.Header?.ToString() == "连续放置副本");
        repeat.IsChecked = true; repeat.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Call(editor, "CommitPasteDraft"); PasteTarget(editor, 30, 70); Call(editor, "CommitPasteDraft");
        Assert(doc.Steps.Count == 3 && doc.Markers.Count == 2 && Field(editor, "pasteDraft") is not null, "The right-click repeat option did not support consecutive placements.");
        CopyKey(editor, Key.Escape);
        Assert(Field(editor, "pasteDraft") is null && doc.Steps.Count == 3, "Escape did not end the repeat preview while retaining placed copies.");
        Call(editor, "SelectSteps", new[] { 1 }, 1, Array.Empty<int>()); Call(editor, "BeginTransform");
        var transform = Field(editor, "transformDraft"); RightPreview();
        Assert(ReferenceEquals(Field(editor, "transformDraft"), transform) && map.ContextMenu.Items.OfType<MenuItem>().Any(item => item.Header?.ToString() == "应用变换"), "Transform preview lost its scoped right-click actions.");
        CopyKey(editor, Key.Escape); Call(editor, "BeginOrderTarget");
        var order = Field(editor, "orderSelection"); RightPreview();
        Assert(ReferenceEquals(Field(editor, "orderSelection"), order) && map.ContextMenu.Items.OfType<MenuItem>().Any(item => item.Header?.ToString() == "确认调整顺序"), "Order preview lost its right-click actions.");
        Call(editor, "CancelOrderTarget");
        Assert(!(bool)Call(editor, "CancelCanvasAction")!, "Selection mode consumed a normal context-menu request.");
        Call(window, "DetachCastle", true); var detached = (Window)Field(window, "blueprintWindow")!;
        Call(editor, "BeginPaste"); paste = Field(editor, "pasteDraft"); RightPreview();
        Assert(ReferenceEquals(Field(editor, "pasteDraft"), paste) && map.ContextMenu.Items.OfType<MenuItem>().Any(item => item.Header?.ToString() == "连续放置副本"), "Detached canvas lost its paste context menu.");
        CopyKey(editor, Key.Escape); detached.Close();

        void RightPreview()
        {
            var down = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right) { RoutedEvent = UIElement.PreviewMouseRightButtonDownEvent };
            map.RaiseEvent(down); Assert(!down.Handled, "Preview right-click was consumed as drawing cancellation.");
            Call(editor, "BuildMapContextMenu", null, false);
            Assert(map.ContextMenu.Items.OfType<MenuItem>().Any(item => item.Header?.ToString() is "取消预览" or "取消调整顺序"), "Preview menu omitted its cancel action.");
        }
    }
}
