using System.Text.Json.Nodes;

namespace Nephren.Core;

public sealed record CastleObjectGroup(Guid Id, string Name, Guid[] Steps, Guid[] Markers);
public enum CastleGuideAxis { Vertical, Horizontal }
public sealed record CastleGuide(Guid Id, CastleGuideAxis Axis, int Coordinate, bool Symmetry = false);

public sealed partial class CastleDocument
{
    private CastleObjectGroup[] objectGroups = [];
    private CastleGuide[] guides = [];
    public IReadOnlyList<CastleObjectGroup> ObjectGroups => objectGroups;
    public IReadOnlyList<CastleGuide> Guides => guides;

    public Guid AddObjectGroup(string name, IReadOnlySet<int> selected, IReadOnlySet<int> markers)
    {
        RequireBoundAnnotations(); name = AnnotationName(name);
        var ids = EnsureObjectIds();
        if (selected.Count + markers.Count == 0 || selected.Any(index => index < 0 || index >= ids.Steps.Length) || markers.Any(index => index < 0 || index >= ids.Markers.Length))
            throw new InvalidDataException("请选择要编组的完整施工步骤或标记。");
        if (objectGroups.Length >= 1024 || objectGroups.Any(group => group.Name == name)) throw new InvalidDataException("对象组名称已使用，或已达到 1024 组。");
        var group = new CastleObjectGroup(Guid.NewGuid(), name, selected.Order().Select(index => ids.Steps[index]).ToArray(), markers.Order().Select(index => ids.Markers[index]).ToArray());
        Edit(_ => { }, () => { objectGroups = [.. objectGroups, group]; hasCompanion = true; });
        return group.Id;
    }
    public void RenameObjectGroup(Guid id, string name)
    {
        RequireBoundAnnotations(); name = AnnotationName(name);
        if (!objectGroups.Any(group => group.Id == id)) throw new InvalidDataException("对象组已不存在。");
        if (objectGroups.Any(group => group.Id != id && group.Name == name)) throw new InvalidDataException("对象组名称已使用。");
        Edit(_ => { }, () => objectGroups = objectGroups.Select(group => group.Id == id ? group with { Name = name } : group).ToArray());
    }
    public void RemoveObjectGroup(Guid id) { RequireBoundAnnotations(); Edit(_ => { }, () => objectGroups = objectGroups.Where(group => group.Id != id).ToArray()); }
    public Guid AddGuide(CastleGuideAxis axis, int coordinate, bool symmetry = false)
    {
        RequireBoundAnnotations();
        if (!Enum.IsDefined(axis) || coordinate is < 1 or > 99 || guides.Length >= 512) throw new InvalidDataException("参考线坐标需要 1–99，最多 512 条。");
        if (guides.Any(guide => guide.Axis == axis && guide.Coordinate == coordinate && guide.Symmetry == symmetry)) throw new InvalidDataException("此参考线已存在。");
        var guide = new CastleGuide(Guid.NewGuid(), axis, coordinate, symmetry);
        Edit(_ => { }, () => { guides = [.. guides, guide]; hasCompanion = true; }); return guide.Id;
    }
    public void RemoveGuide(Guid id) { RequireBoundAnnotations(); Edit(_ => { }, () => guides = guides.Where(guide => guide.Id != id).ToArray()); }

