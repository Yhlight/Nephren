using System.IO.Compression;
using System.Text.Json;
using Nephren.Core;

internal static class WorkflowChecks
{
    private static LordField Hp => LordSchema.Fields.Single(item => item.Id == "lord_hps_percent");
    private static LordDocument Sample() => LordDocument.Load(Path.Combine(AppContext.BaseDirectory, "Samples/IndustryDemo.lordjson"));
    private static void Assert(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static void Reject<T>(Action action) where T : Exception { try { action(); } catch (T) { return; } throw new InvalidOperationException("Expected " + typeof(T).Name); }
    private static LordWorkspaceSession Open(string root)
    {
        var session = LordWorkspaceSession.Create(Path.Combine(root, "data"), "Workflow", Sample(), CastleDocument.New(), cacheRoot: Path.Combine(root, "cache"));
        new WorkspaceCommitService().Commit(session); return session;
    }
    private sealed class Editors(LordWorkspaceSession session) : IWorkspaceEditors
    {
        public bool IsBusy { get; set; }
        public WorkspaceSelection Selection { get; set; } = new(null, null);
        internal Dictionary<string, string> Values { get; } = [];
        public IReadOnlyDictionary<string, string> Drafts => Values;
        internal bool ConfirmBrush = true;
        internal int CaptureCount, ClearCount, BindCount, MediaCount;
        internal string? MediaText;
        private readonly HashSet<Guid> appliedCastles = [];
        public void CaptureDrafts() { CaptureCount++; session.SetPendingState(Values.Count == 0 ? "" : JsonSerializer.Serialize(Values)); }
        public void ApplyLordDraft(WorkspaceFile file, string draft)
        {
            if (!int.TryParse(draft, out int hp)) { Selection = Selection with { Lord = file.Id }; throw new FormatException("invalid field draft"); }
            ((LordDocument)session.OpenDocument(session.Resolve(file.Path))).Set(Hp, hp);
        }
        public bool ApplyCastleDraft(WorkspaceFile file)
        {
            Selection = Selection with { Castle = file.Id };
            if (!ConfirmBrush) return false;
            if (appliedCastles.Add(file.Id)) ((CastleDocument)session.OpenDocument(session.Resolve(file.Path))).InsertSteps(1, [new CastleStep(25, [2020, 2021], false)]);
            return true;
        }
        public bool ApplyCurrentEdits() { SaveMediaText(); return ConfirmBrush; }
        public void SaveMediaText() { MediaCount++; if (MediaText is not null) session.WorkingDeployment.SaveMediaText(session.Name, MediaText); }
        public void ClearDrafts() { ClearCount++; Values.Clear(); }
        public void Rebind() => BindCount++;
    }
    internal static void SaveAndSelection(string root)
    {
        using var session = Open(root); var workflow = new WorkspaceWorkflow(session);
        string extraLord = session.AddDocument(Sample(), "Other"), extraCastle = session.AddDocument(CastleDocument.New(), "Other castle");
        new WorkspaceCommitService().Commit(session);
        var selected = workflow.ChooseFiles(new(null, null)); var editors = new Editors(session) { Selection = selected, MediaText = "NICKNAME1 = \"workflow title\"\n" };
        var lord = session.Snapshot.Files.Single(file => session.Resolve(file.Path) == extraLord);
        var castle = session.Snapshot.Files.Single(file => session.Resolve(file.Path) == extraCastle);
        editors.Values["lord:" + lord.Id] = "151"; editors.Values["castle:" + castle.Id] = "brush";
        Assert(workflow.SaveAsync(editors).GetAwaiter().GetResult(), "Headless save canceled.");
        Assert(!session.IsDirty && session.PendingState.Length == 0 && editors.Values.Count == 0 && editors.Selection == selected && editors.BindCount == 1, "Save did not preserve selection and clear durable drafts.");
        Assert(LordDocument.Load(Path.Combine(session.TargetDirectory, "Other.lordjson")).Value(Hp.Id) == 151 && CastleDocument.Load(Path.Combine(session.TargetDirectory, "Other castle.aivjson")).Steps.Count == 2, "Multi-file save missed a draft.");
        Assert(File.ReadAllText(new LordDeployment(session.DataDirectory).MediaDirectory(session.Name) + "/text.txt").Contains("workflow title"), "Save omitted media text.");
    }
    internal static void LeaveAndCancellation(string root)
    {
        using var session = Open(root); var workflow = new WorkspaceWorkflow(session); var editors = new Editors(session);
        int choices = 0, saves = 0;
        Assert(workflow.TryLeave(editors, _ => { choices++; return WorkspaceLeaveChoice.Cancel; }, () => { saves++; return true; }) && choices == 0, "Clean leave prompted for confirmation.");
        var file = session.Snapshot.Files.First(file => file.Path.EndsWith(".lordjson")); editors.Values["lord:" + file.Id] = "invalid";
        Assert(!workflow.TryLeave(editors, _ => WorkspaceLeaveChoice.Cancel, () => { saves++; return true; }) && saves == 0 && editors.Values.Count == 1, "Cancel discarded drafts or invoked saving.");
        Reject<FormatException>(() => workflow.Prepare(editors)); Assert(editors.ClearCount == 0 && session.IsDirty, "Invalid input was cleared.");
        editors.Values["lord:" + file.Id] = "152"; editors.ConfirmBrush = false;
        Assert(!workflow.Prepare(editors) && editors.Values.Count == 1 && editors.BindCount == 0, "Canceled brush cleared or rebound the editor.");
        editors.ConfirmBrush = true;
        Assert(workflow.TryLeave(editors, _ => WorkspaceLeaveChoice.Save, () => workflow.SaveAsync(editors).GetAwaiter().GetResult()) && !session.IsDirty, "Save-and-leave did not use the shared save pipeline.");
        editors.Values["lord:" + file.Id] = "153";
        Reject<IOException>(() => workflow.TryLeave(editors, _ => WorkspaceLeaveChoice.Save, () => throw new IOException("save failed")));
        Assert(editors.Values.Count == 1 && session.IsDirty, "Save failure cleared drafts.");
        Assert(workflow.TryLeave(editors, _ => WorkspaceLeaveChoice.Discard, () => false) && !session.IsDirty && editors.Values.Count == 0, "Explicit discard did not finish.");
        editors.IsBusy = true; int captures = editors.CaptureCount;
        Assert(!workflow.TryLeave(editors, _ => throw new InvalidOperationException(), () => false), "Busy editor could leave.");
        Reject<InvalidOperationException>(() => workflow.Prepare(editors)); Assert(editors.CaptureCount == captures, "Busy preparation changed drafts.");
    }
    internal static void FileSelection(string root)
    {
        using var session = Open(root); var workflow = new WorkspaceWorkflow(session);
        string alpha = session.AddDocument(CastleDocument.New(), "Alpha"), zulu = session.AddDocument(CastleDocument.New(), "Zulu");
        var files = session.Snapshot.Files; var a = files.Single(file => session.Resolve(file.Path) == alpha); var z = files.Single(file => session.Resolve(file.Path) == zulu);
        var first = workflow.ChooseFiles(new(null, null));
        Assert(first.Castle == files.Where(file => file.Path.EndsWith(".aivjson")).OrderBy(file => Path.GetFileName(file.Path), StringComparer.CurrentCultureIgnoreCase).First().Id, "Default selection differs from displayed file order.");
        Assert(workflow.ChooseFiles(new(null, a.Id), ["", z.Path]).Castle == a.Id && workflow.ChooseFiles(new(null, Guid.NewGuid()), ["", z.Path]).Castle == z.Id, "Current or remembered selection precedence changed.");
        session.RemoveFile(zulu); Assert(workflow.ChooseFiles(new(null, z.Id), ["", z.Path]).Castle == first.Castle, "Removed remembered file did not fall back.");
        var editors = new Editors(session) { Selection = first }; editors.Values["lord:" + first.Lord] = "raw invalid";
        var next = workflow.SelectFile(editors, alpha); Assert(next.Castle == a.Id && next.Lord == first.Lord && editors.Values.Count == 1 && session.PendingState.Contains("raw invalid"), "File switching lost another file's raw input.");
        int captures = editors.CaptureCount;
        Reject<InvalidOperationException>(() => workflow.SelectFile(editors, Path.Combine(root, "outside.lordjson")));
        Assert(editors.CaptureCount == captures, "Foreign file changed editor state.");
        Assert(workflow.RememberSelection(next)[1] == a.Path, "Selection preferences contain a working-cache absolute path.");
    }
    internal static void SnapshotOutputs(string root)
    {
        using var session = Open(root); var workflow = new WorkspaceWorkflow(session);
        var file = session.Snapshot.Files.First(file => file.Path.EndsWith(".lordjson")); var document = (LordDocument)session.OpenDocument(session.Resolve(file.Path));
        var stale = workflow.CaptureOutputSnapshot(); document.Set(Hp, 161);
        string zip = Path.Combine(root, "output.zip"); File.WriteAllText(zip, "old archive");
        Reject<IOException>(() => workflow.ExportZipAsync(stale, zip).GetAwaiter().GetResult()); Assert(File.ReadAllText(zip) == "old archive", "Stale preview replaced the ZIP.");
        var snapshot = workflow.CaptureOutputSnapshot(); workflow.ExportZipAsync(snapshot, zip).GetAwaiter().GetResult();
        using (var archive = ZipFile.OpenRead(zip)) using (var reader = new StreamReader(archive.Entries.Single(entry => entry.Name.EndsWith(".lordjson")).Open()))
            Assert(LordDocument.Parse(reader.ReadToEnd()).Value(Hp.Id) == 161, "Output used the saved version instead of current content.");
        string copy = Path.Combine(root, "copy.lordjson"); workflow.SaveFileCopyAsync(session.Resolve(file.Path), copy).GetAwaiter().GetResult();
        Assert(LordDocument.Load(copy).Value(Hp.Id) == 161 && session.IsDirty && LordDocument.Load(Path.Combine(session.TargetDirectory, Path.GetFileName(file.Path))).Value(Hp.Id) == 100, "Copy changed the save target or baseline.");
        string target = Path.Combine(root, "published"); workflow.DeployAsync(snapshot, new(target, "Output")).GetAwaiter().GetResult();
        string fingerprint = WorkspaceCommitService.TargetFingerprint(target, "Output"); string external = Path.Combine(new LordDeployment(target).Destination("Output", true), "external.txt"); File.WriteAllText(external, "keep");
        Reject<IOException>(() => workflow.DeployAsync(snapshot, new(target, "Output", true, fingerprint)).GetAwaiter().GetResult()); Assert(File.ReadAllText(external) == "keep" && session.IsDirty, "Output ignored target changes or marked the source saved.");
        File.WriteAllText(session.Resolve(file.Path), "external cache edit");
        Reject<IOException>(() => workflow.ExportZipAsync(snapshot, zip).GetAwaiter().GetResult());
        File.WriteAllBytes(session.Resolve(file.Path), snapshot.Read(snapshot.Files.Single(item => item.Id == file.Id)));
        session.SetPendingState("raw draft"); Reject<InvalidOperationException>(() => workflow.CaptureOutputSnapshot()); session.SetPendingState("");
    }
    internal static void CheckpointFailure(string root)
    {
        using var session = Open(root); var workflow = new WorkspaceWorkflow(session); var editors = new Editors(session);
        var file = session.Snapshot.Files.First(file => file.Path.EndsWith(".lordjson")); editors.Values["lord:" + file.Id] = "170";
        using (var held = new FileStream(Path.Combine(session.CacheDirectory, "workspace.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            bool rejected = false;
            try { workflow.Prepare(editors); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { rejected = true; }
            Assert(rejected, "Locked checkpoint unexpectedly allowed preparation.");
            Assert(editors.Values.Count == 1 && editors.ClearCount == 0 && session.IsDirty, "Checkpoint failure discarded editor state.");
        }
        Assert(workflow.SaveAsync(editors).GetAwaiter().GetResult() && !session.IsDirty, "Headless workflow cannot retry preparation.");
    }
}
