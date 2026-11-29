using System.Text.Json.Nodes;
using Nephren.Core;

internal static class Preview13Checks
{
    private static void Assert(bool value,string message) { if(!value) throw new InvalidOperationException(message); }
    private static LordWorkspaceSession New(string root,string name="Same draft") => LordWorkspaceSession.Create(Path.Combine(root,"data"),name,
        LordDocument.Load(Path.Combine(AppContext.BaseDirectory,"Samples/IndustryDemo.lordjson")),CastleDocument.New(),cacheRoot:Path.Combine(root,"cache"));
    private static void Seed(string root,int count)
    { for(int index=0;index<count;index++) { using var session=New(root); session.SetPendingState("raw draft "+index); } }
    private static string RecordPath(WorkspaceRecoveryEntry entry) => Path.Combine(entry.Directory,"workspace.json");
    private static string Future(string root)
    {
        string directory;
        using(var session=New(root,"Future")) directory=session.CacheDirectory;
        string path=Path.Combine(directory,"workspace.json"); var record=JsonNode.Parse(File.ReadAllText(path))!.AsObject(); record["Version"]=99; File.WriteAllText(path,record.ToJsonString()); return directory;
    }
    internal static void Reminders(string root)
    {
        Seed(root,2); string cache=Path.Combine(root,"cache");
        var records=LordWorkspaceSession.InspectRecoveries(cache); var originals=records.ToDictionary(entry=>entry.Directory,entry=>File.ReadAllBytes(RecordPath(entry)));
        var ignored=LordWorkspaceSession.SetRecoveryReminders(records,cache,true);
        Assert(ignored.Succeeded == 2 && ignored.Failures.Count == 0 && LordWorkspaceSession.PendingRecoveryReminders(cache).Count == 0,"Ignored records still produced startup reminders.");
        Assert(LordWorkspaceSession.Recoverable(cache).Count == 2 && LordWorkspaceSession.InspectRecoveries(cache).All(entry=>entry.Ignored),"Ignoring removed records from manual recovery.");
        Assert(records.All(entry=>File.ReadAllBytes(RecordPath(entry)).SequenceEqual(originals[entry.Directory])),"Ignoring changed draft bytes or undo metadata.");
        using(var changed=LordWorkspaceSession.Recover(records[0].Directory)) changed.PutFile("lord/changed.txt","new content"u8);
        Assert(LordWorkspaceSession.PendingRecoveryReminders(cache).Single().Directory == records[0].Directory,"A changed record remained permanently suppressed.");
        var stale=LordWorkspaceSession.SetRecoveryReminders([records[0]],cache,true); Assert(stale.Failures.Count == 1,"A stale preview suppressed new work.");
        var refreshed=LordWorkspaceSession.InspectRecoveries(cache); var restored=LordWorkspaceSession.SetRecoveryReminders(refreshed,cache,false);
        Assert(restored.Succeeded == 2 && LordWorkspaceSession.PendingRecoveryReminders(cache).Count == 2,"Restoring reminders did not survive re-reading settings.");
        string reminderFile=cache+".reminders.json"; File.WriteAllText(reminderFile,"{\"Kind\":\"NephrenConfiguration\",\"Version\":99}");
        Assert(LordWorkspaceSession.PendingRecoveryReminders(cache).Count == 2,"Unreadable reminder settings silently hid work.");
        bool refused=false; try { LordWorkspaceSession.SetRecoveryReminders(refreshed,cache,true); } catch(IOException) { refused=true; }
        Assert(refused && File.ReadAllText(reminderFile).Contains("99"),"Future reminder settings were downgraded.");
    }
    internal static void BatchRemoval(string root)
    {
        Seed(root,3); string cache=Path.Combine(root,"cache"); var initial=LordWorkspaceSession.InspectRecoveries(cache);
        File.AppendAllText(RecordPath(initial[0])," "); string future=Future(root);
        using var active=New(root,"Active");
        var protectedEntries=LordWorkspaceSession.InspectRecoveries(cache,active).Where(entry=>entry.Active || entry.Directory == future);
        var result=LordWorkspaceSession.RemoveRecoveries(initial.Concat(protectedEntries).ToArray(),cache);
        Assert(result.Succeeded == 2 && result.Skipped == 2 && result.Failures.Count == 1,"Batch removal did not distinguish stale, active and future records.");
        Assert(Directory.Exists(initial[0].Directory) && Directory.Exists(future) && Directory.Exists(active.CacheDirectory),"Batch removal deleted a stale or protected record.");
        Assert(!Directory.Exists(initial[1].Directory) && !Directory.Exists(initial[2].Directory),"Valid selected records were not removed.");
        using var outside=New(Path.Combine(root,"outside")); var outsideEntry=LordWorkspaceSession.InspectRecoveries(Path.Combine(root,"outside","cache"),outside).Single() with { Active=false,CanRemove=true };
        var failed=LordWorkspaceSession.RemoveRecoveries([outsideEntry],cache);
        Assert(failed.Failures.Count == 1 && Directory.Exists(outside.CacheDirectory),"Batch removal escaped its selected cache root.");
    }
    internal static void BatchBackup(string root)
    {
        Seed(root,3); string cache=Path.Combine(root,"cache"); var initial=LordWorkspaceSession.InspectRecoveries(cache);
        var sourceBytes=initial.ToDictionary(entry=>entry.Directory,entry=>File.ReadAllBytes(RecordPath(entry)));
        File.AppendAllText(RecordPath(initial[0])," "); string future=Future(root);
        using var active=New(root,"Active"); active.SetPendingState("active raw input");
        var extras=LordWorkspaceSession.InspectRecoveries(cache,active).Where(entry=>entry.Active || entry.Directory == future);
        var result=LordWorkspaceSession.BackupRecoveries(initial.Concat(extras).ToArray(),Path.Combine(root,"backups"),active);
        Assert(result.Succeeded == 3 && result.Skipped == 1 && result.Failures.Count == 1 && result.Outputs.Distinct().Count() == 3,"Batch backup lost successes after a stale entry, or overwrote duplicate names.");
        foreach(string path in result.Outputs) Assert(LordWorkspaceSession.InspectBackup(path).HasDraft,"Batch backup omitted raw input.");
        Assert(initial.Skip(1).All(entry=>File.ReadAllBytes(RecordPath(entry)).SequenceEqual(sourceBytes[entry.Directory])) && active.PendingState == "active raw input","Batch backup changed its source records.");
        bool refused=false; try { LordWorkspaceSession.BackupRecoveries([initial[1]],Path.Combine(initial[1].Directory,"inside")); } catch(InvalidDataException) { refused=true; }
        Assert(refused && !Directory.Exists(Path.Combine(initial[1].Directory,"inside")),"Batch output was created inside the source cache.");
    }
    internal static void TransientDeployment(string root)
    {
        using var source=New(root,"Source"); var snapshot=source.Snapshot;
        var before=Directory.Exists(LordWorkspaceSession.DefaultCacheRoot) ? Directory.GetDirectories(LordWorkspaceSession.DefaultCacheRoot).ToHashSet(StringComparer.OrdinalIgnoreCase) : [];
        var temporary=Directory.GetDirectories(Path.GetTempPath(),"nephren-output-*").ToHashSet(StringComparer.OrdinalIgnoreCase);
        var service=new WorkspaceCommitService(); service.Deploy(snapshot,source.DataDirectory,"Output"); service.Deploy(snapshot,source.DataDirectory,"Output",true);
        service.CommitStep=_=>throw new IOException("injected deployment failure");
        bool failed=false; try { service.Deploy(snapshot,source.DataDirectory,"Failure"); } catch(IOException) { failed=true; }
        var added=Directory.Exists(LordWorkspaceSession.DefaultCacheRoot) ? Directory.GetDirectories(LordWorkspaceSession.DefaultCacheRoot).Where(path=>!before.Contains(path)).ToArray() : [];
        foreach(string directory in added)
        {
            string path=Path.Combine(directory,"workspace.json"); if(!File.Exists(path)) continue;
            var record=JsonNode.Parse(File.ReadAllText(path));
            Assert(record?["DataDirectory"]?.GetValue<string>() != source.DataDirectory,"Deployment polluted the user's normal recovery cache.");
        }
        Assert(failed && !Directory.GetDirectories(Path.GetTempPath(),"nephren-output-*").Except(temporary,StringComparer.OrdinalIgnoreCase).Any(),"Completed/rolled-back deployment left its owned temporary session.");
        Assert(source.IsDirty && source.PendingState.Length == 0 && Directory.Exists(Path.Combine(source.DataDirectory,"CustomLords","Output")),"Temporary session cleanup changed the source or published output.");
    }
}
