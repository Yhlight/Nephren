using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nephren.Core;

public sealed record CastleStage(Guid Id, string Name, int First, int Last);
public sealed record CastleBookmark(Guid Id, string Name, Guid StepId);

public sealed partial class CastleDocument
{
    public const string CompanionExtension = ".nephren-blueprint";
    public static string CompanionPath(string blueprint) => blueprint + CompanionExtension;
    public static bool IsCompanion(string path) => path.EndsWith(".aivjson" + CompanionExtension, StringComparison.OrdinalIgnoreCase);
    private sealed record EditorSnapshot(Guid[] Steps, Guid[] Markers, CastleStage[] Stages, CastleBookmark[] Bookmarks,
        bool HasCompanion, string? Unbound, string? Problem, byte[]? Preserved, Dictionary<string, byte[]> Backups, CastleObjectGroup[]? Groups = null, CastleGuide[]? Guides = null);
    private sealed record Companion(int Version, string Fingerprint, Guid[] Steps, Guid[] Markers, CastleStage[] Stages, CastleBookmark[] Bookmarks, CastleObjectGroup[]? Groups = null, CastleGuide[]? Guides = null);
    private CastleStage[] stages = [];
    private CastleBookmark[] bookmarks = [];
    private bool hasCompanion;
    private string? unboundCompanion;
    private string? companionDiskHash;
    private byte[]? preservedCompanion;
    private Dictionary<string, byte[]> annotationBackups = [];
    public string? AnnotationProblem { get; private set; }
    public IReadOnlyList<CastleStage> Stages => stages;
    public IReadOnlyList<CastleBookmark> Bookmarks => bookmarks;
    public Guid StepIdentity(int index) => EnsureObjectIds().Steps[index];
    public int FindStep(Guid identity) => Array.IndexOf(EnsureObjectIds().Steps, identity);
    public Guid MarkerIdentity(int index) => EnsureObjectIds().Markers[index];
    public int FindMarker(Guid identity) => Array.IndexOf(EnsureObjectIds().Markers, identity);

