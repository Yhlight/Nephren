using System.Text.Json.Nodes;

namespace Nephren.Core;

public sealed record RecoveryBatchResult(int Succeeded,int Skipped,IReadOnlyList<string> Failures,IReadOnlyList<string> Outputs);

public sealed partial class LordWorkspaceSession
{
    private static ConfigurationStore ReminderStore(string cacheRoot) => new(System.IO.Path.GetFullPath(cacheRoot).TrimEnd(System.IO.Path.DirectorySeparatorChar)+".reminders.json",validate:values=>
    {
        if(values["Ignored"] is null) return;
        if(values["Ignored"] is not JsonObject entries || entries.Count > 10000 || entries.Any(pair=>!Guid.TryParseExact(pair.Key,"N",out _) ||
            pair.Value is not JsonValue value || !value.TryGetValue<string>(out var hash) || !WorkspaceStorageService.IsHash(hash) || hash != hash.ToUpperInvariant()))
            throw new InvalidDataException("恢复提醒设置无效，已保留原件。");
    });
    private static JsonObject IgnoredRecoveries(string cacheRoot)
    {
        var state=ReminderStore(cacheRoot).Load();
        return state.CanWrite && state.Values?["Ignored"] is JsonObject ignored ? ignored : new();
    }
    private static bool IgnoredRecovery(JsonObject ignored,string directory,string fingerprint) =>
        ignored[System.IO.Path.GetFileName(directory)]?.GetValue<string>() == fingerprint;
    public static IReadOnlyList<WorkspaceRecovery> PendingRecoveryReminders(string cacheRoot)
    {
        var ignored=IgnoredRecoveries(cacheRoot);
        var result=new List<WorkspaceRecovery>();
        foreach(var entry in Recoverable(cacheRoot))
            try { if(!IgnoredRecovery(ignored,entry.Directory,WorkspaceStorageService.HashFile(System.IO.Path.Combine(entry.Directory,"workspace.json")))) result.Add(entry); }
            catch(Exception error) when(RecoveryError(error)) { }
        return result;
    }
    private static string RecoveryDirectory(WorkspaceRecoveryEntry entry,string cacheRoot)
    {
        string parent=System.IO.Path.GetFullPath(cacheRoot).TrimEnd(System.IO.Path.DirectorySeparatorChar), directory=System.IO.Path.GetFullPath(entry.Directory);
        if(!string.Equals(System.IO.Path.GetDirectoryName(directory),parent,StringComparison.OrdinalIgnoreCase) || !Guid.TryParseExact(System.IO.Path.GetFileName(directory),"N",out _))
            throw new InvalidDataException("恢复记录不在指定工作区目录。");
        WorkspaceStorageService.CheckNoLinks(directory); return directory;
    }
    public static RecoveryBatchResult SetRecoveryReminders(IReadOnlyList<WorkspaceRecoveryEntry> entries,string cacheRoot,bool ignore)
    {
        var selected=entries.DistinctBy(entry=>System.IO.Path.GetFullPath(entry.Directory),StringComparer.OrdinalIgnoreCase).ToArray();
        var store=ReminderStore(cacheRoot); var state=store.Load();
        if(!state.CanWrite) throw new IOException(state.Message);
        var ignored=state.Values?["Ignored"]?.DeepClone().AsObject() ?? new JsonObject();
        var errors=new List<string>(); var processed=new List<string>(); int skipped=0;
        foreach(var entry in selected)
        {
            if(entry.Active || !WorkspaceStorageService.IsHash(entry.Fingerprint)) { skipped++; continue; }
            try
            {
                string directory=RecoveryDirectory(entry,cacheRoot);
                using var handle=new FileStream(System.IO.Path.Combine(directory,"session.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.Delete);
                if(WorkspaceStorageService.HashFile(System.IO.Path.Combine(directory,"workspace.json")) != entry.Fingerprint) throw new IOException("记录已变化，请刷新后重试。");
                string key=System.IO.Path.GetFileName(directory);
                if(ignore) ignored[key]=entry.Fingerprint; else ignored.Remove(key);
                processed.Add(directory);
            }
            catch(Exception error) when(RecoveryError(error)) { errors.Add(entry.Name+"："+error.Message); }
        }
        if(processed.Count > 0) store.Save(state,new JsonObject { ["Ignored"]=ignored });
        return new(processed.Count,skipped,errors,processed);
    }
    public static RecoveryBatchResult RemoveRecoveries(IReadOnlyList<WorkspaceRecoveryEntry> entries,string cacheRoot,IProgress<WorkspaceOperationProgress>? progress=null)
    {
        int succeeded=0,skipped=0,index=0; var errors=new List<string>();
        foreach(var entry in entries.DistinctBy(item=>item.Directory,StringComparer.OrdinalIgnoreCase))
        {
            if(entry.Active || !entry.CanRemove) { skipped++; continue; }
            try { RemoveRecovery(entry,cacheRoot); succeeded++; }
            catch(Exception error) when(RecoveryError(error)) { errors.Add(entry.Name+"："+error.Message); }
            progress?.Report(new("移除恢复记录",++index,entries.Count));
        }
        return new(succeeded,skipped,errors,[]);
    }
    public static RecoveryBatchResult BackupRecoveries(IReadOnlyList<WorkspaceRecoveryEntry> entries,string outputDirectory,LordWorkspaceSession? active=null,IProgress<WorkspaceOperationProgress>? progress=null,
        IReadOnlyList<LordWorkspaceSession>? openSessions=null)
    {
        var opened=OpenCaches(active,openSessions);
        string parent=System.IO.Path.GetFullPath(outputDirectory);
        WorkspaceStorageService.CheckNoLinks(parent);
        foreach(var entry in entries)
            if(string.Equals(parent,System.IO.Path.GetFullPath(entry.Directory),StringComparison.OrdinalIgnoreCase) || IsInside(parent,entry.Directory))
                throw new InvalidDataException("请在工作副本目录之外保存批量备份。");
        string batch=System.IO.Path.Combine(parent,"Nephren-workspaces-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(batch);
        int skipped=0,index=0; var errors=new List<string>(); var outputs=new List<string>();
        foreach(var entry in entries.DistinctBy(item=>item.Directory,StringComparer.OrdinalIgnoreCase))
        {
            if(!entry.CanBackup) { skipped++; continue; }
            try
            {
                string path=System.IO.Path.Combine(batch,System.IO.Path.GetFileName(entry.Directory)+".nephren-backup");
                if(File.Exists(path)) throw new IOException("备份文件已存在，停止覆盖。");
                if(entry.Active)
                {
                    if(!opened.TryGetValue(System.IO.Path.GetFullPath(entry.Directory),out var owner)) throw new IOException("活动工作区已变化。");
                    owner.ExportBackup(path,progress);
                }
                else ExportRecoveryBackup(entry,path,progress);
                outputs.Add(path);
            }
            catch(Exception error) when(RecoveryError(error)) { errors.Add(entry.Name+"："+error.Message); }
            progress?.Report(new("批量备份工作区",++index,entries.Count));
        }
        return new(outputs.Count,skipped,errors,outputs);
    }
}
