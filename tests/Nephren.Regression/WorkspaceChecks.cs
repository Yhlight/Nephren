using System.IO.Compression;
using System.Text;
using Nephren.Core;

internal static class WorkspaceChecks
{
    internal static void Staging(string root)
    {
        var deployment = Seed(root);
        string original = deployment.Destination("甲", true);
        using var session = LordWorkspaceSession.Open(deployment.DataDirectory, deployment.Installed().Single(), Path.Combine(root, "cache"));
        var lord = (LordDocument)session.OpenDocument(Path.Combine(session.Owner.Directory, "行为配置.lordjson"));
        lord.Set(LordSchema.Fields.Single(field => field.Id == "lord_hps_percent"), 150);
        session.WorkingDeployment.SaveMediaText("甲", "NICKNAME1 = \"新版\"\n");
        session.Capture("称号");
        Directory.CreateDirectory(session.WorkingDeployment.MediaDirectory("Conflict"));
        Expect<IOException>(() => session.Rename("Conflict"));
        Assert(session.Name == "甲" && Directory.Exists(session.Owner.Directory) && deployment.ReadMediaText("甲").Contains("原版"), "Failed staged rename did not restore both working paths.");
        session.RenameFile(Path.Combine(session.Owner.Directory, "城堡蓝图.aivjson"), "新版蓝图");
        session.Rename("乙");
        Assert(session.IsDirty && Directory.Exists(original) && !Directory.Exists(deployment.Destination("乙", true)), "Staging mutated the source.");
        new WorkspaceCommitService().Commit(session);
        string target = deployment.Destination("乙", true);
        Assert(!Directory.Exists(original) && File.Exists(Path.Combine(target, "新版蓝图.aivjson")), "Rename did not commit the lord and files.");
        Assert(deployment.ReadMediaText("乙").Contains("新版") && File.ReadAllText(Path.Combine(target, "notes.txt")) == "unknown", "Commit lost media or opaque files.");
        Assert(LordDocument.Load(Path.Combine(target, "行为配置.lordjson")).Value("lord_hps_percent") == 150 && !session.IsDirty, "Commit did not establish its saved baseline.");
        session.Undo();
        Assert(session.Name == "甲" && session.IsDirty && Directory.Exists(target), "Undo after saving should stage an edit, not change disk.");
        session.Redo();
        Assert(session.Name == "乙" && !session.IsDirty, "Redo did not return to the committed state.");
    }

    internal static void Rollback(string root)
    {
        for (int step = 1; step <= 4; step++)
        {
            string test = Path.Combine(root, step.ToString());
            var deployment = Seed(test);
            using var session = LordWorkspaceSession.Open(deployment.DataDirectory, deployment.Installed().Single(), Path.Combine(test, "cache"));
            session.WorkingDeployment.SaveMediaText("甲", "NICKNAME1 = \"changed\"\n");
            session.Capture("媒体");
            session.Rename("乙");
            var service = new WorkspaceCommitService { CommitStep = current => { if (current == step) throw new IOException("injected interruption"); } };
            Expect<IOException>(() => service.Commit(session));
            Assert(Directory.Exists(deployment.Destination("甲", true)) && !Directory.Exists(deployment.Destination("乙", true)), "Rollback left a partial directory rename.");
            Assert(deployment.ReadMediaText("甲").Contains("原版") && session.IsDirty, "Rollback lost source or staged edits.");
            new WorkspaceCommitService().Commit(session);
            Assert(deployment.ReadMediaText("乙").Contains("changed"), "Retry did not publish staged media.");
        }
    }

    internal static void Conflicts(string root)
    {
        var deployment = Seed(root);
        using var session = LordWorkspaceSession.Open(deployment.DataDirectory, deployment.Installed().Single(), Path.Combine(root, "cache"));
        session.Rename("乙");
        string original = Path.Combine(deployment.Destination("甲", true), "notes.txt");
        File.WriteAllText(original, "external");
        Expect<IOException>(() => new WorkspaceCommitService().Commit(session));
        Assert(File.ReadAllText(original) == "external" && session.IsDirty, "Conflict overwrote external content.");
    }

