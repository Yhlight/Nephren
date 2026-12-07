using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nephren.Core;

public sealed record LordSlider(int Minimum, int Maximum, decimal Step = 1);
public sealed record LordField(string Id, string Label, string Group, string Description, int Length, int Default, string? Options, int NativeWord,
    string Aliases, LordSlider? Slider = null, string? Unit = null, int Scale = 1, bool Optional = false);
public sealed record IntOption(int Value, string Label)
{
    public string Display => $"{Label}  ·  {Value}";
}

public static class LordSchema
{
    public static IReadOnlyList<LordField> Fields { get; } = LoadFields();
    public static IReadOnlyDictionary<string, IReadOnlyList<IntOption>> Options { get; } = new Dictionary<string, IReadOnlyList<IntOption>>
    {
        ["flags"] = List((-1, "无"), (10, "小旗"), (11, "中旗"), (12, "大旗"), (13, "巨旗"), (15, "骷髅旗")),
        ["lordIdentity"] = GameLibrary.LordsInSelectionOrder.Select(lord => new IntOption(lord.Id, lord.Name)).ToArray(),
        ["lordPower"] = Enumerable.Range(0, 11).Select(level => new IntOption(level, $"{level} 级")).ToArray(),
        ["factions"] = List((0, "十字军 · 男"), (4, "十字军 · 女"), (1, "阿拉伯 · 男"), (6, "阿拉伯 · 女"), (2, "贝都因 · 男"), (7, "贝都因 · 女")),
        ["tax"] = Names(0, "慷慨贿赂", "大额贿赂", "小额贿赂", "无", "低", "普通", "高", "吝啬", "敲诈式", "非常残酷", "更加残酷", "极其残酷", "作弊"),
        ["allowance"] = Names(0, "无", "低", "高"),
        ["farms"] = List((0, "无"), (30, "小麦农场"), (31, "啤酒花农场"), (32, "苹果园"), (33, "奶牛场")),
        ["blacksmith"] = List((21, "链锤"), (22, "剑"), (-999, "两者")),
        ["fletcher"] = List((17, "弓"), (18, "弩"), (-999, "两者")),
        ["poleturner"] = List((19, "长矛"), (20, "长枪"), (-999, "两者")),
        ["goods"] = List((0, "无"), (2, "木材"), (3, "啤酒花"), (4, "石料"), (5, "牛皮"), (6, "铁"), (7, "沥青"),
            (9, "小麦"), (10, "面包"), (11, "奶酪"), (12, "肉"), (13, "苹果"), (14, "麦酒"), (16, "面粉"), (17, "弓"),
            (18, "弩"), (19, "长矛"), (20, "长枪"), (21, "链锤"), (22, "剑"), (23, "皮甲"), (24, "金属甲")),
        ["recruit"] = List((0, "每天两次"), (1, "每天一次"), (4, "每周一次"), (8, "每两周一次")),
        ["patrol"] = Names(0, "固定", "机动"),
        ["troops"] = TroopOptions(),
        ["reactive"] = TroopOptions().Where(option => option.Value is 5 or (>= 22 and <= 28) or 30 or 37 or (>= 70 and <= 76) or (>= 78 and <= 85)).ToArray(),
        ["diggers"] = TroopOptions().Where(option => option.Value is 0 or 22 or 24 or 25 or 26 or 30 or 71 or 80 or 81 or 82 or 84 or 85).ToArray(),
        ["harassMachines"] = List((0, "无"), (190, "投石机"), (191, "巨型投石机"), (192, "攻城塔"), (193, "攻城槌"), (194, "移动盾牌"), (358, "火弩车")),
        ["siegeMachines"] = List((0, "无"), (39, "投石机"), (40, "巨型投石机"), (58, "攻城塔"), (59, "攻城槌"), (60, "移动盾牌"), (77, "火弩车")),
        ["target"] = Names(0, "最富玩家", "最弱玩家", "最近玩家", "任意玩家", "人类玩家")
    };

