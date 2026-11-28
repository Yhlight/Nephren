using System.Buffers.Binary;

namespace Nephren.Core;

public static class LegacyCastleImport
{
    private const int DirectorySize = 2036;
    private const int GridCells = 10_000;
    private static readonly Dictionary<int, int> Types = new()
    {
        [10] = 25, [11] = 46, [12] = 26, [13] = 35, [14] = 181, [15] = 182, [16] = 183, [17] = 184, [18] = 185, [19] = 186,
        [20] = 106, [21] = 106, [22] = 106, [23] = 106, [24] = 99,
        [30] = 110, [31] = 111, [32] = 112, [33] = 113, [34] = 114, [35] = 180, [36] = 312,
        [37] = 98, [38] = 61, [39] = 86, [40] = 144, [41] = 145, [42] = 146, [43] = 147, [44] = 105,
        [50] = 82, [51] = 50, [52] = 83, [53] = 85, [54] = 84, [55] = 87, [56] = 81, [57] = 88, [58] = 89,
        [59] = 65, [60] = 52, [61] = 51, [62] = 56, [63] = 55, [64] = 90, [65] = 91, [66] = 77,
        [70] = 80, [71] = 72, [72] = 73, [73] = 70, [74] = 78, [75] = 71, [76] = 74, [77] = 75, [78] = 76, [79] = 92,
        [80] = 54, [81] = 95, [82] = 96, [83] = 97, [84] = 93, [85] = 330, [86] = 342,
        [90] = 175, [91] = 324, [92] = 313, [93] = 318, [94] = 169, [95] = 166, [96] = 325, [97] = 327,
        [100] = 176, [101] = 301, [102] = 177, [103] = 305, [104] = 307, [105] = 308, [106] = 306, [107] = 310, [108] = 311
    };

    private sealed record Tile(int Offset, int Type, byte Part);

    public static CastleDocument Load(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length is < DirectorySize or > 16 * 1024 * 1024)
            throw new InvalidDataException("旧版城堡文件长度无效。");
        var data = new byte[stream.Length];
        stream.ReadExactly(data);
        CastleDocument result = Convert(data);
        result.Title = Path.GetFileNameWithoutExtension(path);
        return result;
    }

    public static CastleDocument Convert(byte[] data)
    {
        if (data.Length < DirectorySize || ReadInt(data, 0) != DirectorySize || ReadInt(data, 4) != data.Length - DirectorySize)
            throw new InvalidDataException("旧版城堡文件目录损坏。");
        int count = ReadInt(data, 8);
        int version = ReadInt(data, 12);
        if (version != 200 || count is < 1 or > 100)
            throw new InvalidDataException($"当前支持版本 200 的旧版城堡。文件版本为 {version}。");

        var sections = new Dictionary<int, byte[]>();
        for (int index = 0; index < count; index++)
        {
            int unpacked = ReadInt(data, 32 + index * 4);
            int size = ReadInt(data, 432 + index * 4);
            int id = ReadInt(data, 832 + index * 4);
            int compressed = ReadInt(data, 1232 + index * 4);
            int offset = ReadInt(data, 1632 + index * 4);
            if (id is not (2005 or 2007 or 2008 or 2011 or 2012 or 2014))
                continue;
            if (offset < 0 || size < 0 || (long)offset + size > data.Length - DirectorySize ||
                unpacked is < 0 or > GridCells * 4 || compressed is not (0 or 1) || sections.ContainsKey(id))
                throw new InvalidDataException($"旧版城堡的数据段 {id} 无效。");
            ReadOnlySpan<byte> section = data.AsSpan(DirectorySize + offset, size);
            if (compressed == 1)
            {
                if (section.Length < 12 || ReadInt(section, 0) != unpacked || ReadInt(section, 4) != size - 12)
                    throw new InvalidDataException($"旧版城堡的压缩段 {id} 长度无效。");
                sections.Add(id, ImplodeDecoder.Decode(section[12..], unpacked));
            }
            else if (size == unpacked)
                sections.Add(id, section.ToArray());
            else
                throw new InvalidDataException($"旧版城堡的数据段 {id} 长度无效。");
        }

        byte[] parts = Require(2005, GridCells);
        byte[] buildings = Require(2007, GridCells * 2);
        byte[] order = Require(2008, GridCells * 4);
        byte[] offsets = Require(2012, 24 * 10 * 4);
        int delay = ReadInt(Require(2014, 4), 0);
        if (delay <= 0)
            delay = 100;
        if (!sections.TryGetValue(2011, out byte[]? pauses) || pauses.Length is not (40 or 200))
            throw new InvalidDataException("无法读取旧版城堡的暂停列表。");
        var pauseSteps = new HashSet<int>();
        for (int index = 0; index < pauses.Length; index += 4)
        {
            int step = ReadInt(pauses, index);
            if (step > 0)
                pauseSteps.Add(step - 2);
        }

        var byStep = new SortedDictionary<int, List<Tile>>();
        for (int offset = 0; offset < GridCells; offset++)
        {
            int type = BinaryPrimitives.ReadUInt16LittleEndian(buildings.AsSpan(offset * 2));
            int step = ReadInt(order, offset * 4);
            if (step <= 0 || type <= 2)
                continue;
            if (!Types.TryGetValue(type, out int mapped))
                throw new InvalidDataException($"旧版施工步骤 {step} 使用暂未支持的建筑类型 {type}。");
            if (!byStep.TryGetValue(step, out List<Tile>? tiles))
                byStep.Add(step, tiles = []);
            tiles.Add(new Tile(offset, mapped, parts[offset]));
        }

        var frames = new List<CastleStep>();
        foreach ((int number, List<Tile> tiles) in byStep)
        {
            // Some stair steps contain a second tile from an adjacent stair. The first tile sets the step type.
            int type = tiles[0].Type;
            var candidates = tiles.Where(tile => tile.Type == type);
            int[] positions = CastleCatalog.IsTileGroup(type)
                ? candidates.Where(tile => tile.Offset > 0).Select(tile => Flip(tile.Offset)).ToArray()
                : [Flip((candidates.FirstOrDefault(tile => tile.Part == 1) ?? tiles[0]).Offset)];
            positions = positions.Where(position => CastleCell.FromOffset(position).IsInterior).ToArray();
            if (positions.Length == 0)
                throw new InvalidDataException($"旧版施工步骤 {number} 没有有效的可编辑坐标。");
            frames.Add(new CastleStep(type, positions, pauseSteps.Contains(frames.Count)));
        }

        if (frames.Count == 0 || frames[0].Type != 61)
            throw new InvalidDataException("旧版城堡需要以主堡开始。");
        var markers = new List<CastleMarker>();
        for (int type = 1; type < 24; type++)
            for (int slot = 0; slot < 10; slot++)
            {
                int offset = ReadInt(offsets, (type * 10 + slot) * 4);
                if (offset <= 0)
                    continue;
                if (offset >= GridCells)
                    throw new InvalidDataException($"旧版标记 {type}[{slot}] 的坐标越界。");
                markers.Add(new CastleMarker(type >= 22 ? type + 9000 : type, Flip(offset), slot));
            }
        return CastleDocument.Create(delay, frames, markers);

        byte[] Require(int id, int length) => sections.TryGetValue(id, out byte[]? section) && section.Length == length
            ? section : throw new InvalidDataException($"无法读取旧版城堡的数据段 {id}。");
    }

    private static int Flip(int offset) => (99 - offset / 100) * 100 + offset % 100;
    private static int ReadInt(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadInt32LittleEndian(bytes[offset..]);
}
