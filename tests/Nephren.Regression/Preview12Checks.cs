using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Nephren.Core;

internal static class Preview12Checks
{
    internal static void UnchangedValidation(string root)
    {
        int validations=0;
        var store=new ConfigurationStore(Path.Combine(root,"settings-v1.json"),null,_=>validations++);
        var state=store.Save(store.Load(),new JsonObject { ["Known"]=1,["FutureOption"]=new JsonArray(1,2,3) });
        int before=validations; byte[] original=File.ReadAllBytes(store.Path); var modified=File.GetLastWriteTimeUtc(store.Path);
        using(var trace=WorkflowTrace.Capture())
        {
            var unchanged=store.Save(state,new JsonObject { ["Known"]=1 });
            Assert(ReferenceEquals(state,unchanged) && validations==before+1 && trace.Records.Any(step=>step.Phase=="configuration-unchanged"),"Unchanged settings re-parsed the output or skipped validation.");
        }
        Assert(File.ReadAllBytes(store.Path).SequenceEqual(original) && File.GetLastWriteTimeUtc(store.Path)==modified && state.Values!["FutureOption"]!.AsArray().Count==3,"No-op save rewrote configuration or lost unknown fields.");
        File.AppendAllText(store.Path," ");
        Reject<IOException>(()=>store.Save(state,new JsonObject { ["Known"]=1 }));
        Assert(File.ReadAllText(store.Path).EndsWith(' '),"No-op optimization bypassed an external change.");
    }
    private static void Assert(bool value,string message) { if(!value) throw new InvalidOperationException(message); }
    private static void Reject<T>(Action action) where T:Exception
    { try { action(); } catch(T) { return; } throw new InvalidOperationException("Expected "+typeof(T).Name); }
    private static void RejectWrite(Action action)
    { try { action(); } catch(Exception error) when(error is IOException or UnauthorizedAccessException) { return; } throw new InvalidOperationException("Expected write failure"); }
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static JsonObject Values(string root) => new() { ["DataDirectory"]=Path.Combine(root,"作品 空格"),["WorkOffline"]=true,
        ["ArtworkBindings"]=new JsonObject { ["25"]=new JsonObject { ["RelativePath"]="assets/picture.png",["Name"]="wall",["UnknownBinding"]=17 } },
        ["LastFiles"]=new JsonObject { ["target"]=new JsonArray("lord/a.lordjson","lord/b.aivjson") },["WindowWidth"]=1200,["FutureOption"]=new JsonArray(1,2,3) };
    private static ConfigurationStore Store(string root) => new(Path.Combine(root,"settings-v1.json"));
    internal static void Migration(string root)
    {
        string legacy=Path.Combine(root,"settings.json"), target=Path.Combine(root,"settings-v1.json");
        byte[] original=[0xEF,0xBB,0xBF,..Encoding.UTF8.GetBytes(Values(root).ToJsonString()+"\r\n")]; File.WriteAllBytes(legacy,original);
        var store=new ConfigurationStore(target,legacy); var state=store.Load();
        Assert(state.CanWrite && state.Version == 0 && state.SourcePath == legacy && !File.Exists(target) && !Directory.Exists(store.BackupDirectory),"Read-only migration discovery created files or lost its source.");
        var saved=store.Save(state,new JsonObject { ["WindowWidth"]=1400 });
        Assert(saved.Version == 1 && saved.Values!["WindowWidth"]!.GetValue<int>() == 1400 && saved.Values.ContainsKey("FutureOption"),"Migration lost settings or unknown fields.");
        Assert(File.ReadAllBytes(legacy).SequenceEqual(original) && File.ReadAllBytes(Path.Combine(store.BackupDirectory,Hash(original)+".json")).SequenceEqual(original),"Migration changed BOM/source or omitted its exact original backup.");
        File.WriteAllText(legacy,"{\"WorkOffline\":false}");
        Assert(store.Load().Values!["WorkOffline"]!.GetValue<bool>(),"An older program's settings overwrote the isolated new configuration.");
        int count=store.Backups().Count; store.Save(saved,new JsonObject());
        Assert(store.Backups().Count == count,"An unchanged save generated duplicate raw backups.");
    }
    internal static void RoundTrip(string root)
    {
        var store=Store(root); var state=store.Save(store.Load(),Values(root));
        var envelope=JsonNode.Parse(File.ReadAllText(store.Path))!.AsObject(); envelope["UnknownMetadata"]=new JsonObject { ["keep"]=true }; File.WriteAllText(store.Path,envelope.ToJsonString()); state=store.Load();
        string output=Path.Combine(root,"private.nephren-settings"); store.Export(state,output);
        var preview=store.InspectBackup(output); var expected=store.ReadBackupValues(preview);
        state=store.Save(state,new JsonObject { ["WorkOffline"]=false }); byte[] before=File.ReadAllBytes(store.Path);
        state=store.Restore(state,preview);
        Assert(JsonNode.DeepEquals(state.Values,expected) && state.Envelope!["UnknownMetadata"]!["keep"]!.GetValue<bool>(),"Configuration restoration lost unknown values/metadata or changed saved preferences.");
        Assert(File.ReadAllBytes(Path.Combine(store.BackupDirectory,Hash(before)+".json")).SequenceEqual(before),"Restoring replaced current preferences without preserving them.");
        Assert(!Directory.Exists(expected["DataDirectory"]!.GetValue<string>()) && !Directory.Exists(Path.Combine(root,"workspaces")),"Restoration moved projects or created target/game directories.");
        Reject<IOException>(()=>store.Export(state,store.Path));
        Reject<IOException>(()=>store.Export(state,Path.Combine(store.BackupDirectory,"overwrite.json")));
    }
    internal static void CorruptRecovery(string root)
    {
        var store=Store(root); var state=store.Save(store.Load(),Values(root)); string output=Path.Combine(root,"good.nephren-settings"); store.Export(state,output); var backup=store.InspectBackup(output);
        byte[] broken=Encoding.UTF8.GetBytes("{\"DataDirectory\": \"unfinished"); File.WriteAllBytes(store.Path,broken); state=store.Load();
        Assert(!state.CanWrite && !state.Future && state.Message.Contains("保护"),"Corrupt settings were silently treated as writable defaults.");
        Reject<IOException>(()=>store.Save(state,new JsonObject()));
        Assert(File.ReadAllBytes(store.Path).SequenceEqual(broken),"A rejected automatic save changed corrupt evidence.");
        state=store.Restore(state,backup);
        string raw=Path.Combine(store.BackupDirectory,Hash(broken)+".json");
        Assert(state.CanWrite && File.ReadAllBytes(raw).SequenceEqual(broken) && store.Backups().Any(item=>item.Path == raw && !item.CanRestore),"Recovery lost corrupt raw bytes or offered them as a valid backup.");
        state=store.Reset(state); Assert(state.Values!.Count == 0 && File.Exists(output) && File.Exists(raw),"Explicit reset consumed backups or retained old settings.");
    }
    internal static void Concurrency(string root)
    {
        var store=Store(root); var state=store.Save(store.Load(),Values(root)); var peer=store.Load();
        state=store.Save(state,new JsonObject { ["WindowWidth"]=1600 }); byte[] before=File.ReadAllBytes(store.Path);
        Reject<IOException>(()=>store.Save(peer,new JsonObject { ["WindowWidth"]=1700 }));
        using(File.Open(store.Path+".lock",FileMode.Open,FileAccess.ReadWrite,FileShare.None))
            Reject<IOException>(()=>store.Save(state,new JsonObject { ["WindowWidth"]=1800 }));
        using(File.Open(store.Path,FileMode.Open,FileAccess.Read,FileShare.Read))
            RejectWrite(()=>store.Save(state,new JsonObject { ["WindowWidth"]=1800 }));
        Assert(File.ReadAllBytes(store.Path).SequenceEqual(before) && !Directory.EnumerateFiles(root,".nephren-*.tmp").Any(),"Write failure changed current configuration or left temporary files.");
        string backup=Path.Combine(root,"changed.nephren-settings"); store.Export(state,backup); var preview=store.InspectBackup(backup); File.AppendAllText(backup," ");
        Reject<IOException>(()=>store.Restore(state,preview));
        Assert(File.ReadAllBytes(store.Path).SequenceEqual(before),"Stale restore preview overwrote current settings.");
        string legacy=Path.Combine(root,"legacy.json"), desired=Path.Combine(root,"new.json"); File.WriteAllText(legacy,"{}");
        var migration=new ConfigurationStore(desired,legacy); var initial=migration.Load(); File.WriteAllText(legacy,"{\"changed\":true}");
        Reject<IOException>(()=>migration.Save(initial,new())); Assert(!File.Exists(desired),"A changed migration source was committed.");
    }
    internal static void InvalidAndFuture(string root)
    {
        var store=Store(root); var state=store.Save(store.Load(),Values(root)); string good=Path.Combine(root,"good.json"); store.Export(state,good); var backup=store.InspectBackup(good);
        var future=JsonNode.Parse(File.ReadAllText(store.Path))!.AsObject(); future["Version"]=99; File.WriteAllText(store.Path,future.ToJsonString()); byte[] original=File.ReadAllBytes(store.Path);
        state=store.Load(); Assert(!state.CanWrite && state.Future,"Future configuration format was not protected.");
        Reject<IOException>(()=>store.Reset(state)); Reject<IOException>(()=>store.Restore(state,backup));
        Assert(File.ReadAllBytes(store.Path).SequenceEqual(original),"Unsupported settings were downgraded.");
        future["Version"]=1; future["MinimumReaderVersion"]=99; File.WriteAllText(store.Path,future.ToJsonString()); Assert(store.Load().Future,"Minimum reader requirement was ignored.");
        foreach(string content in new[]{"null","[]","{\"DataDirectory\":1,\"datadirectory\":2}","{\"x\":{\"a\":1,\"A\":2}}","{\"Kind\":\"other\",\"Version\":1}"})
        { File.WriteAllText(store.Path,content); Assert(!store.Load().CanWrite,"Malformed or duplicate configuration was accepted: "+content); }
        File.WriteAllBytes(store.Path,new byte[ConfigurationStore.MaxBytes+1]); Assert(!store.Load().CanWrite && store.Load().Fingerprint is null,"Oversize configuration bypassed bounded reading.");
        string obstruction=Path.Combine(root,"obstruction"); File.WriteAllText(obstruction,"preserve"); var blocked=new ConfigurationStore(Path.Combine(obstruction,"settings.json"));
        Reject<IOException>(()=>blocked.Save(blocked.Load(),new JsonObject())); Assert(File.ReadAllText(obstruction) == "preserve","A blocked parent was replaced.");
    }
    internal static void BackupProtection(string root)
    {
        var store=Store(root); var state=store.Save(store.Load(),Values(root)); byte[] original=File.ReadAllBytes(store.Path);
        Directory.CreateDirectory(store.BackupDirectory); string slot=Path.Combine(store.BackupDirectory,Hash(original)+".json"); File.WriteAllText(slot,"tampered");
        Reject<IOException>(()=>store.Save(state,new JsonObject { ["WorkOffline"]=false })); Assert(File.ReadAllBytes(store.Path).SequenceEqual(original),"A corrupted raw backup was replaced or ignored during save.");
        File.Delete(slot);
        string outside=Path.Combine(root,"outside.json"); File.WriteAllText(outside,"{}"); string link=Path.Combine(root,"link.json"); bool created=false;
        try
        {
            try { File.CreateSymbolicLink(link,outside); created=true; } catch(UnauthorizedAccessException) { Console.WriteLine("INFO Configuration link test skipped: privilege unavailable."); }
            if(created)
            {
                var linked=new ConfigurationStore(link); Assert(!linked.Load().CanWrite,"Configuration loading followed a link.");
                Reject<IOException>(()=>store.Export(state,link)); Assert(File.ReadAllText(outside) == "{}","Configuration export followed a linked output.");
            }
        }
        finally { if(created) File.Delete(link); }
        string output=Path.Combine(root,"locked.nephren-settings"); File.WriteAllText(output,"existing output");
        using(File.Open(output,FileMode.Open,FileAccess.Read,FileShare.Read)) RejectWrite(()=>store.Export(state,output));
        Assert(File.ReadAllText(output) == "existing output" && !Directory.EnumerateFiles(root,".nephren-*.tmp").Any(),"Failed export changed its destination or left temporary files.");
    }
}
