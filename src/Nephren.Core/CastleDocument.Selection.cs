using System.Text.Json.Nodes;

namespace Nephren.Core;

/// <summary>Stable object targets; partial offsets refer to the source revision's grid cells.</summary>
public sealed record CastleSelection(IReadOnlySet<Guid> Steps, IReadOnlyDictionary<Guid, IReadOnlySet<int>> Cells, IReadOnlySet<Guid> Markers);
public enum CastleSelectionEdit { Split, Move, Delete }
public sealed record CastleSelectionPreview(CastlePastePreview Placement, int StepDelta)
{
    public bool CanApply => Placement.CanPaste;
    public string? Problem => Placement.Problem;
}
public enum CastleAlignment { Left, Right, Top, Bottom, HorizontalCenter, VerticalCenter, HorizontalSpacing, VerticalSpacing }
public sealed record CastleLayoutPreview(CastlePastePreview Placement, IReadOnlyDictionary<Guid, CastleCell> Moves);

public sealed partial class CastleDocument
{
    public CastleSelection CaptureSelection(IReadOnlySet<int> fullSteps, IReadOnlyDictionary<int, IReadOnlySet<int>> cells, IReadOnlySet<int> markerIndexes)
    {
        var ids = EnsureObjectIds();
        if (fullSteps.Concat(cells.Keys).Any(index => index < 0 || index >= ids.Steps.Length) || markerIndexes.Any(index => index < 0 || index >= ids.Markers.Length))
            throw new InvalidDataException("选区已变化，请重新选择。");
        return new(fullSteps.Select(index => ids.Steps[index]).ToHashSet(),
            cells.Where(pair => !fullSteps.Contains(pair.Key)).ToDictionary(pair => ids.Steps[pair.Key], pair => pair.Value),
            markerIndexes.Select(index => ids.Markers[index]).ToHashSet());
    }
    private (Dictionary<int, HashSet<int>?> Steps, HashSet<int> Markers) ResolveSelection(CastleSelection selection, JsonObject root)
    {
        var ids = EnsureObjectIds(); var frames = RequireArray(root, "frames");
        var chosen = new Dictionary<int, HashSet<int>?>();
        foreach (Guid id in selection.Steps)
        {
            int index = Array.IndexOf(ids.Steps, id);
            if (index < 0) throw new InvalidDataException("来源步骤已变化，请重新选择。");
            chosen[index] = null;
        }
        foreach (var (id, cells) in selection.Cells)
        {
            int index = Array.IndexOf(ids.Steps, id);
            if (index < 0) throw new InvalidDataException("来源步骤已变化，请重新选择。");
            if (chosen.ContainsKey(index)) continue;
            var step = ReadStep(frames[index]);
            if (cells.Count == 0 || !CastleCatalog.IsTileGroup(step.Type) || !cells.All(step.Offsets.Contains))
                throw new InvalidDataException("局部选区已变化，或此对象需要整步选择。");
            if (cells.Count == step.Offsets.Count) chosen[index] = null;
            else
            {
                if (HasExtraFields(frames[index])) throw new InvalidDataException($"第 {index + 1} 步带有扩展字段，请使用整步操作。");
                chosen[index] = cells.ToHashSet();
            }
        }
        var markers = selection.Markers.Select(id => Array.IndexOf(ids.Markers, id)).ToHashSet();
        if (markers.Contains(-1)) throw new InvalidDataException("来源标记已变化，请重新选择。");
        if (chosen.Count + markers.Count == 0) throw new InvalidDataException("请先选择施工内容。");
        return (chosen, markers);
    }
    public CastleFragment CopySelection(CastleSelection selection)
    {
        var chosen = ResolveSelection(selection, Root);
        if (chosen.Steps.Values.All(cells => cells is null)) return CopySelection(chosen.Steps.Keys.ToHashSet(), chosen.Markers);
        var frames = RequireArray(Root, "frames"); var markers = RequireArray(Root, "miscItems");
        var copied = new JsonArray();
        foreach (var (index, cells) in chosen.Steps.OrderBy(pair => pair.Key))
        {
            var frame = frames[index]!.DeepClone();
            if (cells is not null) { frame["tilePositionOfsets"] = Offsets(ReadStep(frame).Offsets.Where(cells.Contains)); frame["shouldPause"] = false; }
            copied.Add(frame);
        }
        if (PauseDelay is not (>= 0 and <= short.MaxValue)) throw new InvalidDataException("请先修复全局暂停时长。");
        return new(Title, PauseDelay.Value, copied, new JsonArray(chosen.Markers.Order().Select(index => markers[index]!.DeepClone()).ToArray()), CopyFragmentGroups(chosen.Steps.Keys.ToHashSet(), chosen.Markers, chosen.Steps.Where(pair => pair.Value is null).Select(pair => pair.Key).ToHashSet()));
    }
    private static JsonArray Offsets(IEnumerable<int> offsets) => new(offsets.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());

