using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Nephren.Core;
using Nephren.Desktop;

internal static partial class DesktopRegression
{
    private static void CreationArraysAndGroups(MainWindow window, LordWorkspaceSession session, string root)
    {
        var editor = CopyEditor(window); var doc = CopyDocument(window); ShowReview(window, editor);
        doc.InsertSteps(1, [new(54, [2030], false)]); doc.InsertMarker(6, 2030);
        Guid group = doc.AddObjectGroup("东侧", new HashSet<int> { 1 }, new HashSet<int> { 0 });
        Call(editor, "SelectObjectGroup", group);
        Assert(((HashSet<int>)Field(editor, "selection")!).SetEquals([1]) && ((HashSet<int>)Field(editor, "selectedMarkers")!).SetEquals([0]), "Group selection omitted its marker.");
        string original = doc.ToJson(); bool checkedArray = false;
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            var dialog = Application.Current.Windows.Cast<Window>().Single(item => item.Title == "阵列复制");
            ((TextBox)Field(dialog, "ColumnsField")!).Text = "3"; ((TextBox)Field(dialog, "RowsField")!).Text = "2";
            ((TextBox)Field(dialog, "SpacingXField")!).Text = "0"; ((TextBox)Field(dialog, "SpacingYField")!).Text = "12";
            var apply = (Button)Field(dialog, "ApplyButton")!;
            Assert(!apply.IsEnabled && doc.ToJson() == original, "Overlapping array preview was enabled or mutated the source.");
            ((TextBox)Field(dialog, "SpacingXField")!).Text = "12";
            Assert(apply.IsEnabled, "Valid array preview could not be applied.");
            apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); checkedArray = true;
        }));
        Call(editor, "BeginArray");
        Assert(checkedArray && doc.Steps.Count == 7 && doc.Markers.Count == 6 && doc.ObjectGroups.Count == 6, "Array failed to create all copies and independent groups.");
        Assert(Field((CastleCanvas)Field(editor, "Map")!, "stagedPlacement") is null, "Array left a stale preview.");
        Call(window, "Undo"); doc = CopyDocument(window);
        Assert(doc.ToJson() == original && doc.ObjectGroups.Count == 1, "Workspace undo did not revert the complete array.");
        Call(window, "RedoWorkspace"); doc = CopyDocument(window);
        Assert(doc.ObjectGroups.Count == 6, "Workspace redo lost copied groups.");
        Assert((bool)Call(window, "SaveWorkspace")!, "Saving groups and arrays failed.");
        var saved = CastleDocument.Load(Path.Combine(session.TargetDirectory, "城堡蓝图.aivjson"));
        Assert(saved.ObjectGroups.Count == 6, "Save All omitted group metadata.");
        using var clipboard = new BlueprintClipboardScope(); Call(editor, "SelectSteps", new[] { 1 }, 1, Array.Empty<int>());
        CopyKey(editor, Key.C, ModifierKeys.Control); Call(editor, "SetEditorPreferences", new BlueprintEditorPreferences(RepeatPaste: true));
        Call(editor, "BeginPaste"); PasteTarget(editor, 70, 65); Call(editor, "CommitPasteDraft");
        Assert(Field(editor, "pasteDraft") is not null && CopyDocument(window).Steps.Count == 8, "Continuous paste did not prepare the next copy.");
        CopyKey(editor, Key.Escape); Assert(Field(editor, "pasteDraft") is null, "Escape did not end continuous placement.");
        Call(window, "Undo"); Assert(CopyDocument(window).Steps.Count == 7, "Continuous placement was not one undo per copy.");
    }
    private static void CreationGuidesAndSymmetry(MainWindow window, LordWorkspaceSession session, string root)
    {
        var editor = CopyEditor(window); var doc = CopyDocument(window); ShowReview(window, editor);
        doc.InsertSteps(1, [new(54, [2030], false)]);
        var guide = doc.AddGuide(CastleGuideAxis.Vertical, 50, true); doc.AddGuide(CastleGuideAxis.Horizontal, 15);
        Call(editor, "SetEditorPreferences", new BlueprintEditorPreferences(SnapEnabled: true));
        var map = (CastleCanvas)Field(editor, "Map")!; Call(editor, "SelectSteps", new[] { 1 }, 1, Array.Empty<int>());
        var gesture = new CastleGesture(new(30, 20), [new(30, 20), new(45, 20)], ModifierKeys.None);
        var snapped = (CastleGesture)Call(editor, "SnapCreationGesture", gesture, CastleCatalog.Find(0), true)!;
        Assert(snapped.End.X != gesture.End.X, "Nearby guide did not snap a moved building edge.");
        var bypass = new CastleGesture(gesture.Start, gesture.Cells, ModifierKeys.Control);
        Assert(ReferenceEquals(Call(editor, "SnapCreationGesture", bypass, CastleCatalog.Find(0), true), bypass), "Ctrl did not bypass snapping.");
        string before = doc.ToJson(); Call(editor, "MirrorAboutGuide", doc.Guides.Single(line => line.Id == guide));
        Assert(doc.ToJson() == before && ((Button)Field(editor, "PlacementCommit")!).IsEnabled, "Mirror changed the source before confirmation or was invalid.");
        Call(editor, "CommitTransformDraft");
        var box = CastleCatalog.Footprint(54, CastleCell.FromOffset(doc.Steps[1].Offsets[0])).Where(tile => !tile.Reserved).Select(tile => tile.Cell).ToArray();
        var oldBox = CastleCatalog.Footprint(54, new(30, 20)).Where(tile => !tile.Reserved).Select(tile => tile.Cell).ToArray();
        Assert(box.Min(cell => cell.X) == 100 - oldBox.Max(cell => cell.X) - 1, "Mirror did not use the saved symmetry axis.");
        Call(window, "Undo"); Assert(CopyDocument(window).ToJson() == before && CopyDocument(window).Guides.Count == 2, "Mirror undo lost the guide or source position.");
        var geometry = Field(map, "symmetryGuides"); for (int index = 0; index < 10; index++) { PasteTarget(editor, 20 + index, 70); RenderMap(map); }
        Assert(ReferenceEquals(geometry, Field(map, "symmetryGuides")), "Hover rebuilt world-space guide geometry.");
        SaveVisual(editor, (int)editor.ActualWidth, (int)editor.ActualHeight, Path.Combine(DisplayEvidence(), "creation-guides.png"));
    }
    private static void CreationCommands(MainWindow window, LordWorkspaceSession session, string root)
    {
        var editor = CopyEditor(window); var doc = CopyDocument(window); ShowReview(window, editor); var map = (CastleCanvas)Field(editor, "Map")!;
        doc.InsertSteps(1, [new(54, [2030], false)]); Call(editor, "SelectSteps", new[] { 1 }, 1, Array.Empty<int>());
        var preferences = new BlueprintEditorPreferences(Shortcuts: new() { ["snap"] = "Ctrl+Alt+B", ["focus"] = "L" });
        Call(editor, "SetEditorPreferences", preferences);
        try { new BlueprintEditorPreferences(Shortcuts: new() { ["focus"] = "P" }).Validate(); throw new InvalidOperationException("Conflicting shortcuts accepted."); } catch (InvalidDataException) { }
        try { new BlueprintEditorPreferences(Shortcuts: new() { ["focus"] = "W" }).Validate(); throw new InvalidOperationException("Navigation shortcut reassigned."); } catch (InvalidDataException) { }
        map.Focus(); Assert((bool)Call(editor, "HandleInteractionKey", Key.B, ModifierKeys.Control | ModifierKeys.Alt, map)! && ((CheckBox)Field(editor, "SnapEnabled")!).IsChecked == true, "Custom chord did not dispatch.");
        Assert((bool)Call(editor, "HandleInteractionKey", Key.S, ModifierKeys.Control | ModifierKeys.Alt, map)! && ((CheckBox)Field(editor, "SnapEnabled")!).IsChecked == true, "Old shortcut fell through after remapping.");
        var input = (TextBox)Field(editor, "PauseDelay")!; input.Focus();
        Assert(!(bool)Call(editor, "HandleBlueprintCommandKey", Key.B, ModifierKeys.Control | ModifierKeys.Alt, input)!, "Custom shortcut intercepted a text input.");
        map.Focus(); bool inspected = false;
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            var dialog = Application.Current.Windows.Cast<Window>().Single(item => item.Title == "蓝图命令");
            var results = (ListBox)Field(dialog, "Results")!; ((TextBox)Field(dialog, "Search")!).Text = "复制";
            Assert(!results.Items.Cast<object>().Any(item => item.ToString()!.Contains("所选")), "Empty-canvas command search exposed retained selection actions.");
            ((TextBox)Field(dialog, "Search")!).Text = "吸附";
            Assert(results.Items.Cast<object>().Any(item => item.ToString()!.Contains("Ctrl+Alt+B")), "Command search displayed a stale shortcut.");
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                var settings = Application.Current.Windows.Cast<Window>().Single(item => item.Title == "蓝图快捷键设置");
                Assert(ReferenceEquals(settings.Owner, dialog), "Nested shortcut settings did not belong to its command palette.");
                var action = (ComboBox)Field(settings, "action")!;
                action.SelectedItem = action.Items.Cast<object>().Single(item => item.GetType().GetProperty("Id")!.GetValue(item)?.ToString() == "snap");
                ((TextBox)Field(settings, "keys")!).Text = "Ctrl+Alt+T";
                StorageChildren(settings).OfType<Button>().Single(button => button.Content?.ToString() == "绑定此键").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                StorageChildren(settings).OfType<Button>().Single(button => button.Content?.ToString() == "保存").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }));
            StorageChildren(dialog).OfType<Button>().Single(button => button.Content?.ToString() == "快捷键设置…").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(results.Items.Cast<object>().Any(item => item.ToString()!.Contains("Ctrl+Alt+T")), "Palette did not refresh effective keys after editing settings.");
            inspected = true; dialog.Close();
        })); Call(editor, "ShowCommandPalette", false); Assert(inspected, "Command search did not open.");
        var effective = typeof(CastleCanvas).Assembly.GetType("Nephren.Desktop.ShortcutReference")!.GetMethod("EffectiveQuery", BindingFlags.Static | BindingFlags.NonPublic)!;
        var currentBindings = ((BlueprintEditorPreferences)Call(editor, "get_EditorPreferences")!).Shortcuts;
        var entries = ((IEnumerable)effective.Invoke(null, ["blueprint", "吸附", currentBindings])!).Cast<object>().ToArray();
        Assert(entries.Any(item => item.GetType().GetProperty("Keys")!.GetValue(item)?.ToString() == "Ctrl+Alt+T"), "Shortcut reference ignored effective bindings.");
        Call(window, "DetachCastle", true); var detached = (Window)Field(window, "blueprintWindow")!; ReviewLayout(detached); map.Focus();
        Assert((bool)Call(editor, "HandleInteractionKey", Key.T, ModifierKeys.Control | ModifierKeys.Alt, map)! && ((CheckBox)Field(editor, "SnapEnabled")!).IsChecked == false, "Detached editor did not reuse custom bindings."); detached.Close();
        var roundTrip = JsonSerializer.Deserialize<BlueprintEditorPreferences>(JsonSerializer.Serialize(Call(editor, "get_EditorPreferences")))!;
        Assert(roundTrip.Shortcuts!["focus"] == "L", "Preference round-trip lost bindings.");
    }


}
