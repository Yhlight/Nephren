using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using Nephren.Core;
using Nephren.Desktop;

internal static partial class DesktopRegression
{
    private static IEnumerable<DependencyObject> StorageChildren(DependencyObject root)
    {
        yield return root;
        foreach (object child in LogicalTreeHelper.GetChildren(root))
            if (child is DependencyObject dependency)
                foreach (var descendant in StorageChildren(dependency)) yield return descendant;
    }
    private static Window StorageDialog(LordWorkspaceSession session, string root) => (Window)Activator.CreateInstance(
        typeof(MainWindow).Assembly.GetType("Nephren.Desktop.StorageWindow")!, Hidden, null,
        [session.DataDirectory, Path.Combine(root, "workspaces"), session], null)!;

    private static void StorageDrafts(MainWindow window, LordWorkspaceSession session, string root)
    {
        bool opened = false;
        Type settingsType = typeof(MainWindow).Assembly.GetType("Nephren.Desktop.SettingsWindow")!;
        var settings = (Window)Activator.CreateInstance(settingsType, Hidden, null,
            [null, session.DataDirectory, null, true, new Action<Window>(owner => opened = owner.GetType() == settingsType)], null)!;
        StorageChildren(settings).OfType<Button>().Single(button => Equals(button.Content, "存储空间…")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert(opened, "Settings did not dispatch the storage action with its owner.");
        settings.Close();
        byte[] orphan = new byte[4 * 1024 * 1024];
        Random.Shared.NextBytes(orphan);
        string block = Path.Combine(session.BlobDirectory, Convert.ToHexString(SHA256.HashData(orphan)));
        File.WriteAllBytes(block, orphan);
        HpInput(window).Text = "raw-invalid";
        var editor = Field(window, "LordPane")!;
        var primary = Field(editor, "titles")!.GetType().GetProperty("Primary")!.GetValue(Field(editor, "titles"))!;
        primary.GetType().GetProperty("Text")!.SetValue(primary, "Pending storage title");
        Call(window, "DetachCastle", false);
        var detached = (Window)Field(window, "blueprintWindow")!;
        var dialog = StorageDialog(session, root);
        Call(dialog, "RefreshStorage");
        string pending = session.PendingState;
        Assert(((TextBlock)Field(dialog, "summary")!).Text.Contains("预计可释放") && pending.Contains("raw-invalid"), "Storage statistics missed usage or draft checkpointing.");
        Call(dialog, "CleanStorage");
        Assert(!File.Exists(block) && HpInput(window).Text == "raw-invalid" && session.PendingState == pending, "Cache cleanup changed raw input or left an orphan.");
        Assert((string)primary.GetType().GetProperty("Text")!.GetValue(primary)! == "Pending storage title" && window.IsEnabled && detached.IsEnabled, "Storage maintenance lost title input or left a peer disabled.");
        dialog.Close(); detached.Close();
    }
    private static void StorageHistory(MainWindow window, LordWorkspaceSession session, string root)
    {
        session.PutFile("lord/deleted.txt", "historical bytes"u8);
        new WorkspaceCommitService().Commit(session);
        session.RemoveFile(session.Resolve("lord/deleted.txt"));
        new WorkspaceCommitService().Commit(session);
        HpInput(window).Text = "145";
        var dialog = StorageDialog(session, root);
        Call(dialog, "RefreshStorage");
        var list = (ListBox)Field(dialog, "histories")!;
        Assert(list.Items.Count == 2 && list.Items.Cast<WorkspaceHistoryEntry>().All(entry => entry.Shared), "Storage history list is incomplete.");
        var delete = (Button)Field(dialog, "delete")!;
        Assert(!delete.IsEnabled, "History deletion is enabled without a selection.");
        list.SelectedIndex = 0;
        Assert(delete.IsEnabled && list.SelectionMode == SelectionMode.Extended, "History selection does not enable explicit deletion.");
        list.SelectedIndex = -1;
        Assert(!delete.IsEnabled, "Clearing history selection retained a stale deletion target.");
        var archived = WorkspaceCommitService.ArchivedFiles(session.DataDirectory, session.Name).Single(file => file.Path == "lord/deleted.txt");
        session.PutFile(archived.Path, WorkspaceCommitService.ReadArchivedFile(archived));
        Assert(File.ReadAllText(session.Resolve(archived.Path)) == "historical bytes" && HpInput(window).Text == "145" && session.IsDirty, "Shared history restoration lost contents or unrelated input.");
        session.Undo();
        Assert(!File.Exists(session.Resolve(archived.Path)), "Restoring from shared history cannot be undone.");
        dialog.Close();
    }
}
