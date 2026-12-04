using System.Text.Json.Nodes;
using Nephren.Core;

internal static class BlueprintReviewChecks
{
    private static void Assert(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    private static CastleDocument Sample() => CastleDocument.Create(100, [new(61, [8050], false), new(54, [2020], false), new(110, [4040], false)], [new(6, 3030, 0)]);
    internal static void Comparison(string root)
    {
        var doc = Sample(); string source = doc.ToJson(); var baseline = doc.CaptureComparison();
        Assert(doc.ToJson() == source && !doc.IsDirty, "Snapshot capture changed source or dirty state.");
        doc.InsertSteps(1, [new(54, [6060], false)]);
        var inserted = CastleComparison.Compare(baseline, doc.CaptureComparison());
        Assert(inserted.Changes.Count(item => item.Kind == CastleChangeKind.Added) == 1 && inserted.Changes.All(item => item.Kind != CastleChangeKind.Order), "Insertion renumbered unchanged steps as reordered.");
        doc.Undo(); Assert(CastleComparison.Compare(baseline, doc.CaptureComparison()).Changes.Count == 0, "Undo did not restore comparison.");
        var selected = doc.CaptureSelection(new HashSet<int> { 1 }, new Dictionary<int, IReadOnlySet<int>>(), new HashSet<int>());
        doc.EditSelection(selected, CastleSelectionEdit.Move, 5, 3);
        var moved = CastleComparison.Compare(baseline, doc.CaptureComparison());
        Assert(moved.Changes.Count(item => item.Kind == CastleChangeKind.Moved) == 1 && !moved.Changes.Any(item => item.Kind is CastleChangeKind.Added or CastleChangeKind.Removed), "Stable object movement became deletion/addition.");
        doc.Undo(); doc.MoveSteps(new HashSet<int> { 1 }, 2, true);
        var ordered = CastleComparison.Compare(baseline, doc.CaptureComparison()); Assert(ordered.Changes.Count(item => item.Kind == CastleChangeKind.Order) == 1, "Relative ordering did not isolate the moved row.");
        doc.Undo(); doc.SetPause(1, true); Assert(CastleComparison.Compare(baseline, doc.CaptureComparison()).Changes.Any(item => item.Kind == CastleChangeKind.Settings), "Pause comparison disappeared.");
        var walls = CastleDocument.Create(100, [new(61, [8050], false), new(25, [3030, 3031, 3032, 3033], true)], []);
        var oldWalls = walls.CaptureComparison();
        walls.EditSelection(walls.CaptureSelection(new HashSet<int>(), new Dictionary<int, IReadOnlySet<int>> { [1] = new HashSet<int> { 3031, 3032 } }, new HashSet<int>()), CastleSelectionEdit.Split);
        var split = CastleComparison.Compare(oldWalls, walls.CaptureComparison());
        Assert(split.Changes.Count(item => item.Kind == CastleChangeKind.WallGroup) == 1 && !split.Changes.Any(item => item.Kind is CastleChangeKind.Added or CastleChangeKind.Removed), "Wall split was rendered as added/removed geometry.");
        var swap = CastleDocument.Create(100, [new(25, [3030, 3031], false), new(25, [5050, 5051], false)], []).CaptureComparison();
        var swapped = swap with { Steps = Array.AsReadOnly(swap.Steps.Select((row, index) => row with { Value = swap.Steps[1 - index].Value }).ToArray()), Fingerprint = "swapped" };
        Assert(CastleComparison.Compare(swap, swapped).Changes.Count(item => item.Kind == CastleChangeKind.Moved) == 2, "Swapping wall groups hid movement because the total occupied cells stayed identical.");
        var left = CastleDocument.Create(100, [new(110, [2020], false), new(110, [4040], false)], []);
        var right = CastleDocument.Create(100, [new(110, [6060], false), new(110, [8080], false)], []);
        var ambiguous = CastleComparison.Compare(left.CaptureComparison(), right.CaptureComparison());
        Assert(ambiguous.Changes.Count(item => item.Kind == CastleChangeKind.Moved) == 0 && ambiguous.Changes.Count == 4, "Ambiguous repeated shapes guessed a movement.");
        var changed = JsonNode.Parse(source)!.AsObject(); changed["miscItems"]![0]!["number"] = 3; changed["frames"]![1]!["custom"] = "value";
        var settings = CastleComparison.Compare(baseline, CastleDocument.Parse(changed.ToJsonString()).CaptureComparison());
        Assert(settings.Changes.Any(item => item.Kind == CastleChangeKind.Settings) && settings.Changes.Count >= 2, "Marker or foreign metadata changes disappeared.");
    }
    internal static void Baselines(string root)
    {
        string path = Path.Combine(root, "saved.aivjson"); var doc = Sample(); doc.Save(path);
        var saved = doc.CaptureSavedComparison(); doc.InsertSteps(1, [new(54, [6060], false)]);
        Assert(doc.CaptureSavedComparison().Fingerprint == saved.Fingerprint && doc.CaptureComparison().Fingerprint != saved.Fingerprint, "Standalone baseline followed unsaved edits.");
        doc.Save(path); Assert(doc.CaptureSavedComparison().Fingerprint == doc.CaptureComparison().Fingerprint, "Standalone save did not refresh baseline.");
        var lord = LordDocument.Load(Path.Combine(AppContext.BaseDirectory, "Samples", "IndustryDemo.lordjson"));
        using var session = LordWorkspaceSession.Create(Path.Combine(root, "data"), "Review", lord, Sample(), cacheRoot: Path.Combine(root, "cache"));
        string relative = session.Snapshot.Files.First(file => file.Path.EndsWith(".aivjson")).Path; string working = session.Resolve(relative);
        Assert(session.SavedCastleComparison(working) is null, "New workspace invented a saved baseline.");
        var commits = new WorkspaceCommitService(); commits.Commit(session);
        var baseline = session.SavedCastleComparison(working)!; var live = (CastleDocument)session.OpenDocument(working);
        live.InsertSteps(1, [new(54, [6060], false)]);
        Assert(session.SavedCastleComparison(working)!.Fingerprint == baseline.Fingerprint, "Staging changed the committed comparison baseline.");
        commits.Commit(session);
        Assert(session.SavedCastleComparison(working)!.Fingerprint == live.CaptureComparison().Fingerprint, "Workspace commit left an old comparison baseline.");
    }
    internal static void Costs(string root)
    {
        var common = new CastleStatistics(CastleDocument.Create(100, [new(25, [2020], false), new(46, [3030], false), new(35, [4040], false), new(181, [5050], false), new(106, [6060], false), new(342, [7070], false)], [])).Range(0, 5);
        Assert(common.UnknownTypes.Count == 0 && common.Materials[1] == 2 && common.Materials[4] == 60 && common.Lines.Single(line => line.Type == 25).Subtotals![1] == 0.5m && common.Lines.Single(line => line.Type == 46).Subtotals![1] == 0.25m,
            "Pinned native half/quarter stone units, moat or waterpot prices are incorrect.");
        var profile = new CastleCostProfile("fixture", "fixture", "fixture", "", ["木材", "石料"], [new(25, 111, [0, 1], 5, "格"), new(61, 0, [0, 0])]);
        var doc = CastleDocument.Create(100, [new(61, [8050], false), new(25, [3030, 3031, 3032, 3033, 3034, 3035], true), new(9999, [2020], false)], []);
        var result = new CastleStatistics(doc, profile).Range(0, 2);
        Assert(result.Materials.SequenceEqual(new long[] { 0, 2 }) && result.Lines.Single(line => line.Type == 25).UnitQuantity == 5, "Quantity-based unit cost was not rounded per type.");
        Assert(result.Lines.Single(line => line.Type == 9999).UnitCosts is null && result.Lines.Single(line => line.Type == 61).UnitCosts!.All(value => value == 0), "Unknown and zero cost were conflated.");
        doc.EditSelection(doc.CaptureSelection(new HashSet<int>(), new Dictionary<int, IReadOnlySet<int>> { [1] = new HashSet<int> { 3031, 3032 } }, new HashSet<int>()), CastleSelectionEdit.Split);
        Assert(new CastleStatistics(doc, profile).Range(0, doc.Steps.Count - 1).Materials.SequenceEqual(result.Materials), "Wall splitting changed the quantity budget.");
        var part = new CastleStatistics(doc, profile).Selection(doc.CaptureSelection(new HashSet<int> { 2 }, new Dictionary<int, IReadOnlySet<int>>(), new HashSet<int>()));
        Assert(part.Lines.Count == 1 && part.Lines[0].Quantity == 2 && part.Materials[1] == 1, "Selection cost included outside cells.");
    }
}
