using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using Nephren.Core;
using Nephren.Desktop;

internal static partial class DesktopRegression
{
    // An observational probe, intentionally separate from the passing regression suite.
    // A successful run means observations were collected; it does not mean 0.4 is implemented.
    private sealed record WorkspaceObservation(string Id, string Feedback, string Scope,
        string Expected, string Actual, bool MeetsTarget)
    {
        public string Status => MeetsTarget ? "target-met" : "target-not-met";
    }

    private static void RunWorkspaceBaseline(string reportPath)
    {
        string output = Path.GetFullPath(reportPath);
        if (File.Exists(output)) throw new IOException("Choose a new report; existing evidence is never overwritten.");
        string theme = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestTheme.xaml"))
            .Replace("x:Class=\"Nephren.Desktop.App\"", "");
        var app = (Application)XamlReader.Parse(theme);
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var observations = new List<WorkspaceObservation>();
        int protectedDataChecks = 0;
        try
        {
            Observe("NAV-CASTLE", "V04-NAV-01", "WPF open handler", "Opening a lord retains the requested blueprint page.", fixture =>
            {
                ((RadioButton)Field(fixture.Window, "CastleTab")!).IsChecked = true;
                OpenLord(fixture.Window, "Alpha");
                return (Checked(fixture.Window, "CastleTab"), "Requested CastleTab; resulting page: " + Page(fixture.Window));
            });
            Observe("NAV-BEHAVIOR", "V04-NAV-01", "WPF open handler", "Opening a lord retains the requested behavior page.", fixture =>
            {
                ((RadioButton)Field(fixture.Window, "LordTab")!).IsChecked = true;
                OpenLord(fixture.Window, "Alpha");
                return (Checked(fixture.Window, "LordTab"), "Requested LordTab; resulting page: " + Page(fixture.Window));
            });
            Observe("LEAVE-DRAFT", "V04-WS-01", "Workflow component, not native dialog automation",
                "Activation will retain A and continue to B without a save/discard decision.", fixture =>
            {
                OpenLord(fixture.Window, "Alpha");
                HpInput(fixture.Window).Text = "unfinished-A";
                var workflow = (WorkspaceWorkflow)fixture.Window.GetType().GetProperty("Workflow", Hidden)!.GetValue(fixture.Window)!;
                var editors = (IWorkspaceEditors)fixture.Window.GetType().GetProperty("WorkspaceEditors", Hidden)!.GetValue(fixture.Window)!;
                int decisions = 0;
                bool continued = workflow.TryLeave(editors, _ => { decisions++; return WorkspaceLeaveChoice.Cancel; },
                    () => throw new InvalidOperationException("The probe must never save."));
                Assert(HpInput(fixture.Window).Text == "unfinished-A", "Cancel lost the original draft.");
                return (continued && decisions == 0, $"Current leave gate requested {decisions} decision(s); Cancel continued={continued}; A raw input retained. Actual double-click prompt is documented by the user screenshot.");
            });
            Observe("LOCAL-FILE-DRAFT", "V04-WS-01", "WPF library file open handler",
                "Opening an existing file in the same work preserves another file's invalid input without saving.", fixture =>
            {
                OpenLord(fixture.Window, "Alpha");
                HpInput(fixture.Window).Text = "unfinished-local-A";
                var files = (ListBox)Field(fixture.Window, "LibraryFiles")!;
                OpenListed(".aivjson");
                OpenListed(".lordjson");
                bool retained = HpInput(fixture.Window).Text == "unfinished-local-A";
                return (retained, $"Existing castle and behavior file opened through OpenLibraryFile; invalid input retained={retained}. This does not cover native templates or cross-lord switching.");

                void OpenListed(string extension)
                {
                    files.SelectedItem = files.Items.Cast<object>().Single(item =>
                        item.GetType().GetProperty("Path")!.GetValue(item) is string path && path.EndsWith(extension, StringComparison.OrdinalIgnoreCase));
                    UiTask(() => (Task)Call(fixture.Window, "OpenLibraryFile")!);
                }
            });
            Observe("BUILTIN-IDENTITY", "V04-UX-02", "WPF, offline built-in extension fixture",
                "The library and current-work profile retain the same localized built-in identity.", fixture =>
            {
                var identity = GameLibrary.Lords.Single(item => item.Directory == "Baldwin");
                OpenLord(fixture.Window, identity.Name);
                object opened = Call(fixture.Window, "OpenLordEntry")!;
                string profileName = Label(opened);
                return (profileName == identity.Name, $"Library label={identity.Name}; current-work label={profileName}. Native default behavior and installed portrait artwork are not exercised offline.");
            });
            Observe("CREATE-PREVIEWS", "V04-UX-01", "WPF logical control tree, not visual acceptance",
                "Creation provides portrait and castle preview surfaces before committing a work.", fixture =>
            {
                var type = typeof(MainWindow).Assembly.GetType("Nephren.Desktop.NewLordWindow")!;
                var dialog = (Window)Activator.CreateInstance(type, Hidden, null,
                    [fixture.Deployment, true, GameLibrary.Lords[0], null, null], null)!;
                try
                {
                    var children = StorageChildren(dialog).ToArray();
                    int images = children.OfType<Image>().Count(), canvases = children.OfType<CastleCanvas>().Count();
                    return (images > 0 && canvases > 0, $"Creation logical tree: Image={images}, CastleCanvas={canvases}; full appearance remains covered by the user screenshot, not this structural probe.");
                }
                finally { dialog.Close(); }
            });
            Observe("SIEGE-CONTEXT", "V04-DATA-01", "Field option catalog",
                "The main siege-machine menu excludes tower-defense IDs 41 and 61.", _ =>
            {
                var invalid = LordSchema.Options["siegeMachines"].Where(item => item.Value is 41 or 61).ToArray();
                return (invalid.Length == 0, "Tower-defense entries in main siege options: " + string.Join(", ", invalid.Select(item => $"{item.Value}:{item.Label}")));
            });
            Observe("CORE-SESSION-ISOLATION", "V04-WS-01", "Core component, not multi-workspace UI",
                "Existing Core sessions can independently retain drafts and working-document edits.", fixture =>
            {
                OpenLord(fixture.Window, "Alpha");
                var first = (LordWorkspaceSession)Field(fixture.Window, "workspace")!;
                HpInput(fixture.Window).Text = "unfinished-core-A";
                Call(fixture.Window, "CheckpointBeforeOperation");
                string firstPending = first.PendingState;
                using var second = LordWorkspaceSession.Open(fixture.Deployment.DataDirectory,
                    fixture.Deployment.Installed().Single(item => item.Name == "Beta"), Path.Combine(fixture.Root, "workspaces"));
                var secondFile = second.Snapshot.Files.Single(item => item.Path.EndsWith(".lordjson", StringComparison.OrdinalIgnoreCase));
                second.SetPendingState(JsonSerializer.Serialize(new { Editors = new Dictionary<string, string> { ["lord:" + secondFile.Id] = "unfinished-core-B" }, Lord = secondFile.Id, Castle = (Guid?)null }));
                var hp = LordSchema.Fields.Single(item => item.Id == "lord_hps_percent");
                ((LordDocument)second.OpenDocument(second.Resolve(secondFile.Path))).Set(hp, 177);
                bool independent = first.Id != second.Id && first.PendingState == firstPending &&
                    second.PendingState != firstPending && HpInput(fixture.Window).Text == "unfinished-core-A" &&
                    ((LordDocument)Field(fixture.Window, "lord")!).Value(hp.Id) == 100;
                return (independent, $"Two Core sessions independent={independent}; only B's cached document changed. This does not establish UI activation, multi-work recovery, or detached-window ownership.");
            });

            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            using var stream = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            JsonSerializer.Serialize(stream, new
            {
                kind = "NephrenWorkspaceBaseline", schemaVersion = 1, collectedAtUtc = DateTime.UtcNow,
                applicationVersion = typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
                mode = "observational; successful execution is not feature acceptance",
                isolatedFixtures = true, gameInstallationRead = false, protectedDataChecks,
                targetMet = observations.Count(item => item.MeetsTarget),
                targetNotMet = observations.Count(item => !item.MeetsTarget),
                observations,
                notExecuted = new[] { "Native default behavior and portrait loading", "Native castle template browsing and copy boundaries", "Native modal prompt automation", "Multi-workspace UI, recovery and detached ownership (not implemented)", "Real-user visual/DPI and full-game acceptance" }
            }, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
            Console.WriteLine($"OBSERVATIONS {observations.Count}; target-met={observations.Count(item => item.MeetsTarget)}; target-not-met={observations.Count(item => !item.MeetsTarget)}; read-only data guards={protectedDataChecks}");
            Console.WriteLine("REPORT " + output);
        }
        finally { app.Shutdown(); }

        void Observe(string id, string feedback, string scope, string expected, Func<WorkspaceBaselineFixture, (bool Met, string Actual)> run)
        {
            using var fixture = new WorkspaceBaselineFixture();
            string before = fixture.DataFingerprint();
            var result = run(fixture);
            Assert(fixture.DataFingerprint() == before, id + " changed the simulated game data directory while browsing.");
            protectedDataChecks++;
            observations.Add(new(id, feedback, scope, expected, result.Actual, result.Met));
            Console.WriteLine($"OBSERVED {id}: {(result.Met ? "target-met" : "target-not-met")} — {result.Actual}");
        }
    }

    private static bool Checked(MainWindow window, string name) => ((RadioButton)Field(window, name)!).IsChecked == true;
    private static string Page(MainWindow window) => new[] { "OverviewTab", "LordTab", "CastleTab", "AssetsTab" }.FirstOrDefault(name => Checked(window, name)) ?? "none";

    private sealed class WorkspaceBaselineFixture : IDisposable
    {
        internal string Root { get; } = Directory.CreateTempSubdirectory("nephren-workspace-baseline-").FullName;
        internal LordDeployment Deployment { get; }
        internal MainWindow Window { get; }
        internal WorkspaceBaselineFixture()
        {
            Deployment = new LordDeployment(Path.Combine(Root, "data"));
            foreach (string name in new[] { "Alpha", "Beta" })
                Deployment.CreateCustom(name, LordDocument.Load(Path.Combine(AppContext.BaseDirectory, "Sample.lordjson")), CastleDocument.New());
            string extension = Directory.CreateDirectory(Deployment.Destination("Baldwin", false)).FullName;
            File.WriteAllText(Path.Combine(extension, "Default.aivjson"), CastleDocument.New().ToJson());
            string settings = Path.Combine(Root, "settings.json");
            File.WriteAllText(settings, JsonSerializer.Serialize(new { Deployment.DataDirectory, WorkOffline = true, CheckForUpdates = false }));
            Window = ConfiguredWindow(settings);
            Call(Window, "RefreshLibrary");
        }
        internal string DataFingerprint()
        {
            var rows = Directory.EnumerateFileSystemEntries(Deployment.DataDirectory, "*", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(Deployment.DataDirectory, path) + ":" + (File.Exists(path)
                    ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) : "directory"))
                .Order(StringComparer.Ordinal);
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', rows))));
        }
        public void Dispose()
        {
            if (Field(Window, "workspace") is LordWorkspaceSession session) session.Discard();
            Call(Window, "ReleaseWorkspace");
            Window.Close();
            string full = Path.GetFullPath(Root);
            string tempPrefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(tempPrefix, StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(full).StartsWith("nephren-workspace-baseline-", StringComparison.Ordinal))
                throw new IOException("Fixture cleanup escaped its owned temporary directory.");
            Directory.Delete(full, true);
        }
    }
}
