using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nephren.Core;

public sealed record CastleFragmentGroup(string Name, int[] Steps, int[] Markers);

/// <summary>An immutable, versioned selection. Raw objects retain fields not understood by the editor.</summary>
public sealed partial class CastleFragment
{
    internal const int MaximumBytes = GameDocument.MaxJsonBytes;
    private readonly string json;
    internal JsonObject Read() => JsonNode.Parse(json)!.AsObject();
    public string Source { get; }
    public int PauseDelay { get; }
    public CastleCell Origin { get; }
    public int StepCount { get; }
    public int MarkerCount { get; }
    public IReadOnlyList<CastleFragmentGroup> Groups { get; }
    public string ToJson() => json;
    public (IReadOnlyList<CastleStep> Steps, IReadOnlyList<CastleMarker> Markers) ReadForPreview()
    {
        var data = Read();
        return (data["frames"]!.AsArray().Select(frame => new CastleStep(Int(frame!["itemType"])!.Value,
            frame["tilePositionOfsets"]!.AsArray().Select(offset => Int(offset)!.Value).ToArray(), frame["shouldPause"]?.GetValue<bool>() ?? false)).ToArray(),
            data["miscItems"]!.AsArray().Select(marker => new CastleMarker(Int(marker!["itemType"])!.Value, Int(marker["positionOfset"])!.Value, Int(marker["number"])!.Value)).ToArray());
    }

    internal CastleFragment(string source, int delay, JsonArray frames, JsonArray markers, CastleFragmentGroup[]? groups = null)
        : this(new JsonObject { ["version"] = groups is { Length: > 0 } ? 2 : 1, ["source"] = source, ["pauseDelay"] = delay, ["frames"] = frames, ["miscItems"] = markers,
            ["groups"] = JsonSerializer.SerializeToNode(groups ?? []) }.ToJsonString()) { }

    private CastleFragment(string source)
    {
        if (Encoding.UTF8.GetByteCount(source) > MaximumBytes) throw new InvalidDataException("复制内容超过 32 MiB，请减少选中的步骤。");
        JsonObject data;
        try { data = JsonNode.Parse(source) as JsonObject ?? throw new InvalidDataException("剪贴板中的蓝图选区无效。"); }
        catch (JsonException error) { throw new InvalidDataException("剪贴板中的蓝图选区无法读取。", error); }
        if (Int(data["version"]) is not (1 or 2)) throw new InvalidDataException("不支持此版本的蓝图选区。");
        if (data["source"] is not JsonValue name || !name.TryGetValue<string>(out var title) || title.Length > 1024 ||
            Int(data["pauseDelay"]) is not (>= 0 and <= short.MaxValue) || data["frames"] is not JsonArray frames || data["miscItems"] is not JsonArray markers ||
            frames.Count > short.MaxValue || markers.Count > short.MaxValue || frames.Count + markers.Count == 0)
            throw new InvalidDataException("剪贴板中的蓝图选区结构无效。");
        var anchors = new List<CastleCell>();
        foreach (var item in frames)
        {
            if (item is not JsonObject frame || Int(frame["itemType"]) is not (>= 1 and <= short.MaxValue) ||
                frame["tilePositionOfsets"] is not JsonArray { Count: > 0 and <= short.MaxValue } offsets ||
                frame.ContainsKey("shouldPause") && (frame["shouldPause"] is not JsonValue pause || !pause.TryGetValue<bool>(out _)))
                throw new InvalidDataException("选区包含无效的施工步骤。");
            foreach (var offset in offsets)
            {
                if (Int(offset) is not int value || value is < 0 or > 9999) throw new InvalidDataException("选区包含无效施工坐标。");
                anchors.Add(CastleCell.FromOffset(value));
            }
        }
        foreach (var item in markers)
        {
            if (item is not JsonObject marker || Int(marker["itemType"]) is not (>= 1 and <= short.MaxValue) ||
                Int(marker["positionOfset"]) is not int offset || offset is < 0 or > 9999 || Int(marker["number"]) is not (>= 0 and <= short.MaxValue))
                throw new InvalidDataException("选区包含无效标记。");
            anchors.Add(CastleCell.FromOffset(offset));
        }
        Source = title;
        PauseDelay = Int(data["pauseDelay"])!.Value;
        Origin = new(anchors.Min(cell => cell.X), anchors.Max(cell => cell.Y));
        StepCount = frames.Count;
        MarkerCount = markers.Count;
        CastleFragmentGroup[] groups;
        try { groups = data["groups"]?.Deserialize<CastleFragmentGroup[]>() ?? []; }
        catch (JsonException error) { throw new InvalidDataException("片段对象组资料无效。", error); }
        if (groups.Length > 1024 || groups.Any(group => group is null || string.IsNullOrWhiteSpace(group.Name) || group.Name.Length > 120 || group.Steps is null || group.Markers is null ||
            group.Steps.Length + group.Markers.Length == 0 || group.Steps.Any(index => index < 0 || index >= StepCount) || group.Markers.Any(index => index < 0 || index >= MarkerCount) ||
            group.Steps.Distinct().Count() != group.Steps.Length || group.Markers.Distinct().Count() != group.Markers.Length)) throw new InvalidDataException("片段对象组资料无效。");
        Groups = Array.AsReadOnly(groups);
        json = data.ToJsonString();
    }
    public static CastleFragment Parse(string source) => new(source);
    internal static int? Int(JsonNode? node) => node is JsonValue value && value.TryGetValue<int>(out int number) ? number : null;
}

