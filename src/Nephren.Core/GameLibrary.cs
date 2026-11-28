using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Nephren.Core;

public sealed record LordIdentity(int Id, string Directory, string Name);
public sealed record CastleTemplate(int Lord, int Slot, bool Community = false, bool Historical = false)
{
    public string Name => Historical ? "社区历史" : Community ? $"社区遭遇战 {Slot + 1}" : $"默认城堡 {Slot + 1}";
}

public static class GameLibrary
{
    private const string GameName = "Stronghold Crusader Definitive Edition";
    private const string EditorName = GameName + " - Castle & CPU Lord Editor";

    public static IReadOnlyList<LordIdentity> Lords { get; } = new (string Directory, string Name)[]
    {
        ("Rat", "老鼠"), ("Snake", "毒蛇"), ("Pig", "肥猪"), ("Wolf", "野狼"), ("Saladin", "萨拉丁"),
        ("Caliph", "哈里发"), ("Sultan", "苏丹"), ("Richard", "狮心王"), ("Frederick", "腓特烈皇帝"), ("Philip", "菲利普"),
        ("Wazir", "维齐尔"), ("Emir", "埃米尔"), ("Nizar", "尼泽尔"), ("Sheriff", "郡长"), ("Marshal", "元帅"),
        ("Abbot", "修道院长"), ("Jewel", "明珠"), ("Sentinel", "哨兵"), ("Nomad", "游牧者"), ("Kahinah", "卡希娜"),
        ("Canary", "金丝雀"), ("Trader", "商人"), ("Sergeant", "军士"), ("Lioness", "雌狮"), ("Crocodile", "鳄鱼"),
        ("Baldwin", "鲍德温"), ("Bullseye", "靶心"), ("Surgeon", "军医"), ("Baibars", "拜巴尔斯")
    }.Select((item, index) => new LordIdentity(index + 1, item.Directory, item.Name)).ToArray();

    // The skirmish picker shows Crocodile before Canary. Game data still uses the internal IDs above.
    public static IReadOnlyList<LordIdentity> LordsInSelectionOrder { get; } = Lords.OrderBy(lord => lord.Id switch
    {
        25 => 21,
        >= 21 and <= 24 => lord.Id + 1,
        _ => lord.Id
    }).ToArray();

    public static string GameDataDirectory(string gameDirectory) => Path.Combine(gameDirectory, $"{GameName}_Data");
    public static string ManagedAssembly(string gameDirectory) => Path.Combine(GameDataDirectory(gameDirectory), "Managed", "Assembly-CSharp.dll");
    public static string NativeLibrary(string gameDirectory) => Path.Combine(GameDataDirectory(gameDirectory), "Plugins", "x86_64", "CrusaderDE.dll");

    public static bool IsInstallation(string gameDirectory) => Path.IsPathFullyQualified(gameDirectory)
        && File.Exists(ManagedAssembly(gameDirectory)) && File.Exists(NativeLibrary(gameDirectory));

    public static IEnumerable<CastleTemplate> Templates(LordIdentity lord)
    {
        for (int index = 0; index < 8; index++)
            yield return new CastleTemplate(lord.Id, index);
        if (lord.Id <= 16)
        {
            for (int index = 0; index < 8; index++)
                yield return new CastleTemplate(lord.Id, index, Community: true);
            yield return new CastleTemplate(lord.Id, 0, Historical: true);
        }
    }

    public static string? FindInstallation(string? preferred = null)
    {
        if (!string.IsNullOrEmpty(preferred) && IsInstallation(preferred))
            return preferred;

        foreach (string apps in SteamAppsDirectories())
        {
            string candidate = SteamInstallation(apps, "3024040", GameName);
            if (IsInstallation(candidate))
                return candidate;
        }
        return null;
    }

    public static string? FindAvatarTemplate(string? gameDirectory)
    {
        const string editorData = "CrusaderCastleEditorUnity_Data";
        if (gameDirectory is not null && Path.IsPathFullyQualified(gameDirectory) &&
            Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(gameDirectory)) is { } parent)
        {
            string adjacent = Path.Combine(parent, EditorName, editorData, "StreamingAssets", "avatar.png");
            if (File.Exists(adjacent))
                return adjacent;
        }

