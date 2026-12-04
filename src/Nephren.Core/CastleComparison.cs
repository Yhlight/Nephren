using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Nephren.Core;

public enum CastleChangeKind { Added, Removed, Moved, Order, WallGroup, Settings }
public sealed record CastleComparisonStep(Guid Identity, CastleStep Value, string Settings);
public sealed record CastleComparisonMarker(Guid Identity, CastleMarker Value, string Settings);
public sealed record CastleComparisonSnapshot(IReadOnlyList<CastleComparisonStep> Steps,
    IReadOnlyList<CastleComparisonMarker> Markers, string Settings, string Fingerprint);
public sealed record CastleChangeItem(CastleChangeKind Kind, string Label, IReadOnlyList<int> BeforeSteps,
    IReadOnlyList<int> AfterSteps, IReadOnlyList<CastleCell> BeforeCells, IReadOnlyList<CastleCell> AfterCells);
public sealed record CastleComparisonResult(string Baseline, string Current, IReadOnlyList<CastleChangeItem> Changes);

public sealed partial class CastleDocument
{
    internal static string Canonical(JsonNode? node) => node switch
    {
        JsonObject obj => "{" + string.Join(",", obj.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => System.Text.Json.JsonSerializer.Serialize(pair.Key) + ":" + Canonical(pair.Value))) + "}",
        JsonArray array => "[" + string.Join(",", array.Select(Canonical)) + "]",
        _ => node?.ToJsonString() ?? "null"
    };
    public CastleComparisonSnapshot CaptureComparison()
    {
        string Extra(JsonNode? source, params string[] excluded)
        {
            var node = source?.DeepClone() as JsonObject;
            if (node is not null) foreach (string key in excluded) node.Remove(key);
            return Canonical(node);
        }
        var rows = Steps.Select((step, index) => new CastleComparisonStep(StepIdentity(index),
            step with { Offsets = Array.AsReadOnly(step.Offsets.ToArray()) }, Extra(Root["frames"]?[index], "itemType", "tilePositionOfsets"))).ToArray();
        var items = Markers.Select((marker, index) => new CastleComparisonMarker(MarkerIdentity(index), marker,
            Extra(Root["miscItems"]?[index], "itemType", "positionOfset", "number"))).ToArray();
        string annotations = System.Text.Json.JsonSerializer.Serialize(new { Stages = stages.Select(stage => new { stage.Name, stage.First, stage.Last }), Bookmarks = bookmarks.Select(bookmark => new { bookmark.Name, Step = FindStep(bookmark.StepId) }),
            Groups = objectGroups.Select(group => new { group.Name, Steps = group.Steps.Select(FindStep), Markers = group.Markers.Select(FindMarker) }), Guides = guides.Select(guide => new { guide.Axis, guide.Coordinate, guide.Symmetry }) });
        string settings = Extra(Root, "frames", "miscItems") + annotations;
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Canonical(Root) + annotations)));
        return new(Array.AsReadOnly(rows), Array.AsReadOnly(items), settings, hash);
    }
    public CastleComparisonSnapshot CaptureSavedComparison() => ((CastleDocument)SavedCopy()).CaptureComparison();
}

public static class CastleComparison
{
    private static string Geometry(CastleStep step) => step.Type + ":" + string.Join(',', step.Offsets.Order());
    private static string Shape(CastleStep step)
    {
        if (step.Offsets.Count == 0) return step.Type + ":empty";
        var cells = step.Offsets.Select(CastleCell.FromOffset).ToArray(); int x = cells.Min(cell => cell.X), y = cells.Min(cell => cell.Y);
        return step.Type + ":" + string.Join(';', cells.Select(cell => (cell.X - x, cell.Y - y)).Order().Select(cell => $"{cell.Item1},{cell.Item2}"));
    }
    private static IReadOnlyList<CastleCell> Cells(IEnumerable<CastleStep> steps) => Array.AsReadOnly(steps
        .SelectMany(step => step.Offsets.Where(offset => offset is >= 0 and <= 9999).SelectMany(offset => CastleCatalog.Footprint(step.Type, CastleCell.FromOffset(offset))))
        .Where(tile => !tile.Reserved).Select(tile => tile.Cell).Distinct().ToArray());

