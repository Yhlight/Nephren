using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Threading;
using Nephren.Core;
using Nephren.Desktop;
using Nephren.Desktop.Workspaces;

internal static partial class DesktopRegression
{
    private static WorkbenchSessionManager Manager(MainWindow window) => (WorkbenchSessionManager)Field(window,"workbench")!;
    private static object RestoreRequest(string name,WorkspaceRecoveryEntry entry,bool original=false) => Activator.CreateInstance(
        typeof(MainWindow).Assembly.GetType("Nephren.Desktop.RecoveryRequest")!,Hidden,null,
        ["record",name,original,entry,null,null,null,null,null],null)!;
    private static void RestoreRecord(MainWindow window,string name,WorkspaceRecoveryEntry entry,bool original=false) =>
        UiTask(async()=>await (Task)Call(window,"RestoreWorkspaceRequest",RestoreRequest(name,entry,original))!);

    // The parent terminates this process after the durable signal, without Close/Dispose.
    private static void Recovery04CrashWriter(string root)
    {
        string theme=File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"TestTheme.xaml")).Replace("x:Class=\"Nephren.Desktop.App\"", "");
        var app=(Application)XamlReader.Parse(theme); app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        string data=Path.Combine(root,"data"); var deployment=new LordDeployment(data);
        var sample=LordDocument.Load(Path.Combine(AppContext.BaseDirectory,"Sample.lordjson"));
        deployment.CreateCustom("Crash A",sample,CastleDocument.New()); deployment.CreateCustom("Crash B",sample,CastleDocument.New());
        string settings=Path.Combine(root,"settings.json"); File.WriteAllText(settings,JsonSerializer.Serialize(new{DataDirectory=data,WorkOffline=true,CheckForUpdates=false}));
        var window=(MainWindow)Activator.CreateInstance(typeof(MainWindow),Hidden,null,[null,settings],null)!;
        foreach(string name in new[]{"Crash A","Crash B"})
        {
            var session=LordWorkspaceSession.Open(data,deployment.Installed().Single(owner=>owner.Name==name),Path.Combine(root,"workspaces"));
            Call(window,"AdoptWorkspace",session,true);
            session.PutFile("lord/notes.txt",System.Text.Encoding.UTF8.GetBytes(name+" undo"));
            session.PutFile("lord/notes.txt",System.Text.Encoding.UTF8.GetBytes(name+" redo")); session.Undo();
            HpInput(window).Text="invalid "+name;
            Call(Field(window,"CastlePane")!,"RestoreDraft","""{"Brush":{"Type":25,"Steps":[{"Type":25,"Offsets":[2020,2021],"Pause":false}]},"Index":0,"Delay":null}""");
            Call(window,"SelectPage",name=="Crash A" ? WorkspacePage.Behavior : WorkspacePage.Castle);
        }
        Call(window,"CaptureActiveProject"); Call(window,"CheckpointBeforeOperation");
        File.WriteAllText(Path.Combine(root,"ready"),"checkpointed");
        app.Run();
    }
    private static void Recovery04Crash(MainWindow window,LordWorkspaceSession session,string root)
    {
        string fixture=Directory.CreateDirectory(Path.Combine(root,"crash")).FullName;
        var start=new ProcessStartInfo("dotnet") { UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true };
        start.ArgumentList.Add(typeof(DesktopRegression).Assembly.Location); start.ArgumentList.Add("--workbench-crash"); start.ArgumentList.Add(fixture);
        using var child=Process.Start(start)!;
        try
        {
            var timer=Stopwatch.StartNew();
            while(!File.Exists(Path.Combine(fixture,"ready")) && !child.HasExited && timer.Elapsed<TimeSpan.FromSeconds(40)) Thread.Sleep(50);
            Assert(File.Exists(Path.Combine(fixture,"ready")),"Crash child failed before checkpointing both works. "+(child.HasExited ? child.StandardError.ReadToEnd() : "Timeout"));
            child.Kill(entireProcessTree:true); Assert(child.WaitForExit(10000),"Crash child did not terminate.");
        }
        finally { if(!child.HasExited) { child.Kill(entireProcessTree:true); child.WaitForExit(10000); } }
        var entries=LordWorkspaceSession.InspectRecoveries(Path.Combine(fixture,"workspaces"));
        Assert(entries.Count==2 && entries.All(entry=>entry.CanRestore && entry.HasDraft && entry.RedoCount==1),"Crash records lost their drafts, redo history or leases.");
        HpInput(window).Text="unrelated active input";
        var original=Manager(window).Active!;
        foreach(var entry in entries.OrderBy(entry=>entry.Name))
        {
            RestoreRecord(window,"Recovered "+entry.Name,entry);
            Assert(HpInput(window).Text=="invalid "+entry.Name && ((string)Call(Field(window,"CastlePane")!,"CaptureDraft")!).Contains("2020"),"Recovery lost the owning raw field or brush.");
        }
        Assert(Manager(window).Sessions.Count==3,"Restoring a second work replaced a previous work.");
        var a=Manager(window).Sessions.Single(project=>project.Workspace.Name=="Recovered Crash A");
        var b=Manager(window).Sessions.Single(project=>project.Workspace.Name=="Recovered Crash B");
        Assert(a.Editors.Page==WorkspacePage.Behavior && b.Editors.Page==WorkspacePage.Castle && a.Workspace.CanRedo && b.Workspace.CanRedo,"Recovery lost each work's page or history.");
        Call(window,"ActivateProject",original,null); Assert(HpInput(window).Text=="unrelated active input","Recovery applied or discarded the unrelated active work.");
        foreach(var project in new[]{a,b})
        {
            Call(window,"ActivateProject",project,null); Call(Field(window,"CastlePane")!,"CancelWorkspaceDraft"); HpInput(window).Text="165";
            Assert((bool)Call(window,"SaveWorkspace")!,"Recovered work did not save independently.");
        }
        Assert(!Directory.Exists(new LordDeployment(session.DataDirectory).Destination("Crash A",true)) &&
            LordDocument.Load(Path.Combine(fixture,"data","CustomLords","Crash A","行为配置.lordjson")).Value("lord_hps_percent")==100,"Restoring published over a source work.");
        Call(window,"ActivateProject",original,null);
    }
    private static void Recovery04OpenInventory(MainWindow window,LordWorkspaceSession session,string root)
    {
        SeedLibrary(session,"Alpha"); Call(window,"RefreshLibrary"); HpInput(window).Text="A unsaved";
        OpenLord(window,"Alpha"); HpInput(window).Text="B unsaved";
        var manager=Manager(window); var opened=manager.Sessions.Select(project=>project.Workspace).ToArray();
        var dialog=(Window)Activator.CreateInstance(typeof(MainWindow).Assembly.GetType("Nephren.Desktop.RecoveryWindow")!,Hidden,null,
            [session.DataDirectory,Path.Combine(root,"workspaces"),manager.Active!.Workspace,opened],null)!;
        Call(dialog,"RefreshRecords"); var records=(ListBox)Field(dialog,"records")!;
        Assert(records.Items.Cast<WorkspaceRecoveryEntry>().All(entry=>entry.Active && !entry.CanRemove && entry.HasDraft),"An inactive open work appeared abandoned or lacked its checkpoint.");
        records.SelectAll(); Call(dialog,"BackupSelectedBatchTo",Path.Combine(root,"batch"));
        var backups=Directory.GetFiles(Path.Combine(root,"batch"),"*.nephren-backup",SearchOption.AllDirectories);
        Assert(backups.Length==2 && backups.All(path=>LordWorkspaceSession.InspectBackup(path).HasDraft),"Recovery center omitted one open work from batch backup.");
        dialog.Close();
        var storage=(Window)Activator.CreateInstance(typeof(MainWindow).Assembly.GetType("Nephren.Desktop.StorageWindow")!,Hidden,null,
            [session.DataDirectory,Path.Combine(root,"workspaces"),manager.Active.Workspace,opened],null)!;
        Call(storage,"CleanStorage");
        Assert(((TextBox)Field(storage,"protectedItems")!).Text.Split("已打开作品").Length==3 && HpInput(window).Text=="B unsaved","Storage did not recognize or preserve both open works.");
        storage.Close(); Call(window,"ActivateProject",manager.Sessions.First(),null); Assert(HpInput(window).Text=="A unsaved","Maintenance changed inactive raw input.");
    }
    private static void Recovery04External(MainWindow window,LordWorkspaceSession session,string root)
    {
        SeedLibrary(session,"Alpha"); Call(window,"RefreshLibrary");
        var a=Manager(window).Active!; HpInput(window).Text="150"; OpenLord(window,"Alpha"); var b=Manager(window).Active!; HpInput(window).Text="170";
        string path=Path.Combine(session.TargetDirectory,"行为配置.lordjson"); var external=LordDocument.Load(path);
        external.Set(LordSchema.Fields.Single(field=>field.Id=="lord_hps_percent"),199); external.Save(path);
        Call(window,"RefreshWorkspaceLibrary"); Assert(a.SourceChanged && !b.SourceChanged && HpInput(window).Text=="170","External checking mixed owners or lost active input.");
        Assert(!(bool)Call(window,"SaveAllProjects")! && a.SourceChanged && !b.IsDirty && LordDocument.Load(path).Value("lord_hps_percent")==199,"A conflict overwrote external data or prevented B saving.");
        Assert(((TextBlock)Field(window,"Status")!).Text.Contains("Test Lord"),"Conflict result omitted its owner.");
        Call(window,"ActivateProject",a,null); Assert(HpInput(window).Text=="150","Conflicted draft was discarded.");
        Func<string,WorkspaceLeaveChoice> discard=_=>WorkspaceLeaveChoice.Discard;
        Assert((bool)Call(window,"CloseProject",a,discard)!,"Closing conflicted work failed.");
        OpenLord(window,"Test Lord"); Assert(HpInput(window).Text=="199" && !Manager(window).Active!.SourceChanged && Manager(window).Sessions.Count==2,"Reopening retained stale baseline or stale lease.");
    }
    private static void Recovery04Lifecycle(MainWindow window,LordWorkspaceSession session,string root)
    {
        var manager=Manager(window); var active=manager.Active!;
        string checkpoint=Path.Combine(session.CacheDirectory,"workspace.json");
        using(var held=new FileStream(checkpoint,FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            try { manager.Close(active); throw new InvalidOperationException("Locked checkpoint closed successfully."); }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException) { }
            Assert(manager.Sessions.Contains(active) && ReferenceEquals(manager.Active,active),"Failed close removed the only live session.");
        }
        SeedLibrary(session,"Alpha"); Call(window,"RefreshLibrary");
        for(int index=0;index<8;index++)
        {
            OpenLord(window,"Alpha"); var project=manager.Active!; HpInput(window).Text="loop "+index; Call(window,"CheckpointBeforeOperation");
            Assert((bool)Call(window,"CloseProject",project,new Func<string,WorkspaceLeaveChoice>(_=>WorkspaceLeaveChoice.Discard))!,"Repeated close was canceled.");
            Assert(project.Editors.Drafts.Count==0 && project.Editors.Comparisons.Count==0 && project.Editors.CastleSessions.Count==0 && manager.Sessions.Count==1,"Closed works retained editor payloads or remained registered.");
            using var lease=new FileStream(Path.Combine(project.Workspace.CacheDirectory,"session.lock"),FileMode.Open,FileAccess.ReadWrite,FileShare.Delete);
        }
        // A renamed restore still owns the original path, so both names must be reserved.
        var sample=LordDocument.Load(Path.Combine(AppContext.BaseDirectory,"Sample.lordjson"));
        string cache=Path.Combine(root,"duplicate"); WorkspaceRecoveryEntry entry;
        using(var source=LordWorkspaceSession.Open(session.DataDirectory,new("Test Lord",true,session.TargetDirectory),cache)) source.Rename("Renamed Recovery");
        entry=LordWorkspaceSession.InspectRecoveries(cache).Single();
        int caches=Directory.GetDirectories(Path.Combine(root,"workspaces")).Length;
        try { RestoreRecord(window,"Renamed Recovery",entry,true); throw new InvalidOperationException("Renamed restore shared an already opened original target."); }
        catch(InvalidOperationException error) when(error.Message.Contains("保存目标或原始目录")) { }
        Assert(manager.Sessions.Count==1 && ReferenceEquals(manager.Active,active) && Directory.GetDirectories(Path.Combine(root,"workspaces")).Length==caches,"Duplicate recovery changed the current work or created an abandoned cache.");
    }
}
