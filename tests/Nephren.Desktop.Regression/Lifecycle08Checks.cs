using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using Nephren.Core;
using Nephren.Desktop;
using Nephren.Desktop.Workspaces;

internal static partial class DesktopRegression
{
    private static object CreateRequest(MainWindow window,string name,byte[]? avatar=null)=>Activator.CreateInstance(
        typeof(MainWindow).Assembly.GetType("Nephren.Desktop.LordCreationRequest")!,Hidden,null,
        [name,Manager(window).Sessions.First().Workspace.DataDirectory,LordDocument.Load(Path.Combine(AppContext.BaseDirectory,"Sample.lordjson")),CastleDocument.New(),avatar],null)!;
    private static void Lifecycle08Creation(MainWindow window,LordWorkspaceSession session,string root)
    {
        object service=Field(window,"lifecycle")!,environment=Field(window,"WorkbenchEnvironment")!;var manager=Manager(window);var active=manager.Active!;
        HpInput(window).Text="keep unrelated raw";Call(window,"CheckpointBeforeOperation");string before=TreeFingerprint(session.DataDirectory);
        try { UiTask(()=>(Task)Call(service,"CreateAsync",CreateRequest(window,"Bad avatar",[1,2,3]),environment)!);throw new InvalidOperationException("Invalid portrait was accepted."); }
        catch(Exception error) when(error is InvalidDataException or ArgumentException) { }
        Assert(manager.Sessions.Count==1 && ReferenceEquals(manager.Active,active) && HpInput(window).Text=="keep unrelated raw","Failed application creation changed the active draft or registered an incomplete work.");
        UiTask(async()=>
        {
            var pending=(Task)Call(service,"CreateAsync",CreateRequest(window,"Racing name"),environment)!;
            var occupied=LordWorkspaceSession.Create(session.DataDirectory,"Racing name",LordDocument.Load(Path.Combine(AppContext.BaseDirectory,"Sample.lordjson")),CastleDocument.New(),cacheRoot:Path.Combine(root,"workspaces"));
            var peer=manager.Add(occupied);
            try { await pending;throw new InvalidOperationException("Creation did not recheck newly occupied targets."); }
            catch(IOException) { }
            manager.Close(peer);
        });
        Assert(manager.Sessions.Count==1 && TreeFingerprint(session.DataDirectory)==before && HpInput(window).Text=="keep unrelated raw","A racing creation installed files, dropped a peer draft or left an extra registered session.");
        foreach(string directory in Directory.GetDirectories(Path.Combine(root,"workspaces")).Where(path=>path!=active.Workspace.CacheDirectory))
        { using var lease=new FileStream(Path.Combine(directory,"session.lock"),FileMode.Open,FileAccess.ReadWrite,FileShare.Delete); }
    }
    private static void Lifecycle08Recovery(MainWindow window,LordWorkspaceSession session,string root)
    {
        string cache=Path.Combine(root,"recoverable");WorkspaceRecoveryEntry entry;
        using(var original=LordWorkspaceSession.Create(session.DataDirectory,"Original recovery",LordDocument.Load(Path.Combine(AppContext.BaseDirectory,"Sample.lordjson")),CastleDocument.New(),cacheRoot:cache))
            original.SetPendingState("{\"Editors\":{\"lord:owner\":\"unsupported raw\"}}");
        entry=LordWorkspaceSession.InspectRecoveries(cache).Single();string fingerprint=TreeFingerprint(entry.Directory);
        object service=Field(window,"lifecycle")!,environment=Field(window,"WorkbenchEnvironment")!;int decisions=0;
        Func<Task<bool>> reject=()=>{decisions++;return Task.FromResult(false);};
        UiTask(()=>(Task)Call(service,"RecoverAsync",RestoreRequest("Cancelled recovery",entry),environment,reject,null)!);
        Assert(decisions==1 && Manager(window).Sessions.Count==1 && TreeFingerprint(entry.Directory)==fingerprint,"Declined unreadable recovery registered a work or rewrote original evidence.");
        Func<Task<bool>> preserve=()=>Task.FromResult(true);
        UiTask(()=>(Task)Call(service,"RecoverAsync",RestoreRequest("Preserved recovery",entry),environment,preserve,null)!);
        var restored=Manager(window).Sessions.Single(project=>project.Workspace.Name=="Preserved recovery");
        Assert(restored.Workspace.PendingState.Length==0 && Directory.GetFiles(Path.Combine(restored.Workspace.CacheDirectory,"recovery-material"),"*.txt",SearchOption.AllDirectories).Any(path=>File.ReadAllText(path).Contains("unsupported raw")) && Manager(window).Active!.Workspace==session && !Directory.Exists(restored.Workspace.TargetDirectory),
            "Preserving unreadable input lost its material, changed active work or installed recovery.");
    }
    private static void Lifecycle08Resume(MainWindow window,LordWorkspaceSession session,string root)
    {
        string cache=Path.Combine(root,"documents"),valid=LooseLord(root,"Resume valid"),invalid=LooseLord(root,"Resume invalid");
        WorkbenchResumeItem Item(string path,string raw)
        {
            using var doc=new DocumentEditSession(LordDocument.Load(path),path,cache);doc.Editors.Drafts[doc.DraftKey]=raw;doc.Checkpoint();
            return new(doc.Id,"document",doc.CacheDirectory,path,Page:WorkspacePage.Behavior);
        }
        var bad=Item(invalid,"unsupported raw envelope");var good=Item(valid,"");string evidence=TreeFingerprint(bad.Cache!);
        string metadata=Path.Combine(bad.Cache!,"document.json");var record=JsonNode.Parse(File.ReadAllText(metadata))!;
        // Inject a valid cache with an unsupported application draft without changing the Core format.
        string blobText=JsonSerializer.Serialize(new DocumentDraft("unsupported raw envelope",WorkspacePage.Behavior));
        byte[] bytes=System.Text.Encoding.UTF8.GetBytes(blobText);string hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
        File.WriteAllBytes(Path.Combine(bad.Cache!,"blobs",hash),bytes);record["Pending"]=hash;File.WriteAllText(metadata,record.ToJsonString());evidence=TreeFingerprint(bad.Cache!);
        object? result=null;UiTask(async()=>result=await AwaitObject((Task)Call(Field(window,"lifecycle")!,"ResumeAsync",new WorkbenchResume([bad,good],bad.Id),Field(window,"WorkbenchEnvironment")!,null)!));
        Assert(Manager(window).FindDocument(valid) is not null && Manager(window).FindDocument(invalid) is null && TreeFingerprint(bad.Cache!)==evidence,"Partial resume blocked its good peer or rewrote rejected draft evidence.");
        Assert(((System.Collections.IEnumerable)Field(result!,"Failures")!).Cast<object>().Count()==1 && Field(Field(result!,"Active")!,"Id")!.Equals(good.Id),"Resume did not attribute the failed item or fall back to the successful target.");
        using var lease=new FileStream(Path.Combine(bad.Cache!,"session.lock"),FileMode.Open,FileAccess.ReadWrite,FileShare.Delete);
    }
    private static async Task<object?> AwaitObject(Task task) { await task;return task.GetType().GetProperty("Result")!.GetValue(task); }
    private static void Lifecycle08Storage(MainWindow window,LordWorkspaceSession session,string root)
    {
        OpenLoose(window,LooseLord(root,"Storage draft"));HpInput(window).Text="retained raw";Call(window,"CheckpointBeforeOperation");
        var active=Manager(window).ActiveDocument!;string cacheRoot=Path.Combine(root,"documents"),clean=Path.Combine(cacheRoot,Guid.NewGuid().ToString("N"));
        using(var store=new DocumentSessionStore(clean)) store.Write(LordDocument.Load(LooseLord(root,"Expired clean")));
        File.SetLastWriteTimeUtc(Path.Combine(clean,"document.json"),DateTime.UtcNow.AddDays(-10));
        string ambiguous=Path.Combine(cacheRoot,Guid.NewGuid().ToString("N"));
        using(var store=new DocumentSessionStore(ambiguous)) store.Write(LordDocument.Load(LooseLord(root,"Ambiguous raw")),"""{"Raw":"unread raw","Raw":"","Page":1}""");
        File.SetLastWriteTimeUtc(Path.Combine(ambiguous,"document.json"),DateTime.UtcNow.AddDays(-10));
        var maintenance=(DocumentMaintenance)Call(window,"DocumentMaintenance")!;
        var storage=(Window)Activator.CreateInstance(typeof(MainWindow).Assembly.GetType("Nephren.Desktop.StorageWindow")!,Hidden,null,
            [session.DataDirectory,Path.Combine(root,"workspaces"),null,Manager(window).Sessions.Select(project=>project.Workspace).ToArray(),maintenance],null)!;
        try
        {
            window.Show();storage.Show();ReviewLayout(storage);
            Assert(((TextBlock)Field(storage,"summary")!).Text.Contains("独立文件缓存") && ((TextBlock)Field(storage,"summary")!).Text.Contains("预计可释放") &&
                ((TextBox)Field(storage,"protectedItems")!).Text.Contains("已打开文件"),"Storage did not explain independent file occupation and retention.");
            Call(storage,"CleanStorage");
            Assert(!Directory.Exists(clean) && Directory.Exists(active.CacheDirectory) && Directory.Exists(ambiguous) && HpInput(window).Text=="retained raw","Storage failed to collect the clean cache, deleted ambiguous raw evidence or changed the active raw draft.");
            SaveVisual((FrameworkElement)storage.Content,(int)((FrameworkElement)storage.Content).ActualWidth,(int)((FrameworkElement)storage.Content).ActualHeight,Path.Combine(DisplayEvidence(),"preview8-document-storage.png"));
        }
        finally { storage.Close(); }
        var plan=maintenance.Inspect();Assert(plan.Entries.Single(entry=>entry.Directory==active.CacheDirectory).ReclaimableBytes==0,"Active independent cache remained collectible.");
        string resume=Path.Combine(root,"protected-resume.json");File.WriteAllText(resume,"{\"WorkbenchFormat\":999}");
        var protectedMaintenance=new DocumentMaintenance(cacheRoot,()=>DocumentMaintenance.Protection(resume,[]));
        Assert(protectedMaintenance.Inspect().ReclaimableBytes==0,"Future workbench record did not protect unbound document caches.");
    }
}
