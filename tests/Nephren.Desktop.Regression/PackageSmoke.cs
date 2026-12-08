using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Automation;
using Nephren.Core;

internal static partial class PackageSmoke
{
    private static SmokeEvidence? activeEvidence;
    internal static void Run(string directory, string commit, string version, string? scenarioFilter = null, int repeat = 1, string? evidenceDirectory = null, string? failStage = null)
    {
        using var dpiContext = new SmokeDpiContext();
        using var pointerContext = new SmokePointerContext();
        directory = Path.GetFullPath(directory);
        string executable = Path.Combine(directory, "Nephren.exe");
        string productVersion = FileVersionInfo.GetVersionInfo(Path.Combine(directory, "Nephren.dll")).ProductVersion ?? "";
        if (productVersion != version + "+" + commit)
            throw new InvalidDataException($"Package version differs from source: {productVersion}");

        string?[] scenarios = [null, "IndustryDemo.lordjson", "IndustryDemo.aivjson", "support", "recovery", "configuration", "protected-configuration", "ignored-recovery", "library", "library-keyboard", "creation", "multi-recovery", "document-resume","document-storage","original-speech"];
        if (repeat is < 1 or > 100 || scenarioFilter is not null && !scenarios.Any(value => (value ?? "startup") == scenarioFilter)) throw new ArgumentException("Invalid package scenario or repeat count.");
        if (failStage is not null and not ("window-ready" or "library-ready" or "input" or "blueprint-open")) throw new ArgumentException("Invalid evidence self-test stage.");
        evidenceDirectory ??= Path.Combine(Path.GetTempPath(), "nephren-smoke-evidence-" + Guid.NewGuid().ToString("N"));
        foreach (var (iteration, scenario) in Enumerable.Range(1, repeat).SelectMany(iteration => scenarios.Where(value => scenarioFilter is null || (value ?? "startup") == scenarioFilter).Select(scenario => (iteration, scenario))))
        {
            string? originalGame=scenario=="original-speech" ? GameLibrary.FindInstallation(null) : null;
            if(scenario=="original-speech" && originalGame is null) { Console.WriteLine("INFO Original speech package scenario not executed: no local game installation.");continue; }
            using var evidence = new SmokeEvidence(evidenceDirectory, scenario ?? "startup", iteration, failStage);
            activeEvidence = evidence;
            evidence.Stage("fixture", new { previousDpiAwareness = dpiContext.PreviousAwareness, dpiAwareness = GetAwarenessFromDpiAwarenessContext(GetThreadDpiAwarenessContext()) });
            string? sample = scenario is "support" or "recovery" or "configuration" or "protected-configuration" or "ignored-recovery" or "library" or "library-keyboard" or "creation" or "multi-recovery" or "document-resume" or "document-storage" or "original-speech" ? null : scenario;
            string root = Directory.CreateTempSubdirectory("nephren-package-smoke-").FullName;
            Process? process = null;
            try
            {
                string settings = Path.Combine(root, "settings.json");
                string data = Path.Combine(root, "data");
                File.WriteAllText(settings, JsonSerializer.Serialize(new { WorkOffline = true, DataDirectory = data }));
                if(scenario == "protected-configuration") File.WriteAllText(settings,"{\"corrupt\":");
                string originalSettings=Hash(settings);
                string? firstLibraryBlueprint=null;
                Dictionary<string,string>? libraryData=null;
                Dictionary<string,string>? externalData=null;
                string? expiredCache=null,futureCache=null;string? futureMetadata=null;
                if(scenario=="original-speech")
                {
                    var deployment=new LordDeployment(data);var lord=LordDocument.Load(Path.Combine(directory,"samples","IndustryDemo.lordjson"));
                    lord.Set(LordSchema.Fields.Single(field=>field.Id=="opponent_type"),26);lord.Set(LordSchema.Fields.Single(field=>field.Id=="opponent_type_for_speech"),26);deployment.CreateCustom("Speech fixture",lord,CastleDocument.New());
                    using var workspace=LordWorkspaceSession.Open(data,deployment.Installed().Single(),Path.Combine(root,"workspaces"));
                    var behavior=workspace.Snapshot.Files.Single(file=>file.Path.EndsWith(".lordjson"));var castle=workspace.Snapshot.Files.Single(file=>file.Path.EndsWith(".aivjson"));
                    workspace.SetPendingState(JsonSerializer.Serialize(new Nephren.Desktop.Workspaces.WorkspaceDraft([],behavior.Id,castle.Id,Nephren.Desktop.Workspaces.WorkspacePage.Behavior)));
                    new Nephren.Desktop.Workspaces.WorkbenchResumeStore(Path.Combine(root,"workbench-v1.json")).Save(new([new(workspace.Id,"project",Cache:workspace.CacheDirectory,Data:data,Name:workspace.Name,Page:Nephren.Desktop.Workspaces.WorkspacePage.Behavior)],workspace.Id));
                    libraryData=Directory.GetFiles(data,"*",SearchOption.AllDirectories).ToDictionary(path=>path,Hash);
                    File.WriteAllText(settings,JsonSerializer.Serialize(new{GamePath=originalGame,WorkOffline=false,DataDirectory=data,CheckForUpdates=false}));
                }
                if(scenario is "document-resume" or "document-storage")
                {
                    string loose=Directory.CreateDirectory(Path.Combine(root,"loose")).FullName;
                    string a=Path.Combine(loose,"Resume A.lordjson"),b=Path.Combine(loose,"Resume B.aivjson");
                    File.Copy(Path.Combine(directory,"samples","IndustryDemo.lordjson"),a); CastleDocument.New().Save(b);
                    using var first=new Nephren.Desktop.Workspaces.DocumentEditSession(LordDocument.Load(a),a,Path.Combine(root,"documents"));
                    using var second=new Nephren.Desktop.Workspaces.DocumentEditSession(CastleDocument.Load(b),b,Path.Combine(root,"documents"));
                    first.Checkpoint(); second.Checkpoint();
                    new Nephren.Desktop.Workspaces.WorkbenchResumeStore(Path.Combine(root,"workbench-v1.json")).Save(new([
                        new(first.Id,"document",first.CacheDirectory,a,Page:Nephren.Desktop.Workspaces.WorkspacePage.Behavior),
                        new(second.Id,"document",second.CacheDirectory,b,Page:Nephren.Desktop.Workspaces.WorkspacePage.Castle)],second.Id));
                    externalData=new(){[a]=Hash(a),[b]=Hash(b)};
                    if(scenario=="document-storage")
                    {
                        expiredCache=Path.Combine(root,"documents",Guid.NewGuid().ToString("N"));
                        futureCache=Path.Combine(root,"documents",Guid.NewGuid().ToString("N"));
                        using(var clean=new DocumentSessionStore(expiredCache)) clean.Write(LordDocument.Load(a));
                        using(var future=new DocumentSessionStore(futureCache)) future.Write(LordDocument.Load(a));
                        File.SetLastWriteTimeUtc(Path.Combine(expiredCache,"document.json"),DateTime.UtcNow.AddDays(-10));
                        string recordPath=Path.Combine(futureCache,"document.json");var record=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(recordPath))!;record["Version"]=999;File.WriteAllText(recordPath,record.ToJsonString());futureMetadata=Hash(recordPath);
                    }
                }
                if(scenario is "library" or "library-keyboard" or "creation")
                {
                    var deployment=new LordDeployment(data);
                    foreach(string name in new[]{"Alpha","Beta"}) deployment.CreateCustom(name,LordDocument.Load(Path.Combine(directory,"samples","IndustryDemo.lordjson")),CastleDocument.New());
                    CastleDocument.New().Save(Path.Combine(deployment.Destination("Alpha",true),"Alpha first.aivjson"));
                    firstLibraryBlueprint=Path.GetFileNameWithoutExtension(new LocalLord("Alpha",true,deployment.Destination("Alpha",true)).Files(".aivjson").First());
                    libraryData=Directory.GetFiles(data,"*",SearchOption.AllDirectories).ToDictionary(path=>path,Hash);
                    File.WriteAllText(settings,JsonSerializer.Serialize(new { WorkOffline=true,DataDirectory=data,LibraryOrders=new Dictionary<string,string[]> { [data]=["custom:Beta","custom:Alpha"] } }));
                }
                if(scenario is "ignored-recovery" or "multi-recovery")
                {
                    string cache=Path.Combine(root,"workspaces");
                    for(int index=0;index<2;index++)
                    {
                        using var draft=LordWorkspaceSession.Create(data,"Ignored "+index,LordDocument.Load(Path.Combine(directory,"samples","IndustryDemo.lordjson")),CastleDocument.New(),cacheRoot:cache);
                        if(scenario == "ignored-recovery") draft.SetPendingState("unsubmitted input");
                        else draft.PutFile("lord/notes.txt",System.Text.Encoding.UTF8.GetBytes("draft "+index));
                    }
                    var ignored=LordWorkspaceSession.SetRecoveryReminders(LordWorkspaceSession.InspectRecoveries(cache),cache,true);
                    if(ignored.Succeeded != 2) throw new IOException("Cannot prepare ignored recovery startup fixture.");
                }
                string? samplePath = sample is null ? null : Path.Combine(directory, "samples", sample);
                string? originalHash = samplePath is null ? null : Hash(samplePath);
                var start = new ProcessStartInfo(executable)
                {
                    WorkingDirectory = directory, UseShellExecute = false,
                    CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden
                };
                start.ArgumentList.Add("--settings");
                start.ArgumentList.Add(settings);
                if (samplePath is not null) start.ArgumentList.Add(samplePath);
                evidence.Stage("launch");
                process = Process.Start(start) ?? throw new IOException("Cannot start packaged Nephren.");
                nint window = WaitForWindow(process, samplePath is null ? null : "IndustryDemo");
                evidence.Window = window;
                evidence.Stage("window-ready");
                if(scenario is "library" or "library-keyboard") CheckLibrary(process,window,firstLibraryBlueprint!, scenario == "library-keyboard");
                if(scenario == "creation") CheckCreation(process,window);
                if(scenario=="document-resume") CheckResumedDocuments(process,window);
                if(scenario=="document-storage") { CheckResumedDocuments(process,window);CheckDocumentStorage(process,window,expiredCache!,futureCache!,futureMetadata!); }
                if(scenario=="original-speech") CheckOriginalSpeech(process,window,root);
                if(scenario == "multi-recovery") CheckMultipleRecovery(process,window);
                if (scenario is "support" or "recovery" or "configuration")
                {
                    var rootElement = AutomationElement.FromHandle(window);
                    var button = rootElement.FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.AutomationIdProperty,scenario switch { "support"=>"SupportButton","recovery"=>"RecoveryCenterButton",_=>"ConfigurationButton" }))
                        ?? throw new IOException("Packaged public entry is missing: "+scenario);
                    ((InvokePattern)button.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
                    nint help = WaitForPublicDialog(process,scenario switch { "support"=>"Nephren 帮助与环境","recovery"=>"Nephren 恢复中心",_=>"Nephren 配置备份与恢复" },
                        scenario switch { "support"=>"环境检查","recovery"=>"导入备份",_=>null });
                    if (!PostMessage(help,0x0010,0,0)) throw new IOException("Cannot close packaged help.");
                }
                if (!PostMessage(window, 0x0010, 0, 0)) throw new IOException("Cannot close packaged Nephren.");
                if(scenario is "multi-recovery" or "original-speech")
                {
                    nint confirm=WaitForNamedWindow(process,"未保存的作品");
                    if(!PostMessage(confirm,0x0111,7,0)) throw new IOException("Cannot discard packaged recovery fixture copies.");
                }
                if (!process.WaitForExit(10_000)) throw new TimeoutException("Packaged Nephren did not close cleanly.");
                if (process.ExitCode != 0) throw new IOException($"Packaged Nephren exited with code {process.ExitCode}.");
                if (samplePath is not null && Hash(samplePath) != originalHash)
                    throw new IOException("Opening a packaged sample modified its contents.");
                if(scenario == "protected-configuration" && Hash(settings) != originalSettings) throw new IOException("Packaged exit overwrote a corrupt protected configuration.");
                if(scenario == "ignored-recovery" && (LordWorkspaceSession.Recoverable(Path.Combine(root,"workspaces")).Count != 2 || LordWorkspaceSession.PendingRecoveryReminders(Path.Combine(root,"workspaces")).Count != 0))
                    throw new IOException("Packaged startup/exit changed ignored drafts or their reminder state.");
                if (scenario is not ("library" or "library-keyboard" or "creation" or "original-speech") && Directory.Exists(data) && Directory.EnumerateFiles(data, "*", SearchOption.AllDirectories).Any())
                    throw new IOException("Offline package smoke unexpectedly installed game data.");
                if(libraryData is not null && (Directory.GetFiles(data,"*",SearchOption.AllDirectories).Length != libraryData.Count || libraryData.Any(pair=>!File.Exists(pair.Key) || Hash(pair.Key) != pair.Value)))
                    throw new IOException("Packaged library browsing modified installed data.");
                if(externalData is not null && (externalData.Any(pair=>Hash(pair.Key)!=pair.Value) || new Nephren.Desktop.Workspaces.WorkbenchResumeStore(Path.Combine(root,"workbench-v1.json")).Read().Items.Count!=2))
                    throw new IOException("Packaged document resume changed source files or lost its reopened tabs on exit.");
                evidence.Stage("verified-and-closed");
                evidence.Complete();
                Console.WriteLine("PASS Packaged "+(scenario=="original-speech" ? "installed-game " : "offline ") + (scenario ?? "first startup") + (repeat > 1 ? " #" + iteration : ""));
            }
            catch (Exception error)
            {
                evidence.Fail(process, root, error);
                throw;
            }
            finally
            {
                activeEvidence = null;
                if (process is not null)
                {
                    if (!process.HasExited) { process.Kill(entireProcessTree: true); process.WaitForExit(5_000); }
                    process.Dispose();
                }
                // This is the absolute, newly created fixture directory, never a user-selected path.
                if (Path.GetFileName(root).StartsWith("nephren-package-smoke-", StringComparison.Ordinal))
                    Directory.Delete(root, recursive: true);
            }
        }
    }

    private static nint WaitForNamedWindow(Process process,string name)
    {
        var timer=Stopwatch.StartNew();
        while(timer.Elapsed<TimeSpan.FromSeconds(15))
        {
            nint found=0;
            EnumWindows((handle,_)=>
            {
                GetWindowThreadProcessId(handle,out uint owner);
                if(owner==process.Id)
                {
                    var title=new StringBuilder(512); GetWindowText(handle,title,title.Capacity);
                    if(title.ToString()==name) found=handle;
                }
                return found==0;
            },0);
            if(found!=0) return found;
            if(process.HasExited) throw new IOException("Packaged process exited while waiting for "+name);
            Thread.Sleep(100);
        }
        throw new TimeoutException("Packaged dialog did not open: "+name);
    }
    private static void CheckMultipleRecovery(Process process,nint window)
    {
        for(int index=0;index<2;index++)
        {
            var main=AutomationElement.FromHandle(window);
            var open=main.FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.AutomationIdProperty,"RecoveryCenterButton"))!;
            ((InvokePattern)open.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            nint handle=WaitForPublicDialog(process,"Nephren 恢复中心","导入备份");
            var timer=Stopwatch.StartNew(); bool restored=false;
            while(timer.Elapsed<TimeSpan.FromSeconds(15))
            {
                var center=AutomationElement.FromHandle(handle);
                var list=center.FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.NameProperty,"工作区恢复记录"));
                var item=list?.FindAll(TreeScope.Children,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.ListItem))
                    .Cast<AutomationElement>().FirstOrDefault(row=>row.Current.Name.StartsWith("Ignored "+index+" ·"));
                if(item is not null)
                {
                    ((SelectionItemPattern)item.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
                    var name=center.FindFirst(TreeScope.Descendants,new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Edit),new PropertyCondition(AutomationElement.NameProperty,"恢复副本名称")))!;
                    ((ValuePattern)name.GetCurrentPattern(ValuePattern.Pattern)).SetValue("Restored "+index);
                    var restore=center.FindFirst(TreeScope.Descendants,new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Button),new PropertyCondition(AutomationElement.NameProperty,"恢复所选记录")))!;
                    if(restore.Current.IsEnabled) { ((InvokePattern)restore.GetCurrentPattern(InvokePattern.Pattern)).Invoke(); restored=true; break; }
                }
                Thread.Sleep(100);
            }
            if(!restored) throw new TimeoutException("Packaged recovery record was not selectable.");
            timer.Restart(); bool ready=false;
            while(timer.Elapsed<TimeSpan.FromSeconds(20))
            {
                main=AutomationElement.FromHandle(window);
                if(main.Current.IsEnabled)
                {
                    var titles=main.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Button)).Cast<AutomationElement>().Select(button=>button.Current.Name).ToArray();
                    if(Enumerable.Range(0,index+1).All(number=>titles.Any(title=>title.StartsWith("Restored "+number)))) { ready=true; break; }
                }
                if(process.HasExited) throw new IOException("Packaged process exited during multi-work recovery.");
                Thread.Sleep(100);
            }
            if(!ready) throw new TimeoutException("Packaged multi-work recovery did not retain all prior tabs.");
        }
        activeEvidence?.Stage("multiple-workspaces-recovered",new { opened=2,implicitPublication=false });
    }

    private static void CheckOriginalSpeech(Process process,nint window,string fixture)
    {
        var timer=Stopwatch.StartNew();bool opened=false;
        while(timer.Elapsed<TimeSpan.FromSeconds(20))
        {
            var categories=AutomationElement.FromHandle(window).FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.AutomationIdProperty,"CategoryList"))
                .Cast<AutomationElement>().FirstOrDefault(element=>!element.Current.IsOffscreen);
            var row=categories?.FindAll(TreeScope.Children,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.ListItem)).Cast<AutomationElement>()
                .FirstOrDefault(element=>element.Current.Name.Contains("语音与媒体") || element.FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.NameProperty,"语音与媒体")) is not null);
            if(row is not null) { ((SelectionItemPattern)row.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();opened=true;break; }Thread.Sleep(100);
        }
        if(!opened) throw new IOException("Packaged speech category could not be opened.");
        timer.Restart();AutomationElement? fill=null;
        while(timer.Elapsed<TimeSpan.FromSeconds(20))
        {
            fill=AutomationElement.FromHandle(window).FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.AutomationIdProperty,"ApplyOriginalButton"));
            if(fill?.Current.IsEnabled==true && !fill.Current.IsOffscreen) break;Thread.Sleep(100);
        }
        if(fill?.Current.IsEnabled!=true) throw new IOException("Packaged original speech did not become available.");
        AutomationElement Subtitle()=>AutomationElement.FromHandle(window).FindFirst(TreeScope.Descendants,new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Edit),new PropertyCondition(AutomationElement.NameProperty,"字幕 · 挑衅玩家 1"))) ?? throw new IOException("Packaged subtitle editor is missing.");
        ((ValuePattern)Subtitle().GetCurrentPattern(ValuePattern.Pattern)).SetValue("P0 original raw subtitle");
        var apply=Task.Run(()=>((InvokePattern)fill.GetCurrentPattern(InvokePattern.Pattern)).Invoke());
        nint confirm=WaitForNamedWindow(process,"应用原版领主");
        if(!PostMessage(confirm,0x0111,6,0)) throw new IOException("Cannot confirm packaged media apply.");
        apply.GetAwaiter().GetResult();
        timer.Restart();int staged=0;
        while(timer.Elapsed<TimeSpan.FromSeconds(20))
        {
            staged=Directory.GetFiles(Path.Combine(fixture,"workspaces"),"TAUNT1.wav",SearchOption.AllDirectories).Length;
            if(staged>0 && AutomationElement.FromHandle(window).Current.IsEnabled) break;Thread.Sleep(100);
        }
        string installedMedia=Path.Combine(fixture,"data","CustomMedia","Speech fixture");
        if(staged!=1 || Directory.GetFiles(Path.Combine(fixture,"workspaces"),"angry.webm",SearchOption.AllDirectories).Length!=1 || Directory.GetFiles(Path.Combine(fixture,"workspaces"),"text.txt",SearchOption.AllDirectories).Length!=1 || Directory.Exists(installedMedia) && Directory.EnumerateFiles(installedMedia,"*",SearchOption.AllDirectories).Any()) throw new IOException("Packaged original speech was not staged separately from installed files.");
        activeEvidence?.Stage("original-speech-staged-from-local-install",new{staged=true,implicitSave=false});
        var clear=AutomationElement.FromHandle(window).FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.AutomationIdProperty,"ClearSpeechButton"))!;
        var clearing=Task.Run(()=>((InvokePattern)clear.GetCurrentPattern(InvokePattern.Pattern)).Invoke());
        nint clearConfirm=WaitForNamedWindow(process,"清空语音");
        if(!PostMessage(clearConfirm,0x0111,6,0)) throw new IOException("Cannot confirm packaged speech clear.");
        clearing.GetAwaiter().GetResult();timer.Restart();
        while(timer.Elapsed<TimeSpan.FromSeconds(20) && (Directory.GetFiles(Path.Combine(fixture,"workspaces"),"*.wav",SearchOption.AllDirectories).Length>0 || !AutomationElement.FromHandle(window).Current.IsEnabled)) Thread.Sleep(100);
        if(Directory.GetFiles(Path.Combine(fixture,"workspaces"),"*.wav",SearchOption.AllDirectories).Length!=0 || Directory.GetFiles(Path.Combine(fixture,"workspaces"),"angry.webm",SearchOption.AllDirectories).Length!=1 || Directory.GetFiles(Path.Combine(fixture,"workspaces"),"text.txt",SearchOption.AllDirectories).Length!=1) throw new IOException("Packaged clear changed other media or retained speech.");
        var undo=AutomationElement.FromHandle(window).FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.AutomationIdProperty,"UndoButton"))!;
        ((InvokePattern)undo.GetCurrentPattern(InvokePattern.Pattern)).Invoke();timer.Restart();
        while(timer.Elapsed<TimeSpan.FromSeconds(15) && Directory.GetFiles(Path.Combine(fixture,"workspaces"),"TAUNT1.wav",SearchOption.AllDirectories).Length!=1) Thread.Sleep(100);
        if(Directory.GetFiles(Path.Combine(fixture,"workspaces"),"TAUNT1.wav",SearchOption.AllDirectories).Length!=1) throw new IOException("Packaged clear undo did not restore speech.");
        activeEvidence?.Stage("whole-media-applied-speech-cleared-and-undone",new{expressions=true,subtitles=true,implicitSave=false});
        ((InvokePattern)AutomationElement.FromHandle(window).FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.AutomationIdProperty,"UndoButton")).GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        timer.Restart();bool restoredInput=false;
        while(timer.Elapsed<TimeSpan.FromSeconds(15))
        {
            restoredInput=((ValuePattern)Subtitle().GetCurrentPattern(ValuePattern.Pattern)).Current.Value=="P0 original raw subtitle";
            if(restoredInput && Directory.GetFiles(Path.Combine(fixture,"workspaces"),"TAUNT1.wav",SearchOption.AllDirectories).Length==0) break;Thread.Sleep(100);
        }
        if(!restoredInput || Directory.GetFiles(Path.Combine(fixture,"workspaces"),"TAUNT1.wav",SearchOption.AllDirectories).Length!=0) throw new IOException("Packaged media undo did not restore its raw subtitle and files together.");
        ((InvokePattern)AutomationElement.FromHandle(window).FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.AutomationIdProperty,"RedoButton")).GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        timer.Restart();while(timer.Elapsed<TimeSpan.FromSeconds(15) && Directory.GetFiles(Path.Combine(fixture,"workspaces"),"TAUNT1.wav",SearchOption.AllDirectories).Length!=1) Thread.Sleep(100);
        if(Directory.GetFiles(Path.Combine(fixture,"workspaces"),"TAUNT1.wav",SearchOption.AllDirectories).Length!=1 || ((ValuePattern)Subtitle().GetCurrentPattern(ValuePattern.Pattern)).Current.Value=="P0 original raw subtitle") throw new IOException("Packaged media redo retained the superseded raw subtitle.");
        activeEvidence?.Stage("p0-media-and-raw-subtitle-undone-and-redone",new{restoredInput=true,implicitSave=false});
    }
    private static void CheckDocumentStorage(Process process,nint window,string expired,string future,string original)
    {
        static AutomationElement? Named(nint handle,string name)=>AutomationElement.FromHandle(handle).FindFirst(TreeScope.Descendants,
            new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Button),new PropertyCondition(AutomationElement.NameProperty,name)));
        ((InvokePattern)(Named(window,"设置") ?? throw new IOException("Packaged settings entry missing.")).GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        nint settings=WaitForNamedWindow(process,"Nephren 设置");
        var timer=Stopwatch.StartNew();AutomationElement? open=null;
        while(timer.Elapsed<TimeSpan.FromSeconds(15))
        { open=Named(settings,"存储空间…");if(open?.Current.IsEnabled==true) break;Thread.Sleep(100); }
        ((InvokePattern)(open ?? throw new IOException("Packaged storage entry missing.")).GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        nint storage=WaitForNamedWindow(process,"存储空间");timer.Restart();bool ready=false;
        while(timer.Elapsed<TimeSpan.FromSeconds(15))
        {
            var root=AutomationElement.FromHandle(storage);
            ready=root.Current.IsEnabled && root.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Text)).Cast<AutomationElement>()
                .Any(element=>element.Current.Name.Contains("独立文件缓存：") && element.Current.Name.Contains("预计可释放："));
            if(ready) break;Thread.Sleep(100);
        }
        if(!ready) throw new IOException("Packaged independent cache preview did not become ready.");
        ((InvokePattern)(Named(storage,"清理无用缓存") ?? throw new IOException("Packaged cleanup command missing.")).GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        timer.Restart();
        while(timer.Elapsed<TimeSpan.FromSeconds(15) && (Directory.Exists(expired) || !AutomationElement.FromHandle(storage).Current.IsEnabled)) Thread.Sleep(100);
        if(Directory.Exists(expired) || !Directory.Exists(future) || Hash(Path.Combine(future,"document.json"))!=original) throw new IOException("Packaged cache maintenance deleted protected evidence or retained its verified candidate.");
        if(!PostMessage(storage,0x0010,0,0)) throw new IOException("Cannot close packaged storage.");
        timer.Restart();while(timer.Elapsed<TimeSpan.FromSeconds(10) && !AutomationElement.FromHandle(settings).Current.IsEnabled) Thread.Sleep(100);
        if(!PostMessage(settings,0x0010,0,0)) throw new IOException("Cannot close packaged settings.");
        activeEvidence?.Stage("document-cache-preview-clean-retain-future",new { expiredRemoved=true,futureUnchanged=true });
    }
    private static void CheckCreation(Process process,nint window)
    {
        AutomationElement? Find(string id) => AutomationElement.FromHandle(window).FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.AutomationIdProperty,id));
        var open=Find("NewLordButton") ?? throw new IOException("Packaged new-lord entry is missing.");
        ((InvokePattern)open.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        var timer=Stopwatch.StartNew(); bool named=false;
        while(timer.Elapsed<TimeSpan.FromSeconds(20))
        {
            if(process.HasExited) throw new IOException("Packaged creation exited unexpectedly.");
            var name=Find("LordName"); var create=Find("Create");
            if(name is not null && !name.Current.IsOffscreen && !named)
            { ((ValuePattern)name.GetCurrentPattern(ValuePattern.Pattern)).SetValue("Smoke Created"); named=true; }
            if(named && create?.Current.IsEnabled==true && !create.Current.IsOffscreen)
            {
                var fullscreen=Find("PreviewFullscreenButton") ?? throw new IOException("Packaged creation fullscreen entry is missing.");
                ((InvokePattern)fullscreen.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
                var popupTimer=Stopwatch.StartNew();nint popup=0;
                while(popupTimer.Elapsed<TimeSpan.FromSeconds(10) && popup==0)
                {
                    EnumWindows((handle,_)=>
                    {
                        GetWindowThreadProcessId(handle,out uint owner);var title=new StringBuilder(512);GetWindowText(handle,title,title.Capacity);
                        if(owner==process.Id && title.ToString().Contains("起始城堡预览 · Nephren")) popup=handle;
                        return popup==0;
                    },0);
                    if(popup==0) Thread.Sleep(100);
                }
                if(popup==0) throw new IOException("Packaged creation preview did not open.");
                AutomationElement? PreviewEntry(string id)=>AutomationElement.FromHandle(popup).FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.AutomationIdProperty,id));
                popupTimer.Restart();AutomationElement? exitFullscreen=null;
                while(popupTimer.Elapsed<TimeSpan.FromSeconds(10))
                {
                    exitFullscreen=PreviewEntry("FullscreenButton");
                    if(exitFullscreen?.Current.Name=="退出全屏 F11" && !exitFullscreen.Current.IsOffscreen) break;
                    Thread.Sleep(100);
                }
                if(exitFullscreen?.Current.Name!="退出全屏 F11") throw new IOException("Packaged preview did not enter fullscreen.");
                ((InvokePattern)exitFullscreen.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
                var back=PreviewEntry("ReturnButton") ?? throw new IOException("Packaged preview return entry is missing.");
                ((InvokePattern)back.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
                if(Find("LordName")?.GetCurrentPattern(ValuePattern.Pattern) is not ValuePattern preserved || preserved.Current.Value!="Smoke Created")
                    throw new IOException("Packaged preview lost the creation form.");
                activeEvidence?.Stage("creation-independent-preview-fullscreen-return",new { name="Smoke Created",formPreserved=true });
                var cancel=Find("Cancel") ?? throw new IOException("Packaged creation cancel entry is missing.");
                ((InvokePattern)cancel.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
                activeEvidence?.Stage("creation-preview-and-cancel",new { name="Smoke Created",ready=true });
                return;
            }
            Thread.Sleep(100);
        }
        throw new TimeoutException("Packaged creation previews did not become ready.");
    }
    private static void CheckResumedDocuments(Process process,nint window)
    {
        foreach(string name in new[]{"Resume A.lordjson","Resume B.aivjson"})
        {
            var timer=Stopwatch.StartNew(); bool selected=false,ready=false;
            while(timer.Elapsed<TimeSpan.FromSeconds(20))
            {
                var root=AutomationElement.FromHandle(window);
                var button=root.FindFirst(TreeScope.Descendants,new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Button),new PropertyCondition(AutomationElement.NameProperty,name)));
                if(button is not null && !selected) { ((InvokePattern)button.GetCurrentPattern(InvokePattern.Pattern)).Invoke(); selected=true; }
                var title=root.FindFirst(TreeScope.Descendants,new AndCondition(new PropertyCondition(AutomationElement.AutomationIdProperty,"DocumentName"),new PropertyCondition(AutomationElement.NameProperty,Path.GetFileNameWithoutExtension(name))));
                if(selected && title?.Current.IsOffscreen==false) { ready=true; break; }
                if(process.HasExited) throw new IOException("Packaged document session exited unexpectedly.");
                Thread.Sleep(100);
            }
            if(!ready) throw new TimeoutException("Packaged document session did not restore and activate "+name);
        }
        activeEvidence?.Stage("independent-document-tabs-restored",new{documents=2,sourceWrites=0});
    }
    private static nint WaitForPublicDialog(Process process,string expectedTitle,string? expectedTab)
    {
        var timeout = Stopwatch.StartNew();
        while (timeout.Elapsed < TimeSpan.FromSeconds(15))
        {
            nint found = 0;
            EnumWindows((window,_)=>
            {
                GetWindowThreadProcessId(window,out uint owner);
                if (owner != process.Id) return true;
                var title = new StringBuilder(512); GetWindowText(window,title,title.Capacity);
                if (title.ToString() == expectedTitle) found = window;
                return found == 0;
            },0);
            if (found != 0)
            {
                try
                {
                    var help = AutomationElement.FromHandle(found);
                    bool ready=expectedTab is null ? help.FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.NameProperty,"当前配置路径")) is not null :
                        help.FindFirst(TreeScope.Descendants,new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.TabItem),new PropertyCondition(AutomationElement.NameProperty,expectedTab))) is not null;
                    if(ready && help.Current.IsEnabled) return found;
                }
                catch (ElementNotAvailableException) { }
            }
            if (process.HasExited) throw new IOException("Packaged process exited while opening help.");
            Thread.Sleep(150);
        }
        throw new TimeoutException("Packaged help did not become accessible.");
    }
    private static AutomationElement[] LibraryRows(nint window)
    {
        var library=AutomationElement.FromHandle(window).FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.AutomationIdProperty,"LibraryList"));
        return library?.FindAll(TreeScope.Children,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.ListItem)).Cast<AutomationElement>().ToArray() ?? [];
    }
    private static void CheckLibrary(Process process,nint window,string expectedBlueprint, bool keyboard = false)
    {
        if (!keyboard && !SetWindowPos(window, (nint)(-1), 0, 0, 0, 0, 0x0053)) throw new IOException("Cannot expose the test window for mouse hit-testing.");
        var timer=Stopwatch.StartNew(); AutomationElement[] rows=[];
        System.Windows.Rect previous = System.Windows.Rect.Empty;
        int stable = 0;
        while(timer.Elapsed < TimeSpan.FromSeconds(15))
        {
            rows=LibraryRows(window);
            if(rows.Length == 2 && rows.All(row=>row.Current.IsEnabled && !row.Current.IsOffscreen && row.Current.BoundingRectangle.Width > 0 && row.Current.BoundingRectangle.Height > 0))
            {
                var bounds = rows[1].Current.BoundingRectangle;
                stable = bounds == previous ? stable + 1 : 1;
                previous = bounds;
                if (stable >= 3) break;
            }
            else stable = 0;
            if(process.HasExited) throw new IOException("Packaged library closed before testing."); Thread.Sleep(100);
        }
        if (stable < 3) throw new TimeoutException("Packaged library rows did not reach a stable visible layout.");
        if(!rows.Select(row=>row.Current.Name).SequenceEqual(new[]{"Beta","Alpha"})) throw new IOException("Packaged library did not load its saved order.");
        activeEvidence?.Stage("library-ready", new { rows = rows.Select(row => new { row.Current.Name, Bounds = row.Current.BoundingRectangle.ToString() }).ToArray(), dpi = GetDpiForWindow(window) });
        var rect=rows[1].Current.BoundingRectangle;
        var point=new NativePoint { X=(int)(rect.Left+rect.Width/2),Y=(int)(rect.Top+rect.Height/2) };
        if(!ScreenToClient(window,ref point)) throw new IOException("Cannot locate packaged library row.");
        nint coordinate=(nint)((point.Y<<16)|(point.X&0xFFFF));
        activeEvidence?.Stage("input", new { keyboard, point.X, point.Y, expectedBlueprint });
        if (keyboard)
        {
            ((SelectionItemPattern)rows[1].GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
            rows[1].SetFocus();
            Send(window,0x0100,0x0D,0); Send(window,0x0101,0x0D,0);
        }
        else
        {
            int screenX = (int)(rect.Left + rect.Width / 2), screenY = (int)(rect.Top + rect.Height / 2);
            bool moved = SetPhysicalCursorPos(screenX, screenY);
            GetPhysicalCursorPos(out var cursor);
            nint hitWindow = WindowFromPoint(cursor);
            activeEvidence?.Stage("mouse-hit-test", new { moved, cursor.X, cursor.Y, target = window.ToInt64(), hit = hitWindow.ToInt64() });
            if (!moved || hitWindow != window) throw new IOException("The desktop cannot provide mouse hit-testing over the package window.");
            // WPF rejects inactive-provider input unless the physical cursor is over
            // its HWND. Posting button messages alone depends on an unrelated cursor.
            Send(window,0x0200,0,coordinate);
            Send(window,0x0201,1,coordinate); Send(window,0x0202,0,coordinate);
            Send(window,0x0203,1,coordinate); Send(window,0x0202,0,coordinate);
        }
        timer.Restart();
        bool blueprintPageSelected = false;
        while(timer.Elapsed < TimeSpan.FromSeconds(15))
        {
            var root=AutomationElement.FromHandle(window);
            var project=root.FindFirst(TreeScope.Descendants,new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Button),new PropertyCondition(AutomationElement.NameProperty,"Alpha")));
            if(project is not null && !blueprintPageSelected)
            {
                var castleTab=root.FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.AutomationIdProperty,"CastleTab"));
                if(castleTab is not null) { ((SelectionItemPattern)castleTab.GetCurrentPattern(SelectionItemPattern.Pattern)).Select(); blueprintPageSelected=true; }
            }
            var blueprint=root.FindFirst(TreeScope.Descendants,new AndCondition(new PropertyCondition(AutomationElement.AutomationIdProperty,"DocumentName"),new PropertyCondition(AutomationElement.NameProperty,expectedBlueprint)));
            if(project is not null && blueprint?.Current.IsOffscreen == false)
            {
                activeEvidence?.Stage("blueprint-open", new { title = project.Current.Name, files = blueprint.Current.Name });
                if(!LibraryRows(window).Select(row=>row.Current.Name).SequenceEqual(new[]{"Beta","Alpha"})) throw new IOException("Packaged double-click reordered the library.");
                return;
            }
            if(process.HasExited) throw new IOException("Packaged library closed during opening."); Thread.Sleep(150);
        }
        throw new TimeoutException("Packaged double-click did not open the first blueprint.");
    }

    private static nint WaitForWindow(Process process, string? expectedDocument)
    {
        var timeout = Stopwatch.StartNew();
        while (timeout.Elapsed < TimeSpan.FromSeconds(25))
        {
            if (process.HasExited) throw new IOException($"Packaged Nephren exited before startup: {process.ExitCode}.");
            nint found = 0;
            EnumWindows((window, _) =>
            {
                GetWindowThreadProcessId(window, out uint owner);
                if (owner != process.Id) return true;
                var title = new StringBuilder(512);
                GetWindowText(window, title, title.Capacity);
                if (title.ToString().StartsWith("Nephren", StringComparison.Ordinal)) found = window;
                return found == 0;
            }, 0);
            if (found != 0)
            {
                try
                {
                    var element = AutomationElement.FromHandle(found);
                    if (expectedDocument is null)
                    {
                        var open = element.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, "OpenButton"));
                        if (element.Current.IsEnabled && open is not null && open.Current.IsEnabled && !open.Current.IsOffscreen)
                            return found;
                    }
                    else if (element.Current.IsEnabled && element.FindFirst(TreeScope.Descendants, new AndCondition(
                                 new PropertyCondition(AutomationElement.AutomationIdProperty, "DocumentName"),
                                 new PropertyCondition(AutomationElement.NameProperty, expectedDocument))) is not null)
                        return found;
                }
                catch (ElementNotAvailableException) { }
            }
            Thread.Sleep(150);
        }
        throw new TimeoutException($"Packaged window or document did not become accessible: {expectedDocument ?? "first startup"}.");
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    private delegate bool WindowCallback(nint window, nint parameter);
    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X; public int Y; }
    [DllImport("user32.dll")] private static extern bool ScreenToClient(nint window,ref NativePoint point);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, nint parameter);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint window, StringBuilder title, int length);
    [DllImport("user32.dll")] private static extern bool PostMessage(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool SetPhysicalCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern bool GetPhysicalCursorPos(out NativePoint point);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(NativePoint point);
    private sealed class SmokePointerContext : IDisposable
    {
        private readonly NativePoint position;
        private readonly bool captured;
        internal SmokePointerContext() { captured = GetPhysicalCursorPos(out position); }
        public void Dispose() { if (captured) SetPhysicalCursorPos(position.X, position.Y); }
    }
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll")] private static extern nint GetThreadDpiAwarenessContext();
    [DllImport("user32.dll")] private static extern int GetAwarenessFromDpiAwarenessContext(nint context);
    private sealed class SmokeDpiContext : IDisposable
    {
        private readonly nint previous;
        internal int PreviousAwareness { get; }
        internal SmokeDpiContext()
        {
            PreviousAwareness = GetAwarenessFromDpiAwarenessContext(GetThreadDpiAwarenessContext());
            // UI Automation rectangles are physical pixels. ScreenToClient must run
            // with the same per-monitor awareness as the packaged WPF window.
            previous = SetThreadDpiAwarenessContext((nint)(-4));
            if (previous == 0) throw new IOException("Cannot establish per-monitor DPI coordinates for package interaction.");
        }
        public void Dispose() => SetThreadDpiAwarenessContext(previous);
    }
    private static void Send(nint window, uint message, nint wParam, nint lParam)
    {
        if (!PostMessage(window, message, wParam, lParam)) throw new IOException($"Cannot post input message 0x{message:X}: {Marshal.GetLastWin32Error()}");
    }
}
