using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Automation;

internal static class PackageSmoke
{
    internal static void Run(string directory, string commit, string version)
    {
        directory = Path.GetFullPath(directory);
        string executable = Path.Combine(directory, "Nephren.exe");
        string productVersion = FileVersionInfo.GetVersionInfo(Path.Combine(directory, "Nephren.dll")).ProductVersion ?? "";
        if (productVersion != version + "+" + commit)
            throw new InvalidDataException($"Package version differs from source: {productVersion}");

        foreach (string? scenario in new string?[] { null, "IndustryDemo.lordjson", "IndustryDemo.aivjson", "support" })
        {
            string? sample = scenario == "support" ? null : scenario;
            string root = Directory.CreateTempSubdirectory("nephren-package-smoke-").FullName;
            Process? process = null;
            try
            {
                string settings = Path.Combine(root, "settings.json");
                string data = Path.Combine(root, "data");
                File.WriteAllText(settings, JsonSerializer.Serialize(new { WorkOffline = true, DataDirectory = data }));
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
                if (scenario == "support")
                {
                    var rootElement = AutomationElement.FromHandle(window);
                    var button = rootElement.FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.AutomationIdProperty,"SupportButton"))
                        ?? throw new IOException("Packaged help entry is missing.");
                    ((InvokePattern)button.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
                    nint help = WaitForHelp(process);
                    if (!PostMessage(help,0x0010,0,0)) throw new IOException("Cannot close packaged help.");
                }
                if (!PostMessage(window, 0x0010, 0, 0)) throw new IOException("Cannot close packaged Nephren.");
                if (!process.WaitForExit(10_000)) throw new TimeoutException("Packaged Nephren did not close cleanly.");
                if (process.ExitCode != 0) throw new IOException($"Packaged Nephren exited with code {process.ExitCode}.");
                if (samplePath is not null && Hash(samplePath) != originalHash)
                    throw new IOException("Opening a packaged sample modified its contents.");
                if (Directory.Exists(data) && Directory.EnumerateFiles(data, "*", SearchOption.AllDirectories).Any())
                    throw new IOException("Offline package smoke unexpectedly installed game data.");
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

    private static nint WaitForHelp(Process process)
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
                if (title.ToString() == "Nephren 帮助与环境") found = window;
                return found == 0;
            },0);
            if (found != 0)
            {
                try
                {
                    var help = AutomationElement.FromHandle(found);
                    if (help.FindFirst(TreeScope.Descendants,new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.TabItem),
                        new PropertyCondition(AutomationElement.NameProperty,"环境检查"))) is not null) return found;
                }
                catch (ElementNotAvailableException) { }
            }
            if (process.HasExited) throw new IOException("Packaged process exited while opening help.");
            Thread.Sleep(150);
        }
        throw new TimeoutException("Packaged help did not become accessible.");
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
                        if (element.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, "WorkspaceTitle")) is not null)
                            return found;
                    }
                    else if (element.FindFirst(TreeScope.Descendants, new AndCondition(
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
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, nint parameter);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint window, StringBuilder title, int length);
    [DllImport("user32.dll")] private static extern bool PostMessage(nint window, uint message, nint wParam, nint lParam);
}
