namespace Nephren.Core;

public sealed record IndustryPreview(string Name, string Summary, string Detail, string Path, string? HopsDetail = null);

public sealed record IndustryReport(IReadOnlyList<IndustryPreview> Previews, IReadOnlyList<DocumentIssue> Issues);

public static class IndustryAnalysis
{
    public const string GameVersion = "V2.8.2";
    private const int Wheat = 30;
    private const int Hops = 31;
    private const int Mill = 74;
    private const int Bakery = 75;
    private const int Brewery = 76;
    private const int Inn = 92;
    private const int PitchTiles = 99;
    private const string PitchThreshold = "extract_pitch_ratio";

    public static IndustryReport Analyze(LordDocument lord, CastleDocument? castle = null)
    {
        var issues = new List<DocumentIssue>();
        var farms = LordSchema.Options["farms"];
        int slotCount = LordSchema.Fields.Single(field => field.Id == "farm_types").Length;
        int?[] slots = Enumerable.Range(0, slotCount).Select(index => lord.Value("farm_types", index)).ToArray();
        int firstEmpty = Array.IndexOf(slots, 0);
        int?[] cycle = firstEmpty < 0 ? slots : slots[..firstEmpty];
        var previews = new[]
        {
            Extraction(lord, "伐木场", "extract_wood_ratio", "max_woodcutters", wood: true),
            Extraction(lord, "采石场", "extract_stone_ratio", "max_quarries", firstLimit: 16),
            Extraction(lord, "铁矿", "extract_iron_ratio", "max_mines"),
            Extraction(lord, "沥青坑", PitchThreshold, "max_pitch_dugouts"),
            FarmPreview(lord, cycle, farms)
        };

        if (firstEmpty >= 0)
        {
            string[] unused = Enumerable.Range(firstEmpty + 1, slots.Length - firstEmpty - 1)
                .Where(index => slots[index] is not (null or 0))
                .Select(index => $"第 {index + 1} 槽").ToArray();
            if (unused.Length > 0)
                issues.Add(new DocumentIssue(DocumentSeverity.Warning, $"lord.farm_types[{firstEmpty}]",
                    $"农场在第 {firstEmpty + 1} 槽遇到「无」{(firstEmpty == 0 ? "，首槽为空会停止自动安排" : "后会回到首槽")}。后方的{string.Join("、", unused)}排不到。"));
        }

        if (castle is not null)
        {
            int?[] knownCycle = cycle.TakeWhile(value => farms.Any(option => option.Value == value)).ToArray();
            CheckSupply(lord, castle, knownCycle, knownCycle.Length == cycle.Length, issues);
        }
        return new IndustryReport(previews, issues);
    }

    private static IndustryPreview Extraction(LordDocument lord, string name, string thresholdField, string limitField, int? firstLimit = null, bool wood = false)
    {
        string path = $"lord.{thresholdField}";
        int? threshold = lord.Value(thresholdField);
        if (threshold is null)
            return new IndustryPreview(name, "人口阈值无效", "填写有效的人口阈值后可预览建设条件。", path);
        if (threshold <= 0)
            return new IndustryPreview(name, "已停建", $"当前人口阈值为 {threshold}。设为正值后，AI 才会考虑自动建设。", path);

        int first = Math.Min(threshold.Value, firstLimit ?? threshold.Value);
        int? limit = lord.Value(limitField);
        string details = $"扩建须满足：人口 ÷ 已有数量 ≥ {threshold}，且已有数量小于上限。" +
            (limit is int count ? $"上限 {count} 仅限制扩建，首座不受数量上限限制。" : "数量上限无效。") +
            (wood ? "伐木场还受地图木材资源条件限制。" : "");
        return new IndustryPreview(name, $"已启用 · 人口达到 {first} 时可尝试首座", details, path);
    }