    private string FramesFingerprint()
    {
        JsonNode? Sort(JsonNode? node) => node switch
        {
            JsonObject obj => new JsonObject(obj.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => new KeyValuePair<string, JsonNode?>(pair.Key, Sort(pair.Value)))),
            JsonArray array => new JsonArray(array.Select(Sort).ToArray()),
            _ => node?.DeepClone()
        };
        var data = new JsonArray(Sort(Root["frames"]), Sort(Root["miscItems"]));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(data.ToJsonString())));
    }

    public string? ExportCompanion()
    {
        if (unboundCompanion is not null) return unboundCompanion;
        if (AnnotationProblem is not null) return null;
        if (!hasCompanion) return null;
        var ids = EnsureObjectIds();
        return JsonSerializer.Serialize(new Companion(objectGroups.Length + guides.Length == 0 ? 1 : 2, FramesFingerprint(), ids.Steps, ids.Markers, stages, bookmarks, objectGroups, guides),
            new JsonSerializerOptions { WriteIndented = true });
    }

    public void AttachCompanion(string source)
    {
        CheckJsonSize(Encoding.UTF8.GetByteCount(source), "蓝图资料");
        try
        {
            var data = JsonSerializer.Deserialize<Companion>(source) ?? throw new InvalidDataException("蓝图资料为空。");
            if (data.Version is not (1 or 2)) throw new InvalidDataException("蓝图资料版本不受支持。");
            if (data.Fingerprint != FramesFingerprint()) throw new InvalidDataException("蓝图资料与当前施工内容不匹配。");
            var ids = EnsureObjectIds();
            if (data.Steps is null || data.Markers is null || data.Stages is null || data.Bookmarks is null ||
                data.Steps.Length != ids.Steps.Length || data.Markers.Length != ids.Markers.Length ||
                data.Steps.Concat(data.Markers).Any(id => id == Guid.Empty) ||
                data.Steps.Concat(data.Markers).Distinct().Count() != data.Steps.Length + data.Markers.Length)
                throw new InvalidDataException("蓝图资料的对象身份无效。");
            ValidateStages(data.Stages, data.Steps.Length);
            if (data.Bookmarks.Any(item => item is null || item.Id == Guid.Empty || string.IsNullOrWhiteSpace(item.Name) || item.Name.Length > 120 || !data.Steps.Contains(item.StepId)) ||
                data.Bookmarks.Select(item => item.Id).Distinct().Count() != data.Bookmarks.Length)
                throw new InvalidDataException("蓝图书签无效。");
            ValidateCreationData(data.Groups ?? [], data.Guides ?? [], data.Steps, data.Markers);
            objectIds = new(data.Steps, data.Markers);
            objectGroups = data.Groups ?? []; guides = data.Guides ?? [];
            stages = data.Stages.OrderBy(stage => stage.First).ToArray(); bookmarks = data.Bookmarks;
            editingSession.Remember(IdentityHash(Root), objectIds);
            unboundCompanion = null; AnnotationProblem = null;
            preservedCompanion = null;
        }
        catch (Exception error) when (error is JsonException or InvalidDataException or ArgumentException)
        {
            unboundCompanion = source; AnnotationProblem = error.Message + " 原资料已保留，可备份后重建。";
            preservedCompanion = Encoding.UTF8.GetBytes(source);
            stages = []; bookmarks = []; objectGroups = []; guides = [];
        }
        hasCompanion = true;
        if (FilePath is { } path) CompanionSaved(path);
        InitializeEditorHistory();
    }
    internal void AttachCompanionBytes(byte[] source)
    {
        CheckJsonSize(source.LongLength, "蓝图资料");
        try
        {
            using var reader = new StreamReader(new MemoryStream(source), new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
            AttachCompanion(reader.ReadToEnd());
        }
        catch (DecoderFallbackException)
        {
            hasCompanion = true;
            AnnotationProblem = "蓝图资料无法解码，原始资料已保留。";
        }
        if (AnnotationProblem is not null) preservedCompanion = source.ToArray();
        InitializeEditorHistory();
    }
    protected override void CheckCompanionSave(string path)
    {
        if (!string.Equals(FilePath, path, StringComparison.OrdinalIgnoreCase)) return;
        string companion = CompanionPath(path);
        string? actual = File.Exists(companion) ? WorkspaceStorageService.HashFile(companion) : null;
        if (actual != companionDiskHash) throw new IOException("蓝图资料已在外部更改，请另存为副本或重新打开。");
    }
    protected override void CompanionSaved(string path) => companionDiskHash = File.Exists(CompanionPath(path)) ? WorkspaceStorageService.HashFile(CompanionPath(path)) : null;
    protected override void CopyStorageContext(GameDocument copy) { if (copy is CastleDocument castle) castle.companionDiskHash = companionDiskHash; }
    protected override string? CaptureSessionStorage() => companionDiskHash;
    protected override void RestoreSessionStorage(string? value)
    {
        if(value is not null && !WorkspaceStorageService.IsHash(value)) throw new InvalidDataException("蓝图资料保存基准无效。");
        companionDiskHash=value;
    }
    protected override void ValidateSessionEditor(string? value)
    {
        if(value is null) throw new InvalidDataException("蓝图编辑状态缺失。");
        var data=JsonSerializer.Deserialize<EditorSnapshot>(value) ?? throw new InvalidDataException("蓝图编辑状态无效。");
        if(data.Steps is null || data.Markers is null || data.Stages is null || data.Bookmarks is null ||
            data.Steps.Length!=Steps.Count || data.Markers.Length!=Markers.Count || data.Steps.Concat(data.Markers).Any(id=>id==Guid.Empty) ||
            data.Steps.Concat(data.Markers).Distinct().Count()!=data.Steps.Length+data.Markers.Length) throw new InvalidDataException("蓝图恢复对象身份无效。");
        ValidateStages(data.Stages,data.Steps.Length); ValidateCreationData(data.Groups ?? [],data.Guides ?? [],data.Steps,data.Markers);
        if(data.Bookmarks.Any(item=>item is null || !data.Steps.Contains(item.StepId))) throw new InvalidDataException("蓝图恢复书签无效。");
        if((data.Backups ?? []).Any(pair=>!WorkspaceStorageService.IsHash(pair.Key) || pair.Value is null ||
            Convert.ToHexString(SHA256.HashData(pair.Value))!=pair.Key)) throw new InvalidDataException("蓝图恢复原始资料无效。");
    }

    public void ResetAnnotations() => Edit(_ => { }, () =>
    {
        if (AnnotationProblem is not null)
        {
            byte[] original = preservedCompanion ?? (FilePath is { } path ? File.ReadAllBytes(CompanionPath(path)) : Encoding.UTF8.GetBytes(unboundCompanion ?? ""));
            CheckJsonSize(original.Length, "原蓝图资料");
            annotationBackups = new(annotationBackups) { [Convert.ToHexString(SHA256.HashData(original))] = original };
        }
        preservedCompanion = null;
        stages = []; bookmarks = []; objectGroups = []; guides = []; unboundCompanion = null; AnnotationProblem = null; hasCompanion = true;
    });

    public Guid AddStage(string name, int first, int last)
    {
        name = AnnotationName(name);
        RequireBoundAnnotations();
        if (stages.Any(stage => first <= stage.Last && last >= stage.First)) throw new InvalidDataException("阶段不能重叠，请先调整已有区间。");
        var stage = new CastleStage(Guid.NewGuid(), name, first, last);
        ValidateStages(stages.Append(stage).ToArray(), Steps.Count);
        Edit(_ => { }, () => { stages = stages.Append(stage).OrderBy(item => item.First).ToArray(); hasCompanion = true; });
        return stage.Id;
    }
    public void RenameStage(Guid id, string name)
    {
        name = AnnotationName(name); RequireBoundAnnotations();
        Edit(_ => { }, () => stages = stages.Select(stage => stage.Id == id ? stage with { Name = name } : stage).ToArray());
    }
    public void RemoveStage(Guid id) => Edit(_ => { }, () => stages = stages.Where(stage => stage.Id != id).ToArray());
    public Guid AddBookmark(string name, int index)
    {
        name = AnnotationName(name); RequireBoundAnnotations();
        if (index < 0 || index >= Steps.Count) throw new InvalidDataException("请选择书签目标步骤。");
        var bookmark = new CastleBookmark(Guid.NewGuid(), name, StepIdentity(index));
        Edit(_ => { }, () => { bookmarks = bookmarks.Append(bookmark).ToArray(); hasCompanion = true; });
        return bookmark.Id;
    }
    public void RenameBookmark(Guid id, string name)
    {
        name = AnnotationName(name); RequireBoundAnnotations();
        Edit(_ => { }, () => bookmarks = bookmarks.Select(item => item.Id == id ? item with { Name = name } : item).ToArray());
    }
    public void RemoveBookmark(Guid id) => Edit(_ => { }, () => bookmarks = bookmarks.Where(item => item.Id != id).ToArray());
    private void RequireBoundAnnotations() { if (AnnotationProblem is not null) throw new InvalidDataException(AnnotationProblem); }
    private static string AnnotationName(string name) => !string.IsNullOrWhiteSpace(name) && name.Trim().Length <= 120
        ? name.Trim() : throw new InvalidDataException("请输入 1 到 120 字的名称。");
    private static void ValidateStages(CastleStage[] values, int count)
    {
        int previous = -1;
        foreach (var item in values.OrderBy(item => item?.First))
        {
            if (item is null || item.Id == Guid.Empty || string.IsNullOrWhiteSpace(item.Name) || item.Name.Length > 120 || item.First <= previous || item.First < 0 || item.Last < item.First || item.Last >= count)
                throw new InvalidDataException("施工阶段区间无效或重叠。");
            previous = item.Last;
        }
        if (values.Select(item => item.Id).Distinct().Count() != values.Length) throw new InvalidDataException("施工阶段身份重复。");
    }

    protected override string CaptureEditorState()
    {
        var ids = EnsureObjectIds();
        return JsonSerializer.Serialize(new EditorSnapshot(ids.Steps, ids.Markers, stages, bookmarks, hasCompanion, unboundCompanion, AnnotationProblem, preservedCompanion, annotationBackups, objectGroups, guides));
    }
    protected override void RestoreEditorState(string? state)
    {
        if (state is null) { objectGroups = []; guides = []; RestoreEditingState(); return; }
        var data = JsonSerializer.Deserialize<EditorSnapshot>(state)!;
        objectIds = new(data.Steps, data.Markers); stages = data.Stages; bookmarks = data.Bookmarks;
        objectGroups = data.Groups ?? []; guides = data.Guides ?? [];
        hasCompanion = data.HasCompanion; unboundCompanion = data.Unbound; AnnotationProblem = data.Problem;
        preservedCompanion = data.Preserved; annotationBackups = data.Backups ?? [];
        editingSession.Remember(IdentityHash(Root), objectIds); pendingIdentity = null;
    }
    internal override IReadOnlyDictionary<string, byte[]> StorageFiles(string path)
    {
        var files = new Dictionary<string, byte[]> { [path] = EncodeForStorage() };
        if (AnnotationProblem is not null && preservedCompanion is null)
        {
            if (!string.Equals(path, FilePath, StringComparison.OrdinalIgnoreCase)) throw new IOException("蓝图资料无法读取，请保留原资料文件后再另存。");
        }
        else if (preservedCompanion is not null) files[CompanionPath(path)] = preservedCompanion;
        else if (ExportCompanion() is { } companion) files[CompanionPath(path)] = Encoding.UTF8.GetBytes(companion);
        foreach (var (hash, bytes) in annotationBackups) files[CompanionPath(path) + ".unbound-" + hash[..12] + ".bak"] = bytes;
        return files;
    }
    private void InheritStage(JsonNode node, int source)
    {
        if (pendingIdentity is not null) pendingIdentity.StageSources[node] = stages.FirstOrDefault(stage => source >= stage.First && source <= stage.Last)?.Id;
        InheritGroups(node, source);
    }
    private void PreserveIdentity(JsonNode node, int source)
    {
        if (pendingIdentity is not null) pendingIdentity.Nodes[node] = pendingIdentity.Before.Steps[source];
    }
    private void UpdateStageRanges(Guid[] before, Guid[] after, Dictionary<JsonNode, Guid?> sources)
    {
        bookmarks = bookmarks.Where(bookmark => after.Contains(bookmark.StepId)).ToArray();
        if (stages.Length == 0 || before.Length == after.Length && before.ToHashSet().SetEquals(after)) return;
        var byId = before.Select((id, index) => (id, stage: stages.FirstOrDefault(stage => index >= stage.First && index <= stage.Last)?.Id)).ToDictionary(item => item.id, item => item.stage);
        var memberships = new Guid?[after.Length];
        var frames = RequireArray(Root, "frames");
        for (int index = 0; index < after.Length; index++)
            memberships[index] = byId.TryGetValue(after[index], out var stage) ? stage : frames[index] is { } node && sources.TryGetValue(node, out var inherited) ? inherited : index > 0 ? memberships[index - 1] : byId.GetValueOrDefault(after.Skip(index + 1).FirstOrDefault(byId.ContainsKey));
        stages = stages.Select(stage => (stage, indexes: Enumerable.Range(0, after.Length).Where(index => memberships[index] == stage.Id).ToArray()))
            .Where(item => item.indexes.Length > 0).Select(item => item.stage with { First = item.indexes[0], Last = item.indexes[^1] }).OrderBy(stage => stage.First).ToArray();
    }
}