    public CastleSelectionPreview PreviewSelectionEdit(CastleSelection selection, CastleSelectionEdit operation, int dx = 0, int dy = 0)
    {
        try
        {
            var root = (JsonObject)Root.DeepClone();
            return ApplySelection(root, selection, operation, dx, dy, false);
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException)
        {
            return new(new([], [], [], [new(error.Message, [])], 0, false), 0);
        }
    }
    public void EditSelection(CastleSelection selection, CastleSelectionEdit operation, int dx = 0, int dy = 0) => Edit(root =>
    {
        var preview = ApplySelection(root, selection, operation, dx, dy, true);
        if (!preview.CanApply) throw new InvalidDataException(preview.Problem);
    });

    private CastleSelectionPreview ApplySelection(JsonObject root, CastleSelection selection, CastleSelectionEdit operation, int dx, int dy, bool identities)
    {
        var chosen = ResolveSelection(selection, root);
        if (chosen.Steps.Keys.Any(LockedSteps.Contains) || chosen.Markers.Any(LockedMarkers.Contains)) throw new InvalidDataException("操作涉及锁定对象，请先解锁。");
        var frames = RequireArray(root, "frames"); var items = RequireArray(root, "miscItems");
        var oldSteps = frames.Select(ReadStep).ToArray(); var oldPauses = CountPauses(frames); var oldDisconnected = DisconnectedFrames(frames);
        var stationary = oldSteps.SelectMany((step, index) => step.Offsets.Where(offset => !chosen.Steps.TryGetValue(index, out var cells) || cells is not null && !cells.Contains(offset))
            .SelectMany(offset => CastleCatalog.Footprint(step.Type, CastleCell.FromOffset(offset))).Select(tile => tile.Cell)).ToHashSet();
        var placed = new Dictionary<CastleCell, int>(); var affected = new HashSet<CastleCell>(); var previewSteps = new List<CastleStep>(); var previewMarkers = new List<CastleMarker>();
        var output = new List<JsonNode?>(); var outputSources = new List<int>();
        int beforeCount = frames.Count;
        for (int index = 0; index < frames.Count; index++)
        {
            var frame = frames[index]!;
            if (!chosen.Steps.TryGetValue(index, out var cells)) { output.Add(frame); outputSources.Add(index); continue; }
            var step = oldSteps[index]; var selected = step.Offsets.Where(offset => cells is null || cells.Contains(offset)).ToArray();
            var rest = cells is null ? [] : step.Offsets.Where(offset => !cells.Contains(offset)).ToArray();
            if (operation == CastleSelectionEdit.Delete)
            {
                affected.UnionWith(selected.SelectMany(offset => CastleCatalog.Footprint(step.Type, CastleCell.FromOffset(offset))).Select(tile => tile.Cell));
                previewSteps.Add(new(step.Type, selected, false));
                if (rest.Length > 0) { frame["tilePositionOfsets"] = Offsets(rest); output.Add(frame); outputSources.Add(index); }
                continue;
            }
            if (operation == CastleSelectionEdit.Split && rest.Length == 0) { output.Add(frame); outputSources.Add(index); continue; }
            if (rest.Length > 0)
            {
                var remainder = WriteStep(new(step.Type, rest, false));
                if (identities) InheritStage(remainder, index);
                output.Add(remainder); outputSources.Add(index);
            }
            int[] moved = selected.Select(offset => operation == CastleSelectionEdit.Move ? ShiftOffset(offset, dx, dy) : offset).ToArray();
            var footprint = moved.SelectMany(offset => CastleCatalog.Footprint(step.Type, CastleCell.FromOffset(offset))).Select(tile => tile.Cell).Distinct().ToArray();
            affected.UnionWith(footprint);
            if (operation == CastleSelectionEdit.Move)
            {
                if (footprint.Any(cell => !cell.IsInterior)) throw new InvalidDataException("移动后建筑或预留区域越界。");
                if (footprint.Any(stationary.Contains) || footprint.Any(cell => placed.TryGetValue(cell, out int other) && other != index))
                    throw new InvalidDataException("移动后与其他建筑或预留区域重叠。");
                foreach (var cell in footprint) placed[cell] = index;
            }
            frame["tilePositionOfsets"] = Offsets(moved);
            output.Add(frame); outputSources.Add(index); previewSteps.Add(ReadStep(frame));
        }
        frames.Clear(); foreach (var node in output) frames.Add(node);
        for (int index = items.Count - 1; index >= 0; index--)
        {
            if (!chosen.Markers.Contains(index)) continue;
            var marker = ReadMarker(items[index]);
            if (operation == CastleSelectionEdit.Delete) { affected.Add(CastleCell.FromOffset(marker.Offset)); previewMarkers.Add(marker); items.RemoveAt(index); }
            else if (operation == CastleSelectionEdit.Move)
            {
                int offset = ShiftOffset(marker.Offset, dx, dy);
                if (items.Where((_, other) => !chosen.Markers.Contains(other)).Any(item => ReadMarker(item).Type == marker.Type && ReadMarker(item).Offset == offset))
                    throw new InvalidDataException("移动后此格已有同类标记。");
                items[index]!["positionOfset"] = offset; affected.Add(CastleCell.FromOffset(offset)); previewMarkers.Add(ReadMarker(items[index]));
            }
        }
        if (frames.Count > short.MaxValue) throw new InvalidDataException("拆分后施工步骤超过 32767 步。");
        if (frames.Count == 0) throw new InvalidDataException("蓝图至少保留一个施工步骤。");
        if (CountPauses(frames).OutOfRange > oldPauses.OutOfRange) throw new InvalidDataException(PauseTooLate);
        if (operation == CastleSelectionEdit.Move && DisconnectedFrames(frames).Any(index => !oldDisconnected.Contains(outputSources[index])))
            throw new InvalidDataException("移动后仓库、粮仓或军械库无法与先前同类建筑共边。");
        return new(new(previewSteps, previewMarkers, affected.ToArray(), [], 0, false), frames.Count - beforeCount);
    }

