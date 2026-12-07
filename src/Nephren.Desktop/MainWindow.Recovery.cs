using System.IO;
using System.Windows;
using Nephren.Core;
using Nephren.Desktop.Workspaces;

namespace Nephren.Desktop;

public partial class MainWindow
{
    private async void RecoveryClick(object sender,RoutedEventArgs e) => await ShowRecoveryAsync();
    private async void SettingsRecovery(Window owner) => await ShowRecoveryFromAsync(owner);
    private Task ShowRecoveryAsync() => ShowRecoveryFromAsync(null);
    private async Task ShowRecoveryFromAsync(Window? owner)
    {
        if(loading || OperationWindow.IsBusy || workbench.Sessions.Any(project=>project.IsBusy) || !WorkspaceMessageBox.CanInteractWith(owner ?? DialogOwner)) return;
        try
        {
            CheckpointBeforeOperation();
            var dialog=new RecoveryWindow(deployment.DataDirectory,WorkspaceCacheRoot,workspace,workbench.Sessions.Select(project=>project.Workspace).ToArray());
            var recoveryOwner=owner ?? DialogOwner;if(recoveryOwner.IsVisible) dialog.Owner=recoveryOwner;
            if(dialog.ShowDialog()==true && dialog.Request is { } request) await RestoreWorkspaceRequest(request);
        }
        catch(Exception error) { ShowError(error); }
    }
    private async Task RestoreWorkspaceRequest(RecoveryRequest request)
    {
        if(workbench.Sessions.Any(project=>project.IsBusy)) throw new InvalidOperationException("请等待作品保存完成后恢复。");
        CheckpointBeforeOperation();
        if(request.Kind=="file") { if(request.File is { } file) await RestoreHistoricalFile(file);return; }
        if(workspace is null && (!ConfirmDiscard(lord) || !ConfirmDiscard(castle))) return;
        var result=OperationWindow.Run(DialogOwner,"恢复到工作副本",progress=>lifecycle.RecoverAsync(request,WorkbenchEnvironment,()=>Task.FromResult(
            WorkspaceMessageBox.Show(DialogOwner,"无法读取编辑草稿。\n是否将原文另存到恢复资料，并打开作品文件？","恢复编辑草稿",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes),progress));
        foreach(string warning in result.Warnings) DiagnosticLog.Error("更新已恢复记录的提醒",new IOException(warning));
        if(result.Project is not { } project) return;
        ActivateProject(project);Status.Text="已恢复 · "+project.Workspace.Name;
    }
    private static bool CanReadRecoveredDraft(string source) => WorkbenchLifecycle.CanReadDraft(source,LordEditor.CanReadRecoveryDraft,CastleEditor.CanReadRecoveryDraft);
    private Task RestoreHistoricalFile(ArchivedWorkspaceFile file)
    {
        if(workbench.Active is not { } project) return Task.CompletedTask;
        OperationWindow.Run(DialogOwner,"恢复历史文件",progress=>lifecycle.RestoreFileAsync(project,file,progress));
        Status.Text="已恢复历史文件 · "+file.Path;return Task.CompletedTask;
    }
}
