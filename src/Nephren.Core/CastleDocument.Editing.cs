using System.Text.Json.Nodes;

namespace Nephren.Core;

public enum CastleTransform { RotateLeft, RotateRight, MirrorHorizontal, MirrorVertical }

public sealed partial class CastleFragment
{
    public CastleFragment Normalize()
    {
        var data = Read(); int dx = 1 - Origin.X, dy = 98 - Origin.Y;
        foreach (var frame in data["frames"]!.AsArray())
        {
            var offsets = frame!["tilePositionOfsets"]!.AsArray();
            for (int index = 0; index < offsets.Count; index++)
            {
                var cell = CastleCell.FromOffset(Int(offsets[index])!.Value); var shifted = new CastleCell(cell.X + dx, cell.Y + dy);
                if (shifted.X is < 0 or >= 100 || shifted.Y is < 0 or >= 100) throw new InvalidDataException("选区过大，无法放入蓝图坐标范围。");
                offsets[index] = shifted.Offset;
            }
        }
        foreach (var marker in data["miscItems"]!.AsArray())
        {
            var cell = CastleCell.FromOffset(Int(marker!["positionOfset"])!.Value); var shifted = new CastleCell(cell.X + dx, cell.Y + dy);
            if (shifted.X is < 0 or >= 100 || shifted.Y is < 0 or >= 100) throw new InvalidDataException("选区过大，无法放入蓝图坐标范围。");
            marker["positionOfset"] = shifted.Offset;
        }
        return Parse(data.ToJsonString());
    }

    public CastleFragment Transform(CastleTransform operation)
    {
        var data = Read();
        var frames = data["frames"]!.AsArray();
        var markers = data["miscItems"]!.AsArray();
        var cells = new List<CastleCell>();
        foreach (var frame in frames)
        {
            int type = Int(frame!["itemType"])!.Value;
            if (CastleCatalog.Find(type)?.Kind is not (CastleToolKind.Building or CastleToolKind.Tiles) && type is not (>= 181 and <= 186))
                throw new InvalidDataException($"施工类型 {type} 无法确定变换占地。");
            foreach (var offset in frame["tilePositionOfsets"]!.AsArray())
                cells.AddRange(CastleCatalog.Footprint(type, CastleCell.FromOffset(Int(offset)!.Value)).Where(tile => !tile.Reserved).Select(tile => tile.Cell));
        }
        cells.AddRange(markers.Select(marker => CastleCell.FromOffset(Int(marker!["positionOfset"])!.Value)));
        int left = cells.Min(cell => cell.X), top = cells.Max(cell => cell.Y);
        int width = cells.Max(cell => cell.X) - left + 1, height = top - cells.Min(cell => cell.Y) + 1;
        CastleCell Move(CastleCell cell)
        {
            int x = cell.X - left, y = top - cell.Y;
            (x, y) = operation switch
            {
                CastleTransform.RotateRight => (height - 1 - y, x),
                CastleTransform.RotateLeft => (y, width - 1 - x),
                CastleTransform.MirrorHorizontal => (width - 1 - x, y),
                CastleTransform.MirrorVertical => (x, height - 1 - y),
                _ => throw new ArgumentOutOfRangeException(nameof(operation))
            };
            var result = new CastleCell(left + x, top - y);
            if (result.X is < 0 or >= 100 || result.Y is < 0 or >= 100)
                throw new InvalidDataException("变换后超出蓝图坐标范围，请先将选区移向画布中央。");
            return result;
        }
        foreach (var frame in frames)
        {
            int type = Int(frame!["itemType"])!.Value;
            var offsets = frame["tilePositionOfsets"]!.AsArray();
            for (int index = 0; index < offsets.Count; index++)
            {
                var solid = CastleCatalog.Footprint(type, CastleCell.FromOffset(Int(offsets[index])!.Value))
                    .Where(tile => !tile.Reserved).Select(tile => Move(tile.Cell)).ToArray();
                offsets[index] = new CastleCell(solid.Min(cell => cell.X), solid.Max(cell => cell.Y)).Offset;
            }
            if (operation is CastleTransform.RotateLeft or CastleTransform.RotateRight)
                frame["itemType"] = type switch { 144 => 145, 145 => 144, 146 => 147, 147 => 146, _ => type };
        }
        foreach (var marker in markers)
            marker!["positionOfset"] = Move(CastleCell.FromOffset(Int(marker["positionOfset"])!.Value)).Offset;
        return Parse(data.ToJsonString());
    }
}

public sealed record CastleStepMovePreview(bool CanMove,string? Problem,IReadOnlyDictionary<int,int> IndexMap);

