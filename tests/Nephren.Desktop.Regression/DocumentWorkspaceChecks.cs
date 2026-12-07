using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using Nephren.Core;
using Nephren.Desktop;
using Nephren.Desktop.Workspaces;

internal static partial class DesktopRegression
{
    private static string LooseLord(string root,string name)
    {
        string path=Path.Combine(Directory.CreateDirectory(Path.Combine(root,"loose")).FullName,name+".lordjson");
        File.Copy(Path.Combine(AppContext.BaseDirectory,"Sample.lordjson"),path); return path;
    }
    private static void OpenLoose(MainWindow window,params string[] paths) => UiTask(async()=>await (Task)Call(window,"OpenPaths",new object[]{paths})!);
    private static void Documents06Isolation(MainWindow window,LordWorkspaceSession session,string root)
    {
        HpInput(window).Text="unfinished project";
        string a=LooseLord(root,"A"),b=LooseLord(root,"B"),c=LooseLord(root,"C");
        OpenLoose(window,a,b,c); var manager=Manager(window);
        Assert(manager.Documents.Count==3 && manager.Sessions.Count==1 && manager.ActiveDocument!.Document.FilePath==c,"Opening external files replaced an existing work or another document.");
        var first=manager.FindDocument(a)!; Call(window,"ActivateDocument",first); HpInput(window).Text="unfinished file A";
        Call(window,"ActivateDocument",manager.FindDocument(b)!); HpInput(window).Text="172";
        Assert((bool)Call(window,"SaveWorkspace")! && LordDocument.Load(b).Value("lord_hps_percent")==172 && LordDocument.Load(a).Value("lord_hps_percent")==100,"Saving B wrote A or the hidden work.");
        Call(window,"ActivateDocument",first); Assert(HpInput(window).Text=="unfinished file A","Returning to A lost its raw field.");
        ((System.Windows.Controls.Primitives.ToggleButton)Field(window,"OverviewTab")!).IsChecked=true;
        Assert(((Button)Field(window,"SaveButton")!).IsEnabled && ((TextBlock)Field(Field(window,"OverviewPane")!,"EmptyDescription")!).Text.Contains(a),"Independent overview lost file identity or the save-current command.");
        OpenLoose(window,a.ToUpperInvariant()); Assert(manager.Documents.Count==3 && ReferenceEquals(manager.ActiveDocument,first),"Duplicate document paths created another writer.");
        Call(window,"ActivateProject",manager.Sessions.Single(),null); Assert(HpInput(window).Text=="unfinished project","Opening independent files applied or lost the project draft.");
        Call(window,"ActivateDocument",first);
        Func<string,WorkspaceLeaveChoice> cancel=_=>WorkspaceLeaveChoice.Cancel;
        Assert(!(bool)Call(window,"CloseDocument",first,cancel)! && manager.Documents.Count==3,"Canceling close removed a document.");
        Func<string,WorkspaceLeaveChoice> discard=_=>WorkspaceLeaveChoice.Discard;
        Assert((bool)Call(window,"CloseDocument",first,discard)! && manager.Documents.Count==2 && !Directory.Exists(first.CacheDirectory),"Discarding one independent file affected peer ownership or retained its disposable cache.");
        OpenLoose(window,a); Assert(HpInput(window).Text=="100","Reopening a closed document retained stale input or a lease.");
    }
    private static void Documents06SaveAll(MainWindow window,LordWorkspaceSession session,string root)
    {
        string a=LooseLord(root,"Invalid"),b=LooseLord(root,"Valid"); OpenLoose(window,a); HpInput(window).Text="invalid";
        OpenLoose(window,b); HpInput(window).Text="183"; var manager=Manager(window); var active=manager.ActiveDocument;
        Assert(!(bool)Call(window,"SaveAllProjects")! && ReferenceEquals(manager.ActiveDocument,active) && LordDocument.Load(b).Value("lord_hps_percent")==183,"A failed standalone save prevented a peer saving or switched the active tab.");
        Assert(manager.FindDocument(a)!.Editors.Drafts.Values.Single().Contains("invalid") && ((TextBlock)Field(window,"Status")!).Text.Contains("Invalid"),"Save-all failure lost or misattributed the raw input.");
        var external=LordDocument.Load(b); external.Set(LordSchema.Fields.Single(field=>field.Id=="lord_hps_percent"),199); external.Save(b);
        HpInput(window).Text="177";
        try { Call(window,"SaveWorkspace"); throw new InvalidOperationException("External file was overwritten."); } catch(IOException) { }
        Assert(LordDocument.Load(b).Value("lord_hps_percent")==199 && manager.ActiveDocument!.SourceChanged,"Standalone save ignored its baseline.");
        try { manager.CheckDocumentDestination(manager.FindDocument(a)!,b); throw new InvalidOperationException("Save As targeted another open document."); } catch(IOException) { }
    }
    private static void Documents06Detached(MainWindow window,LordWorkspaceSession session,string root)
    {
        string a=Path.Combine(root,"A.aivjson"),b=Path.Combine(root,"B.aivjson"); CastleDocument.New().Save(a); CastleDocument.New().Save(b);
        OpenLoose(window,a); var first=Manager(window).ActiveDocument!;
        Call(window,"DetachCastle",false); var pinned=Field(window,"detachedEditor")!;
        ((CastleDocument)first.Document).InsertSteps(1,[new CastleStep(25,[2020],false)]);
        OpenLoose(window,b); var second=Manager(window).ActiveDocument!;
        Assert(Field(window,"blueprintWindow") is not null && !ReferenceEquals(pinned,Field(window,"CastlePane")),"Switching an external file closed or rebound the detached editor.");
        Call(window,"ExecuteBlueprintCommand",Enum.Parse(typeof(MainWindow).Assembly.GetType("Nephren.Desktop.BlueprintCommand")!,"Save"));
        Assert(CastleDocument.Load(a).Steps.Count==2 && CastleDocument.Load(b).Steps.Count==1 && ReferenceEquals(Manager(window).ActiveDocument,second),"Detached save wrote the active B instead of pinned A.");
        Call(window,"ExecuteBlueprintCommand",Enum.Parse(typeof(MainWindow).Assembly.GetType("Nephren.Desktop.BlueprintCommand")!,"Undo"));
        Assert(((CastleDocument)first.Document).Steps.Count==1 && ((CastleDocument)second.Document).Steps.Count==1,"Detached undo crossed file ownership.");
        ((Window)Field(window,"blueprintWindow")!).Close();
        Assert(ReferenceEquals(Manager(window).ActiveDocument,second),"Docking changed the active standalone file.");
    }
    private static void Documents06ResumeWriter(string root)
    {
        string theme=File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"TestTheme.xaml")).Replace("x:Class=\"Nephren.Desktop.App\"", "");
        var app=(Application)XamlReader.Parse(theme); app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        string data=Path.Combine(root,"data"); var deploy=new LordDeployment(data); deploy.CreateCustom("Resumed work",LordDocument.Load(Path.Combine(AppContext.BaseDirectory,"Sample.lordjson")),CastleDocument.New());
        string settings=Path.Combine(root,"settings.json"); File.WriteAllText(settings,JsonSerializer.Serialize(new{DataDirectory=data,WorkOffline=true,CheckForUpdates=false}));
        var window=(MainWindow)Activator.CreateInstance(typeof(MainWindow),Hidden,null,[null,settings],null)!;
        UiTask(async()=>await (Task)Call(window,"RestoreWorkbench")!);
        Call(window,"AdoptWorkspace",LordWorkspaceSession.Open(data,deploy.Installed().Single(),Path.Combine(root,"workspaces")),true);
        HpInput(window).Text="resumed project input";
        OpenLoose(window,LooseLord(root,"Restart A")); HpInput(window).Text="resumed independent input";
        string castle=Path.Combine(root,"Restart B.aivjson"); CastleDocument.New().Save(castle); OpenLoose(window,castle);
        var doc=(CastleDocument)Manager(window).ActiveDocument!.Document; doc.InsertSteps(1,[new CastleStep(25,[2020],false)]); doc.AddStage("recovered stage",0,1); doc.Undo();
        Call(Field(window,"CastlePane")!,"RestoreDraft","""{"Brush":{"Type":25,"Steps":[{"Type":25,"Offsets":[3030],"Pause":false}]} ,"Index":0,"Delay":null}""");
        Call(window,"CheckpointBeforeOperation");
        File.WriteAllText(Path.Combine(root,"ready"),"checkpointed"); app.Run();
    }
    private static void Documents06Resume(MainWindow window,LordWorkspaceSession session,string root)
    {
        string fixture=Directory.CreateDirectory(Path.Combine(root,"restart")).FullName;
        var start=new ProcessStartInfo("dotnet") { UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true };
        start.ArgumentList.Add(typeof(DesktopRegression).Assembly.Location); start.ArgumentList.Add("--documents-resume-crash"); start.ArgumentList.Add(fixture);
        using(var child=Process.Start(start)!)
        {
            try
            {
                var timer=Stopwatch.StartNew(); while(!File.Exists(Path.Combine(fixture,"ready")) && !child.HasExited && timer.Elapsed<TimeSpan.FromSeconds(40)) Thread.Sleep(50);
                Assert(File.Exists(Path.Combine(fixture,"ready")),"Resume writer did not checkpoint: "+(child.HasExited ? child.StandardError.ReadToEnd() : "timeout"));
            }
            finally { if(!child.HasExited) child.Kill(entireProcessTree:true); child.WaitForExit(10000); }
        }
        var restored=(MainWindow)Activator.CreateInstance(typeof(MainWindow),Hidden,null,[null,Path.Combine(fixture,"settings.json")],null)!;
        try
        {
            UiTask(async()=>await (Task)Call(restored,"RestoreWorkbench")!); var manager=Manager(restored);
            Assert(manager.Sessions.Count==1 && manager.Documents.Count==2 && manager.ActiveDocument!.Document is CastleDocument,"Restart did not reconstruct the mixed workspace or active file.");
            Assert(manager.ActiveDocument!.Document.CanUndo && manager.ActiveDocument.Document.CanRedo && ((string)Call(Field(restored,"CastlePane")!,"CaptureDraft")!).Contains("3030"),"Restart lost independent history or the pending brush.");
            var behavior=manager.Documents.Single(document=>document.Document is LordDocument); Call(restored,"ActivateDocument",behavior);
            Assert(HpInput(restored).Text=="resumed independent input","Restart lost invalid standalone field text.");
            Call(restored,"ActivateProject",manager.Sessions.Single(),null); Assert(HpInput(restored).Text=="resumed project input","Restart lost the project raw field.");
            foreach(var doc in manager.Documents) doc.Discard(); foreach(var project in manager.Sessions) project.Workspace.Discard();
            Call(restored,"ReleaseAllWorkspaces");
        }
        finally { Call(restored,"ReleaseAllWorkspaces"); restored.Close(); }
    }
    private static void Documents06StateProtection(MainWindow window,LordWorkspaceSession session,string root)
    {
        string path=Path.Combine(root,"resume.json"); var a=new WorkbenchResumeStore(path); var b=new WorkbenchResumeStore(path);
        a.Save(new([],null));
        try { b.Save(new([],Guid.NewGuid())); throw new InvalidOperationException("Resume records allowed concurrent overwriting."); } catch(IOException) { }
        var state=new ConfigurationStore(path); var current=state.Load(); state.Save(current,new JsonObject { ["WorkbenchFormat"]=999 });
        string original=File.ReadAllText(path); var future=new WorkbenchResumeStore(path); Assert(future.Error is not null,"A future workbench record was not protected.");
        try { future.Save(new([],null)); throw new InvalidOperationException("Future workbench state was overwritten."); } catch(IOException) { }
        Assert(File.ReadAllText(path)==original,"A rejected UI-state write changed the source.");
        string valid=LooseLord(root,"Partial"),invalid=Path.Combine(root,"invalid.lordjson"); File.WriteAllText(invalid,"invalid json");
        try { OpenLoose(window,invalid,valid); throw new InvalidOperationException("Batch open omitted the damaged-file report."); } catch(IOException) { }
        Assert(Manager(window).FindDocument(valid) is not null,"One damaged file prevented an independent valid file opening.");
    }
    private static void Documents06NormalResume(MainWindow window,LordWorkspaceSession session,string root)
    {
        string settings=Path.Combine(Directory.CreateDirectory(Path.Combine(root,"normal-resume")).FullName,"settings.json");
        File.WriteAllText(settings,JsonSerializer.Serialize(new{DataDirectory=session.DataDirectory,WorkOffline=true,CheckForUpdates=false}));
        MainWindow NewWindow() => (MainWindow)Activator.CreateInstance(typeof(MainWindow),Hidden,null,[null,settings],null)!;
        var first=NewWindow(); string source=LooseLord(root,"Normal restart");
        UiTask(async()=>await (Task)Call(first,"RestoreWorkbench")!); Call(first,"RefreshLibrary"); OpenLord(first,"Test Lord");
        string projectCache=Manager(first).Sessions.Single().Workspace.CacheDirectory;
        OpenLoose(first,source); UseTemplateFixture(first,root);
        Preview(first,new OriginalLordResource(Baldwin),WorkspacePage.Castle); string cache=Manager(first).Documents.Single().CacheDirectory;
        first.Close(); Assert(Directory.Exists(cache),"Normal app exit deleted the next-start document checkpoint.");
        File.SetLastWriteTimeUtc(Path.Combine(projectCache,"workspace.json"),DateTime.UtcNow.AddDays(-10));
        var second=NewWindow(); UseTemplateFixture(second,root);
        try
        {
            UiTask(async()=>await (Task)Call(second,"RestoreWorkbench")!);
            Assert(Manager(second).Sessions.Count==1 && Manager(second).Documents.Count==1 && CurrentPreview(second).Page==WorkspacePage.Castle && CurrentPreview(second).Identity==Baldwin,"Normal restart lost an aged project cache, external tab, readonly original or active page.");
            Call(second,"CloseTemplatePreview",CurrentPreview(second));
            Assert(Manager(second).ActiveDocument?.Document.FilePath==source,"Closing a resumed original preview did not return to its open document.");
            Call(second,"ReleaseAllWorkspaces");
        }
        finally { Call(second,"ReleaseAllWorkspaces"); second.Close(); }
    }
}
