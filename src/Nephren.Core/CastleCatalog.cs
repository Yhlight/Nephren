namespace Nephren.Core;

public enum CastleToolKind { Select, Building, Tiles, Stairs, Marker, Delete, FloodDelete, DeleteMarker }

public sealed record CastleTool(int Id, string Name, string Group, CastleToolKind Kind, int Size = 1);

public enum CastleReservedKind { Clearance, Stockpile, Campfire, Rally }

public readonly record struct CastleReservedArea(int Column, int Row, int Width, int Height, CastleReservedKind Kind);

public readonly record struct CastleCell(int X, int Y)
{
    public const int GridSize = 100;
    public const int First = 1;
    public const int Last = GridSize - 2;
    public bool IsInterior => X is >= First and <= Last && Y is >= First and <= Last;
    public int Offset => Y * GridSize + X;
    public static CastleCell FromOffset(int offset) => new(offset % GridSize, offset / GridSize);
}

public static class CastleCatalog
{
    private const string DefenseMarkers = "防御器械与标记";

    public static IReadOnlyList<CastleTool> Tools { get; } =
    [
        new(0, "选择", "编辑", CastleToolKind.Select),
        new(1000, "点删", "编辑", CastleToolKind.Delete),
        new(1001, "连通区域删除", "编辑", CastleToolKind.FloodDelete),
        new(1007, "删除标记", "编辑", CastleToolKind.DeleteMarker),
        new(25, "高墙", "墙体与地面", CastleToolKind.Tiles),
        new(46, "矮墙", "墙体与地面", CastleToolKind.Tiles),
        new(26, "高垛口", "墙体与地面", CastleToolKind.Tiles),
        new(35, "低垛口", "墙体与地面", CastleToolKind.Tiles),
        new(36, "楼梯", "墙体与地面", CastleToolKind.Stairs),
        new(106, "护城河 1 格", "墙体与地面", CastleToolKind.Tiles),
        new(107, "护城河 2 格", "墙体与地面", CastleToolKind.Tiles, 2),
        new(108, "护城河 3 格", "墙体与地面", CastleToolKind.Tiles, 3),
        new(109, "护城河 4 格", "墙体与地面", CastleToolKind.Tiles, 4),
        new(99, "沥青", "墙体与地面", CastleToolKind.Tiles),
        .. Buildings("城堡", (61, "主堡", 7), (110, "瞭望塔", 3), (111, "外围塔台", 4), (112, "防御塔台", 5),
            (113, "方塔", 6), (114, "圆塔", 6), (180, "炼油锅", 4), (312, "战犬笼", 3), (98, "杀人坑", 1)),
        .. Buildings("城门与吊桥", (144, "小南北门", 5), (145, "小东西门", 5), (146, "大南北门", 7),
            (147, "大东西门", 7), (105, "吊桥", 5)),
        .. Buildings("军事建筑", (82, "长矛工坊", 4), (50, "制弓匠", 4), (83, "铁匠铺", 4), (85, "皮革匠", 4),
            (84, "制甲匠", 4), (81, "军械库", 4), (88, "工程师行会", 5), (89, "地道兵行会", 5), (65, "马厩", 6),
            (87, "兵营", 5), (86, "佣兵营", 5), (79, "贝都因营地", 5)),
        .. Buildings("工业", (52, "仓库", 5), (51, "伐木工", 3), (77, "市场", 5)),
        .. Buildings("食物", (80, "粮仓", 4), (78, "猎人", 3), (74, "风车", 3), (75, "面包房", 4), (76, "酿酒厂", 4), (92, "酒馆", 5)),
        .. Buildings("城镇", (54, "民居", 4), (95, "礼拜堂", 6), (96, "教堂", 9), (97, "大教堂", 13),
            (93, "药剂师", 6), (330, "水井", 3), (342, "水缸", 4)),
        .. Buildings("有益装饰", (175, "五朔节柱子", 3), (324, "跳舞熊", 5), (160, "灌木花园", 2),
            (169, "大花园", 4), (166, "小镇花园", 3), (313, "雕像", 2), (318, "神龛", 2),
            (122, "旗帜2", 1), (123, "旗帜3", 1), (121, "旗帜4", 1), (120, "旗帜1", 1)),
        .. Buildings("有害设施", (176, "绞刑架", 2), (301, "粪坑", 5), (177, "头枷", 3), (305, "火刑柱", 3),
            (307, "地牢", 5), (308, "车刑台", 3), (306, "吊笼", 2), (310, "砍头台", 3), (311, "浸水椅", 5)),
        .. Markers("十字军驻军", 6, "弓箭手", "弩手", "长矛兵", "长枪兵", "链锤兵", "剑士", "骑士"),
        .. Markers("阿拉伯驻军", 13, "奴隶", "投石手", "刺客", "弓箭手", "骑射手", "剑士", "掷火兵"),
        .. Markers("贝都因驻军", 9022, "骆驼枪骑兵", "医师", "宦官", "伏击兵", "散兵", "重装骆驼兵", "工兵", "爆破兵"),
        .. Markers(DefenseMarkers, 1, "倒油兵", "射石炮", "弩炮"),
        new(5, "火弩车", DefenseMarkers, CastleToolKind.Marker),
        new(20, "火盆", DefenseMarkers, CastleToolKind.Marker)
    ];

