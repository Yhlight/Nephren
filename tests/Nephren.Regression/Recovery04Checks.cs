using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Nephren.Core;

internal static class Recovery04Checks
{
    private static void Assert(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    private static LordWorkspaceSession New(string root, string name) => LordWorkspaceSession.Create(Path.Combine(root,"data"),name,
        LordDocument.Load(Path.Combine(AppContext.BaseDirectory,"Samples/IndustryDemo.lordjson")),CastleDocument.New(),cacheRoot:Path.Combine(root,"cache"));
    internal static void OpenOwners(string root)
    {
        using var a=New(root,"Open A"); using var b=New(root,"Open B");
        var held=new List<LordWorkspaceSnapshot>();
        foreach(var session in new[]{a,b})
        {
            session.PutFile("lord/held.txt",System.Text.Encoding.UTF8.GetBytes(session.Name));
            held.Add(session.CaptureSnapshot()); session.Undo(); session.PutFile("lord/other.txt","current"u8);
            session.SetPendingState("raw "+session.Name);
            byte[] bytes=System.Text.Encoding.UTF8.GetBytes("unreferenced "+session.Name);
            File.WriteAllBytes(Path.Combine(session.BlobDirectory,Convert.ToHexString(SHA256.HashData(bytes))),bytes);
        }
        string cache=Path.Combine(root,"cache"); var opened=new[]{a,b};
        var records=LordWorkspaceSession.InspectRecoveries(cache,a,opened);
        Assert(records.Count==2 && records.All(entry=>entry.Active && entry.CanBackup && !entry.CanRestore && !entry.CanRemove),"Inactive open work was offered for restoration or deletion.");
        var inventory=LordWorkspaceSession.InspectCaches(cache,a,opened);
        Assert(inventory.Entries.All(entry=>!entry.CanDelete && entry.Status.StartsWith("已打开作品")) && inventory.ReclaimableBytes>0,"Open cache inventory did not use every owner's references.");
        var cleaned=LordWorkspaceSession.CleanCaches(cache,a,openSessions:opened);
        Assert(cleaned.RemovedFiles==2 && cleaned.Protected.Count==0,"Cleaning did not collect both owners' orphan blocks.");
        foreach(var snapshot in held) Assert(snapshot.ReadText(snapshot.Files.Single(file=>file.Path=="lord/held.txt")).StartsWith("Open "),"Cleaning removed a snapshot held by an inactive owner.");
        var backups=LordWorkspaceSession.BackupRecoveries(records,Path.Combine(root,"backups"),a,openSessions:opened);
        Assert(backups.Succeeded==2 && backups.Failures.Count==0 && backups.Outputs.Select(path=>LordWorkspaceSession.InspectBackup(path)).All(info=>info.HasDraft),"Batch backup omitted a noncurrent open work.");
        Assert(LordWorkspaceSession.RemoveRecoveries(records,cache).Skipped==2 && Directory.GetDirectories(cache).Length==2,"Removing recovery entries removed an open cache.");
        GC.KeepAlive(held);
    }
    internal static void LegacyFormats(string root)
    {
        foreach(int version in new[]{1,2,3})
        {
            string fixture=Path.Combine(root,"v"+version), directory, data;
            using(var source=New(fixture,"Legacy "+version))
            {
                directory=source.CacheDirectory; data=source.DataDirectory;
                source.PutFile("lord/unknown-extension.json","{\"future\":{\"values\":[1,2,3]}}"u8);
                var castle=(CastleDocument)source.OpenDocument(source.Resolve("lord/城堡蓝图.aivjson"));
                castle.AddStage("保留阶段",0,castle.Steps.Count-1);
                source.SetPendingState("{\"Editors\":{},\"Lord\":null,\"Castle\":null,\"Page\":2}");
            }
            string path=Path.Combine(directory,"workspace.json"); var json=JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            json["Version"]=version; if(version<3) { json.Remove("History"); json.Remove("Extras"); }
            File.WriteAllText(path,json.ToJsonString()); string before=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
            var record=LordWorkspaceSession.InspectRecoveries(Path.Combine(fixture,"cache")).Single();
            using var restored=LordWorkspaceSession.MigrateRecovery(record,data,"Migrated "+version,cacheRoot:Path.Combine(fixture,"imported"));
            Assert(restored.PendingState.Contains("\"Page\":2") && (version<3 || restored.CanUndo) && restored.IsNew,"Legacy migration lost raw data or changed clone semantics.");
            Assert(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))==before,"Migration modified the original recovery record.");
            restored.SetPendingState(""); new WorkspaceCommitService().Commit(restored);
            Assert(CastleDocument.Load(Path.Combine(restored.TargetDirectory,"城堡蓝图.aivjson")).Stages.Single().Name=="保留阶段" && File.ReadAllText(Path.Combine(restored.TargetDirectory,"unknown-extension.json")).Contains("future"),"Legacy save roundtrip lost companion or unknown files.");
        }
    }
    internal static void TargetConflicts(string root)
    {
        using var session=New(root,"Reserved");
        Assert(!WorkspaceCommitService.HasExternalChanges(session),"An empty new target was marked as conflicting.");
        var deployment=new LordDeployment(session.DataDirectory);
        string media=Directory.CreateDirectory(deployment.MediaDirectory(session.Name)).FullName;
        File.WriteAllText(Path.Combine(media,"foreign.txt"),"external media");
        Assert(WorkspaceCommitService.HasExternalChanges(session),"External occupation of a new media target was not detected.");
        try { new WorkspaceCommitService().Commit(session); throw new InvalidOperationException("New target overwrote foreign media."); } catch(IOException) { }
        Assert(File.ReadAllText(Path.Combine(media,"foreign.txt"))=="external media" && session.IsNew,"Rejected save changed foreign media or accepted the work.");
        session.Rename("Unoccupied"); new WorkspaceCommitService().Commit(session);
        string original=session.TargetDirectory; session.Rename("Occupied");
        string target=Directory.CreateDirectory(session.TargetDirectory).FullName; File.WriteAllText(Path.Combine(target,"foreign.txt"),"external lord");
        Assert(WorkspaceCommitService.HasExternalChanges(session),"External occupation of a renamed target was not detected.");
        try { new WorkspaceCommitService().Commit(session); throw new InvalidOperationException("Rename overwrote foreign work."); } catch(IOException) { }
        Assert(Directory.Exists(original) && File.ReadAllText(Path.Combine(target,"foreign.txt"))=="external lord","Rename conflict changed the source or destination.");
    }
}
