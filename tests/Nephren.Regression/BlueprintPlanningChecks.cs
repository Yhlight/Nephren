using System.IO.Compression;
using System.Text.Json.Nodes;
using Nephren.Core;

internal static class BlueprintPlanningChecks
{
    private static void Assert(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    private static void Reject(Action action) { try { action(); } catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException) { return; } throw new InvalidOperationException("Unsafe edit accepted."); }
    private static CastleDocument Sample(int type = 25) => CastleDocument.Create(100,
        [new(61, [8050], false), new(type, [5040, 5041, 5042, 5043], true), new(54, [3040], false)], [new(6, 4030, 7)]);
    private static CastleSelection Partial(CastleDocument doc) => doc.CaptureSelection(new HashSet<int>(), new Dictionary<int, IReadOnlySet<int>> { [1] = new HashSet<int> { 5041, 5042 } }, new HashSet<int>());
    internal static void LocalEditing(string root)
    {
        foreach (int type in new[] { 25, 26, 35, 46, 99, 106 })
        {
            var doc = Sample(type); string before = doc.ToJson(); var selected = Partial(doc); Guid identity = doc.StepIdentity(1);
            var copied = CastleDocument.Parse(doc.CopySelection(selected).ToJson());
            Assert(copied.Steps.Count == 1 && copied.Steps[0].Offsets.SequenceEqual(new[] { 5041, 5042 }) && !copied.Steps[0].Pause && before == doc.ToJson(), "Partial copy changed source or copied outside cells/pause.");
            var preview = doc.PreviewSelectionEdit(selected, CastleSelectionEdit.Split);
            Assert(preview.CanApply && preview.StepDelta == 1 && doc.ToJson() == before, "Split preview mutated or counted per-cell steps.");
            doc.EditSelection(selected, CastleSelectionEdit.Split);
            Assert(doc.Steps.Count == 4 && doc.Steps[1].Offsets.SequenceEqual(new[] { 5040, 5043 }) && !doc.Steps[1].Pause && doc.Steps[2].Pause && doc.FindStep(identity) == 2, "Split lost remainder, pause or completion identity.");
            doc.Undo(); Assert(doc.ToJson() == before && doc.FindStep(identity) == 1, "Split required multiple undo operations.");
            doc.EditSelection(selected, CastleSelectionEdit.Move, 0, 5);
            Assert(doc.Steps[2].Offsets.SequenceEqual(new[] { 5541, 5542 }) && doc.Steps[1].Offsets.SequenceEqual(new[] { 5040, 5043 }), "Partial move changed the whole group.");
            doc.Undo(); doc.EditSelection(selected, CastleSelectionEdit.Delete);
            Assert(doc.Steps.Count == 3 && doc.Steps[1].Pause && doc.Steps[1].Offsets.SequenceEqual(new[] { 5040, 5043 }), "Partial deletion lost remainder/pause.");
            doc.Undo(); doc.SetLayoutLocks(new HashSet<int> { 1 }, new HashSet<int>(), true);
            Assert(!doc.PreviewSelectionEdit(selected, CastleSelectionEdit.Move, 1, 0).CanApply, "Locked partial edit allowed.");
            Reject(() => doc.EditSelection(selected, CastleSelectionEdit.Delete)); Assert(doc.ToJson() == before, "Locked failure partly edited source.");
        }
        var unknown = Sample(); var raw = JsonNode.Parse(unknown.ToJson())!; raw["frames"]![1]!["future"] = 42; unknown = CastleDocument.Parse(raw.ToJsonString());
        Assert(!unknown.PreviewSelectionEdit(Partial(unknown), CastleSelectionEdit.Split).CanApply, "Opaque fields silently duplicated.");
        var conflict = Sample(); string original = conflict.ToJson();
        Assert(!conflict.PreviewSelectionEdit(Partial(conflict), CastleSelectionEdit.Move, 0, -20).CanApply, "Building collision not caught.");
        Assert(!conflict.PreviewSelectionEdit(Partial(conflict), CastleSelectionEdit.Move, 80, 0).CanApply && conflict.ToJson() == original, "Outside edit was accepted or mutated preview.");
    }
    internal static void Annotations(string root)
    {
        var doc = Sample(); string game = doc.ToJson();
        Guid phase = doc.AddStage("外围城墙", 1, 1), book = doc.AddBookmark("城墙完成", 1);
        Assert(doc.IsDirty && doc.ToJson() == game && doc.ExportCompanion() is not null, "Metadata-only edit rewrote game JSON or did not become dirty.");
        doc.Undo(); Assert(doc.Bookmarks.Count == 0 && doc.Stages.Count == 1, "Bookmark not independently undoable."); doc.Redo();
        doc.EditSelection(Partial(doc), CastleSelectionEdit.Split);
        Assert(doc.Stages.Single().First == 1 && doc.Stages.Single().Last == 2 && doc.FindStep(doc.Bookmarks.Single().StepId) == 2, "Split did not expand phase or retain completion bookmark.");
        var copied = CastleDocument.Parse(doc.ToJson()); copied.AttachCompanion(doc.ExportCompanion()!);
        Assert(!copied.IsDirty && copied.AnnotationProblem is null && copied.Stages[0].Id == phase && copied.Bookmarks[0].Id == book, "Companion round trip failed.");
        copied.MoveSteps(new HashSet<int> { 2 }, 3, true);
        Assert(copied.Stages[0].First == 1 && copied.Stages[0].Last == 2 && copied.FindStep(copied.Bookmarks[0].StepId) == 3, "Reorder moved phase boundaries or lost bookmark.");
        copied.Undo(); Assert(copied.FindStep(copied.Bookmarks[0].StepId) == 2, "Undo failed to restore bookmark identity.");
        var malformed = CastleDocument.Parse(game); malformed.AttachCompanion("{");
        Assert(malformed.AnnotationProblem is not null && malformed.ExportCompanion() == "{" && malformed.ToJson() == game, "Malformed companion blocked game or lost evidence.");
        Reject(() => malformed.AddBookmark("wrong", 1));
        var mismatch = CastleDocument.Parse(game); mismatch.AttachCompanion(doc.ExportCompanion()!);
        Assert(mismatch.AnnotationProblem is not null && mismatch.Stages.Count == 0, "Stale numerical ranges attached to other frames.");
        var future = JsonNode.Parse(doc.ExportCompanion()!)!; future["Version"] = 99;
        var futureDoc = CastleDocument.Parse(doc.ToJson()); futureDoc.AttachCompanion(future.ToJsonString());
        Assert(futureDoc.AnnotationProblem is not null, "Future metadata writer not isolated.");
        string path = Path.Combine(root, "paired.aivjson"); doc.SaveAsync(path).GetAwaiter().GetResult();
        Assert(!doc.IsDirty && CastleDocument.Load(path).Stages.Count == 1, "Async save omitted annotations or stayed dirty.");
        byte[] prior = File.ReadAllBytes(path); doc.Translate(0, 1, new HashSet<int> { 3 });
        using (var locked = new FileStream(CastleDocument.CompanionPath(path), FileMode.Open, FileAccess.Read, FileShare.Read))
            Reject(() => doc.Save(path));
        Assert(File.ReadAllBytes(path).SequenceEqual(prior) && doc.IsDirty, "Paired save failure changed original blueprint.");
        doc.Save(path); Assert(CastleDocument.Load(path).AnnotationProblem is null, "Paired save cannot retry.");
        doc.RenameStage(phase, "新阶段"); File.AppendAllText(CastleDocument.CompanionPath(path), " "); Reject(() => doc.Save(path));
        Assert(doc.IsDirty, "External metadata edit did not protect pending state.");
        string damagedPath = Path.Combine(root, "damaged.aivjson"); File.WriteAllText(damagedPath, game);
        byte[] opaque = [0xff, 0x00, 0x81]; File.WriteAllBytes(CastleDocument.CompanionPath(damagedPath), opaque);
        var damaged = CastleDocument.Load(damagedPath);
        Assert(damaged.AnnotationProblem is not null && damaged.ToJson() == game, "Non-UTF8 metadata prevented opening game data.");
        string opaqueCopy = Path.Combine(root, "opaque-copy.aivjson"); damaged.Save(opaqueCopy);
        Assert(File.ReadAllBytes(CastleDocument.CompanionPath(opaqueCopy)).SequenceEqual(opaque), "Opaque companion bytes changed on Save As.");
        damaged.ResetAnnotations(); damaged.Save(opaqueCopy);
        Assert(Directory.EnumerateFiles(root, "opaque-copy.aivjson.nephren-blueprint.unbound-*.bak").Any(file => File.ReadAllBytes(file).SequenceEqual(opaque)), "Reset did not save exact raw evidence.");
        damaged.Undo(); damaged.Save(opaqueCopy);
        Assert(File.ReadAllBytes(CastleDocument.CompanionPath(opaqueCopy)).SequenceEqual(opaque), "Undo reset lost original opaque metadata.");
    }
    internal static void Layout(string root)
    {
        var doc = CastleDocument.Create(100, [new(61, [8050], false), new(54, [6010], false), new(54, [5020], false), new(54, [4034], false)], []);
        var selection = doc.CaptureSelection(new HashSet<int> { 1, 2, 3 }, new Dictionary<int, IReadOnlySet<int>>(), new HashSet<int>());
        string original = doc.ToJson();
        var plan = doc.PreviewLayout(selection, CastleAlignment.HorizontalSpacing);
        Assert(plan.Placement.CanPaste && plan.Moves[doc.StepIdentity(1)] == new CastleCell(0, 0) && plan.Moves[doc.StepIdentity(3)] == new CastleCell(0, 0), "Spacing moved extremes.");
        doc.ApplyLayout(plan.Moves); Assert(doc.Steps[2].Offsets[0] == 5022 && doc.Steps[1].Offsets[0] == 6010 && doc.Steps[3].Offsets[0] == 4034, "Spacing failed equal integer edge gaps.");
        doc.Undo(); Assert(doc.ToJson() == original, "Layout not one undo.");
        var left = doc.PreviewLayout(selection, CastleAlignment.Left); Assert(left.Placement.CanPaste, "Valid edge alignment rejected."); doc.ApplyLayout(left.Moves);
        Assert(doc.Steps.Skip(1).All(step => CastleCell.FromOffset(step.Offsets[0]).X == 10), "Left alignment ignored occupied bounds.");
        doc.Undo(); doc.SetLayoutLocks(new HashSet<int> { 2 }, new HashSet<int>(), true);
        Assert(!doc.PreviewLayout(selection, CastleAlignment.Top).Placement.CanPaste, "Locked alignment allowed.");
        var partial = Sample(); Assert(!partial.PreviewLayout(Partial(partial), CastleAlignment.Left).Placement.CanPaste, "Partial-cell alignment silently ignored selection.");
    }
    internal static void Statistics(string root)
    {
        var doc = CastleDocument.Create(100, [new(61, [8050], false), new(54, [5040], false), new(99, [4040, 4041], false), new(25, [3040, 3041], false), new(54, [5040], false)], [new(6, 6040, 31), new(6, 6041, 0)]);
        var stats = new CastleStatistics(doc); var full = stats.Range(0, 4, true);
        Assert(full.Buildings == 3 && full.TileCells == 4 && full.RepeatedPlacements == 1 && full.MarkerCounts[6] == 2, "Statistics confused records, cells or marker numbers.");
        Assert(full.Materials.SequenceEqual(new long[] { 12, 1, 0, 2, 0 }) && full.UnknownTypes.Count == 0, "Verified wall units or material totals mapped incorrectly.");
        var unknown = new CastleStatistics(CastleDocument.Create(100, [new(9999, [3030], false)], [])).Range(0, 0);
        Assert(unknown.UnknownTypes.SequenceEqual(new[] { 9999 }) && unknown.Lines[0].UnitCosts is null, "Unknown price treated as zero.");
        var keep = stats.Range(0, 0); Assert(keep.UnknownTypes.Count == 0 && keep.Materials.All(value => value == 0), "Verified zero-cost keep became unknown.");
        Assert(stats.Range(0, int.MaxValue).Steps == doc.Steps.Count, "Clamped range end overflowed.");
        var selected = doc.CaptureSelection(new HashSet<int>(), new Dictionary<int, IReadOnlySet<int>> { [2] = new HashSet<int> { 4041 } }, new HashSet<int> { 0 });
        var part = stats.Selection(selected); Assert(part.TileCells == 1 && part.Materials[3] == 1 && part.MarkerCounts[6] == 1, "Partial statistics included unselected cells/markers.");
        for (int last = -1; last < doc.Steps.Count; last++)
        {
            var prefix = stats.Range(0, last); Assert(prefix.Steps == last + 1 && prefix.RemainingSteps == doc.Steps.Count - last - 1, "Current progress prefix has off-by-one step.");
        }
        var varied = CastleDocument.Create(100, Enumerable.Range(1000, 4000).Select(type => new CastleStep(type, [5050], false)), []);
        long allocated = GC.GetAllocatedBytesForCurrentThread(); var variedStats = new CastleStatistics(varied); allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Assert(allocated < 16 * 1024 * 1024 && variedStats.Range(100, 199).Steps == 100 && variedStats.Range(100, 199).Quantities.Count == 100,
            "Many unknown types caused quadratic statistics storage or incorrect sparse ranges.");
    }
    internal static void Workspace(string root)
    {
        var lord = LordDocument.Load(Path.Combine(AppContext.BaseDirectory, "Samples", "IndustryDemo.lordjson"));
        var castle = Sample(); castle.AddStage("防御", 1, 2); castle.AddBookmark("完成", 2);
        castle.AddObjectGroup("塔墙", new HashSet<int> { 1, 2 }, new HashSet<int>()); castle.AddGuide(CastleGuideAxis.Vertical, 50, true);
        string data = Path.Combine(root, "data"), cache = Path.Combine(root, "cache");
        using var session = LordWorkspaceSession.Create(data, "Planning", lord, castle, cacheRoot: cache);
        string path = session.Owner.Directory + Path.DirectorySeparatorChar + "城堡蓝图.aivjson";
        var opened = (CastleDocument)session.OpenDocument(path); opened.RenameStage(opened.Stages[0].Id, "城墙");
        Assert(session.Snapshot.Files.Any(file => CastleDocument.IsCompanion(file.Path)) && CastleDocument.Load(path).Stages[0].Name == "城墙", "Workspace staging omitted companion.");
        var commit = new WorkspaceCommitService(); commit.Commit(session);
        opened.RenameStage(opened.Stages[0].Id, "第二版"); commit.Commit(session);
        var history = WorkspaceStorageService.InspectHistory(data).Entries.First();
        var historical = WorkspaceStorageService.RevisionFiles(data, history).First(file => file.Path.EndsWith(".aivjson", StringComparison.OrdinalIgnoreCase));
        session.PutFileSetAsync(WorkspaceCommitService.ReadArchivedFileSet(data, historical)).GetAwaiter().GetResult();
        Assert(CastleDocument.Load(path).Stages[0].Name == "城墙", "Historical file restore omitted paired metadata.");
        session.Undo(); Assert(CastleDocument.Load(path).Stages[0].Name == "第二版", "Paired historical restore was not one undo.");
        var restored = (CastleDocument)session.OpenDocument(path); restored.RenameStage(restored.Stages[0].Id, "城墙");
        string copied = session.CopyFile(path); Assert(CastleDocument.Load(copied).Bookmarks.Count == 1, "File copy lost annotations.");
        string renamed = session.RenameFile(copied, "改名"); Assert(CastleDocument.Load(renamed).AnnotationProblem is null && !File.Exists(CastleDocument.CompanionPath(copied)), "Rename lost or orphaned companion.");
        session.RemoveFile(renamed); Assert(!File.Exists(CastleDocument.CompanionPath(renamed)), "Remove left companion behind.");
        session.Undo(); Assert(File.Exists(CastleDocument.CompanionPath(renamed)), "Undo did not restore the pair.");
        string zip = Path.Combine(root, "planning.zip"); commit.ExportZip(session.Snapshot, zip);
        using (var archive = ZipFile.OpenRead(zip)) Assert(archive.Entries.Any(entry => CastleDocument.IsCompanion(entry.FullName)), "Lord ZIP skipped companion.");
        using var imported = LordWorkspaceSession.Import(Path.Combine(root, "other"), zip, Path.Combine(root, "import-cache"));
        var importedCastle = CastleDocument.Load(Path.Combine(imported.Owner.Directory, "城堡蓝图.aivjson"));
        Assert(importedCastle.Stages[0].Name == "城墙", "ZIP import lost or misbound metadata.");
        Assert(importedCastle.ObjectGroups.Single().Name == "塔墙" && importedCastle.Guides.Single().Symmetry, "ZIP import lost creation metadata.");
        string deployed = commit.Deploy(session.Snapshot, Path.Combine(root, "game-output"), "Output");
        Assert(!Directory.EnumerateFiles(deployed).Any(CastleDocument.IsCompanion), "Game deployment included editor-only data.");
    }
}
