using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nephren.Core;

public sealed record LordPresetChange(string Field, string Label, string Before, string After);
public sealed class LordBehaviorPreset
{
    private readonly string json;
    public string Name { get; }
    public IReadOnlyList<string> Fields { get; }
    private LordBehaviorPreset(string source)
    {
        GameDocument.CheckJsonSize(Encoding.UTF8.GetByteCount(source), "行为预设");
        JsonObject data;
        try { data = JsonNode.Parse(source) as JsonObject ?? throw new InvalidDataException("行为预设需要一个对象。"); }
        catch (JsonException error) { throw new InvalidDataException("行为预设无法读取。", error); }
        if (CastleFragment.Int(data["version"]) != 1 || data["name"] is not JsonValue title || !title.TryGetValue<string>(out var name) || data["values"] is not JsonObject values || values.Count == 0)
            throw new InvalidDataException("行为预设格式无效。");
        Name = CleanName(name); Fields = Array.AsReadOnly(values.Select(pair => pair.Key).ToArray());
        foreach (var (id, value) in values)
        {
            var field = LordSchema.Fields.FirstOrDefault(field => field.Id == id) ?? throw new InvalidDataException($"预设包含未知参数 {id}。");
            if (field.Length > 0 ? value is not JsonArray array || array.Count != field.Length || array.Any(node => CastleFragment.Int(node) is null)
                : value is null ? !field.Optional : CastleFragment.Int(value) is null) throw new InvalidDataException($"预设中的“{field.Label}”值无效。");
        }
        json = data.ToJsonString();
    }
    public static LordBehaviorPreset Parse(string source) => new(source);
    public string ToJson() => json;
    internal static string CleanName(string name) => !string.IsNullOrWhiteSpace(name) && name.Trim().Length <= 80 && !name.Any(char.IsControl) ? name.Trim() : throw new InvalidDataException("预设名称需要 1–80 个字符。");
    public static LordBehaviorPreset Capture(string name, LordDocument source, IEnumerable<string> fields)
    {
        var lord = JsonNode.Parse(source.ToJson())!["lord"]!; var values = new JsonObject();
        foreach (string id in fields.Distinct())
        {
            var field = LordSchema.Fields.FirstOrDefault(field => field.Id == id) ?? throw new InvalidDataException("请选择已知行为参数。");
            if (field.Length > 0 && lord[id] is JsonArray array) values[id] = new JsonArray(array.Take(field.Length).Select(node => node?.DeepClone()).ToArray());
            else values[id] = lord[id]?.DeepClone();
        }
        if (values.Count == 0) throw new InvalidDataException("请至少选择一个参数。");
        return Parse(new JsonObject { ["version"] = 1, ["name"] = name, ["values"] = values }.ToJsonString());
    }
    public LordBehaviorPreset Select(IEnumerable<string> fields)
    {
        var data = JsonNode.Parse(json)!.AsObject(); var values = data["values"]!.AsObject(); var chosen = fields.ToHashSet();
        if (chosen.Count == 0) throw new InvalidDataException("请至少选择一个预设参数。");
        if (chosen.Any(id => !values.ContainsKey(id))) throw new InvalidDataException("预设参数已变化，请重新选择。");
        foreach (string id in values.Select(pair => pair.Key).Where(id => !chosen.Contains(id)).ToArray()) values.Remove(id);
        return Parse(data.ToJsonString());
    }
    public LordBehaviorPreset Rename(string name) { var data = JsonNode.Parse(json)!; data["name"] = CleanName(name); return Parse(data.ToJsonString()); }
    public IReadOnlyList<LordPresetChange> Preview(LordDocument target)
    {
        var values = JsonNode.Parse(json)!["values"]!.AsObject(); var current = JsonNode.Parse(target.ToJson())!["lord"]!;
        return values.Where(pair => !Equal(pair.Key, current[pair.Key], pair.Value)).Select(pair => new LordPresetChange(pair.Key, LordSchema.Fields.Single(field => field.Id == pair.Key).Label,
            Display(current[pair.Key]), Display(pair.Value))).ToArray();
        static bool Equal(string id, JsonNode? before, JsonNode? after) => before is JsonArray array && LordSchema.Fields.Single(field => field.Id == id).Length is > 0 and var length
            ? JsonNode.DeepEquals(new JsonArray(array.Take(length).Select(node => node?.DeepClone()).ToArray()), after) : JsonNode.DeepEquals(before, after);
    }
    public void Apply(LordDocument target)
    {
        var values = JsonNode.Parse(json)!["values"]!.AsObject();
        target.SetEdits(values.SelectMany(pair =>
        {
            var field = LordSchema.Fields.Single(field => field.Id == pair.Key);
            return field.Length == 0 ? new[] { (field, (int?)null, CastleFragment.Int(pair.Value)) }
                : pair.Value!.AsArray().Select((value, index) => (field, (int?)index, CastleFragment.Int(value)));
        }));
    }
    public static string Display(JsonNode? node) => node is null ? "未设置" : node.ToJsonString();
}

public sealed record LordPresetItem(Guid Id, LordBehaviorPreset Preset) { public string Name => Preset.Name; }
public sealed class LordPresetLibrary(string directory)
{
    public const string Extension = ".nephren-behavior";
    public string DirectoryPath { get; } = Path.GetFullPath(directory);
    public IReadOnlyList<string> ReadProblems { get; private set; } = [];
    private string PathFor(Guid id) => Path.Combine(DirectoryPath, id.ToString("N") + Extension);
    public IReadOnlyList<LordPresetItem> List()
    {
        var items = new List<LordPresetItem>(); var errors = new List<string>();
        if (Directory.Exists(DirectoryPath)) foreach (string path in Directory.EnumerateFiles(DirectoryPath, "*" + Extension))
        {
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var id)) continue;
            try { items.Add(new(id, Read(path))); } catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { errors.Add(Path.GetFileName(path) + "：" + error.Message); }
        }
        ReadProblems = errors; return items.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }
    private static LordBehaviorPreset Read(string path) { GameDocument.CheckJsonSize(new FileInfo(path).Length, "行为预设"); return LordBehaviorPreset.Parse(File.ReadAllText(path)); }
    public LordPresetItem Add(LordBehaviorPreset preset) { Directory.CreateDirectory(DirectoryPath); var item = new LordPresetItem(Guid.NewGuid(), preset); AtomicFile.WriteText(PathFor(item.Id), preset.ToJson()); return item; }
    public LordPresetItem Rename(LordPresetItem item, string name) { var preset = Read(PathFor(item.Id)).Rename(name); AtomicFile.WriteText(PathFor(item.Id), preset.ToJson(), overwrite: true); return new(item.Id, preset); }
    public void Delete(LordPresetItem item) => File.Delete(PathFor(item.Id));
    public LordPresetItem Import(string path) => Add(Read(path));
    public void Export(LordPresetItem item, string path, bool overwrite = false) => AtomicFile.WriteText(path, Read(PathFor(item.Id)).ToJson(), overwrite);
}