public sealed partial class CastleDocument
{
    public CastleStepMovePreview PreviewMoveSteps(IReadOnlySet<int> selected,int target,bool after)
    {
        if(selected.Contains(target)) return new(false,"目标步骤属于当前选区。",new Dictionary<int,int>());
        try { var order=PlanStepOrder(RequireArray(Root,"frames"),selected,target,after); return new(true,null,StepIndexMap(order)); }
        catch(InvalidDataException error) { return new(false,error.Message,new Dictionary<int,int>()); }
    }
    public IReadOnlyDictionary<int,int> MoveSteps(IReadOnlySet<int> selected,int target,bool after)
    {
        var order=PlanStepOrder(RequireArray(Root,"frames"),selected,target,after);
        if(!order.SequenceEqual(Enumerable.Range(0,order.Length))) EditFrames(frames=>
        {
            var originals=frames.ToArray(); frames.Clear(); foreach(int index in order) frames.Add(originals[index]);
        });
        return StepIndexMap(order);
    }
    private static IReadOnlyDictionary<int,int> StepIndexMap(int[] order) => order.Select((old,next)=>(old,next)).ToDictionary(pair=>pair.old,pair=>pair.next);
    private static int[] PlanStepOrder(JsonArray frames,IReadOnlySet<int> selected,int target,bool after)
    {
        int count=frames.Count;
        if(selected.Count==0 || selected.Any(index=>index<0 || index>=count) || target<0 || target>=count)
            throw new InvalidDataException("请选择有效的施工步骤和目标步号。");
        var order=Enumerable.Range(0,count).ToList();
        if(selected.Contains(target)) return order.ToArray();
        order.RemoveAll(selected.Contains); order.InsertRange(order.IndexOf(target)+(after?1:0),selected.Order());
        if(ReadStep(frames[0]).Type==61 && order[0]!=0) throw new InvalidDataException("主堡应保留为第一个施工步骤。");
        var previous=DisconnectedFrames(frames);
        var reordered=new JsonArray(order.Select(index=>frames[index]!.DeepClone()).ToArray());
        if(DisconnectedFrames(reordered).Any(index=>!previous.Contains(order[index])))
            throw new InvalidDataException("调整顺序后，仓库、粮仓或军械库无法与先前同类建筑共边。");
        if(CountPauses(reordered).OutOfRange>CountPauses(frames).OutOfRange) throw new InvalidDataException(PauseTooLate);
        return order.ToArray();
    }

    private static HashSet<int> DisconnectedFrames(JsonArray frames)
    {
        var result = new HashSet<int>();
        var completed = new Dictionary<int, HashSet<CastleCell>>();
        for (int index = 0; index < frames.Count; index++)
        {
            var step = ReadStep(frames[index]);
            if (step.Type is not (52 or 80 or 81)) continue;
            var cells = step.Offsets.SelectMany(offset => CastleCatalog.Footprint(step.Type, CastleCell.FromOffset(offset))).Select(tile => tile.Cell).ToArray();
            if (!completed.TryGetValue(step.Type, out var previous)) completed[step.Type] = previous = [];
            if (previous.Count > 0 && !cells.SelectMany(cell => CastleGeometry.Neighbors(cell, false)).Any(previous.Contains)) result.Add(index);
            previous.UnionWith(cells);
        }
        return result;
    }

    public CastlePastePreview PreviewTransform(IReadOnlySet<int> selected, IReadOnlySet<int> selectedMarkers, CastleFragment fragment, CastleCell target) =>
        PlanTransform(Root, selected, selectedMarkers, fragment, target).Preview;

    public void TransformSelection(IReadOnlySet<int> selected, IReadOnlySet<int> selectedMarkers, CastleFragment fragment, CastleCell target) => Edit(root =>
    {
        var plan = PlanTransform(root, selected, selectedMarkers, fragment, target);
        if (!plan.Preview.CanPaste) throw new InvalidDataException(plan.Preview.Problem);
        var frames = RequireArray(root, "frames"); var markers = RequireArray(root, "miscItems");
        int slot = 0;
        foreach (int index in selected.Order())
        {
            var replacement = plan.Frames[slot++]!.DeepClone(); PreserveIdentity(replacement, index); frames[index] = replacement;
        }
        slot = 0;
        foreach (int index in selectedMarkers.Order())
        {
            var replacement = plan.Markers[slot++]!.DeepClone();
            if (pendingIdentity is not null) pendingIdentity.Nodes[replacement] = pendingIdentity.Before.Markers[index];
            markers[index] = replacement;
        }
    });

