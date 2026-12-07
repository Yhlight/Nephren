using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Nephren.Desktop;

public partial class MainWindow
{
    private void LibraryRightDown(object sender, MouseButtonEventArgs e) => ContextActions.SelectRow((ListBox)sender, e);

    private void ExchangeClick(object sender, RoutedEventArgs e)
    {
        if (loading || sender is not Button button)
            return;
        var menu = new ContextMenu();
        ContextActions.Add(menu, "导入领主 ZIP…", ImportBundleClick);
        ContextActions.Add(menu, "导出所选领主 ZIP…", ExportBundleClick, SelectedEntry?.Local?.IsCustom == true);
        menu.Items.Add(new Separator());
        ContextActions.Add(menu, "制作头像 PNG…", StandaloneAvatarClick);
        ContextActions.OpenBelow(menu, button);
    }

    private void LibraryContextOpening(object sender, ContextMenuEventArgs e)
    {
        if (loading)
        {
            e.Handled = true;
            return;
        }
        var menu = LibraryList.ContextMenu;
        menu.Items.Clear();
        bool hasRow = ContextActions.HasRowContext(LibraryList, e);
        if (recoveryMode)
        {
            if (hasRow && SelectedEntry?.Archive is not null) ContextActions.Add(menu, "恢复到工作区", (_, _) => Run(RestoreSelectedLord));
            ContextActions.Add(menu, "返回领主库", (_, _) => Run(() => SetRecoveryMode(false)));
            return;
        }
        var entry = hasRow ? SelectedEntry : null;
        if (entry is null)
        {
            ContextActions.Add(menu, "新建领主…", NewLordClick);
            ContextActions.Add(menu, "导入领主 ZIP…", ImportBundleClick);
            ContextActions.Add(menu, "刷新领主库", RefreshClick);
            ContextActions.Add(menu, "行为预设与批量应用…", (_, _) => Run(ShowBehaviorPresets));
            return;
        }
        ContextActions.Add(menu, "打开领主", async (_, _) => await OpenLibraryLord(entry));
        ContextActions.Add(menu, "行为预设与批量应用…", (_, _) => Run(ShowBehaviorPresets));
        if (entry.Local?.IsCustom == true)
        {
            ContextActions.Add(menu, "克隆领主…", CloneCustomClick);
            ContextActions.Add(menu, "领主重命名…", RenameSelectedLordClick);
            ContextActions.Add(menu, "制作或编辑头像…", SelectedAvatarClick);
            ContextActions.Add(menu, "管理语音与媒体…", SelectedMediaClick);
            ContextActions.Add(menu, "导出所选领主 ZIP…", ExportBundleClick);
        }
        if (entry.Local is not null) ContextActions.Add(menu, "打开领主目录", OpenLordFolderClick);
        if (entry.Local?.IsCustom == true)
        {
            menu.Items.Add(new Separator());
            ContextActions.Add(menu, "删除领主…", DeleteLordClick);
        }
    }

    private void LibraryFileContextOpening(object sender, ContextMenuEventArgs e)
    {
        var menu = LibraryFiles.ContextMenu;
        menu.Items.Clear();
        var file = LibraryFiles.SelectedItem as LibraryFile;
        if (loading || file is null || !ContextActions.HasRowContext(LibraryFiles, e))
        {
            e.Handled = true;
            return;
        }
        if (file.Path is not null)
        {
            string savedPath = workspace?.Owns(file.Path) == true ? workspace.DisplayPath(file.Path) : file.Path;
            ContextActions.FileMenu(menu, async command => await RunAsync(() => ExecuteLibraryFileCommand(command, file)),
                !IsLordPath(file.Path), Directory.Exists(Path.GetDirectoryName(savedPath)));
            return;
        }
        ContextActions.Add(menu, "只读查看模板", LibraryFileOpenClick);
        if (file.Resource is Nephren.Desktop.Workspaces.GameResource resource && workbench.Active is { } target)
            ContextActions.Add(menu,"复制",async (_, _) => await RunPreviewAsync(() => CopyLibraryTemplate(resource,target)),!target.IsBusy);
    }

    private async void DeleteLordClick(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (SelectedEntry is not { Local: { IsCustom: true } } entry) return;
        await OpenLordFiles(entry);
        if (workspace is not { IsCustom: true } current || (current.Name != entry.Local!.Name && current.OriginalName != entry.Local.Name)) return;
        if (WorkspaceMessageBox.Show(DialogOwner, $"删除领主“{current.Name}”？\n配置、蓝图和媒体将整体归档，可从领主库的已删除恢复。", "删除领主",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        bool draftOnly = current.IsNew;
        if (!ConfirmWorkspaceLeave()) return;
        if (!draftOnly || current.OriginalName is not null)
            new Nephren.Core.LordDeployment(current.DataDirectory).ArchiveCustomLord(current.OriginalName ?? current.Name);
        ReleaseWorkspace();
        OverviewTab.IsChecked = true;
        RefreshLibrary();
        Status.Text = draftOnly ? "已关闭未保存的领主草稿" : "已归档领主，可从已删除恢复";
        Status.ToolTip = null;
    });

}