    private static void ValidateCreationData(CastleObjectGroup[] groups, CastleGuide[] lines, Guid[] steps, Guid[] markers)
    {
        var stepIds = steps.ToHashSet(); var markerIds = markers.ToHashSet();
        if (groups.Length > 1024 || groups.Any(group => group is null || group.Id == Guid.Empty || string.IsNullOrWhiteSpace(group.Name) || group.Name.Length > 120 ||
            group.Steps is null || group.Markers is null || group.Steps.Length + group.Markers.Length == 0 ||
            group.Steps.Any(id => !stepIds.Contains(id)) || group.Markers.Any(id => !markerIds.Contains(id)) ||
            group.Steps.Distinct().Count() != group.Steps.Length || group.Markers.Distinct().Count() != group.Markers.Length) ||
            groups.Select(group => group.Id).Distinct().Count() != groups.Length || groups.Select(group => group.Name).Distinct().Count() != groups.Length)
            throw new InvalidDataException("蓝图对象组资料无效。");
        if (lines.Length > 512 || lines.Any(line => line is null || line.Id == Guid.Empty || !Enum.IsDefined(line.Axis) || line.Coordinate is < 1 or > 99) || lines.Select(line => line.Id).Distinct().Count() != lines.Length)
            throw new InvalidDataException("蓝图参考线资料无效。");
    }
    private void ReconcileObjectGroups(Dictionary<JsonNode, HashSet<Guid>> inherited)
    {
        if (objectGroups.Length == 0) return;
        var ids = EnsureObjectIds(); var validSteps = ids.Steps.ToHashSet(); var validMarkers = ids.Markers.ToHashSet();
        var frames = RequireArray(Root, "frames");
        var descendants = new Dictionary<Guid, List<Guid>>();
        for (int index = 0; index < frames.Count; index++)
        {
            if (frames[index] is not { } node || !inherited.TryGetValue(node, out var sources)) continue;
            foreach (var source in sources)
            {
                if (!descendants.TryGetValue(source, out var members)) descendants[source] = members = [];
                members.Add(ids.Steps[index]);
            }
        }
        objectGroups = objectGroups.Select(group => group with
        {
            Steps = group.Steps.Where(validSteps.Contains).Concat(group.Steps.Where(descendants.ContainsKey).SelectMany(id => descendants[id])).Distinct().ToArray(),
            Markers = group.Markers.Where(validMarkers.Contains).ToArray()
        }).Where(group => group.Steps.Length + group.Markers.Length > 0).ToArray();
    }
    private void InheritGroups(JsonNode node, int source)
    {
        if (pendingIdentity is null) return;
        if (!pendingIdentity.GroupSources.TryGetValue(node, out var ids)) pendingIdentity.GroupSources[node] = ids = [];
        ids.Add(pendingIdentity.Before.Steps[source]);
    }
    private void AdoptFragmentGroups(IReadOnlyList<CastleFragmentGroup> groups, CastlePasteResult pasted)
    {
        if (groups.Count == 0) return;
        RequireBoundAnnotations();
        if (objectGroups.Length + groups.Count > 1024) throw new InvalidDataException("粘贴后对象组超过 1024 组。");
        var ids = EnsureObjectIds(); var names = objectGroups.Select(group => group.Name).ToHashSet(); var added = new List<CastleObjectGroup>();
        foreach (var group in groups)
        {
            string name = group.Name; int suffix = 2;
            while (!names.Add(name)) name = group.Name[..Math.Min(108, group.Name.Length)] + $" ({suffix++})";
            added.Add(new(Guid.NewGuid(), name, group.Steps.Select(index => ids.Steps[pasted.FirstStep + index]).ToArray(), group.Markers.Select(index => ids.Markers[pasted.FirstMarker + index]).ToArray()));
        }
        objectGroups = [.. objectGroups, .. added]; hasCompanion = true;
    }
}

public sealed partial class CastleFragment
{
    public CastleFragment Repeat(int columns, int rows, int spacingX, int spacingY, bool includeOrigin = false)
    {
        if (columns < 1 || rows < 1 || (long)columns * rows > 512 || columns * rows <= (includeOrigin ? 0 : 1) ||
            spacingX is < -99 or > 99 || spacingY is < -99 or > 99)
            throw new InvalidDataException("阵列需要 1–512 个位置，间距为 -99 到 99 格；至少生成一个副本。");
        int copies = columns * rows - (includeOrigin ? 0 : 1);
        if ((long)StepCount * copies > short.MaxValue || (long)MarkerCount * copies > short.MaxValue) throw new InvalidDataException("阵列的步骤或标记数量超过 32767。");
        var source = Read(); var frames = new JsonArray(); var markers = new JsonArray(); var groups = new List<CastleFragmentGroup>();
        for (int row = 0; row < rows; row++) for (int column = 0; column < columns; column++)
        {
            if (!includeOrigin && row == 0 && column == 0) continue;
            int dx = column * spacingX, dy = -row * spacingY;
            int firstStep = frames.Count, firstMarker = markers.Count;
            groups.AddRange(Groups.Select(group => new CastleFragmentGroup(group.Name, group.Steps.Select(index => index + firstStep).ToArray(), group.Markers.Select(index => index + firstMarker).ToArray())));
            int Shift(int offset)
            {
                var cell = CastleCell.FromOffset(offset); int x = cell.X + dx, y = cell.Y + dy;
                if (x is < 0 or > 99 || y is < 0 or > 99) throw new InvalidDataException("阵列超出蓝图范围，请减少行列数或间距。");
                return y * 100 + x;
            }
            foreach (var item in source["frames"]!.AsArray())
            {
                var frame = item!.DeepClone(); var offsets = frame["tilePositionOfsets"]!.AsArray();
                for (int index = 0; index < offsets.Count; index++) offsets[index] = Shift(Int(offsets[index])!.Value);
                frames.Add(frame);
            }
            foreach (var item in source["miscItems"]!.AsArray())
            {
                var marker = item!.DeepClone(); marker["positionOfset"] = Shift(Int(marker["positionOfset"])!.Value); markers.Add(marker);
            }
        }
        return new(Source, PauseDelay, frames, markers, groups.ToArray());
    }
}
