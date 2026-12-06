using System.Text.Json.Nodes;

namespace Nephren.Core;

public sealed record CastleStep(int Type, IReadOnlyList<int> Offsets, bool Pause);
public sealed record CastleMarker(int Type, int Offset, int Number);

public sealed partial class CastleDocument : GameDocument
{
    public const int MaxPauses = 49;
    public const int LastPausableStep = short.MaxValue - 1; // One-based. The game number also includes a leading zero.
    private const string TooManyPauses = "游戏最多容纳 49 个显式施工暂停，请先取消一个已有暂停。";
    private const string PauseTooLate = "第 32767 步及之后的暂停编号超出游戏范围。";

    private CastleDocument(string source, string? path) : base(source, path) { InitializeEditorHistory(); }

    public static CastleDocument Parse(string json) => new(json, null);
    public static CastleDocument Load(string path)
    {
        DocumentFileTransaction.Recover(path);
        var result = new CastleDocument(ReadFile(path), Path.GetFullPath(path));
        string companion = CompanionPath(path);
        if (File.Exists(companion))
        {
            try
            {
                result.AttachCompanion(ReadFile(companion));
                if (result.AnnotationProblem is not null) result.preservedCompanion = File.ReadAllBytes(companion);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.DecoderFallbackException)
            {
                result.hasCompanion = true; result.AnnotationProblem = "蓝图资料无法读取，原文件已保留。";
                try { if (new FileInfo(companion).Length <= MaxJsonBytes) result.preservedCompanion = File.ReadAllBytes(companion); }
                catch (Exception readError) when (readError is IOException or UnauthorizedAccessException) { }
            }
            try { result.CompanionSaved(Path.GetFullPath(path)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            result.InitializeEditorHistory();
        }
        return result;
    }

    public static CastleDocument New() => Create(100, [new CastleStep(61, [5544], false)], []);

    public static CastleDocument Create(int delay, IEnumerable<CastleStep> steps, IEnumerable<CastleMarker> markers) =>
        Parse(new JsonObject
        {
            ["pauseDelayAmount"] = delay,
            ["frames"] = new JsonArray(steps.Select(WriteStep).ToArray()),
            ["miscItems"] = new JsonArray(markers.Select(WriteMarker).ToArray())
        }.ToJsonString());

    public int? PauseDelay => Integer(Root["pauseDelayAmount"]);

    public IReadOnlyList<CastleStep> Steps => Root["frames"] is JsonArray frames
        ? frames.Select(ReadStep).ToArray() : [];

    public IReadOnlyList<CastleMarker> Markers => Root["miscItems"] is JsonArray markers
        ? markers.Select(ReadMarker).ToArray() : [];

    public void SetPauseDelay(int delay) => Edit(root => root["pauseDelayAmount"] = delay);

    public void SetPause(int step, bool pause) => SetPauses(new HashSet<int> { step }, pause);

    public int InsertSteps(int index, IReadOnlyList<CastleStep> steps, IReadOnlySet<int>? replacedOffsets = null)
    {
        EditFrames(frames =>
        {
            if (replacedOffsets is { Count: > 0 })
            {
                for (int i = frames.Count - 1; i >= 0; i--)
                {
                    if (ReadStep(frames[i]).Type is not (25 or 26 or 35 or 46) ||
                        frames[i]?["tilePositionOfsets"] is not JsonArray offsets)
                        continue;
                    RemoveOffsets(offsets, replacedOffsets);
                    if (offsets.Count == 0)
                    {
                        if (ReadStep(frames[i]).Pause || HasExtraFields(frames[i]))
                            throw new InvalidDataException($"第 {i + 1} 步包含暂停或附加数据，不能自动整步覆盖。请先处理原步骤。");
                        frames.RemoveAt(i);
                        if (i < index)
                            index--;
                    }
                }
            }
            foreach (CastleStep step in steps)
                frames.Insert(index++, WriteStep(step));
        });
        return index - 1;
    }

    public void ReorderStep(int from, int to)
    {
        if (from == to)
            return;
        EditFrames(frames =>
        {
            var item = frames[from];
            frames.RemoveAt(from);
            frames.Insert(to, item);
        });
    }

    public void DeleteSteps(IReadOnlySet<int> steps, IReadOnlySet<int>? tileOffsets = null) => Edit(root =>
    {
        var frames = RequireArray(root, "frames");
        foreach (int index in steps.OrderDescending())
        {
            if (tileOffsets is not null && CastleCatalog.IsTileGroup(ReadStep(frames[index]).Type) && frames[index]?["tilePositionOfsets"] is JsonArray offsets)
            {
                RemoveOffsets(offsets, tileOffsets);
                if (offsets.Count > 0)
                    continue;
            }
            frames.RemoveAt(index);
        }
    });

    public void InsertMarker(int type, int offset)
    {
        var used = Markers.Where(marker => marker.Type == type).Select(marker => marker.Number).ToHashSet();
        int number = Enumerable.Range(0, CastleCatalog.MarkerLimit(type)).FirstOrDefault(index => !used.Contains(index), -1);
        if (number < 0)
            throw new InvalidDataException($"{CastleCatalog.Name(type)}已达到标记上限。");
        Edit(root => RequireArray(root, "miscItems").Add(WriteMarker(new CastleMarker(type, offset, number))));
    }

    public void DeleteMarker(int index) => Edit(root => RequireArray(root, "miscItems").RemoveAt(index));

    public void DeleteSelection(IReadOnlySet<int> steps, IReadOnlySet<int> markers) => Edit(root =>
    {
        var frames = RequireArray(root, "frames");
        var items = RequireArray(root, "miscItems");
        foreach (int index in steps.OrderDescending()) frames.RemoveAt(index);
        foreach (int index in markers.OrderDescending()) items.RemoveAt(index);
    });

    public void Translate(int dx, int dy, IReadOnlySet<int>? steps = null, int? marker = null, IReadOnlySet<int>? markerIndexes = null)
    {
        Edit(root =>
        {
            var frames = RequireArray(root, "frames");
            var markers = RequireArray(root, "miscItems");
            bool all = steps is null && marker is null && markerIndexes is null;
            for (int index = 0; index < frames.Count; index++)
            {
                if ((all || steps?.Contains(index) == true) && frames[index]?["tilePositionOfsets"] is JsonArray tiles)
                {
                    CastleStep frame = ReadStep(frames[index]);
                    for (int slot = 0; slot < tiles.Count; slot++)
                    {
                        if (Integer(tiles[slot]) is not int offset)
                            continue;
                        int moved = ShiftOffset(offset, dx, dy);
                        if (CastleCatalog.Find(frame.Type)?.Kind == CastleToolKind.Building && CastleCatalog.Footprint(frame.Type, CastleCell.FromOffset(moved)).Any(tile => !tile.Cell.IsInterior))
                            throw new InvalidDataException("移动会使建筑或预留格越界。");
                        tiles[slot] = moved;
                    }
                }
            }
            for (int index = 0; index < markers.Count; index++)
                if ((all || marker == index || markerIndexes?.Contains(index) == true) && markers[index] is JsonObject item && Integer(item["positionOfset"]) is int offset)
                    item["positionOfset"] = ShiftOffset(offset, dx, dy);
        });
    }

    public override IReadOnlyList<DocumentIssue> Validate()
    {
        var issues = new List<DocumentIssue>();
        void Error(string path, string message) => issues.Add(new(DocumentSeverity.Error, path, message));
        void Warn(string path, string message) => issues.Add(new(DocumentSeverity.Warning, path, message));

        if (PauseDelay is not (>= 0 and <= short.MaxValue))
            Error("pauseDelayAmount", "暂停时长需要 0 到 32767 之间的整数。");
        if (Root["frames"] is not JsonArray frames || frames.Count == 0)
            Error("frames", "至少需要一个施工步骤。");
        else if (frames.Count > short.MaxValue)
            Error("frames", "施工步骤超出游戏转换器的计数范围。");
        else
        {
            if (ReadStep(frames[0]).Type != 61)
                Warn("frames[0]", "建议以主堡作为第一个施工步骤。");
            int pauses = 0;
            var occupied = new Dictionary<CastleCell, int>();
            var singleBuildings = new HashSet<int>();
            for (int index = 0; index < frames.Count; index++)
            {
                CastleStep step = ReadStep(frames[index]);
                string path = $"frames[{index}]";
                if (frames[index] is not JsonObject item ||
                    Integer(item["itemType"]) is not (>= 1 and <= short.MaxValue) ||
                    item["tilePositionOfsets"] is not JsonArray { Count: > 0 and <= short.MaxValue } offsets)
                {
                    Error(path, "施工步骤需要有效的类型和坐标数组。");
                    continue;
                }
                if (item.ContainsKey("shouldPause") && Boolean(item["shouldPause"]) is null)
                    Error($"{path}.shouldPause", "暂停标记应为布尔值。");

                if (step.Pause)
                {
                    if (++pauses > MaxPauses)
                        Error($"{path}.shouldPause", TooManyPauses);
                    if (index >= LastPausableStep)
                        Error($"{path}.shouldPause", PauseTooLate);
                }
                if (step.Offsets.Count != offsets.Count || step.Offsets.Any(offset => offset is < 0 or > 9999))
                {
                    Error($"{path}.tilePositionOfsets", "坐标需要 0 到 9999 之间的整数。");
                    continue;
                }
                if (step.Type == 98 && step.Offsets.Count != 1)
                    Error(path, "杀人坑每个施工步骤只能保存一个锚点。");
                else if (CastleCatalog.Find(step.Type)?.Kind == CastleToolKind.Building && step.Offsets.Count != 1)
                    Warn(path, "建筑通常只保存一个锚点。");
                if (CastleCatalog.Find(step.Type) is not { Kind: CastleToolKind.Building or CastleToolKind.Tiles } &&
                    step.Type is not (>= 181 and <= 186))
                    Warn(path, $"未识别的施工类型 {step.Type}。");
                if (CastleCatalog.IsSingleBuilding(step.Type) && !singleBuildings.Add(step.Type))
                    Warn(path, $"{CastleCatalog.Name(step.Type)}超过原版编辑器的数量上限。");
                var footprint = step.Offsets.SelectMany(offset => CastleCatalog.Footprint(step.Type, CastleCell.FromOffset(offset))).ToArray();
                if (footprint.Any(tile => !tile.Cell.IsInterior))
                    Warn(path, "占地含有超出原版编辑区的格子。");
                if (footprint.Any(tile => occupied.TryGetValue(tile.Cell, out int other) && (other != step.Type || !CastleCatalog.IsTileGroup(step.Type))))
                    Warn(path, "占地与前面的施工步骤重叠。");
                foreach (var tile in footprint)
                    occupied.TryAdd(tile.Cell, step.Type);
            }
        }

        if (Root["miscItems"] is not JsonArray markers || markers.Count > short.MaxValue)
            Error("miscItems", "标记列表需要有效的数组，且最多 32767 项。");
        else
        {
            var slots = new HashSet<(int, int)>();
            for (int index = 0; index < markers.Count; index++)
            {
                string path = $"miscItems[{index}]";
                CastleMarker marker = ReadMarker(markers[index]);
                if (marker.Type is < 1 or > short.MaxValue || marker.Offset is < 0 or > 9999 || marker.Number is < 0 or > short.MaxValue)
                {
                    Error(path, "标记需要有效的类型、坐标和编号。");
                    continue;
                }
                if (!slots.Add((marker.Type, marker.Number)))
                    Warn(path, "同类型标记重复使用了一个编号。");
                if (CastleCatalog.Find(marker.Type)?.Kind != CastleToolKind.Marker)
                    Warn(path, $"未识别的标记类型 {marker.Type}。");
                if (!CastleCell.FromOffset(marker.Offset).IsInterior)
                    Warn(path, "标记超出原版编辑区。");
            }
        }
        return issues;
    }

    public short[] ToGameData()
    {
        EnsurePublishable();
        var steps = Steps;
        var markers = Markers;
        var pauses = steps.Select((step, index) => (step, index)).Where(item => item.step.Pause);
        short[] pauseNumbers = [0, .. pauses.Select(item => checked((short)(item.index + 2)))];
        var result = new List<short> { (short)PauseDelay!.Value, (short)pauseNumbers.Length };
        result.AddRange(pauseNumbers);
        result.Add((short)steps.Count);
        foreach (CastleStep step in steps)
        {
            if (step.Offsets.Count == 1)
                result.Add((short)step.Type);
            else
            {
                result.Add((short)-step.Type);
                result.Add((short)step.Offsets.Count);
            }
            result.AddRange(step.Offsets.Select(offset => (short)offset));
        }
        result.Add((short)markers.Count);
        foreach (CastleMarker marker in markers)
        {
            result.Add((short)(marker.Type > 9000 ? marker.Type - 9000 : marker.Type));
            result.Add((short)marker.Offset);
            result.Add((short)marker.Number);
        }
        return result.ToArray();
    }

    public static CastleDocument FromGameData(short[] data)
    {
        int cursor = 0;
        int Read() => cursor < data.Length ? data[cursor++] : throw new InvalidDataException("游戏城堡模板数据不完整。");
        int Count()
        {
            int count = Read();
            return count >= 0 && count <= data.Length - cursor ? count : throw new InvalidDataException("游戏城堡模板计数无效。");
        }

        int delay = Read();
        int pauseCount = Count();
        var pauses = new HashSet<int>();
        for (int index = 0; index < pauseCount; index++)
            pauses.Add(Read());
        var steps = new CastleStep[Count()];
        for (int index = 0; index < steps.Length; index++)
        {
            int type = Read();
            int count = type < 0 ? Count() : 1;
            var offsets = new int[count];
            for (int slot = 0; slot < count; slot++)
                offsets[slot] = Read();
            steps[index] = new CastleStep(Math.Abs(type), offsets, pauses.Contains(index + 2));
        }
        var markers = new CastleMarker[Count()];
        for (int index = 0; index < markers.Length; index++)
        {
            int type = Read();
            markers[index] = new CastleMarker(type is >= 22 and <= 29 ? type + 9000 : type, Read(), Read());
        }
        if (cursor != data.Length)
            throw new InvalidDataException("游戏城堡模板含有未识别的数据。");
        return Create(delay, steps, markers);
    }

    private static CastleStep ReadStep(JsonNode? node) => node is JsonObject frame
        ? new CastleStep(Integer(frame["itemType"]) ?? 0,
            frame["tilePositionOfsets"] is JsonArray offsets ? offsets.Select(Integer).OfType<int>().ToArray() : [],
            Boolean(frame["shouldPause"]) == true)
        : new CastleStep(0, [], false);

    private static CastleMarker ReadMarker(JsonNode? node) => node is JsonObject marker
        ? new CastleMarker(Integer(marker["itemType"]) ?? 0, Integer(marker["positionOfset"]) ?? -1, Integer(marker["number"]) ?? -1)
        : new CastleMarker(0, -1, -1);

    private static JsonObject WriteStep(CastleStep step) => new()
    {
        ["itemType"] = step.Type,
        ["tilePositionOfsets"] = new JsonArray(step.Offsets.Select(offset => (JsonNode?)JsonValue.Create(offset)).ToArray()),
        ["shouldPause"] = step.Pause
    };

    private static JsonObject WriteMarker(CastleMarker marker) => new()
    {
        ["itemType"] = marker.Type,
        ["positionOfset"] = marker.Offset,
        ["number"] = marker.Number
    };

    private static JsonArray RequireArray(JsonObject json, string key) => json[key] as JsonArray
        ?? throw new InvalidDataException($"文件中的 {key} 需要为数组。");

    private void EditFrames(Action<JsonArray> change) => Edit(root =>
    {
        var frames = RequireArray(root, "frames");
        var before = CountPauses(frames);
        change(frames);
        var after = CountPauses(frames);
        if (after.Count > MaxPauses && after.Count > before.Count)
            throw new InvalidDataException(TooManyPauses);
        if (after.OutOfRange > before.OutOfRange)
            throw new InvalidDataException(PauseTooLate);
    });

    private static (int Count, int OutOfRange) CountPauses(JsonArray frames)
    {
        int count = 0, outOfRange = 0;
        for (int index = 0; index < frames.Count; index++)
        {
            if (frames[index] is not JsonObject frame || Boolean(frame["shouldPause"]) != true)
                continue;
            count++;
            if (index >= LastPausableStep)
                outOfRange++;
        }
        return (count, outOfRange);
    }

    private static void RemoveOffsets(JsonArray array, IReadOnlySet<int> offsets)
    {
        for (int index = array.Count - 1; index >= 0; index--)
            if (Integer(array[index]) is int offset && offsets.Contains(offset))
                array.RemoveAt(index);
    }

    private static int ShiftOffset(int offset, int dx, int dy)
    {
        var cell = CastleCell.FromOffset(offset);
        var shifted = new CastleCell(cell.X + dx, cell.Y + dy);
        if (!shifted.IsInterior)
            throw new InvalidDataException("移动会使布局超出可编辑区域。");
        return shifted.Offset;
    }
}
