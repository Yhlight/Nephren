using System.Text.Json.Nodes;

namespace Nephren.Core;

public readonly record struct CastleCellBounds(int Left, int Bottom, int Right, int Top)
{
    public bool Contains(CastleCell cell) => cell.X >= Left && cell.X <= Right && cell.Y >= Bottom && cell.Y <= Top;
}

public sealed record CastleMergeRange(int Type, int First, int Last, IReadOnlySet<int>? Selected = null,
    CastleCellBounds? Area = null, IReadOnlyList<CastleCellBounds>? Areas = null, IReadOnlyDictionary<int, IReadOnlySet<int>>? Cells = null);

public sealed record CastleMergePreview(int Steps, IReadOnlyList<int> Offsets, int? Destination, string? Problem);
public sealed record CastleMergeBatchPreview(IReadOnlyList<CastleMergePreview> Groups, string? Problem);

public sealed partial class CastleDocument
{
    private sealed record MergePart(int Index, HashSet<int> Offsets);
    private sealed record MergePlan(int Type, CastleMergePreview Preview, List<MergePart> Parts);

    public CastleMergePreview PreviewMerge(CastleMergeRange range) => PlanMerge(RequireArray(Root, "frames"), range).Preview;

    public CastleMergeBatchPreview PreviewMergeBatch(IReadOnlyList<CastleMergeRange> ranges)
    {
        var frames = RequireArray(Root, "frames");
        var plans = ranges.Select(range => PlanMerge(frames, range)).ToArray();
        var ready = plans.Where(plan => plan.Preview.Problem is null);
        string? problem = CollectRemovals(frames, ready, out _);
        return new(plans.Select(plan => plan.Preview).ToArray(), problem);
    }

    public int MergeTiles(CastleMergeRange range) => MergeTilesBatch([range]);

    public int MergeTilesBatch(IReadOnlyList<CastleMergeRange> ranges)
    {
        if (ranges.Count == 0)
            throw new InvalidDataException("没有可合并的分组。");
        int destination = -1;
        EditFrames(frames =>
        {
            var plans = ranges.Select(range => PlanMerge(frames, range)).ToArray();
            string? problem = plans.Select(plan => plan.Preview.Problem).FirstOrDefault(error => error is not null);
            if (problem is not null)
                throw new InvalidDataException(problem);
            if (CollectRemovals(frames, plans, out var removals) is { } conflict)
                throw new InvalidDataException(conflict);

            var additions = plans.ToLookup(plan => plan.Parts[0].Index, plan =>
            {
                var merged = BuildMerged(frames, plan); int source = plan.Parts[0].Index;
                if (FullySelected((JsonArray)frames[source]!["tilePositionOfsets"]!, plan.Parts[0].Offsets)) PreserveIdentity(merged, source);
                InheritStage(merged, source);
                foreach (var part in plan.Parts) InheritGroups(merged, part.Index);
                return merged;
            });
            var updated = new List<JsonNode?>();
            for (int index = 0; index < frames.Count; index++)
            {
                if (additions.Contains(index) && destination == -1)
                    destination = updated.Count;
                updated.AddRange(additions[index]);
                var frame = frames[index];
                if (removals.TryGetValue(index, out var offsets))
                {
                    var tiles = (JsonArray)frame!["tilePositionOfsets"]!;
                    RemoveOffsets(tiles, offsets);
                    if (tiles.Count == 0)
                        continue;
                }
                updated.Add(frame);
            }
            frames.Clear();
            foreach (var frame in updated)
                frames.Add(frame);
        });
        return destination;
    }

    private static JsonObject BuildMerged(JsonArray frames, MergePlan plan)
    {
        var first = (JsonObject)frames[plan.Parts[0].Index]!;
        var firstOffsets = (JsonArray)first["tilePositionOfsets"]!;
        if (!FullySelected(firstOffsets, plan.Parts[0].Offsets))
            return WriteStep(new CastleStep(plan.Type, plan.Preview.Offsets, false));
        var merged = (JsonObject)first.DeepClone();
        merged["tilePositionOfsets"] = new JsonArray(plan.Preview.Offsets.Select(offset => (JsonNode?)JsonValue.Create(offset)).ToArray());
        return merged;
    }

