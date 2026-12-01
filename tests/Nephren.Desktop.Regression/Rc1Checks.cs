using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Input;
using System.Reflection;
using Nephren.Core;
using Nephren.Desktop;

internal static partial class DesktopRegression
{
    private static void SpacingVisualAudit(MainWindow window, LordWorkspaceSession session, string root)
    {
        var dialog = RecoveryCenter(session, root); Call(dialog, "RefreshRecords");
        var content = (FrameworkElement)dialog.Content;
        content.Measure(new Size(800, 720)); content.Arrange(new Rect(0, 0, 800, 720)); content.UpdateLayout();
        var details = (TextBox)Field(dialog, "details")!;
        var overview = (FrameworkElement)Field(window, "OverviewPane")!;
        overview.Measure(new Size(1000, 900)); overview.Arrange(new Rect(0, 0, 1000, 900)); overview.UpdateLayout();
        var heading = StorageChildren(overview).OfType<TextBlock>().Single(item => item.Text.StartsWith("行为与城堡", StringComparison.Ordinal));
        var button = StorageChildren(overview).OfType<Button>().Single(item => Equals(item.Tag, "new-behavior"));
        double gap = button.TranslatePoint(new Point(), overview).Y - heading.TranslatePoint(new Point(), overview).Y - heading.ActualHeight;
        Assert(heading.Text == "行为与城堡" && gap >= 7.5, "The shared heading style lost its gap above the action buttons.");
        var tabs = StorageChildren(dialog).OfType<TabControl>().Single();
        double workspaceHeight = tabs.ActualHeight;
        details.Text = string.Join("\n", Enumerable.Range(0, 80)); details.ScrollToEnd();
        Call(dialog, "ShowRecord"); content.UpdateLayout();
        Assert(details.GetFirstVisibleLineIndex() == 0, "Changing the recovery selection retained the old detail scroll position.");
        var close = StorageChildren(dialog).OfType<Button>().Single(item => Equals(item.Content, "关闭"));
        Assert(close.TranslatePoint(new Point(0, close.ActualHeight), content).Y <= 720, "Recovery footer is outside the compact layout.");
        string evidence = Path.GetFullPath(Path.Combine("artifacts", "rc1-layout", DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff")));
        Directory.CreateDirectory(evidence);
        var metrics = new { headingGap = gap, textAlignment = details.VerticalContentAlignment.ToString(), firstCharacter = details.GetRectFromCharacterIndex(0).ToString(), firstVisibleLine = details.GetFirstVisibleLineIndex(), tabsHeight = StorageChildren(dialog).OfType<TabControl>().Single().ActualHeight };
        File.WriteAllText(Path.Combine(evidence, "metrics.json"), JsonSerializer.Serialize(metrics));
        SaveVisual(content, 800, 720, Path.Combine(evidence, "recovery.png"));
        SaveVisual(overview, 1000, 900, Path.Combine(evidence, "overview.png"));
        foreach (int index in new[] { 1, 2 })
        {
            tabs.SelectedIndex = index; content.Measure(new Size(800, 720)); content.Arrange(new Rect(0, 0, 800, 720)); content.UpdateLayout();
            SaveVisual(content, 800, 720, Path.Combine(evidence, "recovery-tab-" + index + ".png"));
        }
        Assert(tabs.ActualHeight < workspaceHeight - 10, "Short recovery tabs still reserve the workspace tab's fixed height.");
        overview.Measure(new Size(600, 900)); overview.Arrange(new Rect(0, 0, 600, 900)); overview.UpdateLayout();
        Assert(button.TranslatePoint(new Point(), overview).Y - heading.TranslatePoint(new Point(0, heading.ActualHeight), overview).Y >= 7.5, "Narrow overview lost its heading spacing.");
        Console.WriteLine("INFO Layout audit " + evidence + " " + JsonSerializer.Serialize(metrics));
        dialog.Close();
    }

    private static void RecoveryContextMenus(MainWindow window, LordWorkspaceSession session, string root)
    {
        SeedRecoveryRecords(session, root, 3, true);
        SeedArchive(session, "Deleted for context menu");
        session.PutFile("lord/context-note.txt", "history"u8); new WorkspaceCommitService().Commit(session);
        HpInput(window).Text = "unrelated raw input";
        var dialog = RecoveryCenter(session, root); Call(dialog, "RefreshRecords");
        var records = (ListBox)Field(dialog, "records")!;
        var content = (FrameworkElement)dialog.Content; content.Measure(new Size(800, 720)); content.Arrange(new Rect(0, 0, 800, 720)); content.UpdateLayout();
        records.SelectAll();
        var row = (ListBoxItem)records.ItemContainerGenerator.ContainerFromIndex(0);
        RightClick(row); Assert(records.SelectedItems.Count == 4, "Right-click collapsed an existing group selection.");
        var menu = Menu(records, true);
        Assert(!Item(menu, "restore").IsEnabled && Item(menu, "backup").IsEnabled && Item(menu, "remove").IsEnabled, "Batch menu does not match the available recovery actions.");
        Item(menu, "clear-selection").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert(records.SelectedItems.Count == 0, "Context menu did not dispatch clear-selection.");
        RightClick(row); Assert(records.SelectedItems.Count == 1 && records.SelectedIndex == 0, "Right-click did not target the clicked unselected row.");
        var active = records.Items.Cast<WorkspaceRecoveryEntry>().Single(item => item.Active); records.SelectedItem = active;
        menu = Menu(records, true);
        Assert(!Item(menu, "remove").IsEnabled && !Item(menu, "restore").IsEnabled && Item(menu, "backup").IsEnabled, "Active record menu bypasses source-button restrictions.");
        OpenMenu(records, true);
        Assert(Item(records.ContextMenu!, "backup").IsEnabled, "Keyboard context-menu opening lost the selected record.");
        records.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 1, MouseButton.Right) { RoutedEvent = Mouse.PreviewMouseDownEvent, Source = records });
        OpenMenu(records, false);
        Assert(records.ContextMenu!.Items.OfType<MenuItem>().All(item => item.Tag is "refresh" or "select-all" or "clear-selection"), "Right-clicking blank space reused a previous row target.");
        records.SelectedItem = records.Items.Cast<WorkspaceRecoveryEntry>().Single(item => item.Format == 99);
        menu = Menu(records, true);
        Assert(!Item(menu, "restore").IsEnabled && !Item(menu, "backup").IsEnabled, "Future-format menu allows unsupported restoration.");
        menu = Menu(records, false);
        Assert(menu.Items.OfType<MenuItem>().All(item => item.Tag is "refresh" or "select-all" or "clear-selection"), "Blank-area menu contains an action for a stale selected row.");
        Item(menu, "select-all").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Assert(records.SelectedItems.Count == 4, "Context select-all failed.");
        var histories = (ListBox)Field(dialog, "histories")!; histories.SelectedIndex = 0;
        Assert(Item(Menu(histories, true), "restore-history").IsEnabled, "History restoration is absent from the menu.");
        var files = (ListBox)Field(dialog, "historyFiles")!; files.SelectedIndex = 0;
        Assert(Item(Menu(files, true), "restore-file").IsEnabled && Item(Menu(files, true), "copy-path").IsEnabled, "History-file menu is incomplete.");
        var deleted = (ListBox)Field(dialog, "deleted")!; deleted.SelectedIndex = 0;
        Assert(Item(Menu(deleted, true), "restore-deleted").IsEnabled && Item(Menu(deleted, true), "copy-name").IsEnabled, "Deleted-lord menu is incomplete.");
        dialog.Close();
        var noActive = (Window)Activator.CreateInstance(dialog.GetType(), Hidden, null, [session.DataDirectory, Path.Combine(root, "workspaces"), null], null)!;
        Call(noActive, "RefreshRecords"); ((ListBox)Field(noActive, "histories")!).SelectedIndex = 0;
        var unavailable = (ListBox)Field(noActive, "historyFiles")!; unavailable.SelectedIndex = 0;
        var unavailableMenu = new ContextMenu(); Call(noActive, "BuildRecoveryMenu", unavailable, unavailableMenu, true);
        Assert(!Item(unavailableMenu, "restore-file").IsEnabled, "Single-file restore is enabled without an active workspace."); noActive.Close();
        var storage = StorageDialog(session, root); Call(storage, "RefreshStorage");
        var storedHistory = (ListBox)Field(storage, "histories")!; storedHistory.SelectedIndex = 0; OpenMenu(storedHistory, true);
        Assert(Item(storedHistory.ContextMenu!, "delete-history").IsEnabled, "Storage history menu does not route selected-history deletion."); storage.Close();
        Assert(HpInput(window).Text == "unrelated raw input" && ReferenceEquals(Field(window, "workspace"), session), "Context browsing changed active editor input.");

        ContextMenu Menu(ListBox list, bool hasRow)
        {
            Assert(list.ContextMenu is not null, "The list has no attached context menu.");
            Call(dialog, "BuildRecoveryMenu", list, list.ContextMenu!, hasRow); return list.ContextMenu!;
        }
        static MenuItem Item(ContextMenu target, string command) => target.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, command));
        static void RightClick(ListBoxItem target) => target.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 1, MouseButton.Right) { RoutedEvent = Mouse.PreviewMouseDownEvent, Source = target });
        static void OpenMenu(ListBox target, bool keyboard)
        {
            var args = (ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs), Hidden, null, [target, true, keyboard ? -1d : 10d, keyboard ? -1d : 10d], null)!;
            target.RaiseEvent(args);
        }
    }
    private static void SaveVisual(Visual visual, int width, int height, string path)
    {
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(visual);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = File.Create(path); encoder.Save(output);
    }
}