    public static CastleComparisonResult Compare(CastleComparisonSnapshot before, CastleComparisonSnapshot after)
    {
        var changes = new List<CastleChangeItem>(); var pairs = new Dictionary<int, int>(); var used = new HashSet<int>();
        var identities = after.Steps.Select((step, index) => (step.Identity, index)).ToDictionary(item => item.Identity, item => item.index);
        for (int index = 0; index < before.Steps.Count; index++)
            if (identities.TryGetValue(before.Steps[index].Identity, out int match)) { pairs[index] = match; used.Add(match); }
        void Match(Func<CastleStep, string> key, bool unique)
        {
            var left = Enumerable.Range(0, before.Steps.Count).Where(index => !pairs.ContainsKey(index)).GroupBy(index => key(before.Steps[index].Value)).ToDictionary(group => group.Key, group => group.ToArray());
            var right = Enumerable.Range(0, after.Steps.Count).Where(index => !used.Contains(index)).GroupBy(index => key(after.Steps[index].Value)).ToDictionary(group => group.Key, group => group.ToArray());
            foreach (var (name, rows) in left)
                if (right.TryGetValue(name, out var targets) && (!unique || rows.Length == 1 && targets.Length == 1))
                    for (int index = 0; index < Math.Min(rows.Length, targets.Length); index++) { pairs[rows[index]] = targets[index]; used.Add(targets[index]); }
        }
        Match(Geometry, false); Match(Shape, true);
        void Add(CastleChangeKind kind, string label, int[] left, int[] right, IReadOnlyList<CastleCell>? oldCells = null, IReadOnlyList<CastleCell>? newCells = null) =>
            changes.Add(new(kind, label, Array.AsReadOnly(left), Array.AsReadOnly(right), oldCells ?? Cells(left.Select(index => before.Steps[index].Value)), newCells ?? Cells(right.Select(index => after.Steps[index].Value))));

        // Geometry for tile groups is compared by cell multiplicity, independently of grouping.
        var tileTypes = before.Steps.Concat(after.Steps).Select(row => row.Value.Type).Where(CastleCatalog.IsTileGroup).Distinct();
        foreach (int type in tileTypes)
        {
            var left = Enumerable.Range(0, before.Steps.Count).Where(index => before.Steps[index].Value.Type == type).ToArray();
            var right = Enumerable.Range(0, after.Steps.Count).Where(index => after.Steps[index].Value.Type == type).ToArray();
            var oldCells = left.SelectMany(index => before.Steps[index].Value.Offsets).GroupBy(offset => offset).ToDictionary(group => group.Key, group => group.Count());
            var newCells = right.SelectMany(index => after.Steps[index].Value.Offsets).GroupBy(offset => offset).ToDictionary(group => group.Key, group => group.Count());
            bool sameCells = oldCells.Count == newCells.Count && oldCells.All(pair => newCells.GetValueOrDefault(pair.Key) == pair.Value);
            if (sameCells)
            {
                var oldGroups = left.Select(index => Geometry(before.Steps[index].Value)).Order().ToArray();
                var newGroups = right.Select(index => Geometry(after.Steps[index].Value)).Order().ToArray();
                if (!oldGroups.SequenceEqual(newGroups))
                {
                    var oldCounts = oldGroups.GroupBy(value => value).ToDictionary(group => group.Key, group => group.Count());
                    var newCounts = newGroups.GroupBy(value => value).ToDictionary(group => group.Key, group => group.Count());
                    int[] Changed(int[] indexes, IReadOnlyList<CastleComparisonStep> source, Dictionary<string, int> opposite)
                    {
                        var remaining = new Dictionary<string, int>(opposite); var result = new List<int>();
                        foreach (int index in indexes) { string key = Geometry(source[index].Value); if (remaining.GetValueOrDefault(key) > 0) remaining[key]--; else result.Add(index); }
                        return result.ToArray();
                    }
                    Add(CastleChangeKind.WallGroup, $"{CastleCatalog.Name(type)} · 墙组 {left.Length} → {right.Length} 步", Changed(left, before.Steps, newCounts), Changed(right, after.Steps, oldCounts));
                }
                foreach (int index in left)
                    if (pairs.TryGetValue(index, out int match) && after.Steps[match].Value.Type == type &&
                        Geometry(before.Steps[index].Value) != Geometry(after.Steps[match].Value) && Shape(before.Steps[index].Value) == Shape(after.Steps[match].Value))
                        Add(CastleChangeKind.Moved, $"{CastleCatalog.Name(type)} · 第 {index + 1} → {match + 1} 步，位置变化", [index], [match]);
                continue;
            }
            foreach (int index in left)
                if (pairs.TryGetValue(index, out int match) && after.Steps[match].Value.Type == type && Shape(before.Steps[index].Value) == Shape(after.Steps[match].Value))
                {
                    var source = before.Steps[index].Value; var target = after.Steps[match].Value;
                    if (Geometry(source) != Geometry(target)) Add(CastleChangeKind.Moved, $"{CastleCatalog.Name(type)} · 第 {index + 1} → {match + 1} 步，位置变化", [index], [match]);
                    foreach (int offset in source.Offsets) oldCells[offset]--;
                    foreach (int offset in target.Offsets) newCells[offset]--;
                }
            var removed = oldCells.SelectMany(pair => Enumerable.Repeat(pair.Key, Math.Max(0, pair.Value - newCells.GetValueOrDefault(pair.Key)))).Select(CastleCell.FromOffset).ToArray();
            var added = newCells.SelectMany(pair => Enumerable.Repeat(pair.Key, Math.Max(0, pair.Value - oldCells.GetValueOrDefault(pair.Key)))).Select(CastleCell.FromOffset).ToArray();
            if (removed.Length > 0) Add(CastleChangeKind.Removed, $"{CastleCatalog.Name(type)} · 删除 {removed.Length} 格", left, [], Array.AsReadOnly(removed), Array.Empty<CastleCell>());
            if (added.Length > 0) Add(CastleChangeKind.Added, $"{CastleCatalog.Name(type)} · 新增 {added.Length} 格", [], right, Array.Empty<CastleCell>(), Array.AsReadOnly(added));
        }
        foreach (var (index, match) in pairs.OrderBy(pair => pair.Key))
        {
            var source = before.Steps[index]; var target = after.Steps[match];
            if (!CastleCatalog.IsTileGroup(source.Value.Type) && !source.Value.Offsets.Order().SequenceEqual(target.Value.Offsets.Order()))
                Add(CastleChangeKind.Moved, $"{CastleCatalog.Name(target.Value.Type)} · 第 {index + 1} → {match + 1} 步，位置变化", [index], [match]);
            if (source.Settings != target.Settings || source.Value.Type != target.Value.Type)
                Add(CastleChangeKind.Settings, $"{CastleCatalog.Name(target.Value.Type)} · 第 {match + 1} 步，属性变化", [index], [match]);
        }
        foreach (int index in Enumerable.Range(0, before.Steps.Count).Where(index => !pairs.ContainsKey(index) && !CastleCatalog.IsTileGroup(before.Steps[index].Value.Type)))
            Add(CastleChangeKind.Removed, $"删除 {CastleCatalog.Name(before.Steps[index].Value.Type)} · 原第 {index + 1} 步", [index], []);
        foreach (int index in Enumerable.Range(0, after.Steps.Count).Where(index => !used.Contains(index) && !CastleCatalog.IsTileGroup(after.Steps[index].Value.Type)))
            Add(CastleChangeKind.Added, $"新增 {CastleCatalog.Name(after.Steps[index].Value.Type)} · 第 {index + 1} 步", [], [index]);

        // Longest increasing subsequence: insertions/deletions do not mark every later row as reordered.
        var ordered = pairs.OrderBy(pair => pair.Key).ToArray(); var tails = new List<int>(); var tailIndexes = new List<int>(); var previous = new int[ordered.Length];
        for (int index = 0; index < ordered.Length; index++)
        {
            int position = tails.BinarySearch(ordered[index].Value); if (position < 0) position = ~position;
            previous[index] = position == 0 ? -1 : tailIndexes[position - 1];
            if (position == tails.Count) { tails.Add(ordered[index].Value); tailIndexes.Add(index); } else { tails[position] = ordered[index].Value; tailIndexes[position] = index; }
        }
        var stable = new HashSet<int>(); for (int index = tailIndexes.LastOrDefault(-1); index >= 0; index = previous[index]) stable.Add(index);
        for (int index = 0; index < ordered.Length; index++) if (!stable.Contains(index))
            Add(CastleChangeKind.Order, $"{CastleCatalog.Name(after.Steps[ordered[index].Value].Value.Type)} · 顺序 {ordered[index].Key + 1} → {ordered[index].Value + 1}", [ordered[index].Key], [ordered[index].Value]);

        var markerPairs = new Dictionary<int, int>(); var usedMarkers = new HashSet<int>();
        var markerIds = after.Markers.Select((row, index) => (row.Identity, index)).ToDictionary(item => item.Identity, item => item.index);
        for (int index = 0; index < before.Markers.Count; index++) if (markerIds.TryGetValue(before.Markers[index].Identity, out int match)) { markerPairs[index] = match; usedMarkers.Add(match); }
        for (int index = 0; index < before.Markers.Count; index++) if (!markerPairs.ContainsKey(index))
        {
            var source = before.Markers[index].Value;
            var matches = Enumerable.Range(0, after.Markers.Count).Where(match => !usedMarkers.Contains(match) && after.Markers[match].Value.Type == source.Type && after.Markers[match].Value.Number == source.Number).ToArray();
            if (matches.Length == 1) { markerPairs[index] = matches[0]; usedMarkers.Add(matches[0]); }
        }
        void MarkerChange(CastleChangeKind kind, string label, CastleMarker? old, CastleMarker? next) => Add(kind, label, [], [],
            Array.AsReadOnly(old is null ? Array.Empty<CastleCell>() : new[] { CastleCell.FromOffset(old.Offset) }),
            Array.AsReadOnly(next is null ? Array.Empty<CastleCell>() : new[] { CastleCell.FromOffset(next.Offset) }));
        foreach (var (index, match) in markerPairs)
        {
            var source = before.Markers[index]; var target = after.Markers[match];
            if (source.Value != target.Value || source.Settings != target.Settings)
                MarkerChange(source.Value.Offset == target.Value.Offset ? CastleChangeKind.Settings : CastleChangeKind.Moved, $"{CastleCatalog.Name(target.Value.Type)} · 标记 {target.Value.Number + 1} 变化", source.Value, target.Value);
        }
        foreach (int index in Enumerable.Range(0, before.Markers.Count).Where(index => !markerPairs.ContainsKey(index))) MarkerChange(CastleChangeKind.Removed, $"删除 {CastleCatalog.Name(before.Markers[index].Value.Type)}标记", before.Markers[index].Value, null);
        foreach (int index in Enumerable.Range(0, after.Markers.Count).Where(index => !usedMarkers.Contains(index))) MarkerChange(CastleChangeKind.Added, $"新增 {CastleCatalog.Name(after.Markers[index].Value.Type)}标记", null, after.Markers[index].Value);
        if (before.Settings != after.Settings) Add(CastleChangeKind.Settings, "蓝图全局设置变化", [], []);
        return new(before.Fingerprint, after.Fingerprint, changes.AsReadOnly());
    }
}
