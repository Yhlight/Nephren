using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Nephren.Core;

/// <summary>Shared editing identities and transient layout locks. Locks are never serialized.</summary>
public sealed class CastleEditingSession
{
    internal sealed record Ids(Guid[] Steps, Guid[] Markers);
    internal readonly Dictionary<string, Ids> Revisions = [];
    private readonly Queue<string> order = [];
    internal readonly HashSet<Guid> Locked = [];
    internal void Remember(string hash, Ids ids)
    {
        if (!Revisions.ContainsKey(hash)) order.Enqueue(hash);
        Revisions[hash] = ids;
        while (order.Count > 128) Revisions.Remove(order.Dequeue());
        if (Locked.Count > 0)
        {
            var known = Revisions.Values.SelectMany(value => value.Steps.Concat(value.Markers)).ToHashSet();
            Locked.RemoveWhere(id => !known.Contains(id));
        }
    }
}

public sealed partial class CastleDocument
{
    private CastleEditingSession editingSession = new();
    private CastleEditingSession.Ids? objectIds;
    private sealed record EditIdentity(Dictionary<JsonNode, Guid> Nodes, Dictionary<Guid, string> Protected, CastleEditingSession.Ids Before)
    {
        internal readonly Dictionary<JsonNode, Guid?> StageSources = new(ReferenceEqualityComparer.Instance);
        internal readonly Dictionary<JsonNode, HashSet<Guid>> GroupSources = new(ReferenceEqualityComparer.Instance);
    }
    private EditIdentity? pendingIdentity;
    public event EventHandler? EditingStateChanged;
    public void UseEditingSession(CastleEditingSession session)
    {
        var current = EnsureObjectIds();
        editingSession = session;
        if (!hasCompanion && !IsDirty && !CanUndo && !CanRedo && session.Revisions.TryGetValue(IdentityHash(Root), out var remembered))
        {
            objectIds = current = remembered;
            InitializeEditorHistory();
        }
        // Persistent annotation targets take precedence over a transient session cache.
        editingSession.Remember(IdentityHash(Root), current);
    }
    public IReadOnlySet<int> LockedSteps => LockedIndexes(EnsureObjectIds().Steps);
    public IReadOnlySet<int> LockedMarkers => LockedIndexes(EnsureObjectIds().Markers);
    private static readonly IReadOnlySet<int> NoLocks = System.Collections.Frozen.FrozenSet<int>.Empty;
    private IReadOnlySet<int> LockedIndexes(Guid[] ids) => editingSession.Locked.Count == 0 ? NoLocks : ids.Select((id, index) => (id, index))
        .Where(item => editingSession.Locked.Contains(item.id)).Select(item => item.index).ToHashSet();
    public void SetLayoutLocks(IReadOnlySet<int> steps, IReadOnlySet<int> markers, bool locked)
    {
        var ids = EnsureObjectIds();
        if (steps.Any(index => index < 0 || index >= ids.Steps.Length || (Root["frames"] as JsonArray)?[index] is not JsonObject) ||
            markers.Any(index => index < 0 || index >= ids.Markers.Length || (Root["miscItems"] as JsonArray)?[index] is not JsonObject))
            throw new InvalidDataException("请选择有效的施工步骤或标记。");
        foreach (Guid id in steps.Select(index => ids.Steps[index]).Concat(markers.Select(index => ids.Markers[index])))
            if (locked) editingSession.Locked.Add(id); else editingSession.Locked.Remove(id);
        EditingStateChanged?.Invoke(this, EventArgs.Empty);
    }
    public void ClearLayoutLocks() { editingSession.Locked.Clear(); EditingStateChanged?.Invoke(this, EventArgs.Empty); }
    private static string IdentityHash(JsonObject root) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root.ToJsonString())));
    private CastleEditingSession.Ids EnsureObjectIds()
    {
        if (objectIds is not null) return objectIds;
        string hash = IdentityHash(Root);
        if (!editingSession.Revisions.TryGetValue(hash, out objectIds))
        {
            objectIds = new(NewIds(Root["frames"] as JsonArray), NewIds(Root["miscItems"] as JsonArray));
            editingSession.Remember(hash, objectIds);
        }
        return objectIds;
    }
    private static Guid[] NewIds(JsonArray? values) => values is null ? [] : values.Select(_ => Guid.NewGuid()).ToArray();
    private static string Geometry(JsonNode node, bool marker) => marker
        ? new JsonArray(node["itemType"]?.DeepClone(), node["positionOfset"]?.DeepClone(), node["number"]?.DeepClone()).ToJsonString()
        : new JsonArray(node["itemType"]?.DeepClone(), node["tilePositionOfsets"]?.DeepClone()).ToJsonString();
    protected override object BeginEdit(JsonObject updated)
    {
        var ids = EnsureObjectIds();
        var nodes = new Dictionary<JsonNode, Guid>(ReferenceEqualityComparer.Instance);
        var protectedObjects = new Dictionary<Guid, string>();
        Add(updated["frames"] as JsonArray, ids.Steps, false);
        Add(updated["miscItems"] as JsonArray, ids.Markers, true);
        return pendingIdentity = new EditIdentity(nodes, protectedObjects, ids);
        void Add(JsonArray? values, Guid[] identities, bool marker)
        {
            if (values is null) return;
            for (int index = 0; index < values.Count; index++)
                if (values[index] is JsonObject node)
                {
                    nodes[node] = identities[index];
                    if (editingSession.Locked.Contains(identities[index])) protectedObjects[identities[index]] = Geometry(node, marker);
                }
        }
    }
    protected override void ValidateEdit(JsonObject updated, object? context)
    {
        if (context is not EditIdentity state || state.Protected.Count == 0) return;
        var remaining = state.Protected.Keys.ToHashSet();
        Check(updated["frames"] as JsonArray, false); Check(updated["miscItems"] as JsonArray, true);
        if (remaining.Count > 0) throw new InvalidDataException($"操作涉及 {remaining.Count} 个锁定对象，请先解锁。");
        void Check(JsonArray? values, bool marker)
        {
            if (values is null) return;
            foreach (JsonNode? node in values)
                if (node is JsonObject && state.Nodes.TryGetValue(node, out Guid id) && state.Protected.TryGetValue(id, out string? before) && before == Geometry(node, marker)) remaining.Remove(id);
        }
    }
    protected override void CommitEdit(object? context)
    {
        var state = (EditIdentity)context!;
        Guid[] Map(JsonArray? values) => values is null ? [] : values.Select(node => node is not null && state.Nodes.TryGetValue(node, out Guid id) ? id : Guid.NewGuid()).ToArray();
        objectIds = new(Map(Root["frames"] as JsonArray), Map(Root["miscItems"] as JsonArray));
        UpdateStageRanges(state.Before.Steps, objectIds.Steps, state.StageSources);
        ReconcileObjectGroups(state.GroupSources);
        editingSession.Remember(IdentityHash(Root), objectIds);
        pendingIdentity = null;
    }
    protected override void RestoreEditingState() { objectIds = null; EnsureObjectIds(); }
}
