using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Automation;
using Nephren.Core;

internal static class PackageSmoke
{
    internal static void Run(string directory, string commit, string version)
    {
        directory = Path.GetFullPath(directory);
        string executable = Path.Combine(directory, "Nephren.exe");
        string productVersion = FileVersionInfo.GetVersionInfo(Path.Combine(directory, "Nephren.dll")).ProductVersion ?? "";
        if (productVersion != version + "+" + commit)
            throw new InvalidDataException($"Package version differs from source: {productVersion}");

        foreach (string? scenario in new string?[] { null, "IndustryDemo.lordjson", "IndustryDemo.aivjson", "support", "recovery", "configuration", "protected-configuration", "ignored-recovery", "library" })
        {
            string? sample = scenario is "support" or "recovery" or "configuration" or "protected-configuration" or "ignored-recovery" or "library" ? null : scenario;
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
                if(scenario == "library")
                {
                    var deployment=new LordDeployment(data);
                    foreach(string name in new[]{"Alpha","Beta"}) deployment.CreateCustom(name,LordDocument.Load(Path.Combine(directory,"samples","IndustryDemo.lordjson")),CastleDocument.New());
                    CastleDocument.New().Save(Path.Combine(deployment.Destination("Alpha",true),"Alpha first.aivjson"));
                    firstLibraryBlueprint=Path.GetFileNameWithoutExtension(new LocalLord("Alpha",true,deployment.Destination("Alpha",true)).Files(".aivjson").First());
                    libraryData=Directory.GetFiles(data,"*",SearchOption.AllDirectories).ToDictionary(path=>path,Hash);
                    File.WriteAllText(settings,JsonSerializer.Serialize(new { WorkOffline=true,DataDirectory=data,LibraryOrders=new Dictionary<string,string[]> { [data]=["custom:Beta","custom:Alpha"] } }));
                }
                if(scenario == "ignored-recovery")
                {
                    string cache=Path.Combine(root,"workspaces");
                    for(int index=0;index<2;index++)
                    {
                        using var draft=LordWorkspaceSession.Create(data,"Ignored "+index,LordDocument.Load(Path.Combine(directory,"samples","IndustryDemo.lordjson")),CastleDocument.New(),cacheRoot:cache);
                        draft.SetPendingState("unsubmitted input");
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
                process = Process.Start(start) ?? throw new IOException("Cannot start packaged Nephren.");
                nint window = WaitForWindow(process, samplePath is null ? null : "IndustryDemo");
                if(scenario == "library") CheckLibrary(process,window,firstLibraryBlueprint!);
                if (scenario is "support" or "recovery" or "configuration")
                {
                    var rootElement = AutomationElement.FromHandle(window);
                    var button = rootElement.FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.AutomationIdProperty,scenario switch { "support"=>"SupportButton","recovery"=>"RecoveryCenterButton",_=>"ConfigurationButton" }))
                        ?? throw new IOException("Packaged public entry is missing: "+scenario);
                    ((InvokePattern)button.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
                    nint help = WaitForPublicDialog(process,scenario switch { "support"=>"Nephren 帮助与环境","recovery"=>"Nephren 恢复中心",_=>"Nephren 配置备份与恢复" },
                        scenario switch { "support"=>"环境检查","recovery"=>"还原备份与版本",_=>null });
                    if (!PostMessage(help,0x0010,0,0)) throw new IOException("Cannot close packaged help.");
                }
                if (!PostMessage(window, 0x0010, 0, 0)) throw new IOException("Cannot close packaged Nephren.");
                if (!process.WaitForExit(10_000)) throw new TimeoutException("Packaged Nephren did not close cleanly.");
                if (process.ExitCode != 0) throw new IOException($"Packaged Nephren exited with code {process.ExitCode}.");
                if (samplePath is not null && Hash(samplePath) != originalHash)
                    throw new IOException("Opening a packaged sample modified its contents.");
                if(scenario == "protected-configuration" && Hash(settings) != originalSettings) throw new IOException("Packaged exit overwrote a corrupt protected configuration.");
                if(scenario == "ignored-recovery" && (LordWorkspaceSession.Recoverable(Path.Combine(root,"workspaces")).Count != 2 || LordWorkspaceSession.PendingRecoveryReminders(Path.Combine(root,"workspaces")).Count != 0))
                    throw new IOException("Packaged startup/exit changed ignored drafts or their reminder state.");
                if (scenario != "library" && Directory.Exists(data) && Directory.EnumerateFiles(data, "*", SearchOption.AllDirectories).Any())
                    throw new IOException("Offline package smoke unexpectedly installed game data.");
                if(libraryData is not null && (Directory.GetFiles(data,"*",SearchOption.AllDirectories).Length != libraryData.Count || libraryData.Any(pair=>!File.Exists(pair.Key) || Hash(pair.Key) != pair.Value)))
                    throw new IOException("Packaged library browsing modified installed data.");
                Console.WriteLine("PASS Packaged offline " + (scenario ?? "first startup"));
            }
            finally
            {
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
                    bool ready=expectedTab is null ? help.FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.NameProperty,"配置原始备份")) is not null :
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
    private static void CheckLibrary(Process process,nint window,string expectedBlueprint)
    {
        var timer=Stopwatch.StartNew(); AutomationElement[] rows=[];
        while(timer.Elapsed < TimeSpan.FromSeconds(15))
        {
            rows=LibraryRows(window);
            if(rows.Length == 2 && rows.All(row=>row.Current.BoundingRectangle.Width > 0)) break;
            if(process.HasExited) throw new IOException("Packaged library closed before testing."); Thread.Sleep(150);
        }
        if(!rows.Select(row=>row.Current.Name).SequenceEqual(new[]{"Beta","Alpha"})) throw new IOException("Packaged library did not load its saved order.");
        var rect=rows[1].Current.BoundingRectangle;
        var point=new NativePoint { X=(int)(rect.Left+rect.Width/2),Y=(int)(rect.Top+rect.Height/2) };
        if(!ScreenToClient(window,ref point)) throw new IOException("Cannot locate packaged library row.");
        nint coordinate=(nint)((point.Y<<16)|(point.X&0xFFFF));
        PostMessage(window,0x0201,1,coordinate); PostMessage(window,0x0202,0,coordinate); PostMessage(window,0x0203,1,coordinate); PostMessage(window,0x0202,0,coordinate);
        timer.Restart();
        while(timer.Elapsed < TimeSpan.FromSeconds(15))
        {
            var root=AutomationElement.FromHandle(window);
            var title=root.FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.AutomationIdProperty,"WorkspaceTitle"));
            var files=root.FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.AutomationIdProperty,"WorkspaceFilesLabel"));
            if(title?.Current.Name == "Alpha" && files?.Current.Name.Contains(expectedBlueprint,StringComparison.Ordinal) == true)
            {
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
                        if (element.Current.IsEnabled && element.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, "WorkspaceTitle")) is not null)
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
}
