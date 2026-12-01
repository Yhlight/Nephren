using System.IO;
using System.Windows;
using System.Windows.Controls;
using Nephren.Core;

namespace Nephren.Desktop;

internal sealed partial class RecoveryWindow
{
    private void InitializeRecoveryMenus()
    {
        foreach (var list in new[] { records, histories, historyFiles, deleted })
            ContextActions.AttachListMenu(list, (menu, row) => BuildRecoveryMenu(list, menu, row));
    }

    private void BuildRecoveryMenu(ListBox list, ContextMenu menu, bool hasRow)
    {
        menu.Items.Clear();
        if (hasRow && ReferenceEquals(list, records))
        {
            ContextActions.FromButton(menu, restoreRecord, "restore");
            ContextActions.FromButton(menu, backupRecord, "backup");
            ContextActions.FromButton(menu, removeRecord, "remove");
            menu.Items.Add(new Separator());
            ContextActions.FromButton(menu, ignoreRecord, "ignore");
            ContextActions.FromButton(menu, unignoreRecord, "unignore");
            Item("打开记录所在目录", "open-directory", () => OpenFolder(SelectedRecords().Single().Directory), SelectedRecords().Length == 1 && Directory.Exists(SelectedRecords()[0].Directory));
            Item("复制记录信息", "copy-info", () => Clipboard.SetText(string.Join("\n", SelectedRecords().Select(entry => entry + "\n" + entry.Directory))));
        }
        else if (hasRow && ReferenceEquals(list, histories) && histories.SelectedItem is WorkspaceHistoryEntry history)
        {
            ContextActions.FromButton(menu, restoreHistory, "restore-history");
            string directory = Path.Combine(dataRoot, ".nephren-revisions", history.Key);
            Item("打开历史版本目录", "open-directory", () => OpenFolder(directory), Directory.Exists(directory));
            Item("复制历史信息", "copy-info", () => Clipboard.SetText(history.ToString()));
        }
        else if (hasRow && ReferenceEquals(list, historyFiles) && historyFiles.SelectedItem is ArchivedWorkspaceFile file)
        {
            ContextActions.FromButton(menu, restoreFile, "restore-file");
            Item("复制文件相对路径", "copy-path", () => Clipboard.SetText(file.Path));
            Item("复制历史存储路径", "copy-storage-path", () => Clipboard.SetText(file.ContentPath));
            Item("打开历史存储目录", "open-directory", () => OpenFolder(Path.GetDirectoryName(file.ContentPath)!), Directory.Exists(Path.GetDirectoryName(file.ContentPath)));
        }
        else if (hasRow && ReferenceEquals(list, deleted) && deleted.SelectedItem is ArchivedCustomLord archived)
        {
            ContextActions.FromButton(menu, restoreDeleted, "restore-deleted");
            string directory = Path.Combine(dataRoot, ".nephren-trash", archived.Key);
            Item("打开删除归档目录", "open-directory", () => OpenFolder(directory), Directory.Exists(directory));
            Item("复制领主名称", "copy-name", () => Clipboard.SetText(archived.Name));
        }
        if (menu.Items.Count > 0) menu.Items.Add(new Separator());
        Item("刷新", "refresh", RefreshRecords);
        if (ReferenceEquals(list, records))
        {
            Item("全选", "select-all", records.SelectAll, records.Items.Count > 0);
            Item("取消选择", "clear-selection", records.UnselectAll, records.SelectedItems.Count > 0);
        }
        void Item(string label, string command, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = label, Tag = command, IsEnabled = enabled };
            item.Click += (_, _) => Safe(action);
            menu.Items.Add(item);
        }
    }
}