    internal static void RecoveryAndSharing(string root)
    {
        var deployment = Seed(root);
        string cache = Path.Combine(root, "cache");
        string working;
        using (var session = LordWorkspaceSession.Open(deployment.DataDirectory, deployment.Installed().Single(), cache))
        {
            working = session.CacheDirectory;
            var lord = (LordDocument)session.OpenDocument(Path.Combine(session.Owner.Directory, "行为配置.lordjson"));
            lord.Set(LordSchema.Fields.Single(field => field.Id == "lord_hps_percent"), 125);
            session.SetPendingState("pending field buffer");
        }
        Assert(LordWorkspaceSession.Recoverable(cache).Count == 1, "Missing recoverable workspace.");
        using var recovered = LordWorkspaceSession.Recover(working);
        Assert(recovered.IsDirty && recovered.PendingState == "pending field buffer", "Recovery lost pending input state.");
        recovered.SetPendingState("");
        string archive = Path.Combine(root, "current.zip");
        new WorkspaceCommitService().ExportZip(recovered.CaptureSnapshot(), archive);
        using (var zip = ZipFile.OpenRead(archive))
        using (var reader = new StreamReader(zip.Entries.Single(file => file.Name.EndsWith(".lordjson")).Open()))
            Assert(LordDocument.Parse(reader.ReadToEnd()).Value("lord_hps_percent") == 125, "ZIP exported the disk baseline instead of the workspace.");
        Assert(LordDocument.Load(Path.Combine(deployment.Destination("甲", true), "行为配置.lordjson")).Value("lord_hps_percent") == 100 && recovered.IsDirty, "Export saved or cleaned the workspace.");
        using var imported = LordWorkspaceSession.Import(Path.Combine(root, "other-data"), archive, Path.Combine(root, "other-cache"));
        Assert(imported.IsNew && !Directory.Exists(imported.TargetDirectory), "Import installed before Save All.");
        new WorkspaceCommitService().Commit(imported);
        Assert(File.Exists(Path.Combine(imported.TargetDirectory, "行为配置.lordjson")), "Imported workspace did not commit.");
    }

    internal static void RemovalAndMetadata(string root)
    {
        var deployment = Seed(root);
        using var session = LordWorkspaceSession.Open(deployment.DataDirectory, deployment.Installed().Single(), Path.Combine(root, "cache"));
        string path = Path.Combine(session.Owner.Directory, "城堡蓝图.aivjson");
        session.RemoveFile(path);
        Assert(File.Exists(Path.Combine(deployment.Destination("甲", true), "城堡蓝图.aivjson")), "Removal was not staged.");
        session.Undo();
        Assert(File.Exists(path) && !session.IsDirty, "Undo did not restore a staged removal.");
        session.RemoveFile(path);
        new WorkspaceCommitService().Commit(session);
        var archived = WorkspaceCommitService.ArchivedFiles(deployment.DataDirectory, "甲").Single(item => item.Path.EndsWith(".aivjson"));
        session.PutFile(archived.Path, File.ReadAllBytes(archived.ContentPath));
        Assert(!File.Exists(Path.Combine(deployment.Destination("甲", true), "城堡蓝图.aivjson")) && session.IsDirty, "Recovery should be staged.");
        new WorkspaceCommitService().Commit(session);
        var castle = CastleDocument.Parse("""{"pauseDelayAmount":100,"frames":[{"itemType":61,"tilePositionOfsets":[5544],"shouldPause":false},{"itemType":25,"tilePositionOfsets":[2020],"shouldPause":true,"future":1}],"miscItems":[]}""");
        string before = castle.ToJson();
        Expect<InvalidDataException>(() => castle.InsertSteps(2, [new(50, [2020], false)], new HashSet<int> { 2020 }));
        Assert(castle.ToJson() == before, "Blocked replacement changed paused or unknown data.");
    }

