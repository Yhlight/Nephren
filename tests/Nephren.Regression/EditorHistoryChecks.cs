using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using Nephren.Core;

internal static class EditorHistoryChecks
{
    private static void Assert(bool value,string message) { if(!value) throw new InvalidOperationException(message); }
    private static LordWorkspaceSession New(string root)=>LordWorkspaceSession.Create(Path.Combine(root,"data"),"History",
        LordDocument.Load(Path.Combine(AppContext.BaseDirectory,"Samples/IndustryDemo.lordjson")),CastleDocument.New(),cacheRoot:Path.Combine(root,"cache"));
    internal static void Atomic(string root)
    {
        using var work=New(root);work.SetPendingState("before raw");
        work.PutFileSetAsync(new Dictionary<string,byte[]?> { ["media/TAUNT1.wav"]=Preview7Checks.Wave() },transformPending:_=>"after raw").GetAwaiter().GetResult();
        Assert(work.CanUndoEditorState && work.PendingState=="after raw","Batch operation did not own its editor state.");
        work.Undo();Assert(work.PendingState=="before raw" && !File.Exists(work.Resolve("media/TAUNT1.wav")) && work.CanRedoEditorState,"Undo split files and raw inputs.");
        work.Redo();Assert(work.PendingState=="after raw" && File.Exists(work.Resolve("media/TAUNT1.wav")),"Redo failed to restore files and raw inputs together.");
        string before=File.ReadAllText(Path.Combine(work.CacheDirectory,"workspace.json"));
        using(var held=new FileStream(Path.Combine(work.CacheDirectory,"workspace.json"),FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            try { work.Undo();throw new InvalidOperationException("Locked undo checkpoint accepted."); } catch(Exception error) when(error is IOException or UnauthorizedAccessException) { }
        }
        Assert(work.PendingState=="after raw" && File.Exists(work.Resolve("media/TAUNT1.wav")) && File.ReadAllText(Path.Combine(work.CacheDirectory,"workspace.json"))==before,"Failed undo changed accepted history, files or raw input.");
        work.Undo();work.SetPendingState("different raw");work.PutFile("media/TAUNT2.wav",Preview7Checks.Wave());
        Assert(!work.CanRedo,"New operation retained a discarded redo branch.");
        work.Undo();Assert(work.PendingState=="different raw","A batch without input changes discarded unrelated raw input.");
    }
    internal static void Recovery(string root)
    {
        var start=new ProcessStartInfo("dotnet") { UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true,CreateNoWindow=true };
        start.ArgumentList.Add(typeof(EditorHistoryChecks).Assembly.Location);start.ArgumentList.Add("--editor-history-crash");start.ArgumentList.Add(root);
        string cache;
        using(var process=Process.Start(start)!)
        {
            var ready=process.StandardOutput.ReadLineAsync();
            if(!ready.Wait(TimeSpan.FromSeconds(20))) { process.Kill(true);throw new TimeoutException("Editor history crash writer did not become ready."); }
            cache=ready.Result ?? throw new IOException("Editor history crash writer exited early: "+process.StandardError.ReadToEnd());
            process.Kill(true);process.WaitForExit();
        }
        string backup=Path.Combine(root,"complete.nephren-backup");
        using(var restored=LordWorkspaceSession.Recover(cache))
        {
            restored.Undo();Assert(restored.PendingState=="before" && restored.CanRedoEditorState,"Restart lost raw input history.");
            restored.ExportBackup(backup);LordWorkspaceSession.CleanCaches(Path.Combine(root,"cache"),restored);
        }
        var info=LordWorkspaceSession.InspectBackup(backup);
        using(var copy=LordWorkspaceSession.RestoreBackup(backup,info.Fingerprint,Path.Combine(root,"copy-data"),"Copy",cacheRoot:Path.Combine(root,"copy-cache")))
        {
            Assert(copy.CanRedoEditorState,"Backup clone lost editor redo ownership.");copy.Redo();
            Assert(copy.PendingState=="after" && File.Exists(copy.Resolve("media/TAUNT1.wav")),"Backup redo did not restore exact raw input and media.");
            copy.Undo();Assert(copy.PendingState=="before","Cloned history restored the wrong raw input.");
        }
        using(var restored=LordWorkspaceSession.Recover(cache))
        { restored.Redo();Assert(restored.PendingState=="after","Maintenance collected live raw history."); }
        // A writer that changes file history cannot make an old raw-input timeline apply to new files.
        string metadata=Path.Combine(cache,"workspace.json");var json=JsonNode.Parse(File.ReadAllText(metadata))!;
        json["History"]![0]!["Files"]![0]!["Id"]=Guid.NewGuid();File.WriteAllText(metadata,json.ToJsonString());
        using var changed=LordWorkspaceSession.Recover(cache);
        Assert(!changed.CanUndoEditorState && changed.EditorHistoryNotice is not null && changed.PendingState=="after","Mismatched input evidence was applied to a different file history.");
    }
    internal static void CrashWriter(string root)
    {
        using var work=New(root);work.SetPendingState("before");
        work.PutFileSetAsync(new Dictionary<string,byte[]?> { ["media/TAUNT1.wav"]=Preview7Checks.Wave() },transformPending:_=>"after").GetAwaiter().GetResult();
        Console.WriteLine(work.CacheDirectory);Console.Out.Flush();Thread.Sleep(Timeout.Infinite);
    }
    internal static void LegacyAndNoOp(string root)
    {
        string cache;
        using(var work=New(root))
        {
            cache=work.CacheDirectory;work.PutFile("media/TAUNT1.wav",Preview7Checks.Wave());work.SetPendingState("only raw before");
            work.PutFileSetAsync(new Dictionary<string,byte[]?> { ["media/TAUNT1.wav"]=Preview7Checks.Wave() },transformPending:_=>"only raw after").GetAwaiter().GetResult();
            work.Undo();Assert(work.PendingState=="only raw before" && File.Exists(work.Resolve("media/TAUNT1.wav")),"Identical file bytes lost a real raw-input history step.");work.Redo();
        }
        var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory.Parent is not null && !File.Exists(Path.Combine(directory.FullName,"Nephren.slnx"))) directory=directory.Parent;
        string baseline=Path.Combine(directory.FullName,"artifacts/Nephren-0.3.0-rc.1-win-x64/Nephren.Core.dll");
        if(!File.Exists(baseline)) { Console.WriteLine("INFO P0 old-writer fixture unavailable; new history boundary checks passed.");return; }
        var context=new AssemblyLoadContext("p0-old-reader",isCollectible:true);
        try
        {
            var type=context.LoadFromAssemblyPath(baseline).GetType("Nephren.Core.LordWorkspaceSession")!;
            using var old=(IDisposable)type.GetMethod("Recover")!.Invoke(null,[cache])!;
            type.GetMethod("SetPendingState")!.Invoke(old,["older writer current raw"]);
        }
        finally { context.Unload(); }
        using var recovered=LordWorkspaceSession.Recover(cache);
        Assert(recovered.CanUndoEditorState && recovered.PendingState=="older writer current raw","Legacy writer discarded the opaque input history evidence.");
        recovered.Undo();Assert(recovered.PendingState=="only raw before","New reader lost preserved raw-input history after a legacy writer.");
    }
    internal static void FileCommands(string root)
    {
        using var work=New(root);work.SetPendingState("raw fields and brush");
        var document=LordDocument.Load(Path.Combine(AppContext.BaseDirectory,"Samples/IndustryDemo.lordjson"));
        string added=work.AddDocument(document,"extra.lordjson");
        Assert(work.CanUndoEditorState,"File import did not capture an editor-aware boundary.");work.Undo();
        Assert(!File.Exists(added) && work.PendingState=="raw fields and brush","File import undo discarded unrelated raw fields.");work.Redo();
        work.RemoveFile(added);work.Undo();Assert(File.Exists(added) && work.PendingState=="raw fields and brush","File removal undo lost raw state.");
        var snapshot=work.CaptureSnapshot();work.PutFile("media/TAUNT1.wav",Preview7Checks.Wave());
        work.ReplaceContents(snapshot);Assert(!File.Exists(work.Resolve("media/TAUNT1.wav")),"Snapshot replacement did not apply.");
        work.Undo();Assert(File.Exists(work.Resolve("media/TAUNT1.wav")) && work.PendingState=="raw fields and brush","Snapshot replacement undo split files and raw state.");
    }
    internal static void Bounds(string root)
    {
        using var work=New(root);
        for(int i=0;i<75;i++)
        {
            work.SetPendingState("input "+i);
            work.PutFileSetAsync(new Dictionary<string,byte[]?> { ["media/TAUNT1.wav"]=Preview7Checks.Wave(128+i*2) },transformPending:raw=>raw+" applied").GetAwaiter().GetResult();
        }
        var sidecars=Directory.GetFiles(Path.Combine(work.CacheDirectory,"recovery-material","editor-history-v1"),"*.json");
        Assert(sidecars.Length==1,"Accepted history retained superseded editor sidecars.");
        int count=0;while(work.CanUndo) { work.Undo();count++; }
        Assert(count==64 && work.PendingState=="input 11","History trimming mismatched raw entries and file boundaries.");
        while(work.CanRedo) work.Redo();
        Assert(work.PendingState=="input 74 applied","Bounded redo lost the latest raw state.");
        work.SetPendingState("unrelated");
        using var held=new FileStream(Path.Combine(work.CacheDirectory,"workspace.json"),FileMode.Open,FileAccess.Read,FileShare.Read);
        try { work.PutFileSetAsync(new Dictionary<string,byte[]?> { ["media/TAUNT2.wav"]=Preview7Checks.Wave() },transformPending:_=>"discard").GetAwaiter().GetResult();throw new InvalidOperationException("Failed batch checkpoint accepted."); }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException) { }
        Assert(work.PendingState=="unrelated" && !File.Exists(work.Resolve("media/TAUNT2.wav")),"Failed new operation replaced the accepted input state.");
    }
}
