using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Markup;
using Nephren.Core;
using Nephren.Desktop;
using Nephren.Desktop.Workspaces;

internal static partial class DesktopRegression
{
    private sealed record PhaseSample(string Phase,double Milliseconds,long AllocatedBytes,long ManagedBytes,long PrivateBytes,long WorkingSetBytes,long CacheBytes,IReadOnlyList<WorkflowTiming> Breakdown);
    private static void MeasureWorkbench(string output,bool skipSoak=false)
    {
        output=Path.GetFullPath(output);
        if(Directory.Exists(output) || File.Exists(output)) throw new IOException("Choose a new measurement directory.");
        Directory.CreateDirectory(output);var runs=new List<JsonElement>();
        foreach(int files in new[]{1,5,10})
            for(int iteration=1;iteration<=3;iteration++)
            {
                string result=Path.Combine(output,$"files-{files}-run-{iteration}.json");
                var start=new ProcessStartInfo("dotnet") { UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=System.Text.Encoding.UTF8,StandardErrorEncoding=System.Text.Encoding.UTF8 };
                start.ArgumentList.Add(typeof(DesktopRegression).Assembly.Location);start.ArgumentList.Add("--measure-workbench-case");start.ArgumentList.Add(result);start.ArgumentList.Add(files.ToString());
                if(skipSoak) start.ArgumentList.Add("--skip-soak");
                using var process=Process.Start(start)!;Task<string> stdout=process.StandardOutput.ReadToEndAsync(),stderr=process.StandardError.ReadToEndAsync();
                if(!process.WaitForExit(300_000)) { process.Kill(true);throw new TimeoutException("Workbench measurement child did not complete."); }
                if(process.ExitCode!=0) throw new IOException(stdout.GetAwaiter().GetResult()+stderr.GetAwaiter().GetResult());
                using var json=JsonDocument.Parse(File.ReadAllText(result));runs.Add(json.RootElement.Clone());
                Console.WriteLine($"MEASURE fresh process, independent files={files}, run={iteration}: {result}");
            }
        var summaries=runs.GroupBy(run=>run.GetProperty("independentFiles").GetInt32()).Select(group=>new
        {
            independentFiles=group.Key,totalTabs=group.First().GetProperty("totalTabs").GetInt32(),
            phases=group.SelectMany(run=>run.GetProperty("samples").EnumerateArray()).GroupBy(sample=>sample.GetProperty("phase").GetString()).Select(phase=>new
            {
                phase=phase.Key,samples=phase.Count(),medianMs=Percentile(phase.Select(sample=>sample.GetProperty("milliseconds").GetDouble()),.5),
                p95Ms=Percentile(phase.Select(sample=>sample.GetProperty("milliseconds").GetDouble()),.95),
                medianAllocatedBytes=Percentile(phase.Select(sample=>(double)sample.GetProperty("allocatedBytes").GetInt64()),.5),
                maximumManagedBytes=phase.Max(sample=>sample.GetProperty("managedBytes").GetInt64()),
                maximumPrivateBytes=phase.Max(sample=>sample.GetProperty("privateBytes").GetInt64()),
                maximumWorkingSetBytes=phase.Max(sample=>sample.GetProperty("workingSetBytes").GetInt64()),
                breakdown=phase.SelectMany(sample=>sample.GetProperty("breakdown").EnumerateArray()).GroupBy(step=>step.GetProperty("phase").GetString())
                    .Select(steps=>new{phase=steps.Key,calls=steps.Count(),totalMs=steps.Sum(step=>step.GetProperty("milliseconds").GetDouble())}).ToArray()
            }).ToArray()
        }).ToArray();
        File.WriteAllText(Path.Combine(output,"workbench-performance.json"),JsonSerializer.Serialize(new
        {
            schemaVersion=1,createdUtc=DateTime.UtcNow,version=typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
            runtime=Environment.Version.ToString(),os=Environment.OSVersion.ToString(),processors=Environment.ProcessorCount,processArchitecture=System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
            scope="Offline synthetic fixtures; each case runs in a fresh process. OS file cache is not purged. Startup excludes process launch/runtime initialization. No native artwork, cross-screen or full-game performance claim.",
            allocation="Process-wide allocation includes opt-in tracing and background work. Breakdown durations are inclusive and overlap; do not add parent and child timings. Working set/private memory are observations.",
            releaseChecks=runs.All(run=>run.GetProperty("releasedObjects").GetInt32()==run.GetProperty("trackedObjects").GetInt32() && run.GetProperty("cacheDirectoriesAfterLoops").GetInt32()==run.GetProperty("cacheDirectoriesBeforeLoops").GetInt32()),
            summaries,runs
        },new JsonSerializerOptions { WriteIndented=true }));
        Console.WriteLine("PASS Multi-tab measurements include fresh startup mixed opening activation recovery batch save and bounded release");
    }
    private static double Percentile(IEnumerable<double> values,double percentile) { var sorted=values.Order().ToArray();return sorted[Math.Clamp((int)Math.Ceiling(sorted.Length*percentile)-1,0,sorted.Length-1)]; }
    private static void MeasureWorkbenchCase(string output,int count,bool skipSoak=false)
    {
        if(count is <1 or >20 || File.Exists(output)) throw new ArgumentException("Invalid measurement case.");
        string fixtureRoot=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!,"fixtures");
        string root=Directory.CreateDirectory(Path.Combine(fixtureRoot,"case-"+Guid.NewGuid().ToString("N"))).FullName;
        bool succeeded=false;string phaseName="setup";
        var fileEvents=new System.Collections.Concurrent.ConcurrentQueue<object>();
        using var watcher=new FileSystemWatcher(root) { IncludeSubdirectories=true,NotifyFilter=NotifyFilters.FileName|NotifyFilters.DirectoryName };
        void Deleted(object sender,FileSystemEventArgs e)
        {
            fileEvents.Enqueue(new {utc=DateTime.UtcNow,phase=phaseName,path=Path.GetRelativePath(root,e.FullPath),change=e.ChangeType.ToString()});
            while(fileEvents.Count>512) fileEvents.TryDequeue(out _);
        }
        watcher.Deleted+=Deleted;watcher.EnableRaisingEvents=true;
        var app=(Application)XamlReader.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"TestTheme.xaml")).Replace("x:Class=\"Nephren.Desktop.App\"",""));
        app.ShutdownMode=ShutdownMode.OnExplicitShutdown;MainWindow? window=null;
        var samples=new List<PhaseSample>();
        try
        {
            var deployment=new LordDeployment(Path.Combine(root,"data"));
            var source=LordDocument.Load(Path.Combine(AppContext.BaseDirectory,"Sample.lordjson"));var castle=CastleDocument.New();
            castle.InsertSteps(1,Enumerable.Range(0,400).Select(index=>new CastleStep(25,[2020+index],false)).ToArray());
            foreach(string name in new[]{"Alpha","Beta"}) deployment.CreateCustom(name,source,castle);
            string settings=Path.Combine(root,"settings.json");File.WriteAllText(settings,JsonSerializer.Serialize(new{deployment.DataDirectory,WorkOffline=true,CheckForUpdates=false}));
            string[] paths=Enumerable.Range(0,count).Select(index=>
            {
                string path=Path.Combine(root,index%2==0 ? $"Loose-{index}.lordjson" : $"Loose-{index}.aivjson");
                File.WriteAllText(path,index%2==0 ? source.ToJson() : castle.ToJson());return path;
            }).ToArray();
            void Phase(string name,Action action)
            {
                phaseName=name;
                using var trace=WorkflowTrace.Capture();
                long allocated=GC.GetTotalAllocatedBytes(false);var clock=Stopwatch.StartNew();action();if(window is { IsLoaded:true }) ReviewLayout(window);clock.Stop();
                using var process=Process.GetCurrentProcess();process.Refresh();
                samples.Add(new(name,clock.Elapsed.TotalMilliseconds,GC.GetTotalAllocatedBytes(false)-allocated,GC.GetTotalMemory(false),process.PrivateMemorySize64,process.WorkingSet64,CacheBytes(root),trace.Records));
            }
            Phase("fresh-window-startup",()=>{window=ConfiguredWindow(settings);UiTask(()=>(Task)Call(window,"RestoreWorkbench")!);window.Show();});
            Phase("open-mixed-tabs",()=>
            {
                Call(window!,"RefreshLibrary");OpenLord(window!,"Alpha");OpenLord(window!,"Beta");OpenLoose(window!,paths);
                UseTemplateFixture(window!,root);Preview(window!,new OriginalLordResource(Baldwin),WorkspacePage.Castle);
            });
            int totalTabs=Manager(window!).Sessions.Count+Manager(window!).Documents.Count+1;
            for(int repeat=0;repeat<3;repeat++)
            {
                Phase("activate-all-tabs",()=>
                {
                    foreach(var project in Manager(window!).Sessions) Call(window!,"ActivateProject",project,null);
                    foreach(var document in Manager(window!).Documents) Call(window!,"ActivateDocument",document);
                    Preview(window!,new OriginalLordResource(Baldwin),WorkspacePage.Castle);
                });
            }
            var hp=LordSchema.Fields.Single(field=>field.Id=="lord_hps_percent");
            foreach(var project in Manager(window!).Sessions)
            {
                var file=project.Workspace.Snapshot.Files.First(file=>file.Path.EndsWith(".lordjson"));((LordDocument)project.Workspace.OpenDocument(project.Workspace.Resolve(file.Path))).Set(hp,151);
            }
            foreach(var document in Manager(window!).Documents.Where(document=>document.Document is LordDocument)) ((LordDocument)document.Document).Set(hp,152);
            Phase("save-all",()=>Assert((bool)Call(window!,"SaveAllProjects")!,"Measured save-all failed."));
            Phase("checkpoint-and-close",()=>{Call(window!,"CheckpointBeforeOperation");window!.Close();});
            window=null;
            Phase("resume-mixed-tabs",()=>{window=ConfiguredWindow(settings);UseTemplateFixture(window,root);UiTask(()=>(Task)Call(window,"RestoreWorkbench")!);window.Show();});
            Assert(Manager(window!).Sessions.Count==2 && Manager(window!).Documents.Count==count,"Measured restart lost mixed sessions.");
            int before=DocumentDirectories(root);var tracked=new List<WeakReference>();
            for(int repeat=0;repeat<12;repeat++)
            {
                Phase("open-close-cycle",()=>tracked.AddRange(OpenCloseMeasuredDocument(window!,LooseLord(root,"Cycle "+repeat))));
            }
            Phase("after-release-gc",()=>{ReviewLayout(window!);GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();});
            int released=tracked.Count(reference=>!reference.IsAlive),after=DocumentDirectories(root);
            Assert(before==after && released==tracked.Count,$"Closed document retention: objects {released}/{tracked.Count}, cache directories {before}/{after}.");
            var soak = new List<object>();
            if(count == 10 && !skipSoak)
            {
                var project=Manager(window!).Sessions.First(); Call(window!,"ActivateProject",project,null);
                var file=project.Workspace.Snapshot.Files.First(file=>file.Path.EndsWith(".aivjson"));
                var large=(CastleDocument)project.Workspace.OpenDocument(project.Workspace.Resolve(file.Path));
                large.InsertSteps(large.Steps.Count,Enumerable.Range(0,3600).Select(index=>new CastleStep(25,[(20+index/60)*100+20+index%60],false)).ToArray());
                var library=Media09Fixture(window!,root);
                string audio=Path.Combine(GameLibrary.GameDataDirectory(library.SourceKey),"StreamingAssets/EnglishSpeech/AI");
                byte[] wave=new byte[44+44100];Media09Wave().AsSpan(0,44).CopyTo(wave);
                System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(wave.AsSpan(4),wave.Length-8);
                System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(wave.AsSpan(40),wave.Length-44);
                foreach(string slot in CustomLordMedia.Audio) File.WriteAllBytes(Path.Combine(audio,OriginalSpeechLibrary.FileName(26,slot)),wave);
                library.Refresh();
                for(int round=1;round<=20;round++)
                {
                    Phase("soak-edit-media-and-activate",()=>
                    {
                        Call(window!,"ActivateProject",project,null);
                        var media=Media09Pane(window!);((System.Windows.Controls.ComboBox)Field(media,"OriginalLord")!).SelectedValue=26;Media09Await(media);
                        Call(media,"RetryOriginalClick",media,new RoutedEventArgs());Media09Await(media);
                        HpInput(window!).Text="invalid retained "+round;
                        Call(media,"ApplyOriginal",new Func<string,bool>(_=>true));Media09Await(media);
                        Call(media,"ClearSpeech",new Func<string,bool>(_=>true));Media09Await(media);
                        Assert((bool)Call(window!,"TryEditorHistory",project,false)!,"Soak undo failed.");Media09Await(Media09Pane(window!));
                        Assert((bool)Call(window!,"TryEditorHistory",project,true)!,"Soak redo failed.");Media09Await(Media09Pane(window!));
                        Assert(HpInput(window!).Text=="invalid retained "+round,"Long-session media lost later raw input.");
                        HpInput(window!).Text=(160+round).ToString();Call(Field(window!,"LordPane")!,"ApplyPending");
                        foreach(var document in Manager(window!).Documents) Call(window!,"ActivateDocument",document);
                    });
                    if(round%5==0) Phase("soak-save-all",()=>Assert((bool)Call(window!,"SaveAllProjects")!,"Long-session save failed: "+((System.Windows.Controls.TextBlock)Field(window!,"Status")!).Text));
                    GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
                    soak.Add(new{round,managedBytes=GC.GetTotalMemory(false),privateBytes=Process.GetCurrentProcess().PrivateMemorySize64,cacheBytes=CacheBytes(root),documentDirectories=DocumentDirectories(root)});
                    Assert(DocumentDirectories(root)==before,"Editing leaked standalone cache directories.");
                }
            }
            File.WriteAllText(output,JsonSerializer.Serialize(new
            {
                independentFiles=count,totalTabs,trackedObjects=tracked.Count,releasedObjects=released,cacheDirectoriesBeforeLoops=before,cacheDirectoriesAfterLoops=after,samples,
                sourceBytes=paths.Sum(path=>new FileInfo(path).Length),castleSteps=castle.Steps.Count,isolatedUserData=true,soak,
                soakScope=count==10 && !skipSoak ? "20 edit/apply/clear/undo/redo/switch rounds, 32 half-second PCM clips, 4001-step castle, save every 5 rounds; no time-based leak guarantee." : null,
                fixtureStorage="Evidence-owned directory outside the shared OS temp cleaner; failed fixtures and deletion events are retained."
            },new JsonSerializerOptions { WriteIndented=true,PropertyNamingPolicy=JsonNamingPolicy.CamelCase }));
            succeeded=true;
        }
        finally
        {
            try
            {
                if(window is not null) { Call(window,"ReleaseAllWorkspaces");window.Close(); }
                app.Shutdown();
            }
            catch { succeeded=false;throw; }
            finally
            {
                watcher.EnableRaisingEvents=false;
                if(!root.StartsWith(Path.GetFullPath(fixtureRoot)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase) || !Guid.TryParseExact(Path.GetFileName(root)[5..],"N",out _)) throw new IOException("Unsafe measurement fixture cleanup.");
                if(succeeded) Directory.Delete(root,true);
                else File.WriteAllText(output+".failure.json",JsonSerializer.Serialize(new{root,phase=phaseName,samples,deletions=fileEvents.ToArray()},new JsonSerializerOptions{WriteIndented=true}));
            }
        }
        static int DocumentDirectories(string directory)=>Directory.Exists(Path.Combine(directory,"documents")) ? Directory.GetDirectories(Path.Combine(directory,"documents")).Length : 0;
        static long CacheBytes(string directory)=>new[]{"documents","workspaces"}.Select(name=>Path.Combine(directory,name)).Where(Directory.Exists).Sum(path=>Directory.GetFiles(path,"*",SearchOption.AllDirectories).Sum(file=>new FileInfo(file).Length));
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference[] OpenCloseMeasuredDocument(MainWindow window,string path)
    {
        OpenLoose(window,path);var session=Manager(window).ActiveDocument!;var references=new[]{new WeakReference(session),new WeakReference(session.Document)};
        Assert((bool)Call(window,"CloseDocument",session,new Func<string,WorkspaceLeaveChoice>(_=>WorkspaceLeaveChoice.Discard))!,"Measured document close was canceled.");
        return references;
    }
}