    internal static void Integrity(string root)
    {
        var deployment = Seed(root);
        string original = Path.Combine(deployment.Destination("甲", true), "行为配置.lordjson");
        File.WriteAllText(original, File.ReadAllText(original), new System.Text.UTF8Encoding(true));
        using var session = LordWorkspaceSession.Open(deployment.DataDirectory, deployment.Installed().Single(), Path.Combine(root, "cache"));
        string file = session.Resolve("lord/行为配置.lordjson");
        var initial = session.Snapshot.Files.Single(item => item.Path.EndsWith(".lordjson"));
        string renamed = session.RenameFile(file, "renamed");
        session.AddDocument(LordDocument.Load(renamed), "行为配置");
        Expect<IOException>(() => session.RestoreFile(initial.Id));
        Assert(File.Exists(renamed), "Restore conflict removed the current renamed file.");
        new WorkspaceCommitService().Commit(session);
        var snapshot = session.CaptureSnapshot();
        var changed = snapshot.Files.Single(item => item.Path.EndsWith("renamed.lordjson"));
        File.WriteAllText(Path.Combine(snapshot.BlobDirectory, changed.Hash), "corrupt");
        Expect<InvalidDataException>(() => new WorkspaceCommitService().ExportZip(snapshot, Path.Combine(root, "corrupt.zip")));
        Assert(!File.Exists(Path.Combine(root, "corrupt.zip")), "Corrupt blob was exported.");
    }

