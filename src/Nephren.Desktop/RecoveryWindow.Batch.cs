using System.IO;
using Nephren.Core;

namespace Nephren.Desktop;

internal sealed partial class RecoveryWindow
{
    private System.Windows.Controls.Button ignoreRecord=null!;
    private System.Windows.Controls.Button unignoreRecord=null!;
    private WorkspaceRecoveryEntry[] SelectedRecords() => records?.SelectedItems.Cast<WorkspaceRecoveryEntry>().ToArray() ?? [];
    private static bool CanSetReminder(WorkspaceRecoveryEntry entry) => !entry.Active && entry.Fingerprint.Length == 64;
    private void ShowBatchResult(string action,RecoveryBatchResult result)
    {
        status.Text=$"{action}：完成 {result.Succeeded} 份，跳过 {result.Skipped} 份，失败 {result.Failures.Count} 份。"+
            (result.Failures.Count > 0 ? "\n"+string.Join("\n",result.Failures.Take(3)) : "");
    }
    private void ApplySelectedReminders(bool ignore)
    {
        var selected=SelectedRecords();
        var result=OperationWindow.Run(this,"更新启动提醒",_=>Task.Run(()=>LordWorkspaceSession.SetRecoveryReminders(selected,cacheRoot,ignore)));
        RefreshRecords(); ShowBatchResult(ignore ? "已忽略启动提醒" : "已恢复启动提醒",result);
    }
    private void IgnoreAllAndClose()
    {
        var entries=records.Items.Cast<WorkspaceRecoveryEntry>().Where(entry=>CanSetReminder(entry) && !entry.Ignored).ToArray();
        var result=OperationWindow.Run(this,"忽略现有记录的启动提醒",_=>Task.Run(()=>LordWorkspaceSession.SetRecoveryReminders(entries,cacheRoot,true)));
        if(result.Failures.Count > 0) { RefreshRecords(); ShowBatchResult("忽略启动提醒",result); return; }
        Close();
    }
    private void RemoveSelectedRecords()
    {
        var selected=SelectedRecords();
        var result=OperationWindow.Run(this,"批量移除恢复记录",progress=>Task.Run(()=>LordWorkspaceSession.RemoveRecoveries(selected,cacheRoot,progress)));
        RefreshRecords(); ShowBatchResult("移除恢复记录",result);
    }
    private void BackupSelectedBatchTo(string path)
    {
        var selected=SelectedRecords();
        foreach (var session in openSessions.Where(session => selected.Any(entry => entry.Active && string.Equals(entry.Directory,session.CacheDirectory,StringComparison.OrdinalIgnoreCase))))
            session.RetryStaging();
        var result=OperationWindow.Run(this,"批量备份工作区",progress=>Task.Run(()=>LordWorkspaceSession.BackupRecoveries(selected,path,active,progress,openSessions)));
        ShowBatchResult("备份工作区",result);
        if(result.Outputs.Count > 0) status.Text+="\n保存目录："+Path.GetDirectoryName(result.Outputs[0]);
    }
}
