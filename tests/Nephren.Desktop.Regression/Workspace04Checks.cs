using System.IO;
using System.Windows.Controls;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Documents;
using Nephren.Core;
using Nephren.Desktop;
using Nephren.Desktop.Workspaces;

internal static partial class DesktopRegression
{
    private static void Workspace04Manager(MainWindow window, LordWorkspaceSession session, string root)
    {
        using var manager = new WorkbenchSessionManager();
        var sample = LordDocument.Load(Path.Combine(AppContext.BaseDirectory, "Sample.lordjson"));
        var a = manager.Add(LordWorkspaceSession.Create(session.DataDirectory, "Manager A", sample, CastleDocument.New(), cacheRoot: Path.Combine(root, "manager")));
        var b = manager.Add(LordWorkspaceSession.Create(session.DataDirectory, "Manager B", sample, CastleDocument.New(), cacheRoot: Path.Combine(root, "manager")));
        a.Editors.Drafts["lord:owner"] = "unfinished-a";
        manager.Activate(a); manager.Activate(b); manager.Activate(a);
        Assert(a.Editors.Drafts["lord:owner"] == "unfinished-a" && b.Editors.Drafts.Count == 0, "Manager activation shared raw buffers.");
        Assert(ReferenceEquals(manager.Find(Path.Combine(a.Workspace.TargetDirectory, ".").ToUpperInvariant()), a), "Canonical duplicate target did not resolve to the same work.");
        Guid id = a.Id;
        manager.Rename(a, "Manager Renamed");
        Assert(a.Id == id && ReferenceEquals(manager.Find(a.Workspace.TargetDirectory), a), "Rename changed the session identity.");
        try { manager.Rename(a, b.Workspace.Name); throw new InvalidDataException("Rename to another opened save target was accepted."); }
        catch (InvalidOperationException) { }
        Assert(a.Workspace.Name == "Manager Renamed", "A rejected rename changed the work.");
        manager.Close(b);
        Assert(manager.Sessions.Count == 1 && ReferenceEquals(manager.Active, a), "Closing B affected A.");
    }
    private static void Workspace04Switching(MainWindow window, LordWorkspaceSession session, string root)
    {
        SeedLibrary(session, "Alpha"); Call(window, "RefreshLibrary");
        var manager = (WorkbenchSessionManager)Field(window, "workbench")!;
        var first = manager.Active!;
        first.Editors.Diagnostics.Add(new("A-only issue", "A", "lord.lord_hps_percent", first.Editors.Lord, null, DocumentSeverity.Warning));
        HpInput(window).Text = "unfinished-A";
        var editor = Field(window, "CastlePane")!;
        Call(editor, "RestoreDraft", """{"Brush":{"Type":25,"Steps":[{"Type":25,"Offsets":[2020,2021],"Pause":false}]},"Index":0,"Delay":null}""");
        var map = (CastleCanvas)Field(editor, "Map")!;
        map.ZoomBy(1.5); double zoom = map.Zoom;
        ((RadioButton)Field(window, "CastleTab")!).IsChecked = true;
        OpenLord(window, "Alpha");
        var second = manager.Active!;
        Assert(((ItemsControl)Field(window, "WorkspaceIssues")!).Items.Count == 0, "B displayed A's cached diagnostics.");
        Assert(!ReferenceEquals(first, second) && manager.Sessions.Count == 2, "Opening B replaced A.");
        HpInput(window).Text = "175";
        Assert((bool)Call(window, "SaveWorkspace")!, "Saving B was canceled by A's invalid input.");
        Assert(LordDocument.Load(Path.Combine(second.Workspace.TargetDirectory, "行为配置.lordjson")).Value("lord_hps_percent") == 175 &&
            LordDocument.Load(Path.Combine(session.TargetDirectory, "行为配置.lordjson")).Value("lord_hps_percent") == 100, "Saving B wrote A or omitted B.");
        Call(window, "ActivateProject", first, null);
        Assert(((ItemsControl)Field(window, "WorkspaceIssues")!).Items.Count == 1, "Returning A lost its cached diagnostics.");
        Assert(HpInput(window).Text == "unfinished-A" && ((RadioButton)Field(window, "CastleTab")!).IsChecked == true,
            "Returning to A lost invalid input or its page.");
        Assert((string)Call(editor, "CaptureDraft")! != "" && map.Zoom == zoom, "Returning to A lost its brush draft or viewport.");
        Call(editor, "CancelWorkspaceDraft");
        HpInput(window).Text = "160"; Call(window, "SaveWorkspace");
        Call(window, "Undo");
        Assert(((LordDocument)Field(window, "lord")!).Value("lord_hps_percent") == 100 &&
            LordDocument.Load(Path.Combine(second.Workspace.TargetDirectory, "行为配置.lordjson")).Value("lord_hps_percent") == 175,
            "Undo in A changed B's history.");
    }
    private static void Workspace04Navigation(MainWindow window, LordWorkspaceSession session, string root)
    {
        foreach (string tab in new[] { "CastleTab", "LordTab" })
        {
            Call(window, "ReleaseAllWorkspaces");
            ((RadioButton)Field(window, tab)!).IsChecked = true;
            OpenLord(window, "Test Lord");
            Assert(((RadioButton)Field(window, tab)!).IsChecked == true, "Opening a lord reset " + tab);
        }
        string extension = Directory.CreateDirectory(new LordDeployment(session.DataDirectory).Destination("Baldwin", false)).FullName;
        File.WriteAllText(Path.Combine(extension, "Only Castle.aivjson"), CastleDocument.New().ToJson());
        Call(window, "RefreshLibrary");
        ((RadioButton)Field(window, "LordTab")!).IsChecked = true;
        OpenLord(window, "鲍德温");
        Assert(Field(window, "lord") is null && ((RadioButton)Field(window, "LordTab")!).IsChecked == true, "A missing behavior silently redirected to overview.");
    }
    private static void Workspace04Background(MainWindow window, LordWorkspaceSession session, string root)
    {
        SeedLibrary(session, "Alpha"); Call(window, "RefreshLibrary");
        var manager = (WorkbenchSessionManager)Field(window, "workbench")!;
        var first = manager.Active!;
        HpInput(window).Text = "155";
        var service = (WorkspaceCommitService)Field(window, "workspaceCommit")!;
        service.CommitStep = _ => Thread.Sleep(35);
        bool switched = false;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(10) };
        timer.Tick += (_, _) =>
        {
            if (!first.IsBusy) return;
            timer.Stop();
            OpenLord(window, "Alpha");
            HpInput(window).Text = "178";
            Assert(((FrameworkElement)Field(window, "LordPane")!).IsEnabled, "B inherited A's save lock.");
            switched = true;
        };
        timer.Start();
        try { Assert((bool)Call(window, "SaveWorkspace")!, "A's background save failed."); }
        finally { timer.Stop(); service.CommitStep = null; }
        Assert(switched && manager.Active!.Workspace.Name == "Alpha" && HpInput(window).Text == "178", "Save completion rebound B to A or lost B's input.");
        Assert(LordDocument.Load(Path.Combine(session.TargetDirectory, "行为配置.lordjson")).Value("lord_hps_percent") == 155 &&
            LordDocument.Load(Path.Combine(manager.Active!.Workspace.TargetDirectory, "行为配置.lordjson")).Value("lord_hps_percent") == 100,
            "A's save wrote B's source.");
        Assert(!first.IsBusy && manager.Active!.IsDirty, "Completion left a stale save lock or lost B's dirty state.");
    }
    private static void Workspace04SaveAll(MainWindow window, LordWorkspaceSession session, string root)
    {
        SeedLibrary(session, "Alpha"); Call(window, "RefreshLibrary");
        var manager = (WorkbenchSessionManager)Field(window, "workbench")!;
        var first = manager.Active!;
        HpInput(window).Text = "invalid-A";
        OpenLord(window, "Alpha"); var second = manager.Active!; HpInput(window).Text = "181";
        Assert(!(bool)Call(window, "SaveAllProjects")!, "Save all reported complete success with A's invalid input.");
        Assert(ReferenceEquals(manager.Active, second) && HpInput(window).Text == "181", "Batch save changed the selected work.");
        Assert(first.IsDirty && LordDocument.Load(Path.Combine(second.Workspace.TargetDirectory, "行为配置.lordjson")).Value("lord_hps_percent") == 181,
            "An invalid A prevented B from saving or cleared A's buffer.");
        Assert(((TextBlock)Field(window, "Status")!).Text.Contains("Test Lord"), "Batch failure omitted the owning work.");
        Call(window, "ActivateProject", first, null); Assert(HpInput(window).Text == "invalid-A", "Background validation discarded A's raw input.");
        HpInput(window).Text = "162";
        Assert((bool)Call(window, "SaveAllProjects")! && !first.IsDirty && !second.IsDirty, "Batch retry did not save both independent works.");
    }
    private static void Workspace04MediaAndCancellation(MainWindow window, LordWorkspaceSession session, string root)
    {
        SeedLibrary(session, "Alpha"); Call(window, "RefreshLibrary");
        var manager = (WorkbenchSessionManager)Field(window, "workbench")!;
        var first = manager.Active!;
        var editor = Field(window, "LordPane")!;
        var titles = Field(editor, "titles")!;
        var primary = titles.GetType().GetProperty("Primary")!.GetValue(titles)!;
        primary.GetType().GetProperty("Text")!.SetValue(primary, "Inactive A title");
        OpenLord(window, "Alpha"); var second = manager.Active!; HpInput(window).Text = "171";
        Assert((bool)Call(window, "SaveAllProjects")!, "Saving inactive media failed: " + ((TextBlock)Field(window, "Status")!).Text);
        Assert(new LordDeployment(session.DataDirectory).ReadMediaText(session.Name).Contains("Inactive A title") && ReferenceEquals(manager.Active, second),
            "Inactive media was lost or its work was activated during the batch.");
        using var cancellation = new CancellationTokenSource();
        int calls = 0; ProjectSaveBatchResult? result = null;
        UiTask(async () => result = await manager.SaveAllAsync(_ => { calls++; cancellation.Cancel(); return Task.FromResult(true); }, cancellation.Token));
        Assert(result is { Canceled: true } && calls == 1 && result.Saved.Count == 1 && manager.Sessions.Count == 2,
            "Canceling a batch rolled back completed work or started the next work.");
        Call(window, "ActivateProject", first, null);
        titles = Field(Field(window, "LordPane")!, "titles")!;
        primary = titles.GetType().GetProperty("Primary")!.GetValue(titles)!;
        primary.GetType().GetProperty("Text")!.SetValue(primary, "Local A title");
        OpenLord(window, "Alpha");
        string stagedText = session.WorkingDeployment.ReadMediaText(session.Name);
        session.WorkingDeployment.SaveMediaText(session.Name, CustomLordMedia.SetText(stagedText, "NICKNAME1", "External A"), stagedText);
        Assert(!(bool)Call(window, "SaveAllProjects")! && first.Editors.Drafts.Values.Any(value => value.Contains("Local A title")) &&
            new LordDeployment(session.DataDirectory).ReadMediaText(session.Name).Contains("Inactive A title"),
            "A conflicting media edit was overwritten, published or silently cleared while A was inactive.");
    }
    private static void Workspace04Detached(MainWindow window, LordWorkspaceSession session, string root)
    {
        SeedLibrary(session, "Alpha"); Call(window, "RefreshLibrary");
        var manager = (WorkbenchSessionManager)Field(window, "workbench")!; var first = manager.Active!;
        HpInput(window).Text = "154";
        var pinned = Field(window, "CastlePane")!;
        Call(window, "DetachCastle", false); var detached = (Window)Field(window, "blueprintWindow")!;
        OpenLord(window, "Alpha"); var second = manager.Active!; HpInput(window).Text = "183";
        Assert(!ReferenceEquals(Field(window, "CastlePane"), pinned) && ReferenceEquals(((ContentControl)Field(detached, "EditorHost")!).Content, pinned),
            "Switching B retargeted the pinned A editor.");
        ((TextBox)Field(pinned, "PauseDelay")!).Text = "140";
        BlueprintCommand(window, "Save");
        Assert(ReferenceEquals(manager.Active, second) && HpInput(window).Text == "183" &&
            LordDocument.Load(Path.Combine(session.TargetDirectory, "行为配置.lordjson")).Value("lord_hps_percent") == 154 &&
            CastleDocument.Load(Path.Combine(session.TargetDirectory, "城堡蓝图.aivjson")).PauseDelay == 140,
            "Detached A save changed B's binding or missed A's drafts.");
        BlueprintCommand(window, "Undo");
        Assert(((CastleDocument)Field(pinned, "document")!).PauseDelay == 100 && ReferenceEquals(manager.Active, second) && HpInput(window).Text == "183",
            "Detached undo acted on B or failed to rebind A's document.");
        detached.Close();
        Assert(Field(window, "blueprintWindow") is null && ReferenceEquals(manager.Active, second) && HpInput(window).Text == "183", "Docking inactive A changed B.");
        Call(window, "ActivateProject", first, null);
        Assert(((CastleDocument)Field(window, "castle")!).PauseDelay == 100, "Returning A lost detached history.");
    }
    private static void Workspace04DetachedFiles(MainWindow window, LordWorkspaceSession session, string root)
    {
        string original = session.Resolve("lord/城堡蓝图.aivjson");
        string second = session.AddDocument(CastleDocument.New(), "Other Castle");
        var pinned = Field(window, "CastlePane")!;
        Call(window, "DetachCastle", false); var detached = (Window)Field(window, "blueprintWindow")!;
        Call(window, "OpenWorkspaceFile", second);
        Assert(!ReferenceEquals(Field(window, "CastlePane"), pinned), "Opening another file retargeted the detached file.");
        ((TextBox)Field(pinned, "PauseDelay")!).Text = "130";
        ((TextBox)Field(Field(window, "CastlePane")!, "PauseDelay")!).Text = "150";
        BlueprintCommand(window, "Save");
        Assert(CastleDocument.Load(Path.Combine(session.TargetDirectory, Path.GetFileName(original))).PauseDelay == 130 &&
            CastleDocument.Load(Path.Combine(session.TargetDirectory, Path.GetFileName(second))).PauseDelay == 150, "Detached and main file drafts crossed file identities.");
        detached.Close();
        Assert(((CastleDocument)Field(window, "castle")!).FilePath == second, "Closing the other file's window changed main selection.");
    }
    private static void Workspace04RenameClose(MainWindow window, LordWorkspaceSession session, string root)
    {
        SeedLibrary(session, "Alpha"); Call(window, "RefreshLibrary");
        var manager = (WorkbenchSessionManager)Field(window, "workbench")!; var first = manager.Active!;
        HpInput(window).Text = "unfinished-A";
        OpenLord(window, "Alpha"); var second = manager.Active!;
        string source = Path.Combine(second.Workspace.TargetDirectory, "行为配置.lordjson");
        UiTask(() => (Task)Call(window, "OpenFile", source.ToUpperInvariant())!);
        Assert(manager.Sessions.Count == 2 && ReferenceEquals(manager.Active, second), "Duplicate file opening created another writer.");
        Guid id = second.Id; second.Workspace.Rename("Renamed Alpha");
        Assert(second.Id == id && ReferenceEquals(manager.Find(second.Workspace.TargetDirectory), second), "Renaming lost target identity.");
        Call(window, "SaveWorkspace");
        Assert((bool)Call(window, "CloseProject", second, null)! && manager.Sessions.Count == 1 && ReferenceEquals(manager.Active, first) && HpInput(window).Text == "unfinished-A",
            "Closing clean B discarded A's raw input or closed both works.");
    }
    private static void Workspace04CloseCancellation(MainWindow window, LordWorkspaceSession session, string root)
    {
        SeedLibrary(session, "Alpha"); Call(window, "RefreshLibrary");
        var manager = (WorkbenchSessionManager)Field(window, "workbench")!; var first = manager.Active!;
        HpInput(window).Text = "invalid-close-A";
        OpenLord(window, "Alpha"); var second = manager.Active!; HpInput(window).Text = "invalid-close-B";
        int decisions = 0;
        Func<string, WorkspaceLeaveChoice> cancel = name => { Assert(name == first.Workspace.Name, "Closing A asked about B."); decisions++; return WorkspaceLeaveChoice.Cancel; };
        Assert(!(bool)Call(window, "CloseProject", first, cancel)! && decisions == 1 && ReferenceEquals(manager.Active, second), "Canceling A's close changed active B.");
        Func<IReadOnlyList<ProjectEditSession>, MessageBoxResult> cancelAll = dirty =>
        { Assert(dirty.Select(project => project.Id).ToHashSet().SetEquals([first.Id, second.Id]), "Exit summary omitted a dirty work."); return MessageBoxResult.Cancel; };
        Assert(!(bool)Call(window, "ConfirmAllWorkspaces", cancelAll)! && manager.Sessions.Count == 2 && HpInput(window).Text == "invalid-close-B",
            "Canceling exit applied, saved or dropped input.");
        Func<string, WorkspaceLeaveChoice> discard = _ => WorkspaceLeaveChoice.Discard;
        Assert((bool)Call(window, "CloseProject", first, discard)! && manager.Sessions.Count == 1 && ReferenceEquals(manager.Active, second) && HpInput(window).Text == "invalid-close-B",
            "Discarding A changed B or required activating A.");
        Assert(LordDocument.Load(Path.Combine(session.TargetDirectory, "行为配置.lordjson")).Value("lord_hps_percent") == 100, "Close cancellation or discard published a draft.");
    }
    private static void Workspace04CheckpointFailure(MainWindow window, LordWorkspaceSession session, string root)
    {
        SeedLibrary(session, "Alpha"); Call(window, "RefreshLibrary");
        var manager = (WorkbenchSessionManager)Field(window, "workbench")!; var first = manager.Active!;
        string checkpoint = Path.Combine(session.CacheDirectory, "workspace.json");
        HpInput(window).Text = "unfinished-checkpoint";
        using (var held = new FileStream(checkpoint, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            OpenLord(window, "Alpha");
            Assert(first.CheckpointError is not null && first.Editors.Drafts.Values.Any(value => value.Contains("unfinished-checkpoint")), "Checkpoint failure lost the only in-memory input or was reported durable.");
        }
        Call(window, "ActivateProject", first, null);
        Assert(HpInput(window).Text == "unfinished-checkpoint", "Returning after checkpoint failure lost raw input.");
        Call(window, "CheckpointBeforeOperation");
        Assert(first.CheckpointError is null && File.ReadAllText(checkpoint).Contains("unfinished-checkpoint"), "Retry did not persist the same pending buffer after unlocking.");
    }
    private static void Workspace04Layout(MainWindow window, LordWorkspaceSession session, string root)
    {
        SeedLibrary(session, "Alpha", "Beta", "Gamma"); Call(window, "RefreshLibrary");
        foreach (string name in new[] { "Alpha", "Beta", "Gamma", "Test Lord" }) OpenLord(window, name);
        HpInput(window).Text = "layout draft";
        string output = Path.Combine(Environment.CurrentDirectory, "artifacts", "workspace04", DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff"));
        Directory.CreateDirectory(output);
        var content = (FrameworkElement)window.Content;
        content.SetValue(TextElement.ForegroundProperty, System.Windows.Application.Current.FindResource("Text"));
        foreach (var size in new[] { new Size(1280, 860), new Size(760, 460) })
        {
            Call(window, "UpdateCompactLayout", size);
            content.Measure(size); content.Arrange(new Rect(new Point(), size)); content.UpdateLayout();
            var save = (Button)Field(window, "SaveAllProjectsButton")!;
            var point = save.TranslatePoint(new Point(), content);
            Assert(save.ActualWidth > 40 && save.ActualHeight > 10 && point.X >= 0 && point.X + save.ActualWidth <= size.Width + 1 && point.Y + save.ActualHeight <= size.Height,
                "Save-all is clipped in workspace tabs at " + size);
            Assert(((ItemsControl)Field(window, "ProjectTabs")!).Items.Count == 4, "Project tabs do not represent all opened works.");
            var picture = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
            picture.Render(content); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(picture));
            using var stream = File.Create(Path.Combine(output, $"workspace-{size.Width}x{size.Height}.png")); encoder.Save(stream);
        }
        Console.WriteLine("INFO Workspace04 visual evidence " + output);
    }
}
