using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Nephren.Core;

internal static class Preview11Checks
{
    private static void Assert(bool value,string message) { if (!value) throw new InvalidOperationException(message); }
    private static void Reject<T>(Action action) where T:Exception
    { try { action(); } catch (T) { return; } throw new InvalidOperationException("Expected "+typeof(T).Name); }
    private sealed class InlineProgress(Action<WorkspaceOperationProgress> action):IProgress<WorkspaceOperationProgress>
    { public void Report(WorkspaceOperationProgress value) => action(value); }
    private static LordWorkspaceSession New(string root) => LordWorkspaceSession.Create(Path.Combine(root,"data"),"Recovery11",
        LordDocument.Load(Path.Combine(AppContext.BaseDirectory,"Samples/IndustryDemo.lordjson")),CastleDocument.New(),cacheRoot:Path.Combine(root,"cache"));
    private static string Text(LordWorkspaceSession session,string path) => session.Snapshot.ReadText(session.Snapshot.Files.Single(file=>file.Path == path));
    private static string Hash(string path) { using var input = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(input)); }
    private static JsonObject Checkpoint(string directory) => JsonNode.Parse(File.ReadAllText(Path.Combine(directory,"workspace.json")))!.AsObject();
    private static void WriteCheckpoint(string directory,JsonObject value) => File.WriteAllText(Path.Combine(directory,"workspace.json"),value.ToJsonString());

    internal static void PersistentHistory(string root)
    {
        string directory;
        using (var session = New(root))
        {
            directory = session.CacheDirectory;
            session.PutFile("lord/notes.txt","baseline"u8);
            new WorkspaceCommitService().Commit(session);
            for (int index=0;index<90;index++) session.PutFile("lord/notes.txt",Encoding.UTF8.GetBytes("edit "+index));
            session.Undo(); session.Undo(); session.Undo();
            session.SetPendingState("raw invalid field + unfinished paste");
            session.CollectUnusedBlobs();
        }
        var record = LordWorkspaceSession.InspectRecoveries(Path.Combine(root,"cache")).Single();
        Assert(record.Format == 3 && record.UndoCount == 61 && record.RedoCount == 3 && record.HasDraft && record.CanContinue,"Persistent undo/redo inventory is incorrect.");
        using var recovered = LordWorkspaceSession.Recover(directory);
        Assert(Text(recovered,"lord/notes.txt") == "edit 86" && recovered.PendingState.Contains("unfinished paste"),"Restart lost current content or raw drafts.");
        int undos=0,redos=0;
        while (recovered.CanUndo) { recovered.Undo(); undos++; _=Text(recovered,"lord/notes.txt"); }
        Assert(undos == 61 && Text(recovered,"lord/notes.txt") == "edit 25","Restart lost bounded history roots.");
        while (recovered.CanRedo) { recovered.Redo(); redos++; }
        Assert(redos == 64 && Text(recovered,"lord/notes.txt") == "edit 89","Restart lost redo branches.");
        recovered.RestoreFile(recovered.Baseline.Single(file=>file.Path == "lord/notes.txt").Id);
        Assert(Text(recovered,"lord/notes.txt") == "baseline","Persistent history lost the independent saved baseline.");
    }

    internal static void BackupRoundTrip(string root)
    {
        using var session = New(root);
        byte[] bom=[0xEF,0xBB,0xBF,..Encoding.UTF8.GetBytes("unknown exact bytes\r\n")];
        session.PutFile("lord/nested/notes.txt",bom);
        session.PutFile("lord/unknown.data",new byte[]{0,1,2,255});
        session.PutFile("media/voice.bin",new byte[2*1024*1024]);
        new WorkspaceCommitService().Commit(session);
        session.PutFile("lord/nested/notes.txt","first"u8); session.PutFile("lord/nested/notes.txt","second"u8); session.Undo();
        session.SetPendingState("{\"raw\":\"invalid-unsubmitted\"}");
        string checkpoint=Hash(Path.Combine(session.CacheDirectory,"workspace.json")), backup=Path.Combine(root,"complete.nephren-backup");
        session.ExportBackup(backup);
        var info=LordWorkspaceSession.InspectBackup(backup);
        Assert(info.HasDraft && info.RedoCount == 1 && info.FileCount == session.Snapshot.Files.Count,"Backup summary lost raw input or redo.");
        using (var archive=ZipFile.OpenRead(backup))
        {
            string voice=Convert.ToHexString(SHA256.HashData(new byte[2*1024*1024]));
            Assert(archive.Entries.Count(entry=>entry.FullName == "objects/"+voice) == 1,"Unchanged media was copied repeatedly.");
        }
        string cache=Path.Combine(root,"restored");
        string restoredDirectory;
        using (var restored=LordWorkspaceSession.RestoreBackup(backup,info.Fingerprint,session.DataDirectory,"Recovered copy",cacheRoot:cache))
        {
            restoredDirectory=restored.CacheDirectory;
            Assert(restored.Name == "Recovered copy" && restored.IsNew && !Directory.Exists(restored.TargetDirectory),"Backup restoration installed a project before explicit save.");
            Assert(restored.PendingState == session.PendingState && restored.Baseline.SequenceEqual(session.Baseline),"Backup changed drafts or the saved baseline.");
            Assert(restored.Snapshot.Files.SequenceEqual(session.Snapshot.Files) && restored.CanRedo,"Restoration changed stable file identities or lost redo.");
            Assert(File.ReadAllBytes(restored.Resolve("lord/unknown.data")).SequenceEqual(new byte[]{0,1,2,255}),"An unknown attachment was filtered like a game ZIP.");
            restored.Redo(); Assert(Text(restored,"lord/nested/notes.txt") == "second","Restored redo is unusable.");
            restored.RestoreFile(restored.Baseline.Single(file=>file.Path == "lord/nested/notes.txt").Id);
            Assert(File.ReadAllBytes(restored.Resolve("lord/nested/notes.txt")).SequenceEqual(bom),"Baseline restoration changed BOM or line endings.");
            restored.CollectUnusedBlobs();
        }
        using var reopened=LordWorkspaceSession.Recover(restoredDirectory);
        Assert(reopened.CanUndo && reopened.Name == "Recovered copy","Imported history did not survive a second restart.");
        Assert(Hash(Path.Combine(session.CacheDirectory,"workspace.json")) == checkpoint && Hash(backup) == info.Fingerprint,"Backup/restore changed its source record or archive.");
    }

    internal static void Migration(string root)
    {
        foreach (int version in new[]{1,2})
        {
            string fixture=Path.Combine(root,"v"+version), directory, data;
            using (var source=New(fixture))
            {
                directory=source.CacheDirectory; data=source.DataDirectory;
                new WorkspaceCommitService().Commit(source);
                source.PutFile("lord/notes.txt","legacy staged"u8); source.SetPendingState("legacy opaque input");
            }
            var checkpoint=Checkpoint(directory); checkpoint["Version"]=version; checkpoint.Remove("History"); checkpoint.Remove("Extras"); checkpoint.Remove("WriterVersion");
            WriteCheckpoint(directory,checkpoint);
            string original=Hash(Path.Combine(directory,"workspace.json"));
            var record=LordWorkspaceSession.InspectRecoveries(Path.Combine(fixture,"cache")).Single();
            Assert(record.CanContinue && record.Format == version && record.Status.Contains("迁移"),"Legacy record was not offered a safe migration.");
            using var migrated=LordWorkspaceSession.MigrateRecovery(record,data,"unused",true,Path.Combine(fixture,"migrated"));
            Assert(migrated.Name == "Recovery11" && !migrated.IsNew && migrated.CanUndo && migrated.PendingState == "legacy opaque input","Legacy migration changed continuation or drafts.");
            Assert(Text(migrated,"lord/notes.txt") == "legacy staged" && Checkpoint(migrated.CacheDirectory)["Version"]!.GetValue<int>() == 3,"Legacy contents were not migrated.");
            Assert(Hash(Path.Combine(directory,"workspace.json")) == original && !File.Exists(Path.Combine(migrated.TargetDirectory,"notes.txt")),"Migration rewrote its source or published staged data.");
            Reject<InvalidDataException>(()=>LordWorkspaceSession.MigrateRecovery(record,Path.Combine(fixture,"different-data"),"copy",true,Path.Combine(fixture,"refused")));
            File.AppendAllText(Path.Combine(directory,"workspace.json")," ");
            Reject<IOException>(()=>LordWorkspaceSession.MigrateRecovery(record,data,"stale",cacheRoot:Path.Combine(fixture,"stale")));
        }
    }

    internal static void ExtraMaterials(string root)
    {
        string directory,data;
        using (var source=New(root))
        { directory=source.CacheDirectory; data=source.DataDirectory; source.PutFile("lord/notes.txt","recorded"u8); }
        File.WriteAllText(Path.Combine(directory,"working","CustomLords","Recovery11","notes.txt"),"external raw");
        File.WriteAllText(Path.Combine(directory,"working","CustomLords","Recovery11","unknown.txt"),"external attachment");
        File.WriteAllText(Path.Combine(directory,"foreign.txt"),"unknown cache material");
        File.WriteAllText(Path.Combine(directory,"blobs",new string('A',64)),"corrupt orphan remains evidence");
        var record=LordWorkspaceSession.InspectRecoveries(Path.Combine(root,"cache")).Single();
        Assert(record.CanRestore && record.CanBackup && !record.CanContinue && !record.CanRemove && record.Status.Contains("核对"),"Divergent raw files were offered destructive continuation/removal.");
        Reject<IOException>(()=>LordWorkspaceSession.RemoveRecovery(record,Path.Combine(root,"cache")));
        using var restored=LordWorkspaceSession.MigrateRecovery(record,data,"Safe copy",cacheRoot:Path.Combine(root,"restored"));
        Assert(Text(restored,"lord/notes.txt") == "recorded","Unrecorded bytes silently replaced the recorded state.");
        string materials=Path.Combine(restored.CacheDirectory,"recovery-material");
        var contents=Directory.EnumerateFiles(materials,"*",SearchOption.AllDirectories).Select(File.ReadAllText).ToArray();
        Assert(new[]{"external raw","external attachment","unknown cache material","corrupt orphan remains evidence"}.All(contents.Contains),"Extra raw materials were omitted during migration.");
        restored.CollectUnusedBlobs();
        Assert(LordWorkspaceSession.InspectRecoveries(Path.Combine(root,"restored"),restored).Single().CanBackup && File.ReadAllText(Path.Combine(directory,"foreign.txt")) == "unknown cache material","GC lost extra roots or migration removed source evidence.");
    }

    private static void Mutate(string source,string destination,Action<ZipArchive> mutation)
    { File.Copy(source,destination); using var archive=ZipFile.Open(destination,ZipArchiveMode.Update); mutation(archive); }
    private static void Manifest(ZipArchive archive,Action<JsonObject> change)
    {
        var entry=archive.GetEntry("manifest.json")!;
        JsonObject value; using (var reader=new StreamReader(entry.Open())) value=JsonNode.Parse(reader.ReadToEnd())!.AsObject();
        entry.Delete(); change(value); using var writer=new StreamWriter(archive.CreateEntry("manifest.json").Open()); writer.Write(value.ToJsonString());
    }
    internal static void BackupProtection(string root)
    {
        using var session=New(root); session.PutFile("lord/notes.txt","protected bytes"u8);
        string original=Path.Combine(root,"original.nephren-backup"); session.ExportBackup(original);
        var info=LordWorkspaceSession.InspectBackup(original);
        string[] failures={"corrupt","future","traversal","duplicate","missing","badpath","oversize"};
        foreach (string kind in failures)
        {
            string altered=Path.Combine(root,kind+".zip");
            Mutate(original,altered,archive=>
            {
                switch (kind)
                {
                    case "corrupt":
                        var entry=archive.Entries.First(value=>value.FullName.StartsWith("objects/")); string name=entry.FullName;
                        byte[] bytes; using(var input=entry.Open()) { using var memory=new MemoryStream(); input.CopyTo(memory); bytes=memory.ToArray(); }
                        bytes[0]^=1; entry.Delete(); using(var output=archive.CreateEntry(name).Open()) output.Write(bytes); break;
                    case "future": Manifest(archive,value=>value["Version"]=99); break;
                    case "traversal": archive.CreateEntry("../outside.txt"); break;
                    case "duplicate": archive.CreateEntry("MANIFEST.JSON"); break;
                    case "missing": archive.Entries.First(value=>value.FullName.StartsWith("objects/")).Delete(); break;
                    case "badpath": Manifest(archive,value=>value["Workspace"]!["Files"]![0]!["Path"]="lord/../escape"); break;
                    case "oversize": Manifest(archive,value=>value["Blocks"]![0]!["Length"]=4L*1024*1024*1024+1); break;
                }
            });
            Reject<InvalidDataException>(()=>LordWorkspaceSession.InspectBackup(altered));
            string cache=Path.Combine(root,"restore-"+kind);
            Reject<InvalidDataException>(()=>LordWorkspaceSession.RestoreBackup(altered,Hash(altered),session.DataDirectory,"Rejected",cacheRoot:cache));
            Assert(!Directory.Exists(cache) || !Directory.EnumerateFileSystemEntries(cache).Any(),"Failed restoration left an incomplete owned cache.");
            Assert(!Directory.Exists(Path.Combine(session.DataDirectory,"CustomLords","Rejected")),"Damaged backup reached the target library.");
        }
        Reject<IOException>(()=>LordWorkspaceSession.RestoreBackup(original,new string('0',64),session.DataDirectory,"Stale",cacheRoot:Path.Combine(root,"stale")));
        byte[] before=File.ReadAllBytes(original);
        Reject<OperationCanceledException>(()=>session.ExportBackup(original,new InlineProgress(_=>throw new OperationCanceledException())));
        Assert(File.ReadAllBytes(original).SequenceEqual(before) && !Directory.EnumerateFiles(root,".nephren-backup-*.tmp").Any(),"Failed export replaced an existing backup or retained temporary output.");
        Assert(Hash(original) == info.Fingerprint,"A refused operation changed the source backup.");
    }

    internal static void FullHistory(string root)
    {
        using var source=New(root);
        source.PutFile("lord/notes.txt","first saved"u8); source.PutFile("media/unchanged.bin",[1,3,5,7]);
        new WorkspaceCommitService().Commit(source);
        source.PutFile("lord/notes.txt","second saved"u8); new WorkspaceCommitService().Commit(source);
        var revision=WorkspaceStorageService.InspectHistory(source.DataDirectory).Entries.Single();
        var files=WorkspaceStorageService.RevisionFiles(source.DataDirectory,revision);
        Assert(files.Any(file=>file.Path == "media/unchanged.bin"),"Complete history recovery omitted unchanged media.");
        using var restored=LordWorkspaceSession.FromHistory(source.DataDirectory,revision,"History copy",Path.Combine(root,"history-copy"));
        Assert(restored.IsNew && !Directory.Exists(restored.TargetDirectory) && Text(restored,"lord/notes.txt") == "first saved" && File.ReadAllBytes(restored.Resolve("media/unchanged.bin")).SequenceEqual(new byte[]{1,3,5,7}),"Full saved version was not restored into an independent workspace.");
        var deployment=new LordDeployment(source.DataDirectory); deployment.ArchiveCustomLord(source.Name);
        var deleted=deployment.ArchivedCustomLords().Single();
        using var recovered=LordWorkspaceSession.FromArchived(source.DataDirectory,deleted,"Deleted copy",Path.Combine(root,"trash-copy"));
        Assert(Text(recovered,"lord/notes.txt") == "second saved" && recovered.Snapshot.Files.Any(file=>file.Path == "media/unchanged.bin") && deployment.ArchivedCustomLords().Count == 1,"Deleted-project recovery lost attachments or consumed its source archive.");
    }

    internal static void InventoryProtection(string root)
    {
        string cache=Path.Combine(root,"cache"),directory;
        using (var source=New(root))
        {
            directory=source.CacheDirectory; new WorkspaceCommitService().Commit(source);
            source.PutFile("lord/notes.txt","saved with undo"u8); new WorkspaceCommitService().Commit(source);
            var active=LordWorkspaceSession.InspectRecoveries(cache,source).Single();
            Assert(active.Active && !active.CanRemove && !active.CanRestore && active.CanBackup,"Active cache actions ignored its lease.");
            Assert(!LordWorkspaceSession.InspectRecoveries(cache).Single().CanBackup,"Another reader bypassed the active lease.");
            Reject<IOException>(()=>LordWorkspaceSession.RemoveRecovery(active,cache));
        }
        File.SetLastWriteTimeUtc(Path.Combine(directory,"workspace.json"),DateTime.UtcNow.AddDays(-10));
        LordWorkspaceSession.CleanupSavedCaches(cache);
        Assert(Directory.Exists(directory),"Automatic cleanup discarded persisted undo history.");
        var record=LordWorkspaceSession.InspectRecoveries(cache).Single();
        Assert(record.CanRemove && record.UndoCount > 0 && !record.HasDraft,"Clean undo-only records disappeared from the recovery center.");
        var future=Checkpoint(directory); future["Version"]=99; WriteCheckpoint(directory,future);
        var protectedRecord=LordWorkspaceSession.InspectRecoveries(cache).Single();
        Assert(protectedRecord.Format == 99 && !protectedRecord.CanRemove && !protectedRecord.CanRestore && protectedRecord.Status.Contains("不支持"),"Future versions are not protected and explained.");
        Reject<IOException>(()=>LordWorkspaceSession.RemoveRecovery(record,cache));
        future["Version"]=3; WriteCheckpoint(directory,future);
        var fresh=LordWorkspaceSession.InspectRecoveries(cache).Single(); LordWorkspaceSession.RemoveRecovery(fresh,cache);
        Assert(!Directory.Exists(directory) && Directory.Exists(Path.Combine(root,"data","CustomLords","Recovery11")),"Explicit cache removal escaped into the saved project.");
        string malformed=Directory.CreateDirectory(Path.Combine(cache,Guid.NewGuid().ToString("N"))).FullName;
        File.WriteAllText(Path.Combine(malformed,"workspace.json"),"{\"Version\":3,\"Files\":null}");
        Assert(!LordWorkspaceSession.InspectRecoveries(cache).Single().CanRestore,"Malformed metadata broke inventory or enabled restoration.");
        Assert(LordWorkspaceSession.Recoverable(cache).Count == 0,"Malformed metadata broke startup recovery discovery.");
    }

    internal static void PreviousReader(string root,string baseline)
    {
        var context=new System.Runtime.Loader.AssemblyLoadContext("preview11-previous-reader",isCollectible:true);
        try
        {
            var assembly=context.LoadFromAssemblyPath(Path.GetFullPath(baseline));
            string? version=assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute),false)
                .Cast<System.Reflection.AssemblyInformationalVersionAttribute>().SingleOrDefault()?.InformationalVersion;
            if(version?.StartsWith("0.2.0-preview.10+",StringComparison.Ordinal) != true) return;
            string fixture=Path.Combine(root,"preview11-reader"), directory, data;
            using(var source=New(fixture)) { directory=source.CacheDirectory; data=source.DataDirectory; source.PutFile("lord/notes.txt","previous-version migration"u8); source.SetPendingState("old reader input"); }
            string cache=Path.Combine(fixture,"cache"), checkpoint=Path.Combine(directory,"workspace.json"), original=Hash(checkpoint);
            var type=assembly.GetType("Nephren.Core.LordWorkspaceSession")!;
            var found=(System.Collections.IEnumerable)type.GetMethod("Recoverable")!.Invoke(null,[cache])!;
            Assert(!found.Cast<object>().Any() && Hash(checkpoint) == original,"Actual preview.10 did not skip format 3 without rewriting it.");
            var legacy=Checkpoint(directory); legacy["Version"]=2; legacy.Remove("History"); legacy.Remove("Extras"); WriteCheckpoint(directory,legacy);
            using(var old=(IDisposable)type.GetMethod("Recover")!.Invoke(null,[directory])!) { }
            Assert(Checkpoint(directory)["Version"]!.GetValue<int>() == 2,"Previous implementation did not generate its native format.");
            var record=LordWorkspaceSession.InspectRecoveries(cache).Single(); original=Hash(checkpoint);
            using var migrated=LordWorkspaceSession.MigrateRecovery(record,data,"From preview10",cacheRoot:Path.Combine(fixture,"imported"));
            Assert(Text(migrated,"lord/notes.txt") == "previous-version migration" && migrated.PendingState == "old reader input" && Hash(checkpoint) == original,"Migration from actual preview.10 changed contents or its source record.");
            Console.WriteLine("PASS Actual preview.10 skips format 3 and its native format migrates without source changes");
        }
        finally { context.Unload(); }
    }
}