public sealed record CastlePasteProblem(string Message, IReadOnlyList<CastleCell> Cells, string? Location = null);
public sealed record CastlePastePreview(IReadOnlyList<CastleStep> Steps, IReadOnlyList<CastleMarker> Markers,
    IReadOnlyList<CastleCell> Cells, IReadOnlyList<CastlePasteProblem> Problems, int InsertIndex, bool UsesTargetPauseDelay)
{
    public bool CanPaste => Problems.Count == 0;
    public string? Problem => Problems.Count == 0 ? null : string.Join("\n", Problems.Take(6).Select(problem => problem.Message));
}
public sealed record CastlePasteResult(int FirstStep, int StepCount, int FirstMarker, int MarkerCount);

public sealed partial class CastleDocument
{
    private sealed record PastePlan(CastlePastePreview Preview, JsonArray Frames, JsonArray Markers);

    public CastleFragment CopySelection(IReadOnlySet<int> stepIndexes, IReadOnlySet<int>? markerIndexes = null)
    {
        var frames = RequireArray(Root, "frames");
        var markers = RequireArray(Root, "miscItems");
        if (stepIndexes.Any(index => index < 0 || index >= frames.Count) || markerIndexes?.Any(index => index < 0 || index >= markers.Count) == true)
            throw new InvalidDataException("所选步骤或标记已变化，请重新选择。");
        if (PauseDelay is not (>= 0 and <= short.MaxValue)) throw new InvalidDataException("请先修复全局暂停时长，再复制选区。");
        return new(Title.Length > 1024 ? Title[..1024] : Title, PauseDelay.Value,
            new JsonArray(stepIndexes.Order().Select(index => frames[index]?.DeepClone()).ToArray()),
            new JsonArray((markerIndexes ?? new HashSet<int>()).Order().Select(index => markers[index]?.DeepClone()).ToArray()), CopyFragmentGroups(stepIndexes, markerIndexes ?? new HashSet<int>(), stepIndexes));
    }
    private CastleFragmentGroup[] CopyFragmentGroups(IReadOnlySet<int> stepIndexes, IReadOnlySet<int> markerIndexes, IReadOnlySet<int> completeSteps)
    {
        var ids = EnsureObjectIds();
        var stepMap = stepIndexes.Order().Select((index, slot) => (id: ids.Steps[index], slot)).ToDictionary(item => item.id, item => item.slot);
        var markerMap = markerIndexes.Order().Select((index, slot) => (id: ids.Markers[index], slot)).ToDictionary(item => item.id, item => item.slot);
        var complete = completeSteps.Select(index => ids.Steps[index]).ToHashSet();
        return objectGroups.Where(group => group.Steps.All(complete.Contains) && group.Markers.All(markerMap.ContainsKey))
            .Select(group => new CastleFragmentGroup(group.Name, group.Steps.Select(id => stepMap[id]).ToArray(), group.Markers.Select(id => markerMap[id]).ToArray())).ToArray();
    }