    public static string TroopName(int id) => Options["troops"].FirstOrDefault(option => option.Value == id)?.Label ?? $"单位 {id}";
    public static string? LegacyOptionLabel(LordField field, int value) => field.Id == "siege_machines" && value is 41 or 61
        ? (value == 41 ? "射石炮" : "弩炮") + $" · 塔防旧值 {value}（不适用于主攻城军）" : null;

    public static string SlotLabel(LordField field, int index)
    {
        if (field.Length == 3)
            return index switch { 0 => "普通", 1 => "弱", _ => "强" };
        if (field.Length != 28)
            return $"槽 {index + 1}";

        int? id = index switch
        {
            <= 6 => 22 + index,
            8 => 30,
            9 => 37,
            >= 10 and <= 17 => 60 + index,
            >= 20 and <= 27 => 58 + index,
            _ => null
        };
        return id is int troop ? TroopName(troop) : $"保留槽 [{index}]";
    }

    private static LordField[] LoadFields()
    {
        using Stream data = typeof(LordSchema).Assembly.GetManifestResourceStream("Nephren.Core.Data.lord-fields.json")!;
        return JsonSerializer.Deserialize<LordField[]>(data, JsonSerializerOptions.Web)!;
    }

    private static IntOption[] Names(int start, params string[] labels) => labels.Select((label, index) => new IntOption(start + index, label)).ToArray();
    private static IntOption[] List(params (int Value, string Label)[] entries) => entries.Select(item => new IntOption(item.Value, item.Label)).ToArray();

    private static IntOption[] TroopOptions() =>
    [
        .. List((0, "无"), (5, "地道兵")),
        .. Names(22, "十字军弓箭手", "弩手", "长矛兵", "长枪兵", "链锤兵", "十字军剑士", "骑士", "云梯兵", "工程师"),
        .. List((37, "僧侣"), (39, "投石机"), (40, "巨型投石机"), (41, "射石炮"), (58, "攻城塔"), (59, "攻城槌"), (60, "移动盾牌"), (61, "弩炮")),
        .. Names(70, "阿拉伯弓箭手", "奴隶", "投石手", "刺客", "骑射手", "阿拉伯剑士", "掷火兵", "火弩车",
            "骆驼枪骑兵", "医师", "宦官", "伏击兵", "散兵", "重装骆驼兵", "工兵", "爆破兵")
    ];
}

public sealed class LordDocument : GameDocument
{
    private LordDocument(string source, string? path) : base(source, path)
    {
        if (Root["lord"] is not JsonObject)
            throw new InvalidDataException("领主文件需要一个 lord 对象。");
    }

    private JsonObject Lord => (JsonObject)Root["lord"]!;

    public static LordDocument Parse(string json) => new(json, null);
    public static LordDocument Load(string path) => new(ReadFile(path), Path.GetFullPath(path));
    public int? Value(string id) => Integer(Lord[id]);
    public int? Value(string id, int index) => Lord[id] is JsonArray array && index < array.Count ? Integer(array[index]) : null;
    public IEnumerable<int> Values(string id) => Lord[id] is JsonArray array ? array.Select(Integer).OfType<int>() : [];

    public void Set(LordField field, int value, int? index = null) => SetValues(field, [(index, value)]);

    public void SetValues(LordField field, IReadOnlyList<(int? Index, int Value)> updates) =>
        SetValues(new Dictionary<LordField, IReadOnlyList<(int? Index, int Value)>> { [field] = updates });

    public void SetValues(IReadOnlyDictionary<LordField, IReadOnlyList<(int? Index, int Value)>> fields) => Edit(root =>
        ApplyValues(root, fields.SelectMany(pair => pair.Value.Select(update => (pair.Key, update.Index, (int?)update.Value)))));

    public void SetEdits(IEnumerable<(LordField Field, int? Index, int? Value)> edits) => Edit(root => ApplyValues(root, edits));