        foreach (string apps in SteamAppsDirectories())
        {
            string editor = SteamInstallation(apps, "4227730", EditorName);
            string candidate = Path.Combine(editor, editorData, "StreamingAssets", "avatar.png");
            if (File.Exists(candidate))
                return candidate;
        }
        return null;
    }

    private static IEnumerable<string> SteamAppsDirectories()
    {
        if (!OperatingSystem.IsWindows())
            yield break;

        string?[] possibleSteamRoots =
        [
            ReadSteamPath(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath"),
            ReadSteamPath(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
            ReadSteamPath(@"HKEY_LOCAL_MACHINE\SOFTWARE\Valve\Steam", "InstallPath"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam")
        ];

        var libraries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string root in possibleSteamRoots.OfType<string>().Where(Directory.Exists))
        {
            libraries.Add(root);
            string manifest = Path.Combine(root, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(manifest))
                continue;
            try
            {
                foreach (Match match in Regex.Matches(File.ReadAllText(manifest), "\"path\"\\s+\"([^\"]+)\""))
                    libraries.Add(match.Groups[1].Value.Replace(@"\\", @"\", StringComparison.Ordinal));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }

        foreach (string library in libraries)
            yield return Path.Combine(library, "steamapps");
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static string? ReadSteamPath(string key, string value)
    {
        try { return Registry.GetValue(key, value, null) as string; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    private static string SteamInstallation(string apps, string id, string fallback)
    {
        string manifest = Path.Combine(apps, $"appmanifest_{id}.acf");
        string directory = fallback;
        if (File.Exists(manifest))
        {
            try
            {
                Match match = Regex.Match(File.ReadAllText(manifest), "\"installdir\"\\s+\"([^\"]+)\"");
                if (match.Success)
                    directory = match.Groups[1].Value;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        return Path.Combine(apps, "common", directory);
    }

    public static string UserDataDirectory()
    {
        string? localLow = null;
        if (OperatingSystem.IsWindows())
        {
            Guid id = new("A520A1A4-1780-4FF6-BD18-167343C5AF16");
            if (SHGetKnownFolderPath(in id, 0, IntPtr.Zero, out IntPtr value) == 0)
            {
                try { localLow = Marshal.PtrToStringUni(value); }
                finally { Marshal.FreeCoTaskMem(value); }
            }
        }
        localLow ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow");
        return Path.Combine(localLow, "Firefly Studios", GameName);
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(in Guid folder, uint flags, IntPtr token, out IntPtr path);
}

public sealed class GameTemplates : IDisposable
{
    private const string VerifiedNativeHash = "FBCB93195FC7EFCA9BDAC5204852EFDD76F9818F59A6711750D77C9CEF2831E2";
    private const int NativeTableOffset = 0x404c950;
    private const int NativeRecordBytes = 0x5e4;

    private readonly AssemblyLoadContext context;
    private readonly MethodInfo getCastle;

    public GameTemplates(string gameDirectory)
    {
        string assemblyPath = Path.GetFullPath(GameLibrary.ManagedAssembly(gameDirectory));
        string directory = Path.GetDirectoryName(assemblyPath)!;
        context = new AssemblyLoadContext("游戏城堡模板", isCollectible: true);
        try
        {
            context.Resolving += (receiver, name) =>
            {
                string candidate = Path.Combine(directory, $"{name.Name}.dll");
                return File.Exists(candidate) ? receiver.LoadFromAssemblyPath(candidate) : null;
            };
            var assembly = context.LoadFromAssemblyPath(assemblyPath);
            getCastle = assembly.GetType("AIVLoader")?.GetMethod("getAIVData", [typeof(int), typeof(int), typeof(bool), typeof(bool)])
                ?? throw new InvalidDataException("此游戏版本的城堡模板入口无法识别。");
        }
        catch
        {
            context.Unload();
            throw;
        }
    }

    public CastleDocument Castle(CastleTemplate template)
    {
        try
        {
            var data = getCastle.Invoke(null, [template.Lord - 1, template.Slot, template.Community, template.Historical]) as short[];
            var document = CastleDocument.FromGameData(data ?? throw new InvalidDataException("游戏中缺少此城堡模板。"));
            document.Title = template.Name;
            return document;
        }
        catch (TargetInvocationException error)
        {
            throw new InvalidDataException("无法读取此版本的城堡模板。", error.InnerException ?? error);
        }
    }

    public void Dispose() => context.Unload();

    public static void ExportNativeLords(string gameDirectory, string output)
    {
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64 || !OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("游戏默认行为需要 Windows x64。");
        string path = Path.GetFullPath(GameLibrary.NativeLibrary(gameDirectory));
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (!Convert.ToHexString(SHA256.HashData(input)).Equals(VerifiedNativeHash, StringComparison.Ordinal))
            throw new InvalidDataException("此游戏版本的默认行为模板尚未适配。可以打开已有的 .lordjson 配置。");
        nint module = NativeLibrary.Load(path);
        try
        {
            var templates = new JsonArray();
            foreach (LordIdentity identity in GameLibrary.Lords)
            {
                nint address = module + NativeTableOffset + identity.Id * NativeRecordBytes;
                if (Marshal.ReadInt32(address) != identity.Id)
                    throw new InvalidDataException("游戏领主默认表的编号不符合预期。");
                var lord = new JsonObject();
                foreach (LordField field in LordSchema.Fields)
                {
                    if (field.Length == 0)
                    {
                        lord[field.Id] = Marshal.ReadInt32(address, field.NativeWord * sizeof(int));
                        continue;
                    }
                    var values = new JsonArray();
                    for (int index = 0; index < field.Length; index++)
                        values.Add(Marshal.ReadInt32(address, (field.NativeWord + index) * sizeof(int)));
                    lord[field.Id] = values;
                }
                templates.Add(new JsonObject { ["lord"] = lord });
            }
            AtomicFile.WriteText(output, templates.ToJsonString());
        }
        finally
        {
            NativeLibrary.Free(module);
        }
    }
}