    private static PastePlan PlanTransform(JsonObject root, IReadOnlySet<int> selected, IReadOnlySet<int> selectedMarkers, CastleFragment fragment, CastleCell target)
    {
        var frames = RequireArray(root, "frames"); var markers = RequireArray(root, "miscItems");
        if (selected.Count != fragment.StepCount || selectedMarkers.Count != fragment.MarkerCount ||
            selected.Any(index => index < 0 || index >= frames.Count) || selectedMarkers.Any(index => index < 0 || index >= markers.Count))
            throw new InvalidDataException("选区已变化，请重新选择。");
        var data = fragment.Read(); var moved = data["frames"]!.AsArray(); var movedMarkers = data["miscItems"]!.AsArray();
        var problems = new List<CastlePasteProblem>(); var affected = new HashSet<CastleCell>();
        void Problem(string message, IEnumerable<CastleCell> cells) { if (problems.Count < 24) problems.Add(new(message, cells.Distinct().ToArray())); }
        int dx = target.X - fragment.Origin.X, dy = target.Y - fragment.Origin.Y;
        CastleCell Shift(int offset) { var cell = CastleCell.FromOffset(offset); return new(cell.X + dx, cell.Y + dy); }
        var combined = (JsonObject)root.DeepClone(); var allFrames = RequireArray(combined, "frames"); var allMarkers = RequireArray(combined, "miscItems");
        int slot = 0;
        foreach (int index in selected.Order())
        {
            var frame = moved[slot++]!; var step = ReadStep(frame);
            if (!KnownStep(step.Type)) throw new InvalidDataException("选区含有无法确认占地的施工类型。");
            var anchors = step.Offsets.Select(Shift).ToArray();
            var footprint = anchors.SelectMany(anchor => CastleCatalog.Footprint(step.Type, anchor).Select(tile => tile.Cell)).ToArray();
            affected.UnionWith(footprint);
            if (footprint.Any(cell => !cell.IsInterior)) Problem($"{CastleCatalog.Name(step.Type)}的建筑或预留区域越界。", footprint.Where(cell => !cell.IsInterior));
            if (anchors.All(cell => cell.IsInterior)) frame["tilePositionOfsets"] = new JsonArray(anchors.Select(cell => (JsonNode?)JsonValue.Create(cell.Offset)).ToArray());
            allFrames[index] = frame.DeepClone();
        }
        slot = 0;
        foreach (int index in selectedMarkers.Order())
        {
            var item = movedMarkers[slot++]!; var marker = ReadMarker(item); var cell = Shift(marker.Offset);
            affected.Add(cell);
            if (!cell.IsInterior) Problem("驻军或器械标记越界。", [cell]);
            if (CastleCatalog.Find(marker.Type)?.Kind != CastleToolKind.Marker) Problem("选区含有无法变换的标记类型。", [cell]);
            if (cell.IsInterior) item["positionOfset"] = cell.Offset;
            item["number"] = ReadMarker(markers[index]).Number;
            allMarkers[index] = item.DeepClone();
        }
        if (problems.Count == 0)
        {
            var before = Overlaps(frames);
            foreach (var pair in Overlaps(allFrames))
                if ((selected.Contains(pair.Key.Item1) || selected.Contains(pair.Key.Item2)) && pair.Value.Count > before.GetValueOrDefault(pair.Key, []).Count)
                    Problem("变换后的建筑或预留区域与其他占地重叠。", pair.Value);
            var oldDisconnected = DisconnectedFrames(frames);
            if (DisconnectedFrames(allFrames).Any(index => !oldDisconnected.Contains(index))) Problem("变换后，仓库、粮仓或军械库无法与先前同类建筑共边。", affected);
            var oldDuplicates = DuplicateMarkers(markers);
            foreach (var pair in DuplicateMarkers(allMarkers))
                if ((selectedMarkers.Contains(pair.Item1) || selectedMarkers.Contains(pair.Item2)) && !oldDuplicates.Contains(pair))
                    Problem("变换后此格已有同类驻军或器械标记。", [CastleCell.FromOffset(ReadMarker(allMarkers[pair.Item1]).Offset)]);
        }
        var previewSteps = moved.Select(ReadStep).ToArray(); var previewMarkers = movedMarkers.Select(ReadMarker).ToArray();
        return new(new(previewSteps, previewMarkers, affected.ToArray(), problems, 0, false), moved, movedMarkers);
    }

    private static Dictionary<(int, int), HashSet<CastleCell>> Overlaps(JsonArray frames)
    {
        var occupied = new Dictionary<CastleCell, List<int>>(); var result = new Dictionary<(int, int), HashSet<CastleCell>>();
        for (int index = 0; index < frames.Count; index++)
        {
            var step = ReadStep(frames[index]);
            foreach (var cell in step.Offsets.SelectMany(offset => CastleCatalog.Footprint(step.Type, CastleCell.FromOffset(offset))).Select(tile => tile.Cell).Distinct())
            {
                if (!occupied.TryGetValue(cell, out var others)) occupied[cell] = others = [];
                foreach (int other in others)
                {
                    if (!result.TryGetValue((other, index), out var overlap)) result[(other, index)] = overlap = [];
                    overlap.Add(cell);
                }
                others.Add(index);
            }
        }
        return result;
    }

    private static HashSet<(int, int)> DuplicateMarkers(JsonArray markers)
    {
        var at = new Dictionary<(int, int), List<int>>(); var result = new HashSet<(int, int)>();
        for (int index = 0; index < markers.Count; index++)
        {
            var marker = ReadMarker(markers[index]); var key = (marker.Type, marker.Offset);
            if (!at.TryGetValue(key, out var others)) at[key] = others = [];
            foreach (int other in others) result.Add((other, index));
            others.Add(index);
        }
        return result;
    }
}
