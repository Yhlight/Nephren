using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Nephren.Core;

internal static class Preview15Checks
{
    private static LordDocument Sample() => LordDocument.Load(Path.Combine(AppContext.BaseDirectory, "Samples/IndustryDemo.lordjson"));
    private static readonly LordField Hp = LordSchema.Fields.Single(field => field.Id == "lord_hps_percent");
    private static void Assert(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static void Reject(Action action)
    {
        try { action(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { return; }
        throw new InvalidOperationException("Expected protected output failure.");
    }
    private static LordWorkspaceSession Session(string root)
    {
        var session = LordWorkspaceSession.Create(Path.Combine(root, "data"), "Retry", Sample(), CastleDocument.New(), cacheRoot: Path.Combine(root, "cache"));
        new WorkspaceCommitService().Commit(session);
        return session;
    }
    internal static void StagingFailures(string root)
    {
        foreach (string fault in new[] { "working", "blob", "checkpoint" })
        {
            using var session = Session(Path.Combine(root, fault));
            var file = session.Snapshot.Files.Single(file => file.Path.EndsWith(".lordjson"));
            var document = (LordDocument)session.OpenDocument(session.Resolve(file.Path));
            int original = document.Value(Hp.Id)!.Value;
            var candidate = LordDocument.Parse(document.ToJson()); candidate.Set(Hp, original + 1);
            string blob = Path.Combine(session.BlobDirectory, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(candidate.ToJson()))));
            string lockedPath = fault == "checkpoint" ? Path.Combine(session.CacheDirectory, "workspace.json") : session.Resolve(file.Path);
            if (fault == "blob") Directory.CreateDirectory(blob);
            using (var held = fault == "blob" ? null : new FileStream(lockedPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                document.Set(Hp, original + 1);
                Assert(session.IsDirty && session.HasUnstagedChanges && session.CanUndo, "Failed staging reported saved or disabled undo: " + fault);
                Assert(document.Value(Hp.Id) == original + 1 && session.StagingIssues.Count > 0, "Failed staging lost the accepted edit.");
                Assert(LordDocument.Parse(session.Snapshot.ReadText(file)).Value(Hp.Id) == original, "Failed checkpoint published a new snapshot.");
                Reject(() => new WorkspaceCommitService().Commit(session));
                Reject(() => session.ExportBackup(Path.Combine(root, fault + ".nephren-backup")));
                Reject(session.Undo);
                Assert(document.Value(Hp.Id) == original + 1, "Failed output replayed or discarded the edit.");
                if (fault != "blob") document.Set(Hp, original + 2);
            }
            if (fault == "blob") Directory.Delete(blob);
            int expected = fault == "blob" ? original + 1 : original + 2;
            new WorkspaceCommitService().Commit(session);
            Assert(!session.HasUnstagedChanges && !session.IsDirty && document.Value(Hp.Id) == expected, "Retry did not accept the current version.");
            Assert(LordDocument.Load(Path.Combine(session.TargetDirectory, Path.GetFileName(file.Path))).Value(Hp.Id) == expected, "Retry saved a stale version.");
            session.Undo();
            Assert(((LordDocument)session.OpenDocument(session.Resolve(file.Path))).Value(Hp.Id) == original, "Retry did not coalesce the failed interval into one undo step.");
            session.Redo();
            Assert(((LordDocument)session.OpenDocument(session.Resolve(file.Path))).Value(Hp.Id) == expected, "Retry redo lost edits.");
        }
    }
    internal static void StagingConflicts(string root)
    {
        using var session = Session(root);
        var file = session.Snapshot.Files.Single(file => file.Path.EndsWith(".lordjson"));
        var document = (LordDocument)session.OpenDocument(session.Resolve(file.Path));
        string checkpoint = Path.Combine(session.CacheDirectory, "workspace.json");
        using (var held = new FileStream(checkpoint, FileMode.Open, FileAccess.Read, FileShare.Read)) document.Set(Hp, 121);
        File.WriteAllText(session.Resolve(file.Path), "external evidence");
        Reject(session.RetryStaging);
        Assert(File.ReadAllText(session.Resolve(file.Path)) == "external evidence" && document.Value(Hp.Id) == 121 && session.HasUnstagedChanges, "Retry overwrote external evidence or lost memory.");
        session.Discard();
        Assert(!session.HasUnstagedChanges && !session.IsDirty && ((LordDocument)session.OpenDocument(session.Resolve(file.Path))).Value(Hp.Id) == 100, "Explicit discard did not restore the saved baseline.");
    }
    internal static void MultipleDocuments(string root)
    {
        using var session = Session(root);
        var files = session.Snapshot.Files;
        var lordFile = files.Single(file => file.Path.EndsWith(".lordjson"));
        var castleFile = files.Single(file => file.Path.EndsWith(".aivjson"));
        var lord = (LordDocument)session.OpenDocument(session.Resolve(lordFile.Path));
        var castle = (CastleDocument)session.OpenDocument(session.Resolve(castleFile.Path));
        using (var held = new FileStream(Path.Combine(session.CacheDirectory, "workspace.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            lord.Set(Hp, 130);
            castle.InsertSteps(1, [new CastleStep(25, [2020, 2021], false)]);
            Assert(session.StagingIssues.Count(issue => issue.FileId is not null) == 2 && castle.Steps.Count == 2, "Multi-file failure lost or replayed a command.");
        }
        session.RetryStaging();
        Assert(!session.HasUnstagedChanges && castle.Steps.Count == 2, "Retry duplicated the brush command.");
        session.Undo();
        Assert(((CastleDocument)session.OpenDocument(session.Resolve(castleFile.Path))).Steps.Count == 1, "Multi-document retry was not one history operation.");
        session.Redo();
        string backup = Path.Combine(root, "retry.nephren-backup"); session.ExportBackup(backup);
        Assert(File.Exists(backup), "Backup after retry did not complete.");
    }
    internal static void Capacity(string root)
    {
        string tiny = "{\"lord\":{},\"future\":\"\"}";
        string exact = tiny.Insert(tiny.LastIndexOf('"'), new string('a', GameDocument.MaxJsonBytes - Encoding.UTF8.GetByteCount(tiny)));
        var boundary = LordDocument.Parse(exact);
        string path = Path.Combine(root, "exact.lordjson"); boundary.Save(path);
        Assert(new FileInfo(path).Length == GameDocument.MaxJsonBytes && !LordDocument.Load(path).IsDirty, "Exact byte limit was rejected.");
        Reject(() => LordDocument.Parse(exact + " "));
        File.AppendAllText(path, " "); Reject(() => LordDocument.Load(path));

        var sample = Sample(); string raw = sample.ToJson().Trim();
        string expanded = raw[..^1] + ",\"future_text\":\"" + new string('\u2028', 6_000_000) + "\"}";
        var document = LordDocument.Parse(expanded);
        string destination = Path.Combine(root, "protected.lordjson"); File.WriteAllText(destination, "original evidence");
        Reject(() => document.Set(Hp, 101));
        Assert(document.Value(Hp.Id) == 100 && !document.IsDirty && !document.CanUndo && document.ToJson() == expanded, "Oversized edit changed document, history or unknown values.");
        document.Save(destination);
        Assert(LordDocument.Load(destination).ToJson() == expanded, "Unchanged original bytes cannot round-trip.");
        // Pretty formatting alone can cross the limit even with ordinary ASCII.
        string compact = "{\"lord\":{},\"pad\":\"" + new string('a', 32_300_000) + "\",\"x\":[" + string.Join(',', Enumerable.Repeat("0", 200_000)) + "]}";
        var formatted = LordDocument.Parse(compact);
        Reject(() => formatted.Set(Hp, 101));
        Assert(!formatted.IsDirty, "Formatting expansion bypassed the byte limit.");
        string repairSource = "{\"lord\":{\"opponent_type_for_speech\":\"" + new string('\u2028', 6_000_000) + "\"}}";
        var repair = LordDocument.Parse(repairSource);
        repair.RestoreField(Sample(), "opponent_type_for_speech");
        repair.Undo();
        Assert(repair.ToJson() == repairSource && repair.CanRedo, "Escaped internal history could not restore a readable original.");
    }
    internal static void MetadataRetry(string root)
    {
        using var session = Session(root);
        using (var held = new FileStream(Path.Combine(session.CacheDirectory, "workspace.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Reject(() => session.SetPendingState("raw input"));
            Assert(session.IsDirty && session.HasUnstagedChanges && session.PendingState == "raw input", "Checkpoint failure lost pending metadata.");
        }
        session.RetryStaging();
        Assert(!session.HasUnstagedChanges && session.PendingState == "raw input", "Metadata retry cleared raw input.");
        session.SetPendingState("");
        Assert(!session.IsDirty, "Cleared metadata stayed dirty.");
    }
    internal static void OutputCapacity(string root)
    {
        using var session = Session(root);
        var file = session.Snapshot.Files.Single(item => item.Path.EndsWith(".lordjson"));
        byte[] oversized = new byte[GameDocument.MaxJsonBytes + 1];
        Reject(() => session.PutFile(file.Path, oversized));
        Assert(!session.IsDirty && LordDocument.Load(session.Resolve(file.Path)).Value(Hp.Id) == 100, "Rejected raw JSON changed the working copy.");
        string hash = Convert.ToHexString(SHA256.HashData(oversized)); File.WriteAllBytes(Path.Combine(session.BlobDirectory, hash), oversized);
        var snapshot = session.Snapshot with { Files = session.Snapshot.Files.Select(item => item.Id == file.Id ? item with { Hash = hash } : item).ToArray() };
        string zip = Path.Combine(root, "existing.zip"); File.WriteAllText(zip, "previous archive");
        Reject(() => new WorkspaceCommitService().ExportZip(snapshot, zip));
        Assert(File.ReadAllText(zip) == "previous archive", "Capacity failure replaced the previous ZIP.");
        Reject(() => new WorkspaceCommitService().Deploy(snapshot, Path.Combine(root, "output"), "Oversized"));
        Assert(!Directory.Exists(Path.Combine(root, "output")), "Capacity failure created an output target.");
    }
}