    private static void ApplyValues(JsonObject root, IEnumerable<(LordField Field, int? Index, int? Value)> edits)
    {
        var lord = (JsonObject)root["lord"]!;
        foreach (var (field, index, value) in edits)
        {
            if (value is not int number)
            {
                if (index is not null || !field.Optional)
                    throw new InvalidDataException($"{field.Label}需要有效的值。");
                lord.Remove(field.Id);
                continue;
            }
            if (index is not int slot)
            {
                lord[field.Id] = number;
                continue;
            }
            var array = lord[field.Id] as JsonArray ?? new JsonArray();
            if (array.Parent is null)
                lord[field.Id] = array;
            while (array.Count < field.Length)
                array.Add(field.Default);
            array[slot] = number;
        }
    }

    public void SetFlag(int mask, bool enabled)
    {
        var field = LordSchema.Fields.Single(item => item.Id == "use_improved_sieging");
        int bits = Value(field.Id) ?? 0;
        Set(field, enabled ? bits | mask : bits & ~mask);
    }

    public bool FieldEquals(LordDocument other, string id) =>
        Lord.ContainsKey(id) == other.Lord.ContainsKey(id) && JsonNode.DeepEquals(Lord[id], other.Lord[id]);

    public void RestoreField(LordDocument other, string id) => Edit(root =>
    {
        var lord = (JsonObject)root["lord"]!;
        if (other.Lord.TryGetPropertyValue(id, out JsonNode? value))
            lord[id] = value?.DeepClone();
        else
            lord.Remove(id);
    });

    public override IReadOnlyList<DocumentIssue> Validate()
    {
        var issues = new List<DocumentIssue>();
        foreach (LordField field in LordSchema.Fields)
        {
            string path = $"lord.{field.Id}";
            if (field.Length > 0)
            {
                if (Lord[field.Id] is not JsonArray values || values.Count < field.Length)
                {
                    issues.Add(new(DocumentSeverity.Error, path, $"{field.Label}需要至少 {field.Length} 个整数槽。"));
                    continue;
                }
                for (int index = 0; index < field.Length; index++)
                    if (Integer(values[index]) is null)
                        issues.Add(new(DocumentSeverity.Error, $"{path}[{index}]", "此槽需要 32 位整数。"));
            }
            else if (Lord.ContainsKey(field.Id) && Value(field.Id) is null)
                issues.Add(new(DocumentSeverity.Error, path, "此字段需要 32 位整数。"));
        }

        for (int slot = 0; slot < 8; slot++)
            if (Value("siege_machines", slot) is 41 or 61)
                issues.Add(new(DocumentSeverity.Warning, $"lord.siege_machines[{slot}]", "此编号为塔防器械，不适用于主攻城军；已保留原始值，请按需要选择攻城器械。"));

        if (Value("vlow_popularity") > Value("low_popularity") || Value("low_popularity") > Value("high_popularity"))
            issues.Add(new(DocumentSeverity.Warning, "lord.low_popularity", "民望阈值应按危急、低、高排列。"));
        if (Value("min_tax") > Value("max_tax"))
            issues.Add(new(DocumentSeverity.Warning, "lord.min_tax", "最低税率高于最高税率。"));

        for (int index = 0; index < 3; index++)
        {
            int? defense = Value("chance_of_defensive", index), harass = Value("chance_of_harrasment", index), siege = Value("chance_of_seiging", index);
            long? total = (long?)defense + harass + siege;
            if (defense is < 0 || harass is < 0 || siege is < 0 || total > int.MaxValue)
            {
                string stance = index switch { 0 => "普通", 1 => "弱", _ => "强" };
                issues.Add(new(DocumentSeverity.Warning, $"lord.chance_of_defensive[{index}]", $"{stance}势态的招募权重应为非负整数，合计最多 {int.MaxValue}。"));
            }
        }
        return issues;
    }
}