    private static string? CollectRemovals(JsonArray frames, IEnumerable<MergePlan> plans, out Dictionary<int, HashSet<int>> removals)
    {
        removals = [];
        var split = new HashSet<int>();
        foreach (var part in plans.SelectMany(plan => plan.Parts))
        {
            if (!removals.TryGetValue(part.Index, out var offsets))
            {
                removals[part.Index] = new HashSet<int>(part.Offsets);
                continue;
            }
            if (offsets.Overlaps(part.Offsets))
                return $"第 {part.Index + 1} 步有格子同时进入多个分组。请调整框选，或把同类区域一起合并。";
            offsets.UnionWith(part.Offsets);
            split.Add(part.Index);
        }
        foreach (int index in split)
            if (HasExtraFields(frames[index]) && frames[index]!["tilePositionOfsets"] is JsonArray tiles && FullySelected(tiles, removals[index]))
                return $"第 {index + 1} 步含有附加数据，请让它保留部分格子，或把同类区域一起合并。";
        return null;
    }

    private static MergePlan PlanMerge(JsonArray frames, CastleMergeRange range)
    {
        var parts = new List<MergePart>();
        if (!CastleCatalog.IsTileGroup(range.Type) || range.First < 0 || range.Last < range.First || range.Last >= frames.Count)
            return new(range.Type, new(0, [], null, "请选择有效的类型和施工步骤范围。"), parts);

        var collected = new List<int>();
        var seen = new HashSet<int>();
        for (int index = range.First; index <= range.Last; index++)
        {
            if (range.Selected is not null && !range.Selected.Contains(index))
                continue;
            var step = ReadStep(frames[index]);
            if (step.Type != range.Type)
                continue;
            var selected = new HashSet<int>();
            foreach (int offset in step.Offsets)
            {
                if (offset is < 0 or >= CastleCell.GridSize * CastleCell.GridSize)
                    continue;
                if (range.Cells?.TryGetValue(index, out var chosenCells) == true && !chosenCells.Contains(offset)) continue;
                var cell = CastleCell.FromOffset(offset);
                if (!cell.IsInterior || (range.Area is { } area && !area.Contains(cell)) ||
                    (range.Areas is { Count: > 0 } areas && !areas.Any(bounds => bounds.Contains(cell))))
                    continue;
                selected.Add(offset);
                if (seen.Add(offset))
                    collected.Add(offset);
            }
            if (selected.Count != 0)
                parts.Add(new(index, selected));
        }

        int? destination = parts.Count == 0 ? null : parts[0].Index;
        string? problem = parts.Count < 2 ? "范围内至少需要两个同类施工步骤。" : null;
        if (range.Cells is not null && parts.Any(part => HasExtraFields(frames[part.Index]) && !FullySelected((JsonArray)frames[part.Index]!["tilePositionOfsets"]!, part.Offsets)))
            problem = "局部选区中有带扩展字段的步骤，请使用整步操作。";
        if (problem is null)
        {
            for (int index = parts[0].Index; index <= parts[^1].Index; index++)
                if (ReadStep(frames[index]).Pause)
                {
                    problem = $"范围经过第 {index + 1} 步的暂停，请调整范围。";
                    break;
                }
        }
        if (problem is null && parts.Skip(1).Any(part => HasExtraFields(frames[part.Index]) &&
            frames[part.Index]!["tilePositionOfsets"] is JsonArray tiles && FullySelected(tiles, part.Offsets)))
            problem = "范围内有带额外数据的步骤，请缩小合并范围。";
        return new(range.Type, new(parts.Count, collected, destination, problem), parts);
    }

    private static bool HasExtraFields(JsonNode? node) => node is JsonObject frame &&
        frame.Any(field => field.Key is not ("itemType" or "tilePositionOfsets" or "shouldPause"));

    private static bool FullySelected(JsonArray tiles, HashSet<int> selection) =>
        tiles.All(tile => Integer(tile) is int offset && selection.Contains(offset));
}