    public CastlePastePreview PreviewPaste(CastleFragment fragment, int insertIndex, CastleCell target)
    {
        var preview = PlanPaste(Root, fragment, insertIndex, target).Preview;
        if (fragment.Groups.Count > 0 && AnnotationProblem is not null) return preview with { Problems = preview.Problems.Append(new CastlePasteProblem(AnnotationProblem, [])).ToArray() };
        return objectGroups.Length + fragment.Groups.Count > 1024 ? preview with { Problems = preview.Problems.Append(new CastlePasteProblem("粘贴后对象组超过 1024 组。", [])).ToArray() } : preview;
    }

    public CastlePasteResult Paste(CastleFragment fragment, int insertIndex, CastleCell target)
    {
        CastlePasteResult? result = null;
        Edit(root =>
        {
            // Re-plan at the mutation boundary: a preview never authorizes a stale placement.
            var plan = PlanPaste(root, fragment, insertIndex, target);
            if (!plan.Preview.CanPaste) throw new InvalidDataException(plan.Preview.Problem);
            var frames = RequireArray(root, "frames");
            var markers = RequireArray(root, "miscItems");
            result = new(insertIndex, plan.Frames.Count, markers.Count, plan.Markers.Count);
            foreach (var frame in plan.Frames) frames.Insert(insertIndex++, frame!.DeepClone());
            foreach (var marker in plan.Markers) markers.Add(marker!.DeepClone());
        }, () => AdoptFragmentGroups(fragment.Groups, result!));
        return result!;
    }

