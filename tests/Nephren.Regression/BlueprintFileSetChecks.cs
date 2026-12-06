using System.Text.Json.Nodes;
using System.Diagnostics;
using System.Reflection;
using Nephren.Core;

internal static class BlueprintFileSetChecks
{
    private static void Assert(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    internal static void WorkspaceCopies(string root)
    {
        var lord = LordDocument.Load(Path.Combine(AppContext.BaseDirectory, "Samples", "IndustryDemo.lordjson"));
        var raw = JsonNode.Parse(CastleDocument.New().ToJson())!;
        raw["future"] = new JsonObject { ["value"] = 42 };
        var castle = CastleDocument.Parse(raw.ToJsonString());
        castle.AddStage("主堡阶段", 0, 0); castle.AddBookmark("完成", 0);
        castle.AddObjectGroup("主堡组", new HashSet<int> { 0 }, new HashSet<int>());
        castle.AddGuide(CastleGuideAxis.Vertical, 50, true);
        using var session = LordWorkspaceSession.Create(Path.Combine(root, "data"), "Copy", lord, castle, cacheRoot: Path.Combine(root, "cache"));
        var workflow = new WorkspaceWorkflow(session);
        var file = session.Snapshot.Files.Single(file => file.Path.EndsWith(".aivjson"));
        var snapshot = session.CaptureSnapshot();
        string source = session.Resolve(file.Path), output = Path.Combine(root, "另存 副本.aivjson");
        workflow.SaveFileCopyAsync(source, output).GetAwaiter().GetResult();
        var reopened = CastleDocument.Load(output);
        Assert(reopened.ToJson() == castle.ToJson() && reopened.Stages.SequenceEqual(castle.Stages) && reopened.Bookmarks.SequenceEqual(castle.Bookmarks), "Workspace Save As omitted game data, stages or bookmarks.");
        Assert(reopened.ObjectGroups.Single().Name == "主堡组" && reopened.Guides.SequenceEqual(castle.Guides) && reopened.StepIdentity(0) == castle.StepIdentity(0), "Workspace Save As lost creation data or identities.");
        Assert(snapshot.Files.SequenceEqual(session.Snapshot.Files) && session.IsNew && !Directory.Exists(session.TargetDirectory), "Save As saved, rebound or changed the source workspace.");
        byte[] oldGame = File.ReadAllBytes(output), oldCompanion = File.ReadAllBytes(CastleDocument.CompanionPath(output));
        using (var locked = new FileStream(CastleDocument.CompanionPath(output), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var opened = (CastleDocument)session.OpenDocument(source);
            opened.RenameStage(opened.Stages[0].Id, "修改后");
            opened.SetPauseDelay(110);
            bool failed = false;
            try { workflow.SaveFileCopyAsync(source, output).GetAwaiter().GetResult(); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { failed = true; }
            Assert(failed && File.ReadAllBytes(output).SequenceEqual(oldGame) && File.ReadAllBytes(CastleDocument.CompanionPath(output)).SequenceEqual(oldCompanion), "Failed Save As partially overwrote an existing pair.");
        }
        foreach (byte[] opaque in new[] { new byte[] { 0xff, 0, 0x81 }, System.Text.Encoding.UTF8.GetBytes("{"), System.Text.Encoding.UTF8.GetBytes("{\"Version\":99}") })
        {
            session.PutFile(CastleDocument.CompanionPath(file.Path), opaque);
            string copy = Path.Combine(root, Guid.NewGuid() + ".aivjson");
            workflow.SaveFileCopyAsync(source, copy).GetAwaiter().GetResult();
            Assert(File.ReadAllBytes(CastleDocument.CompanionPath(copy)).SequenceEqual(opaque), "Save As rewrote malformed, opaque or future companion bytes.");
        }
    }
    internal static void Interrupt(string path, int phase)
    {
        var doc = CastleDocument.Load(path);
        doc.SetPauseDelay(110); doc.RenameStage(doc.Stages.Single().Id, "After");
        var hook = typeof(CastleDocument).Assembly.GetType("Nephren.Core.DocumentFileTransaction")!.GetProperty("WriteStep", BindingFlags.Static | BindingFlags.NonPublic)!;
        hook.SetValue(null, (Action<int>)(step => { if (step == phase) Environment.Exit(73); }));
        doc.Save(path);
        throw new InvalidOperationException("The interruption hook did not run.");
    }
    private static void Crash(string path, int phase)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) start.ArgumentList.Add(typeof(BlueprintFileSetChecks).Assembly.Location);
        start.ArgumentList.Add("--document-crash"); start.ArgumentList.Add(path); start.ArgumentList.Add(phase.ToString());
        using var child = Process.Start(start)!;
        if (!child.WaitForExit(20000)) { child.Kill(); child.WaitForExit(); throw new InvalidOperationException("Document interruption timed out."); }
        Assert(child.ExitCode == 73, "Document interruption did not exit at the requested transition.");
    }
    internal static void InterruptionRecovery(string root)
    {
        foreach (int phase in new[] { 1, 2, 3, 4, 6 })
        {
            string path = Path.Combine(root, phase + ".aivjson");
            var original = CastleDocument.New(); original.AddStage("Before", 0, 0); original.Save(path);
            Crash(path, phase);
            var recovered = CastleDocument.Load(path);
            Assert(recovered.AnnotationProblem is null && recovered.PauseDelay == (phase >= 3 ? 110 : 100) && recovered.Stages.Single().Name == (phase >= 3 ? "After" : "Before"), "Interrupted standalone save left mismatched blueprint and companion.");
            Assert(!Directory.EnumerateDirectories(root, "*.pending").Any(), "Successful recovery retained transaction payloads.");
        }
        string conflict = Path.Combine(root, "external.aivjson");
        var doc = CastleDocument.New(); doc.AddStage("Before", 0, 0); doc.Save(conflict);
        Crash(conflict, 1); byte[] interrupted = File.ReadAllBytes(conflict);
        File.AppendAllText(conflict, " "); byte[] external = File.ReadAllBytes(conflict); bool failed = false;
        try { CastleDocument.Load(conflict); } catch (IOException) { failed = true; }
        Assert(failed && File.ReadAllBytes(conflict).SequenceEqual(external) && Directory.EnumerateDirectories(root, "*.pending").Any(), "Recovery overwrote an external edit or removed recovery evidence.");
        File.WriteAllBytes(conflict, interrupted);
        Assert(CastleDocument.Load(conflict).PauseDelay == 100, "Protected recovery could not retry after resolving the conflict.");
    }
}