    private static IndustryPreview FarmPreview(LordDocument lord, int?[] cycle, IReadOnlyList<IntOption> farms)
    {
        const string path = "lord.farm_types[0]";
        if (cycle.Length == 0)
            return new IndustryPreview("农场", "已停建 · 首槽为空", "把所需农场类型从首槽开始连续填写，即可依序循环。", path);

        string[] names = cycle.Select(value => farms.FirstOrDefault(option => option.Value == value)?.Label ??
            (value is int id ? $"未知类型 {id}" : "无效槽位")).ToArray();
        bool known = cycle.All(value => farms.Any(option => option.Value == value));
        int? limit = lord.Value("max_farms");
        int? threshold = lord.Value("people_to_farm_ratio");
        string expansion = limit is <= 1
            ? $"农场上限 {limit}。三类有计数后停止扩建。"
            : (limit is int count ? $"扩建时三类合计须小于 {count}。" : "农场上限无效。") + (threshold switch
            {
                null => "人口阈值无效。",
                <= 0 => "人口阈值不限制扩建。",
                _ => $"当前人口 ÷ 三类合计的整数结果须达到 {threshold}。"
            });
        string details = $"小麦、苹果和奶牛农场合计为零时，AI 可直接尝试安排当前类型。{expansion}";
        string hops = limit is int maximum ? $"当前轮换门槛为 {Math.Max(3, (maximum + 3L) / 4)} 座。" : "填写有效的农场上限后可计算轮换门槛。";
        hops = $"啤酒花单独计数。轮换门槛取 3 和农场上限除以 4 向上取整中的较大值。{hops}达到门槛后会尝试选择其他类型，单种啤酒花时仍可能继续选择啤酒花。";
        return new IndustryPreview("农场", (known ? "循环 · " : "含无效类型 · ") + string.Join(" → ", names), details, path, hops);
    }

    private static void CheckSupply(LordDocument lord, CastleDocument castle, int?[] cycle, bool cycleIsKnown, List<DocumentIssue> issues)
    {
        var steps = castle.Steps.Select((step, index) => (Step: step, Index: index))
            .Where(item => item.Step.Offsets.Count != 0).ToLookup(item => item.Step.Type, item => item.Index);
        bool mill = steps.Contains(Mill), bakery = steps.Contains(Bakery);
        bool brewery = steps.Contains(Brewery), inn = steps.Contains(Inn);
        bool servesAle = lord.Value("use_of_ale") is 1 or 2;
        int saleSlotCount = LordSchema.Fields.Single(field => field.Id == "sell_all").Length;

        if (cycle.Contains(Wheat) || mill || bakery)
        {
            Missing(Mill, "若要用小麦自产面包，蓝图还需要风车来磨面粉。");
            Missing(Bakery, "若要自产面包，蓝图还需要面包房来加工面粉。");
        }
        if (cycle.Contains(Hops) || brewery || inn || servesAle)
        {
            Missing(Brewery, "若要用啤酒花自产麦酒，蓝图还需要酿酒厂。");
            Missing(Inn, "若要在城内供应麦酒，蓝图还需要酒馆。");
        }
        if (mill)
        {
            if (cycleIsKnown && !cycle.Contains(Wheat))
                Warn("lord.farm_types[0]", "蓝图有风车，农场轮换未安排小麦。若依赖开局库存或外购，请确认原料供给。");
            Sale(9, "风车需要的小麦已列为始终出售，建议检查小麦供给。");
        }
        if (bakery)
        {
            Sale(16, "面包房需要的面粉已列为始终出售，建议检查面粉供给。");
            Sale(10, "面包房生产的面包已列为始终出售。若要留作口粮，请核对出售设置。");
        }
        if (brewery)
        {
            if (cycleIsKnown && !cycle.Contains(Hops))
                Warn("lord.farm_types[0]", "蓝图有酿酒厂，农场轮换未安排啤酒花。若依赖开局库存或外购，请确认原料供给。");
            Sale(3, "酿酒厂需要的啤酒花已列为始终出售，建议检查啤酒花供给。");
        }
        if (inn)
            Sale(14, "酒馆需要的麦酒已列为始终出售，建议检查麦酒供给。");
        if (steps.Contains(83) || steps.Contains(84))
            Sale(6, "铁匠铺或制甲匠需要的铁已列为始终出售，建议确认有足够的铁用于加工。");

        int pitchStep = steps[PitchTiles].FirstOrDefault(-1);
        if (pitchStep >= 0)
        {
            string use = $"蓝图第 {pitchStep + 1} 步铺设沥青";
            if (lord.Value(PitchThreshold) is <= 0)
                Warn($"frames[{pitchStep}]", $"{use}，当前领主的自动开采已关闭。请检查库存或其他供给来源。");
            Sale(7, $"{use}，沥青已列为始终出售，建议确认防御地块的供给。");
        }

        void Missing(int type, string message)
        {
            if (!steps.Contains(type))
                Warn($"tools[{type}]", message);
        }

        void Sale(int goods, string message)
        {
            for (int index = 0; index < saleSlotCount; index++)
                if (lord.Value("sell_all", index) == goods)
                    Warn($"lord.sell_all[{index}]", message);
        }

        void Warn(string path, string message) => issues.Add(new DocumentIssue(DocumentSeverity.Warning, path, message));
    }
}