    private static bool KnownStep(int type) => CastleCatalog.Find(type)?.Kind is CastleToolKind.Building or CastleToolKind.Tiles || type is >= 181 and <= 186;
    private static PastePlan PlanPaste(JsonObject root, CastleFragment fragment, int insertIndex, CastleCell target)
    {
        ArgumentNullException.ThrowIfNull(fragment);
        var problems = new List<CastlePasteProblem>();
        var cells = new HashSet<CastleCell>();
        void Problem(string message, IEnumerable<CastleCell>? affected = null, string? location = null)
        {
            if (problems.Count < 24) problems.Add(new(message, affected?.Distinct().ToArray() ?? [], location));
        }
        var copied = fragment.Read();
        var addedFrames = copied["frames"]!.AsArray();
        var addedMarkers = copied["miscItems"]!.AsArray();
        var frames = RequireArray(root, "frames");
        var markers = RequireArray(root, "miscItems");
        if (insertIndex < 0 || insertIndex > frames.Count) Problem("插入位置已变化，请重新选择施工步骤。");
        if (!target.IsInterior) Problem("请在可编辑区域内选择粘贴位置。", [target]);
        if (frames.Count + addedFrames.Count > short.MaxValue) Problem("粘贴后施工步骤超过 32767 步。");
        if (markers.Count + addedMarkers.Count > short.MaxValue) Problem("粘贴后标记总数超过游戏范围。");
        var shiftedSteps = new List<CastleStep>();
        var shiftedMarkers = new List<CastleMarker>();
        bool differentDelay = addedFrames.Any(frame => ReadStep(frame).Pause) && Integer(root["pauseDelayAmount"]) != fragment.PauseDelay;
        if (problems.Count > 0) return Finish();
        int dx = target.X - fragment.Origin.X, dy = target.Y - fragment.Origin.Y;
        CastleCell Shift(int offset) { var cell = CastleCell.FromOffset(offset); return new(cell.X + dx, cell.Y + dy); }
        var occupied = new Dictionary<CastleCell, int>();
        var completed = new Dictionary<int, HashSet<CastleCell>>();
        var singles = new HashSet<int>();
        for (int index = 0; index < frames.Count; index++)
        {
            var step = ReadStep(frames[index]);
            if (addedFrames.Count > 0 && (!KnownStep(step.Type) || frames[index]?["tilePositionOfsets"] is not JsonArray { Count: > 0 } offsets ||
                step.Offsets.Count != offsets.Count || step.Offsets.Any(offset => offset is < 0 or > 9999)))
                Problem($"第 {index + 1} 步类型或坐标无法确定占地，请先修复目标蓝图。", location: $"frames[{index}]");
            if (CastleCatalog.IsSingleBuilding(step.Type)) singles.Add(step.Type);
            foreach (int offset in step.Offsets.Where(offset => offset is >= 0 and <= 9999))
                foreach (var tile in CastleCatalog.Footprint(step.Type, CastleCell.FromOffset(offset)))
                {
                    occupied.TryAdd(tile.Cell, index);
                    if (index < insertIndex)
                    {
                        if (!completed.TryGetValue(step.Type, out var same)) completed[step.Type] = same = [];
                        same.Add(tile.Cell);
                    }
                }
        }
        for (int index = 0; index < addedFrames.Count; index++)
        {
            var frame = addedFrames[index]!.AsObject();
            var step = ReadStep(frame);
            var anchors = step.Offsets.Select(Shift).ToArray();
            var footprint = anchors.SelectMany(anchor => CastleCatalog.Footprint(step.Type, anchor).Select(tile => tile.Cell)).Distinct().ToArray();
            cells.UnionWith(footprint);
            string name = CastleCatalog.Name(step.Type);
            if (!KnownStep(step.Type)) Problem($"复制内容含未识别施工类型 {step.Type}，无法确认占地。", anchors);
            if ((step.Type == 98 || CastleCatalog.Find(step.Type)?.Kind == CastleToolKind.Building) && anchors.Length != 1)
                Problem($"{name}需要单独的施工锚点。", anchors);
            var outside = footprint.Where(cell => !cell.IsInterior).ToArray();
            if (outside.Length > 0) Problem($"{name}有 {outside.Length} 格建筑或预留区域越界。", outside);
            var overlaps = footprint.Where(occupied.ContainsKey).ToArray();
            if (overlaps.Length > 0)
            {
                int other = occupied[overlaps[0]];
                string where = other < frames.Count ? $"现有第 {other + 1} 步" : $"复制内容第 {other - frames.Count + 1} 步";
                Problem($"{name}与{where}的占地或预留格重叠（{overlaps.Length} 格）。", overlaps, other < frames.Count ? $"frames[{other}]" : null);
            }
            if (CastleCatalog.IsSingleBuilding(step.Type) && !singles.Add(step.Type)) Problem($"{name}最多放置一座；粘贴不会替换现有建筑。", footprint);
            if (step.Type == 61 && insertIndex + index != 0) Problem("主堡必须位于第一个施工步骤。", footprint);
            if (insertIndex == 0 && frames.Count > 0 && ReadStep(frames[0]).Type == 61 && step.Type != 61)
                Problem("请在主堡之后插入施工步骤。", footprint);
            if (step.Type is 52 or 80 or 81)
            {
                if (completed.TryGetValue(step.Type, out var same) && same.Count > 0 &&
                    !footprint.SelectMany(cell => CastleGeometry.Neighbors(cell, false)).Any(same.Contains))
                    Problem($"{name}需要与插入位置之前已建的同类建筑共边。", footprint);
            }
            foreach (CastleCell cell in footprint) occupied.TryAdd(cell, frames.Count + index);
            if (!completed.TryGetValue(step.Type, out var built)) completed[step.Type] = built = [];
            built.UnionWith(footprint);
            if (anchors.All(cell => cell.IsInterior)) frame["tilePositionOfsets"] = new JsonArray(anchors.Select(cell => (JsonNode?)JsonValue.Create(cell.Offset)).ToArray());
            shiftedSteps.Add(new(step.Type, anchors.Where(cell => cell.IsInterior).Select(cell => cell.Offset).ToArray(), step.Pause));
        }
        var insertedConnectedTypes = addedFrames.Select(ReadStep).Select(step => step.Type).Where(type => type is 52 or 80 or 81).ToHashSet();
        for (int index = insertIndex; index < frames.Count; index++)
        {
            var step = ReadStep(frames[index]);
            if (!insertedConnectedTypes.Contains(step.Type)) continue;
            var footprint = step.Offsets.SelectMany(offset => CastleCatalog.Footprint(step.Type, CastleCell.FromOffset(offset))).Select(tile => tile.Cell).ToArray();
            if (completed.TryGetValue(step.Type, out var previous) && previous.Count > 0 &&
                !footprint.SelectMany(cell => CastleGeometry.Neighbors(cell, false)).Any(previous.Contains))
                Problem($"插入后，现有第 {index + 1} 步的{CastleCatalog.Name(step.Type)}无法与先前同类建筑共边。", footprint, $"frames[{index}]");
            if (!completed.TryGetValue(step.Type, out var built)) completed[step.Type] = built = [];
            built.UnionWith(footprint);
        }
        var beforePauses = CountPauses(frames);
        int newPauses = addedFrames.Count(frame => ReadStep(frame).Pause);
        if (beforePauses.Count + newPauses > MaxPauses && newPauses > 0) Problem(TooManyPauses);
        bool shiftsPastLimit = frames.Select((frame, index) => (frame, index)).Any(item => ReadStep(item.frame).Pause &&
            item.index < LastPausableStep && item.index >= insertIndex && item.index + addedFrames.Count >= LastPausableStep);
        if (shiftsPastLimit || addedFrames.Select((frame, index) => (frame, index)).Any(item => ReadStep(item.frame).Pause && item.index + insertIndex >= LastPausableStep)) Problem(PauseTooLate);
        var used = markers.Select(ReadMarker).GroupBy(marker => marker.Type).ToDictionary(group => group.Key, group => group.Select(marker => marker.Number).ToHashSet());
        var markerCells = markers.Select(ReadMarker).Select(marker => (marker.Type, marker.Offset)).ToHashSet();
        foreach (var item in addedMarkers)
        {
            var marker = item!.AsObject();
            var value = ReadMarker(marker);
            CastleCell cell = Shift(value.Offset);
            cells.Add(cell);
            if (CastleCatalog.Find(value.Type)?.Kind != CastleToolKind.Marker) Problem($"未识别标记类型 {value.Type}，无法分配编号。", [cell]);
            if (!cell.IsInterior) Problem("复制的标记超出可编辑区域。", [cell]);
            if (cell.IsInterior && !markerCells.Add((value.Type, cell.Offset))) Problem($"{CastleCatalog.Name(value.Type)}在此格已有同类标记。", [cell]);
            if (!used.TryGetValue(value.Type, out var slots)) used[value.Type] = slots = [];
            int number = Enumerable.Range(0, CastleCatalog.MarkerLimit(value.Type)).FirstOrDefault(number => !slots.Contains(number), -1);
            if (number < 0) Problem($"{CastleCatalog.Name(value.Type)}的标记编号已满。", [cell]);
            else slots.Add(number);
            if (cell.IsInterior) marker["positionOfset"] = cell.Offset;
            marker["number"] = number;
            if (cell.IsInterior && number >= 0) shiftedMarkers.Add(new(value.Type, cell.Offset, number));
        }
        if (problems.Count == 0)
        {
            var combined = (JsonObject)root.DeepClone();
            var combinedFrames = RequireArray(combined, "frames");
            var combinedMarkers = RequireArray(combined, "miscItems");
            for (int index = 0; index < addedFrames.Count; index++) combinedFrames.Insert(insertIndex + index, addedFrames[index]!.DeepClone());
            foreach (var marker in addedMarkers) combinedMarkers.Add(marker!.DeepClone());
            if (EncodedSaveLength(combined) > CastleFragment.MaximumBytes)
                Problem("粘贴后蓝图 JSON 超过 32 MiB，无法安全保存并重新打开。请减少选中的步骤。");
        }
        return Finish();

        PastePlan Finish() => new(new(shiftedSteps.AsReadOnly(), shiftedMarkers.AsReadOnly(), cells.ToArray(), problems.AsReadOnly(), insertIndex, differentDelay), addedFrames, addedMarkers);
    }
}