    internal static void InterruptedJournal(string root)
    {
        for (int step = 1; step <= 4; step++)
        {
            string fixture = Path.Combine(root, "step" + step);
            var deployment = Seed(fixture);
            using var session = LordWorkspaceSession.Open(deployment.DataDirectory, deployment.Installed().Single(), Path.Combine(fixture, "cache"));
            ((LordDocument)session.OpenDocument(session.Resolve("lord/行为配置.lordjson"))).Set(LordSchema.Fields.Single(field => field.Id == "lord_hps_percent"), 180);
            byte[]? journal = null;
            string? interrupted = null;
            new WorkspaceCommitService { CommitStep = current =>
            {
                if (current != step) return;
                string pending = Path.Combine(deployment.DataDirectory, ".nephren-workspace-pending");
                interrupted = Path.Combine(fixture, "interrupted");
                Copy(pending, interrupted);
                journal = File.ReadAllBytes(Path.Combine(pending, "transaction.json"));
                // Copy the exact disk state at the simulated process boundary before normal commit finishes.
                foreach (string category in new[] { "CustomLords", "CustomMedia" })
                    if (Directory.Exists(Path.Combine(deployment.DataDirectory, category))) Copy(Path.Combine(deployment.DataDirectory, category), Path.Combine(fixture, "disk", category));
            }}.Commit(session);
            Assert(journal is not null && interrupted is not null, "Commit transition was not observed.");
            string disk = Path.Combine(fixture, "disk");
            Copy(interrupted!, Path.Combine(disk, ".nephren-workspace-pending"));
            WorkspaceCommitService.Recover(disk);
            Assert(LordDocument.Load(Path.Combine(disk, "CustomLords", "甲", "行为配置.lordjson")).Value("lord_hps_percent") == 100, "Restart recovery did not restore source contents.");
            Assert(new LordDeployment(disk).ReadMediaText("甲").Contains("原版"), "Restart recovery lost media.");
            WorkspaceCommitService.Recover(disk);
        }
        static void Copy(string source, string destination)
        {
            Directory.CreateDirectory(destination);
            foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                string output = Path.Combine(destination, Path.GetRelativePath(source, file));
                Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                File.Copy(file, output);
            }
        }
    }

    internal static void Replacement(string root)
    {
        var deployment = Seed(root);
        using var source = LordWorkspaceSession.Open(deployment.DataDirectory, deployment.Installed().Single(), Path.Combine(root, "cache"));
        ((LordDocument)source.OpenDocument(source.Resolve("lord/行为配置.lordjson"))).Set(LordSchema.Fields.Single(field => field.Id == "lord_hps_percent"), 190);
        var service = new WorkspaceCommitService();
        string target = service.Deploy(source.CaptureSnapshot(), deployment.DataDirectory, "乙");
        File.WriteAllText(Path.Combine(target, "obsolete.txt"), "preserve in archive");
        Expect<IOException>(() => service.Deploy(source.CaptureSnapshot(), deployment.DataDirectory, "乙"));
        string fingerprint = WorkspaceCommitService.TargetFingerprint(deployment.DataDirectory, "乙");
        File.WriteAllText(Path.Combine(target, "obsolete.txt"), "external change after preview");
        Expect<IOException>(() => service.Deploy(source.CaptureSnapshot(), deployment.DataDirectory, "乙", true, fingerprint));
        Assert(File.ReadAllText(Path.Combine(target, "obsolete.txt")) == "external change after preview", "Output overwrote a change made after preview.");
        service.Deploy(source.CaptureSnapshot(), deployment.DataDirectory, "乙", replaceExisting: true);
        Assert(!File.Exists(Path.Combine(target, "obsolete.txt")), "Replacement left obsolete files.");
        Assert(WorkspaceCommitService.ArchivedFiles(deployment.DataDirectory, "乙").Any(item => item.Path == "lord/obsolete.txt"), "Replaced target file has no recovery copy.");
        Assert(LordDocument.Load(Path.Combine(source.TargetDirectory, "行为配置.lordjson")).Value("lord_hps_percent") == 100 && source.IsDirty, "Cross-lord output saved or changed the source.");
    }

    internal static void CacheRetention(string root)
    {
        var deployment = Seed(root);
        string cacheRoot = Path.Combine(root, "cache");
        string saved;
        using (var active = LordWorkspaceSession.Open(deployment.DataDirectory, deployment.Installed().Single(), cacheRoot))
        {
            saved = active.CacheDirectory;
            File.SetLastWriteTimeUtc(Path.Combine(saved, "workspace.json"), DateTime.UtcNow.AddDays(-8));
            LordWorkspaceSession.CleanupSavedCaches(cacheRoot);
            Assert(Directory.Exists(saved), "Cleanup removed an active session.");
        }
        File.SetLastWriteTimeUtc(Path.Combine(saved, "workspace.json"), DateTime.UtcNow.AddDays(-8));
        LordWorkspaceSession.CleanupSavedCaches(cacheRoot);
        Assert(!Directory.Exists(saved), "Cleanup kept an old saved cache.");
        string dirty;
        using (var draft = LordWorkspaceSession.Open(deployment.DataDirectory, deployment.Installed().Single(), cacheRoot))
        {
            dirty = draft.CacheDirectory;
            draft.Rename("未保存");
            Assert(LordWorkspaceSession.Recoverable(cacheRoot).Count == 0, "An active session was offered for recovery.");
        }
        File.SetLastWriteTimeUtc(Path.Combine(dirty, "workspace.json"), DateTime.UtcNow.AddDays(-8));
        LordWorkspaceSession.CleanupSavedCaches(cacheRoot);
        Assert(LordWorkspaceSession.Recoverable(cacheRoot).Count == 1, "Cleanup lost an unsaved draft.");
        using var fresh = LordWorkspaceSession.Create(deployment.DataDirectory, "New", LordDocument.Load(Path.Combine(deployment.Destination("甲", true), "行为配置.lordjson")), CastleDocument.New(), cacheRoot: cacheRoot);
        fresh.Discard();
        Assert(!fresh.IsDirty, "Discarded new draft stayed dirty.");
    }

    private static LordDeployment Seed(string root)
    {
        var deployment = new LordDeployment(Path.Combine(root, "data"));
        var sample = LordDocument.Load(Path.Combine(AppContext.BaseDirectory, "Samples", "IndustryDemo.lordjson"));
        string directory = deployment.CreateCustom("甲", sample, CastleDocument.New());
        File.WriteAllText(Path.Combine(directory, "notes.txt"), "unknown");
        deployment.SaveMediaText("甲", "NICKNAME1 = \"原版\"\n");
        return deployment;
    }

    private static void Assert(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static void Expect<T>(Action action) where T : Exception
    {
        try { action(); } catch (T) { return; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }
}

