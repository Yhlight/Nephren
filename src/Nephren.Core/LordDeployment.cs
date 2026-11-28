using System.Text;
using System.Text.Json;

namespace Nephren.Core;

public sealed record LocalLord(string Name, bool IsCustom, string Directory)
{
    public IEnumerable<string> Files(string extension) => DirectoryExists()
        ? System.IO.Directory.EnumerateFiles(Directory, $"*{extension}", SearchOption.TopDirectoryOnly).Order(StringComparer.CurrentCultureIgnoreCase)
        : [];

    private bool DirectoryExists() => System.IO.Directory.Exists(Directory);
}

public sealed record DeploymentRequest(string Name, bool IsCustom, LordDocument? Lord, CastleDocument? Castle, string FileName, string? Avatar = null);

public sealed record DeploymentFile(string Source, string Target, bool IsOccupied);

public sealed record DeploymentPreview(string Destination, IReadOnlyList<DeploymentFile> Files, string? Obstruction,
    bool HasPendingPublication);

public sealed partial class LordDeployment(string dataDirectory)
{
    public string DataDirectory { get; } = Path.GetFullPath(dataDirectory);

    public IReadOnlyList<LocalLord> Installed()
    {
        var result = new List<LocalLord>();
        foreach (bool custom in new[] { false, true })
        {
            string root = Path.Combine(DataDirectory, custom ? "CustomLords" : "ExtendedLords");
            if (!Directory.Exists(root))
                continue;
            foreach (string directory in Directory.EnumerateDirectories(root))
            {
                string name = Path.GetFileName(directory);
                if (custom || GameLibrary.Lords.Any(lord => lord.Directory.Equals(name, StringComparison.OrdinalIgnoreCase)))
                    result.Add(new LocalLord(name, custom, directory));
            }
        }
        return result.OrderBy(lord => lord.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public string Destination(string name, bool custom)
    {
        ValidateName(name);
        if (!custom)
        {
            name = GameLibrary.Lords.FirstOrDefault(lord => lord.Directory.Equals(name, StringComparison.OrdinalIgnoreCase))?.Directory
                ?? throw new InvalidDataException("请从内置领主中选择一个扩展目标。");
        }
        return Path.Combine(DataDirectory, custom ? "CustomLords" : "ExtendedLords", name);
    }

    public void SaveDocument(GameDocument document, string path, bool overwrite = true)
    {
        string fullPath = Path.GetFullPath(path);
        string? relative = PublishedRelativePath(DataDirectory, fullPath);
        string root = DataDirectory;
        if (relative is null)
        {
            root = GameLibrary.UserDataDirectory();
            relative = PublishedRelativePath(root, fullPath);
        }
        if (relative is null)
        {
            document.Save(fullPath, overwrite);
            return;
        }

        try { document.EnsurePublishable(); }
        catch (InvalidDataException error)
        {
            throw new InvalidDataException($"{error.Message}\n请修正后保存到游戏目录，或另存为普通草稿。", error);
        }
        var publication = root == DataDirectory ? this : new LordDeployment(root);
        using var publicationLock = publication.BeginPublication();
        string? backup = overwrite && File.Exists(fullPath) &&
            IsValidFile(fullPath, document is CastleDocument ? CastleDocument.Load : LordDocument.Load)
            ? Path.Combine(root, ".nephren-backups", relative)
            : null;
        document.Save(fullPath, overwrite, backup);
    }

    public async Task SaveDocumentAsync(GameDocument document, string path, bool overwrite = true)
    {
        var copy = document.DetachedCopy();
        await Task.Run(() => SaveDocument(copy, path, overwrite));
        document.AdoptSavedCopy(copy);
    }

    public async Task<string> SaveNewBlueprintAsync(LocalLord owner, CastleDocument document)
    {
        var copy = (CastleDocument)document.DetachedCopy();
        string path = await Task.Run(() => SaveNewBlueprint(owner, copy));
        document.AdoptSavedCopy(copy);
        return path;
    }

    public string SaveNewBlueprint(LocalLord owner, CastleDocument document)
    {
        string directory = Destination(owner.Name, owner.IsCustom);
        if (!string.Equals(directory, owner.Directory, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InvalidDataException("蓝图的领主目录与当前保存目标不符。");
        ValidateName(document.Title);
        document.EnsurePublishable();
        using var publicationLock = BeginPublication();
        if (!Directory.Exists(directory))
            throw new DirectoryNotFoundException($"找不到蓝图所属的领主目录。\n{directory}");

        string path = Path.Combine(directory, document.Title + ".aivjson");
        for (int number = 2; File.Exists(path) || Directory.Exists(path); number++)
            path = Path.Combine(directory, $"{document.Title} {number}.aivjson");
        document.Save(path, overwrite: false);
        return path;
    }

    private static string? PublishedRelativePath(string root, string path)
    {
        string relative = Path.GetRelativePath(root, path);
        return relative.StartsWith($"CustomLords{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ||
               relative.StartsWith($"ExtendedLords{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
            ? relative
            : null;
    }

    public string Deploy(DeploymentRequest request)
    {
        string destination = DeploymentDestination(request);

        var files = new Dictionary<string, byte[]>();
        AddDocument(request.Lord, ".lordjson");
        AddDocument(request.Castle, ".aivjson");
        var avatar = request.IsCustom && request.Avatar is not null ? ReadAvatar(request.Avatar) : null;
        if (avatar is not null)
            files.Add("Avatar.png", avatar);
        using var publicationLock = BeginPublication();
        if (request.IsCustom &&
            (request.Lord is null && !HasValidFile(destination, ".lordjson", LordDocument.Load) ||
             request.Castle is null && !HasValidFile(destination, ".aivjson", CastleDocument.Load)))
            throw new InvalidDataException("自定义领主需要至少一份有效的行为配置和一座有效的城堡。");
        WritePublication([new(destination, files)]);
        return destination;

        void AddDocument(GameDocument? document, string extension)
        {
            if (document is null)
                return;
            document.EnsurePublishable();
            files.Add(request.FileName + extension, Encoding.UTF8.GetBytes(document.ToJson()));
        }
    }

    public DeploymentPreview PreviewDeployment(DeploymentRequest request)
    {
        string destination = DeploymentDestination(request);
        var files = new List<DeploymentFile>();
        AddDocument(request.Lord, "行为配置", ".lordjson");
        AddDocument(request.Castle, "城堡蓝图", ".aivjson");
        if (request.IsCustom && request.Avatar is { } avatar)
            AddFile($"头像 · {Path.GetFullPath(avatar)}", "Avatar.png");

        string? parent = Path.GetDirectoryName(destination);
        string? obstruction = File.Exists(destination) ? destination : File.Exists(parent) ? parent : null;
        return new DeploymentPreview(destination, files.AsReadOnly(), obstruction, File.Exists(PublicationManifest));

        void AddDocument(GameDocument? document, string label, string extension)
        {
            if (document is null)
                return;
            string source = document.FilePath ?? document.Title;
            string draft = document.FilePath is null || document.IsDirty ? "（当前工作副本）" : "";
            AddFile($"{label} · {source}{draft}", request.FileName + extension);
        }

        void AddFile(string source, string name)
        {
            string target = Path.Combine(destination, name);
            files.Add(new DeploymentFile(source, target, File.Exists(target) || Directory.Exists(target)));
        }
    }

    private string DeploymentDestination(DeploymentRequest request)
    {
        string destination = Destination(request.Name, request.IsCustom);
        ValidateName(request.FileName);
        if (request.Lord is null && request.Castle is null)
            throw new InvalidDataException("请选择一份行为配置或一份城堡蓝图。");
        return destination;
    }

    public static byte[] ReadAvatar(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length is < 33 or >= 80_000)
            throw new InvalidDataException("头像需要小于 80,000 字节的 144 × 144 PNG。");
        byte[] data = new byte[stream.Length];
        stream.ReadExactly(data);
        ValidateAvatar(data);
        return data;
    }

    public string SaveAvatar(string name, ReadOnlySpan<byte> png, bool overwrite)
    {
        string directory = Destination(name, custom: true);
        if (!Directory.Exists(directory))
            throw new DirectoryNotFoundException("请先创建自定义领主，再保存头像。");
        string destination = Path.Combine(directory, "Avatar.png");
        ExportAvatar(destination, png, overwrite);
        return destination;
    }

    public static void ExportAvatar(string path, ReadOnlySpan<byte> png, bool overwrite)
    {
        ValidateAvatar(png);
        AtomicFile.WriteBytes(path, png, overwrite);
    }

    private static void ValidateAvatar(ReadOnlySpan<byte> png)
    {
        if (png.Length is < 33 or >= 80_000)
            throw new InvalidDataException("头像需要小于 80,000 字节的 144 × 144 PNG。");
        if (!png[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
            !png.Slice(12, 4).SequenceEqual("IHDR"u8) ||
            System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png[16..20]) != 144 ||
            System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png[20..24]) != 144)
            throw new InvalidDataException("头像需要 144 × 144 PNG。");
    }

    public static IReadOnlyList<DocumentIssue> CheckPair(LordDocument lord, CastleDocument castle)
    {
        var defenders = lord.Values("defensive_troops").ToHashSet();
        var units = defenders.Concat(lord.Values("harrasment_troops")).Concat(lord.Values("siege_wall_troops"))
            .Concat(new[] { "siege_herring_troop", "siege_cover_troop", "siege_storm_troop", "siege_shock_troop", "siege_reserve_troop", "economy_protection_type", "bodyguard_type", "moat_digger_type", "siege_moat_troop" }
                .Select(id => lord.Value(id)).OfType<int>()).ToHashSet();
        var buildings = castle.Steps.Select(step => step.Type).ToHashSet();
        var issues = new List<DocumentIssue>();
        Check(87, units.Any(id => id is >= 22 and <= 29));
        Check(86, units.Any(id => id is >= 70 and <= 76));
        Check(79, units.Any(id => id is >= 78 and <= 85));
        Check(88, units.Contains(30) || lord.Values("harrasment_machines").Any(id => id > 0) || lord.Values("siege_machines").Any(id => id > 0));
        Check(89, units.Contains(5) || lord.Value("siege_tunnel_amount") > 0);
        var markers = castle.Markers.Select(item => item.Type).ToHashSet();
        foreach (int id in defenders.Order())
        {
            int? marker = id switch
            {
                >= 22 and <= 28 => id - 16,
                70 => 16,
                71 => 13,
                72 => 14,
                73 => 15,
                >= 74 and <= 76 => id - 57,
                >= 78 and <= 85 => id + 8944,
                _ => null
            };
            if (marker is int type && !markers.Contains(type))
                issues.Add(new(DocumentSeverity.Warning, $"tools[{type}]", $"防御单位{LordSchema.TroopName(id)}缺少驻军点。", ["lord.defensive_troops"]));
        }

        var sold = lord.Values("sell_all").ToHashSet();
        var goods = LordSchema.Options["goods"];
        CheckProduction("fletchers_make", 50, 17, 18);
        CheckProduction("poleturners_make", 82, 19, 20);
        CheckProduction("blacksmiths_make", 83, 21, 22);
        return issues;

        void Check(int type, bool required)
        {
            if (required && !buildings.Contains(type))
                issues.Add(new(DocumentSeverity.Warning, $"tools[{type}]", $"当前行为使用需要{CastleCatalog.Name(type)}的单位，城堡蓝图中未找到该建筑。", ["lord.defensive_troops", "lord.siege_wall_troops"]));
        }

        void CheckProduction(string field, int building, int first, int second)
        {
            if (!buildings.Contains(building) || lord.Value(field) is not int mode)
                return;
            var conflicts = goods.Where(option => sold.Contains(option.Value) && (option.Value == first || option.Value == second) &&
                (mode == -999 || mode == option.Value)).Select(option => option.Label).ToArray();
            if (conflicts.Length != 0)
            {
                int slot = Enumerable.Range(0, LordSchema.Fields.Single(field => field.Id == "sell_all").Length)
                    .First(index => lord.Value("sell_all", index) is int goodsId && (goodsId == first || goodsId == second) && (mode == -999 || mode == goodsId));
                int step = castle.Steps.Select((value, index) => (value, index)).First(item => item.value.Type == building).index;
                issues.Add(new(DocumentSeverity.Warning, $"lord.sell_all[{slot}]", $"{CastleCatalog.Name(building)}生产的{string.Join("、", conflicts)}也在始终出售列表中。", [$"frames[{step}]", "lord." + field]));
            }
        }
    }

    private static bool HasValidFile(string directory, string extension, Func<string, GameDocument> load)
    {
        return Directory.Exists(directory) &&
            Directory.EnumerateFiles(directory, $"*{extension}").Any(path => IsValidFile(path, load));
    }

    private static bool IsValidFile(string path, Func<string, GameDocument> load)
    {
        try
        {
            return load(path).Validate().All(issue => issue.Severity != DocumentSeverity.Error);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or DecoderFallbackException)
        {
            return false;
        }
    }

    private static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name != name.Trim() || name.EndsWith('.') || name is "." or ".." ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Any(character => "<>:\"/\\|?*".Contains(character)))
            throw new InvalidDataException("名称不能为空，也不能包含 Windows 文件名保留字符或末尾句点。");
        string baseName = name.Split('.')[0].ToUpperInvariant();
        if (baseName is "CON" or "PRN" or "AUX" or "NUL" ||
            baseName.Length == 4 && (baseName.StartsWith("COM", StringComparison.Ordinal) || baseName.StartsWith("LPT", StringComparison.Ordinal)) && "123456789¹²³".Contains(baseName[3]))
            throw new InvalidDataException("此名称由 Windows 保留。");
    }
}