    private static readonly Dictionary<int, CastleTool> Items = Tools.Concat(
        Buildings("其他建筑", (55, "牛桩", 2), (56, "采石场", 6), (90, "铁矿", 4), (91, "沥青坑", 4),
            (70, "小麦农场", 9), (71, "啤酒花农场", 9), (72, "苹果园", 10), (73, "奶牛场", 10), (325, "小池塘", 5), (327, "大池塘", 6)))
        .Concat([
            new CastleTool(4, "巨型投石机", DefenseMarkers, CastleToolKind.Marker),
            new CastleTool(21, "旗帜", DefenseMarkers, CastleToolKind.Marker)
        ])
        .ToDictionary(tool => tool.Id);

    private static readonly IReadOnlyList<CastleReservedArea> KeepAreas =
    [
        new(7, 2, 5, 5, CastleReservedKind.Stockpile), new(2, 7, 3, 1, CastleReservedKind.Clearance),
        new(0, 8, 7, 7, CastleReservedKind.Campfire)
    ];
    private static readonly IReadOnlyList<CastleReservedArea> OilAreas = [new(0, 4, 4, 4, CastleReservedKind.Clearance)];
    private static readonly IReadOnlyList<CastleReservedArea> GuildAreas = [new(0, 5, 5, 5, CastleReservedKind.Rally)];
    private static readonly IReadOnlyList<CastleReservedArea> BarracksAreas =
        [new(5, 0, 5, 5, CastleReservedKind.Clearance), new(0, 5, 10, 5, CastleReservedKind.Rally)];

    public static string Name(int id, bool mosques = false) => id switch
    {
        95 when mosques => "小清真寺",
        96 when mosques => "清真寺",
        97 when mosques => "大清真寺",
        >= 181 and <= 186 => $"楼梯级别 {id - 180}",
        _ => Items.GetValueOrDefault(id)?.Name ?? $"类型 {id}"
    };
    public static CastleTool? Find(int id) => Items.GetValueOrDefault(id);
    public static bool IsWall(int id) => id is 25 or 26 or 35 or 46;
    public static bool IsTileGroup(int id) => id is 25 or 26 or 35 or 46 or 99 or 106;
    public static int BrushType(int id) => id is >= 106 and <= 109 ? 106 : id;
    public static bool IsSingleBuilding(int id) => id is 61 or 77 or 79 or 86 or 87;
    public static int MarkerLimit(int id) => id switch { 1 => 9, >= 2 and <= 5 => 5, _ => 10 };

    public static IReadOnlyList<CastleReservedArea> ReservedAreas(int type) => type switch
    {
        61 => KeepAreas,
        180 => OilAreas,
        88 or 89 => GuildAreas,
        79 or 86 or 87 => BarracksAreas,
        _ => []
    };

    public static IEnumerable<(CastleCell Cell, bool Reserved)> Footprint(int type, CastleCell anchor)
    {
        int size = Items.GetValueOrDefault(type)?.Size ?? 1;
        if (IsTileGroup(type) || type is >= 107 and <= 109)
            size = 1;
        for (int row = 0; row < size; row++)
            for (int column = 0; column < size; column++)
                yield return (new CastleCell(anchor.X + column, anchor.Y - row), false);

        foreach (var area in ReservedAreas(type))
            for (int row = area.Row; row < area.Row + area.Height; row++)
                for (int column = area.Column; column < area.Column + area.Width; column++)
                    yield return (new CastleCell(anchor.X + column, anchor.Y - row), true);
    }

    private static IEnumerable<CastleTool> Buildings(string group, params (int Id, string Name, int Size)[] items) =>
        items.Select(item => new CastleTool(item.Id, item.Name, group, CastleToolKind.Building, item.Size));

    private static IEnumerable<CastleTool> Markers(string group, int first, params string[] names) =>
        names.Select((name, index) => new CastleTool(first + index, name, group, CastleToolKind.Marker));
}
