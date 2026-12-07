using System.IO;
using System.Text.Json;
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
        if (loading || OperationWindow.IsBusy || workbench.Sessions.Any(project => project.IsBusy) || !WorkspaceMessageBox.CanInteractWith(owner ?? DialogOwner)) return;
        try
        {
            CheckpointBeforeOperation();
            var dialog = new RecoveryWindow(deployment.DataDirectory,WorkspaceCacheRoot,workspace,workbench.Sessions.Select(project => project.Workspace).ToArray());
            var recoveryOwner = owner ?? DialogOwner;
            if (recoveryOwner.IsVisible) dialog.Owner = recoveryOwner;
            if (dialog.ShowDialog() != true || dialog.Request is not { } request) return;
            await RestoreWorkspaceRequest(request);
        }
        catch (Exception error) { ShowError(error); }
    }

    // Restoring opens another work. It never asks to save/discard an unrelated open work.
    private async Task RestoreWorkspaceRequest(RecoveryRequest request)
    {
        if (workbench.Sessions.Any(project => project.IsBusy)) throw new InvalidOperationException("请等待作品保存完成后恢复。");
        CheckpointBeforeOperation();
        if (request.Kind == "file")
        {
            if (workspace is null || request.File is null) return;
            await RestoreHistoricalFile(request.File);
            return;
        }
        if (workspace is null && (!ConfirmDiscard(lord) || !ConfirmDiscard(castle))) return;
        CheckRecoveryTarget(request);
        var restored = OperationWindow.Run(DialogOwner,"恢复到工作副本",progress=>Task.Run(()=>request.Kind switch
        {
            "record" => LordWorkspaceSession.MigrateRecovery(request.Entry!,deployment.DataDirectory,request.Name,request.ContinueOriginal,WorkspaceCacheRoot,progress),
            "backup" => LordWorkspaceSession.RestoreBackup(request.BackupPath!,request.Backup!.Fingerprint,deployment.DataDirectory,request.Name,request.ContinueOriginal,WorkspaceCacheRoot,progress),
            "history" => LordWorkspaceSession.FromHistory(deployment.DataDirectory,request.History!,request.Name,WorkspaceCacheRoot),
            "deleted" => LordWorkspaceSession.FromArchived(deployment.DataDirectory,request.Deleted!,request.Name,WorkspaceCacheRoot),
            _ => throw new InvalidOperationException("恢复操作无效。")
        }));
        if (!CanReadRecoveredDraft(restored.PendingState))
        {
            if (WorkspaceMessageBox.Show(DialogOwner,"无法读取编辑草稿。\n是否将原文另存到恢复资料，并打开作品文件？","恢复编辑草稿",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No) != MessageBoxResult.Yes)
            { restored.Dispose(); return; }
            restored.PreservePendingInput();
        }
        var project = RegisterWorkspace(restored);
        ActivateProject(project);
        if(request.Kind == "record" && request.Entry is { } original)
            try
            {
                var ignored=LordWorkspaceSession.SetRecoveryReminders([original],WorkspaceCacheRoot,true);
                if(ignored.Failures.Count > 0) DiagnosticLog.Error("更新已恢复记录的提醒",new IOException(string.Join("；",ignored.Failures)));
            }
            catch(Exception error) when(error is IOException or InvalidDataException or UnauthorizedAccessException) { DiagnosticLog.Error("更新已恢复记录的提醒",error); }
        Status.Text = "已恢复 · "+restored.Name;
    }
    private void CheckRecoveryTarget(RecoveryRequest request)
    {
        string name = request.Name;
        string? original = null;
        bool custom = true;
        if (request.ContinueOriginal && request.Entry is { } entry)
        { name = entry.Name; original = entry.OriginalName; custom = entry.IsCustom; }
        else if (request.ContinueOriginal && request.Backup is { } backup)
        { name = backup.Name; original = backup.OriginalName; custom = backup.IsCustom; }
        var directories = new[] { deployment.Destination(name,custom) }.Concat(original is null ? [] : new[] { deployment.Destination(original,custom) });
        if (directories.Any(directory => workbench.Find(directory) is not null))
            throw new InvalidOperationException("此保存目标或原始目录已在另一个作品中打开，请切换到已有作品，或恢复为新作品。");
    }
    private static bool CanReadRecoveredDraft(string source)
    {
        if (source.Length == 0) return true;
        try
        {
            if (JsonSerializer.Deserialize<WorkspaceDraft>(source) is not { Editors: { } editors } draft) return false;
            if (draft.Page is { } page && !Enum.IsDefined(page)) return false;
            foreach (var (key,value) in editors)
            {
                if (value is null) return false;
                if (value.Length == 0) continue;
                if (key.StartsWith("lord:",StringComparison.Ordinal)) { if (!LordEditor.CanReadRecoveryDraft(value)) return false; }
                else if (key.StartsWith("castle:",StringComparison.Ordinal)) { if (!CastleEditor.CanReadRecoveryDraft(value)) return false; }
                else return false;
            }
            return true;
        }
        catch (Exception error) when (error is JsonException or InvalidDataException or ArgumentException) { return false; }
    }
    private Task RestoreHistoricalFile(ArchivedWorkspaceFile file)
    {
        if (workspace is null) return Task.CompletedTask;
        OperationWindow.Run(DialogOwner,"恢复历史文件",async progress=>
        {
            var files = await Task.Run(()=>WorkspaceCommitService.ReadArchivedFileSet(workspace.DataDirectory, file));
            await workspace.PutFileSetAsync(files,progress);
        });
        Status.Text = "已恢复历史文件 · "+file.Path;
        return Task.CompletedTask;
    }
}
