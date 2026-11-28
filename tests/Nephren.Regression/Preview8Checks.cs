using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nephren.Core;

internal static class Preview8Checks
{
    private sealed class InlineProgress(Action<WorkspaceOperationProgress> report) : IProgress<WorkspaceOperationProgress>
    { public void Report(WorkspaceOperationProgress value) => report(value); }
    private static void Assert(bool value, string detail) { if (!value) throw new InvalidOperationException(detail); }
    private static void Reject<T>(Action action) where T : Exception
    { try { action(); } catch (T) { return; } throw new InvalidOperationException("Expected " + typeof(T).Name); }
    private static LordWorkspaceSession New(string root)
    {
        var lord = LordDocument.Load(Path.Combine(AppContext.BaseDirectory, "Samples/IndustryDemo.lordjson"));
        return LordWorkspaceSession.Create(Path.Combine(root, "data"), "Preview8", lord, CastleDocument.New(), cacheRoot: Path.Combine(root, "cache"));
    }
    private static string AddBlock(LordWorkspaceSession session, string contents)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(contents);
        string path = Path.Combine(session.BlobDirectory, Convert.ToHexString(SHA256.HashData(bytes)));
        File.WriteAllBytes(path, bytes);
        return path;
    }
    private static string Text(LordWorkspaceSnapshot snapshot, string path) => snapshot.ReadText(snapshot.Files.Single(file => file.Path == path));
    private static string HistoryRoot(LordWorkspaceSession session) => Path.Combine(session.DataDirectory, ".nephren-revisions");
    private static JsonObject Manifest(LordWorkspaceSession session, WorkspaceHistoryEntry entry) => JsonNode.Parse(File.ReadAllText(Path.Combine(HistoryRoot(session), entry.Key, "revision.json")))!.AsObject();
    private static void WriteManifest(LordWorkspaceSession session, WorkspaceHistoryEntry entry, JsonObject manifest) => File.WriteAllText(Path.Combine(HistoryRoot(session), entry.Key, "revision.json"), manifest.ToJsonString());

    internal static void CacheGc(string root)
    {
        using var session = New(root);
        session.PutFile("lord/notes.txt", "baseline"u8);
        new WorkspaceCommitService().Commit(session);
        session.PutFile("lord/notes.txt", "held"u8);
        var held = session.CaptureSnapshot();
        for (int index = 0; index < 90; index++) session.PutFile("lord/notes.txt", Encoding.UTF8.GetBytes("edit " + index));
        string orphan = AddBlock(session, "unreferenced");
        string checkpoint = File.ReadAllText(Path.Combine(session.CacheDirectory, "workspace.json"));
        var usage = LordWorkspaceSession.InspectCaches(Path.Combine(root, "cache"), session);
        Assert(usage.ReclaimableBytes > 0, "Current cache did not identify orphan blocks.");
        var result = session.CollectUnusedBlobs();
        Assert(result.RemovedFiles >= 20 && !File.Exists(orphan), "Unreachable editing blocks were retained.");
        Assert(Text(held, "lord/notes.txt") == "held", "A held snapshot was collected.");
        Assert(File.ReadAllText(Path.Combine(session.CacheDirectory, "workspace.json")) == checkpoint && session.IsDirty, "Maintenance altered checkpoint or dirty state.");
        int undos = 0;
        while (session.CanUndo) { session.Undo(); undos++; _ = Text(session.Snapshot, "lord/notes.txt"); }
        Assert(undos == 64, "Maintenance removed undo roots.");
        while (session.CanRedo) { session.Redo(); _ = Text(session.Snapshot, "lord/notes.txt"); }
        session.RestoreFile(session.Baseline.Single(file => file.Path == "lord/notes.txt").Id);
        Assert(Text(session.Snapshot, "lord/notes.txt") == "baseline", "Maintenance removed the saved baseline.");
        bool pendingProtected = false;
        session.PutFilesAsync(new Dictionary<string, byte[]> { ["media/pending.bin"] = "in flight"u8.ToArray() }, new InlineProgress(_ =>
        {
            Reject<IOException>(() => session.CollectUnusedBlobs());
            pendingProtected = true;
        })).GetAwaiter().GetResult();
        Assert(pendingProtected && Text(session.Snapshot, "media/pending.bin") == "in flight", "Pending async writes were not protected from collection.");
        GC.KeepAlive(held);
    }
    internal static void CacheProtection(string root)
    {
        using var session = New(root);
        new WorkspaceCommitService().Commit(session);
        string orphan = AddBlock(session, "orphan protected during conflict");
        string unknown = Path.Combine(session.CacheDirectory, "recovery-copy.txt");
        File.WriteAllText(unknown, "do not delete");
        Reject<IOException>(() => session.CollectUnusedBlobs());
        Assert(File.Exists(orphan), "Unknown recovery material did not protect the cache.");
        File.Delete(unknown);
        File.WriteAllText(session.Resolve("lord/external.txt"), "external draft");
        Reject<IOException>(() => session.CollectUnusedBlobs());
        File.Delete(session.Resolve("lord/external.txt"));
        string corrupt = Path.Combine(session.BlobDirectory, new string('A', 64));
        File.WriteAllText(corrupt, "corrupt orphan");
        using (File.Open(orphan, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var result = session.CollectUnusedBlobs();
            Assert(result.Protected.Count >= 2 && File.Exists(orphan) && File.Exists(corrupt), "Locked or corrupt blocks were not protected.");
        }
        string activeCache = session.CacheDirectory;
        LordWorkspaceSession.CleanCaches(Path.Combine(root, "cache"));
        Assert(Directory.Exists(activeCache) && File.Exists(orphan), "Another session's active lease was ignored.");
        session.SetPendingState("raw pending input");
        session.Dispose();
        var checkpointPath = Path.Combine(activeCache, "workspace.json");
        File.SetLastWriteTimeUtc(checkpointPath, DateTime.UtcNow.AddDays(-8));
        LordWorkspaceSession.CleanupSavedCaches(Path.Combine(root, "cache"));
        Assert(Directory.Exists(activeCache) && LordWorkspaceSession.Recoverable(Path.Combine(root, "cache")).Count == 1, "Pending input was deleted.");
        using (var recovered = LordWorkspaceSession.Recover(activeCache)) recovered.SetPendingState("");
        File.SetLastWriteTimeUtc(checkpointPath, DateTime.UtcNow.AddDays(-8));
        File.WriteAllText(Path.Combine(session.TargetDirectory, "external.txt"), "only published copy");
        LordWorkspaceSession.CleanupSavedCaches(Path.Combine(root, "cache"));
        Assert(Directory.Exists(activeCache), "Externally changed original did not protect its saved cache.");
        File.Delete(Path.Combine(session.TargetDirectory, "external.txt"));
        string original = session.TargetDirectory;
        string moved = original + "-outside";
        Directory.Move(original, moved);
        LordWorkspaceSession.CleanupSavedCaches(Path.Combine(root, "cache"));
        Assert(Directory.Exists(activeCache), "Missing saved source did not protect its only cache.");
        Directory.Move(moved, original);
    }
    internal static void SharedHistory(string root)
    {
        using var session = New(root);
        byte[] media = new byte[8 * 1024 * 1024];
        Random.Shared.NextBytes(media);
        // Unknown attachments are saved losslessly but are not game exports.
        session.PutFile("media/unchanged.bin", media);
        session.PutFile("lord/notes.txt", "before"u8);
        var commit = new WorkspaceCommitService();
        commit.Commit(session);
        for (int index = 0; index < 3; index++)
        {
            session.PutFile("lord/notes.txt", Encoding.UTF8.GetBytes("saved " + index));
            commit.Commit(session);
        }
        var usage = WorkspaceStorageService.InspectHistory(session.DataDirectory);
        Assert(usage.Entries.Count == 3 && usage.Protected.Count == 0 && usage.Entries.All(entry => entry.Shared), "New saves did not use valid shared history.");
        Assert(usage.LogicalBytes > 24 * 1024 * 1024 && usage.StoredBytes < 9 * 1024 * 1024, "Unchanged media was stored more than once.");
        foreach (var entry in usage.Entries)
        {
            var files = Manifest(session, entry)["Files"]!.AsArray();
            string hash = files.Single(node => node!["Path"]!.GetValue<string>() == "media/unchanged.bin")!["Hash"]!.GetValue<string>();
            Assert(File.ReadAllBytes(Path.Combine(HistoryRoot(session), "blobs", hash)).SequenceEqual(media), "Complete history lost unchanged media.");
        }
        var archived = WorkspaceCommitService.ArchivedFiles(session.DataDirectory, session.Name).Where(item => item.Path == "lord/notes.txt").ToArray();
        Assert(archived.Length == 3 && Encoding.UTF8.GetString(WorkspaceCommitService.ReadArchivedFile(archived[^1])) == "before", "Historical changed contents cannot be restored.");
        Assert(!WorkspaceCommitService.ArchivedFiles(session.DataDirectory, session.Name).Any(item => item.Path.EndsWith("unchanged.bin")), "Restore list now exposes unchanged media as a change.");
        Console.WriteLine("INFO " + JsonSerializer.Serialize(new { storage = "shared-history", versions = 3, mediaBytes = media.Length, usage.LogicalBytes, usage.StoredBytes, savedBytes = usage.LogicalBytes - usage.StoredBytes }));
    }
    private static void MakeLegacy(LordWorkspaceSession session, WorkspaceHistoryEntry entry)
    {
        var manifest = Manifest(session, entry);
        foreach (var node in manifest["Files"]!.AsArray())
        {
            string output = Path.Combine(HistoryRoot(session), entry.Key, "before", node!["Path"]!.GetValue<string>());
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            File.Copy(Path.Combine(HistoryRoot(session), "blobs", node["Hash"]!.GetValue<string>()), output);
        }
        manifest.Remove("Version"); manifest.Remove("Files");
        WriteManifest(session, entry, manifest);
    }
    internal static void LegacyHistory(string root)
    {
        using var session = New(root);
        session.PutFile("media/keep.bin", new byte[1024 * 1024]);
        session.PutFile("lord/notes.txt", "first"u8);
        var commit = new WorkspaceCommitService(); commit.Commit(session);
        session.PutFile("lord/notes.txt", "second"u8); commit.Commit(session);
        var entry = WorkspaceStorageService.InspectHistory(session.DataDirectory).Entries.Single();
        MakeLegacy(session, entry);
        var old = WorkspaceStorageService.InspectHistory(session.DataDirectory);
        Assert(!old.Entries.Single().Shared && old.Protected.Count == 0, "Legacy history is no longer readable.");
        var expected = WorkspaceCommitService.ArchivedFiles(session.DataDirectory, session.Name).ToDictionary(file => file.Path, WorkspaceCommitService.ReadArchivedFile);
        var interrupted = new WorkspaceStorageService { MaintenanceStep = _ => throw new IOException("migration interrupted after manifest commit") };
        Reject<IOException>(() => interrupted.OptimizeHistory(session.DataDirectory));
        Assert(Directory.Exists(Path.Combine(HistoryRoot(session), entry.Key, "before")), "Interrupted migration deleted its old copy prematurely.");
        new WorkspaceStorageService().OptimizeHistory(session.DataDirectory);
        Assert(!Directory.Exists(Path.Combine(HistoryRoot(session), entry.Key, "before")) && WorkspaceStorageService.InspectHistory(session.DataDirectory).Entries.Single().Shared, "Migration retry did not finish cleanup.");
        foreach (var file in WorkspaceCommitService.ArchivedFiles(session.DataDirectory, session.Name)) Assert(expected[file.Path].SequenceEqual(WorkspaceCommitService.ReadArchivedFile(file)), "Migration changed historical bytes.");
        var archived = WorkspaceCommitService.ArchivedFiles(session.DataDirectory, session.Name).First();
        File.WriteAllText(archived.ContentPath, "corrupt");
        Reject<InvalidDataException>(() => WorkspaceCommitService.ReadArchivedFile(archived));
        Assert(WorkspaceStorageService.InspectHistory(session.DataDirectory).Protected.Count > 0, "Corrupt shared history was not protected.");
    }
    internal static void HistoryDeletion(string root)
    {
        using var session = New(root);
        session.PutFile("media/shared.bin", new byte[1024 * 1024]);
        session.PutFile("lord/notes.txt", "first"u8);
        var commit = new WorkspaceCommitService(); commit.Commit(session);
        for (int i = 0; i < 3; i++) { session.PutFile("lord/notes.txt", Encoding.UTF8.GetBytes("save " + i)); commit.Commit(session); }
        var usage = WorkspaceStorageService.InspectHistory(session.DataDirectory);
        var selected = usage.Entries.Take(2).ToArray();
        var interrupted = new WorkspaceStorageService { MaintenanceStep = step => { if (step == 1) throw new IOException("delete interrupted"); } };
        Reject<IOException>(() => interrupted.DeleteHistory(session.DataDirectory, selected));
        Assert(WorkspaceStorageService.InspectHistory(session.DataDirectory).Entries.Count == 3, "Failed deletion did not roll back the moved revision.");
        string path = Path.Combine(HistoryRoot(session), selected[0].Key, "revision.json");
        string original = File.ReadAllText(path);
        File.AppendAllText(path, " ");
        Reject<IOException>(() => new WorkspaceStorageService().DeleteHistory(session.DataDirectory, selected));
        File.WriteAllText(path, original);
        long estimate = WorkspaceStorageService.EstimateHistoryDeletion(session.DataDirectory, selected);
        var result = new WorkspaceStorageService().DeleteHistory(session.DataDirectory, selected);
        Assert(result.ReclaimedBytes == estimate && WorkspaceStorageService.InspectHistory(session.DataDirectory).Entries.Count == 1, "Selected deletion reclaimed unexpected bytes.");
        var last = WorkspaceStorageService.InspectHistory(session.DataDirectory).Entries.Single();
        Assert(last.LogicalBytes > 1024 * 1024 && Directory.GetFiles(Path.Combine(HistoryRoot(session), "blobs")).Any(file => new FileInfo(file).Length == 1024 * 1024), "Shared media referenced by retained history was deleted.");
        new WorkspaceStorageService().DeleteHistory(session.DataDirectory, [last]);
        Assert(Directory.GetFiles(Path.Combine(HistoryRoot(session), "blobs")).Length == 0 && Directory.Exists(session.TargetDirectory), "Last history cleanup removed live data or leaked blocks.");
    }
    internal static void InterruptedStorage(string root)
    {
        using var session = New(root);
        session.PutFile("lord/notes.txt", "before"u8);
        var commit = new WorkspaceCommitService(); commit.Commit(session);
        session.PutFile("lord/notes.txt", "after"u8);
        // Stop committed archival before any block is written, as preview.7 could do.
        string obstruction = HistoryRoot(session);
        var interrupted = new WorkspaceCommitService { CommitStep = step => { if (step == 4) File.WriteAllText(obstruction, "blocked"); } };
        Reject<IOException>(() => interrupted.Commit(session));
        File.Delete(obstruction);
        string journalPath = Path.Combine(session.DataDirectory, ".nephren-workspace-pending", "transaction.json");
        var journal = JsonNode.Parse(File.ReadAllText(journalPath))!.AsObject();
        journal.Remove("ArchiveKey"); journal.Remove("SavedUtc"); // Legacy committed journal compatibility.
        File.WriteAllText(journalPath, journal.ToJsonString());
        WorkspaceCommitService.Recover(session.DataDirectory);
        WorkspaceCommitService.Recover(session.DataDirectory);
        var entry = WorkspaceStorageService.InspectHistory(session.DataDirectory).Entries.Single();
        Assert(Encoding.UTF8.GetString(WorkspaceCommitService.ReadArchivedFile(WorkspaceCommitService.ArchivedFiles(session.DataDirectory, session.Name).Single())) == "before", "Legacy committed journal lost its old bytes.");
        string stage = Path.Combine(HistoryRoot(session), ".deleting");
        var inventory = new Dictionary<string, Dictionary<string, string>> { [entry.Key] = new() { ["revision.json"] = entry.Fingerprint } };
        Directory.CreateDirectory(stage);
        File.WriteAllText(Path.Combine(stage, "deletion.json"), JsonSerializer.Serialize(new { Committed = false, Keys = new[] { entry.Key }, Inventory = inventory }));
        Directory.Move(Path.Combine(HistoryRoot(session), entry.Key), Path.Combine(stage, entry.Key));
        Assert(WorkspaceStorageService.InspectHistory(session.DataDirectory).Protected.Count > 0, "Interrupted deletion was not protected during inspection.");
        new WorkspaceStorageService().CleanHistoryBlocks(session.DataDirectory);
        Assert(WorkspaceStorageService.InspectHistory(session.DataDirectory).Entries.Count == 1, "Uncommitted deletion was not restored.");
        Directory.CreateDirectory(stage);
        File.WriteAllText(Path.Combine(stage, "deletion.json"), JsonSerializer.Serialize(new { Committed = true, Keys = new[] { entry.Key }, Inventory = inventory }));
        Directory.Move(Path.Combine(HistoryRoot(session), entry.Key), Path.Combine(stage, entry.Key));
        string outside = Path.Combine(stage, entry.Key, "external-copy.txt");
        File.WriteAllText(outside, "external recovery copy");
        Reject<IOException>(() => new WorkspaceStorageService().CleanHistoryBlocks(session.DataDirectory));
        Assert(File.Exists(outside), "Resumed deletion removed an externally added recovery copy.");
        File.Delete(outside);
        new WorkspaceStorageService().CleanHistoryBlocks(session.DataDirectory);
        Assert(!Directory.Exists(stage) && WorkspaceStorageService.InspectHistory(session.DataDirectory).Entries.Count == 0 && Directory.GetFiles(Path.Combine(HistoryRoot(session), "blobs")).Length == 0, "Committed deletion was not finalized.");
        using var repeated = New(Path.Combine(root, "idempotent"));
        repeated.PutFile("lord/notes.txt", "original"u8);
        commit.Commit(repeated);
        repeated.PutFile("lord/notes.txt", "saved"u8);
        var blocked = new WorkspaceCommitService { CommitStep = step => { if (step == 4) File.WriteAllText(HistoryRoot(repeated), "blocked"); } };
        Reject<IOException>(() => blocked.Commit(repeated));
        string pendingCopy = Path.Combine(root, "pending-copy");
        string repeatedPending = Path.Combine(repeated.DataDirectory, ".nephren-workspace-pending");
        Copy(repeatedPending, pendingCopy);
        File.Delete(HistoryRoot(repeated));
        WorkspaceCommitService.Recover(repeated.DataDirectory);
        Copy(pendingCopy, repeatedPending);
        WorkspaceCommitService.Recover(repeated.DataDirectory);
        Assert(WorkspaceStorageService.InspectHistory(repeated.DataDirectory).Entries.Count == 1 && File.ReadAllText(repeated.Resolve("lord/notes.txt")) == "saved", "Retrying an already archived commit duplicated history or lost current contents.");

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
    internal static void StorageProtection(string root)
    {
        string absent = Path.Combine(root, "absent");
        Assert(WorkspaceStorageService.InspectHistory(absent).StoredBytes == 0 && LordWorkspaceSession.InspectCaches(absent).StoredBytes == 0 && !Directory.Exists(absent), "Read-only inspection created directories.");
        using var session = New(root);
        session.PutFile("lord/notes.txt", "before"u8);
        var commit = new WorkspaceCommitService(); commit.Commit(session);
        session.PutFile("lord/notes.txt", "after"u8); commit.Commit(session);
        var usage = WorkspaceStorageService.InspectHistory(session.DataDirectory);
        using (File.Open(Path.Combine(session.DataDirectory, ".nephren-publish.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Reject<IOException>(() => new WorkspaceStorageService().DeleteHistory(session.DataDirectory, usage.Entries));
        string pending = Path.Combine(session.DataDirectory, ".nephren-workspace-pending");
        Directory.CreateDirectory(pending);
        File.WriteAllText(Path.Combine(pending, "owner"), "unresolved");
        Reject<IOException>(() => new WorkspaceStorageService().CleanHistoryBlocks(session.DataDirectory));
        Assert(File.Exists(Path.Combine(pending, "owner")), "Maintenance auto-recovered a pending transaction.");
        Directory.Delete(pending, true);
        string unknown = Path.Combine(HistoryRoot(session), "unknown-recovery");
        Directory.CreateDirectory(unknown);
        File.WriteAllText(Path.Combine(unknown, "keep.txt"), "unknown");
        string pool = Path.Combine(HistoryRoot(session), "blobs");
        byte[] bytes = "orphan protected by unknown manifest"u8.ToArray();
        string block = Path.Combine(pool, Convert.ToHexString(SHA256.HashData(bytes)));
        File.WriteAllBytes(block, bytes);
        var result = new WorkspaceStorageService().CleanHistoryBlocks(session.DataDirectory);
        Assert(result.Protected.Count > 0 && File.Exists(block), "Unknown history did not prevent block collection.");
        string extra = Path.Combine(HistoryRoot(session), usage.Entries[0].Key, "external.txt");
        File.WriteAllText(extra, "external recovery");
        Reject<InvalidDataException>(() => new WorkspaceStorageService().DeleteHistory(session.DataDirectory, usage.Entries));
        Assert(File.Exists(extra), "Historical external contents were deleted.");
        File.Delete(extra);
        File.Delete(Path.Combine(unknown, "keep.txt"));
        Directory.Delete(unknown);
        string external = Path.Combine(root, "external-protected");
        Directory.CreateDirectory(external);
        File.WriteAllText(Path.Combine(external, "keep.txt"), "outside cache and history");
        string link = Path.Combine(session.BlobDirectory, "linked-directory");
        bool created = false;
        try
        {
            try { Directory.CreateSymbolicLink(link, external); created = true; }
            catch (UnauthorizedAccessException) { Console.WriteLine("INFO Directory symlink test skipped: Windows privilege is unavailable."); }
            if (created)
            {
                Reject<IOException>(() => session.CollectUnusedBlobs());
                Assert(File.ReadAllText(Path.Combine(external, "keep.txt")) == "outside cache and history", "Cache cleanup followed an external link.");
            }
        }
        finally { if (created) Directory.Delete(link); }
        string blockLink = Path.Combine(pool, new string('B', 64));
        created = false;
        try
        {
            try { File.CreateSymbolicLink(blockLink, Path.Combine(external, "keep.txt")); created = true; }
            catch (UnauthorizedAccessException) { Console.WriteLine("INFO File symlink test skipped: Windows privilege is unavailable."); }
            if (created)
            {
                Assert(WorkspaceStorageService.InspectHistory(session.DataDirectory).Protected.Count > 0, "Linked history content was not protected.");
                new WorkspaceStorageService().CleanHistoryBlocks(session.DataDirectory);
                Assert(File.Exists(blockLink) && File.ReadAllText(Path.Combine(external, "keep.txt")) == "outside cache and history", "History cleanup followed an external link.");
            }
        }
        finally { if (created) File.Delete(blockLink); }
    }
}
