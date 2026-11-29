using System.IO;
using System.Text.Json;
using System.Windows;
using Nephren.Core;

namespace Nephren.Desktop;

public partial class MainWindow
{
    private async void RecoveryClick(object sender,RoutedEventArgs e) => await ShowRecoveryAsync();
    private async Task ShowRecoveryAsync()
    {
        if (loading || OperationWindow.IsBusy || WorkspaceMessageBox.IsShowing) return;
        try
        {
            CheckpointBeforeOperation();
            var dialog = new RecoveryWindow(deployment.DataDirectory,WorkspaceCacheRoot,workspace);
            if (DialogOwner.IsVisible) dialog.Owner = DialogOwner;
            if (dialog.ShowDialog() != true || dialog.Request is not { } request) return;
            if (request.Kind == "file")
            {
                if (workspace is null || request.File is null) return;
                await RestoreHistoricalFile(request.File);
                return;
            }
            if (!ConfirmWorkspaceLeave() || workspace is null && (!ConfirmDiscard(lord) || !ConfirmDiscard(castle))) return;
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
                if (WorkspaceMessageBox.Show(DialogOwner,"原始输入草稿无法由当前界面读取，文件与原文仍保留。\n是否将原文存入额外恢复资料，仅打开文件内容？","保留无法识别的草稿",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No) != MessageBoxResult.Yes)
                { restored.Dispose(); return; }
                restored.PreservePendingInput();
            }
            AdoptWorkspace(restored);
            if(request.Kind == "record" && request.Entry is { } original)
                try
                {
                    var ignored=LordWorkspaceSession.SetRecoveryReminders([original],WorkspaceCacheRoot,true);
                    if(ignored.Failures.Count > 0) DiagnosticLog.Error("更新已恢复记录的提醒",new IOException(string.Join("；",ignored.Failures)));
                }
                catch(Exception error) when(error is IOException or InvalidDataException or UnauthorizedAccessException) { DiagnosticLog.Error("更新已恢复记录的提醒",error); }
            Status.Text = request.ContinueOriginal ? "已在新工作副本中继续原保存目标；保存前会重新检查原作品。源记录保留。" : "已恢复为独立工作副本，保存全部后安装。源记录与备份保留。";
        }
        catch (Exception error) { ShowError(error); }
    }
    private static bool CanReadRecoveredDraft(string source)
    {
        if (source.Length == 0) return true;
        try
        {
            if (JsonSerializer.Deserialize<WorkspaceDraft>(source) is not { Editors: { } editors }) return false;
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
            byte[] bytes = await Task.Run(()=>WorkspaceCommitService.ReadArchivedFile(file));
            await workspace.PutFilesAsync(new Dictionary<string,byte[]> { [file.Path] = bytes },progress);
        });
        Status.Text = "历史文件已暂存，可撤销；其他原始输入保持。保存全部后生效。";
        return Task.CompletedTask;
    }
}