    public CastleLayoutPreview PreviewLayout(CastleSelection selection, CastleAlignment alignment)
    {
        try
        {
            var chosen = ResolveSelection(selection, Root);
            if (selection.Cells.Count > 0 || chosen.Markers.Count > 0 || chosen.Steps.Count < 2)
                throw new InvalidDataException("请选择至少两个完整建筑步骤或墙组；局部格子和标记不参与对齐。");
            if (chosen.Steps.Keys.Any(LockedSteps.Contains)) throw new InvalidDataException("选区含锁定对象，请先解锁。");
            var frames = RequireArray(Root, "frames");
            var bounds = chosen.Steps.Keys.Select(index =>
            {
                var step = ReadStep(frames[index]);
                var cells = step.Offsets.SelectMany(offset => CastleCatalog.Footprint(step.Type, CastleCell.FromOffset(offset))).Where(tile => !tile.Reserved).Select(tile => tile.Cell).ToArray();
                if (cells.Length == 0 || !KnownStep(step.Type)) throw new InvalidDataException("选区中存在无法确定占地的步骤。");
                return (Index: index, Left: cells.Min(cell => cell.X), Right: cells.Max(cell => cell.X), Bottom: cells.Min(cell => cell.Y), Top: cells.Max(cell => cell.Y));
            }).ToArray();
            int left = bounds.Min(b => b.Left), right = bounds.Max(b => b.Right), bottom = bounds.Min(b => b.Bottom), top = bounds.Max(b => b.Top);
            var moves = bounds.ToDictionary(b => StepIdentity(b.Index), _ => new CastleCell(0, 0));
            bool spacing = alignment is CastleAlignment.HorizontalSpacing or CastleAlignment.VerticalSpacing;
            bool horizontal = alignment == CastleAlignment.HorizontalSpacing;
            if (spacing)
            {
                if (bounds.Length < 3) throw new InvalidDataException("等距排列需要至少三个完整步骤。");
                var first = bounds.OrderBy(b => horizontal ? b.Left : b.Bottom).ThenBy(b => b.Index).First();
                var last = bounds.OrderByDescending(b => horizontal ? b.Right : b.Top).ThenByDescending(b => b.Index).First();
                if (first.Index == last.Index) throw new InvalidDataException("选区两端属于同一步骤，无法固定两个端点进行等距排列。");
                var ordered = new[] { first }.Concat(bounds.Where(b => b.Index != first.Index && b.Index != last.Index).OrderBy(b => horizontal ? b.Left : b.Bottom).ThenBy(b => b.Index)).Append(last).ToArray();
                int Start(int i) => horizontal ? ordered[i].Left : ordered[i].Bottom;
                int End(int i) => horizontal ? ordered[i].Right : ordered[i].Top;
                int free = Start(ordered.Length - 1) - End(0) - 1 - Enumerable.Range(1, ordered.Length - 2).Sum(i => End(i) - Start(i) + 1);
                if (free < 0) throw new InvalidDataException("两端之间没有足够空间排列这些对象。");
                int gap = free / (ordered.Length - 1), remainder = free % (ordered.Length - 1), cursor = End(0) + 1;
                for (int index = 1; index < ordered.Length - 1; index++)
                {
                    cursor += gap + (index <= remainder ? 1 : 0);
                    int delta = cursor - Start(index); moves[StepIdentity(ordered[index].Index)] = horizontal ? new(delta, 0) : new(0, delta);
                    cursor += End(index) - Start(index) + 1;
                }
            }
            else foreach (var b in bounds)
            {
                var delta = alignment switch
                {
                    CastleAlignment.Left => new CastleCell(left - b.Left, 0), CastleAlignment.Right => new(right - b.Right, 0),
                    CastleAlignment.Top => new(0, top - b.Top), CastleAlignment.Bottom => new(0, bottom - b.Bottom),
                    CastleAlignment.HorizontalCenter => new((left + right - b.Left - b.Right) / 2, 0),
                    CastleAlignment.VerticalCenter => new(0, (bottom + top - b.Bottom - b.Top) / 2),
                    _ => new(0, 0)
                }; moves[StepIdentity(b.Index)] = delta;
            }
            return new(PlanLayout(moves), moves);
        }
        catch (InvalidDataException error) { return new(new([], [], [], [new(error.Message, [])], 0, false), new Dictionary<Guid, CastleCell>()); }
    }
    public void ApplyLayout(IReadOnlyDictionary<Guid, CastleCell> moves) => Edit(root =>
    {
        var preview = PlanLayout(moves);
        if (!preview.CanPaste) throw new InvalidDataException(preview.Problem);
        var frames = RequireArray(root, "frames");
        foreach (var (id, delta) in moves)
        {
            int index = FindStep(id); frames[index]!["tilePositionOfsets"] = Offsets(ReadStep(frames[index]).Offsets.Select(offset => ShiftOffset(offset, delta.X, delta.Y)));
        }
    });
    private CastlePastePreview PlanLayout(IReadOnlyDictionary<Guid, CastleCell> moves)
    {
        var root = (JsonObject)Root.DeepClone(); var frames = RequireArray(root, "frames"); var affected = new HashSet<CastleCell>();
        var selected = moves.Keys.Select(FindStep).ToHashSet();
        if (selected.Contains(-1) || selected.Count < 2 || selected.Any(LockedSteps.Contains)) throw new InvalidDataException("选区已变化或包含锁定步骤。");
        foreach (var (id, delta) in moves)
        {
            int index = FindStep(id); var frame = frames[index]!;
            frame["tilePositionOfsets"] = Offsets(ReadStep(frame).Offsets.Select(offset => ShiftOffset(offset, delta.X, delta.Y)));
            var step = ReadStep(frame);
            var cells = step.Offsets.SelectMany(offset => CastleCatalog.Footprint(step.Type, CastleCell.FromOffset(offset))).Select(tile => tile.Cell).ToArray();
            if (cells.Any(cell => !cell.IsInterior)) throw new InvalidDataException("排列后建筑或预留格越界。");
            affected.UnionWith(cells);
        }
        var before = Overlaps(RequireArray(Root, "frames"));
        if (Overlaps(frames).Any(pair => (selected.Contains(pair.Key.Item1) || selected.Contains(pair.Key.Item2)) && pair.Value.Count > before.GetValueOrDefault(pair.Key, []).Count))
            throw new InvalidDataException("排列后建筑或预留区域重叠。");
        if (DisconnectedFrames(frames).Except(DisconnectedFrames(RequireArray(Root, "frames"))).Any()) throw new InvalidDataException("排列后仓库、粮仓或军械库无法与先前同类建筑共边。");
        return new(selected.Order().Select(index => ReadStep(frames[index])).ToArray(), [], affected.ToArray(), [], 0, false);
    }
}
