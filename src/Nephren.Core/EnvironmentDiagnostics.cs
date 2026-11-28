using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Nephren.Core;

public enum EnvironmentCheckState { Good, Notice, Problem }
public sealed record EnvironmentCheck(string Id, string Label, EnvironmentCheckState State, string Detail, string? Remedy = null);
public sealed record EnvironmentRequest(string? GameDirectory, string DataDirectory, string SettingsDirectory,
    string CacheDirectory, string? ConverterPath, bool Offline, string? ConfiguredConverter = null, string? ConfiguredGame = null);
public sealed record EnvironmentReport(DateTime CheckedUtc, string OperatingSystem, string Runtime, string Architecture,
    string GameVersion, string SteamBuild, string NativeTemplates, IReadOnlyList<EnvironmentCheck> Checks,
    IReadOnlyDictionary<string, string> Paths);

/// <summary>Inspects files without loading game assemblies or running external programs.</summary>
public static class EnvironmentDiagnostics
{
    public static EnvironmentReport Inspect(EnvironmentRequest request, IProgress<WorkspaceOperationProgress>? progress = null)
    {
        var checks = new List<EnvironmentCheck>();
        var paths = new Dictionary<string,string>
        {
            ["数据目录"] = request.DataDirectory, ["设置目录"] = request.SettingsDirectory, ["工作区目录"] = request.CacheDirectory
        };
        string version = "未检测到", build = "未检测到", native = "未检测";
        void Add(string id, string label, EnvironmentCheckState state, string detail, string? remedy = null) => checks.Add(new(id,label,state,detail,remedy));
        Add("offline-editing","本地编辑与 ZIP",EnvironmentCheckState.Good,"可编辑已有行为与蓝图、制作头像及交换领主 ZIP，无需连接游戏。");
        progress?.Report(new("检查游戏目录与模板能力"));
        if (request.GameDirectory is not { Length: > 0 } game)
            Add("game","游戏安装",EnvironmentCheckState.Notice,request.Offline ? "当前选择离线工作。连接游戏后可读取默认模板和原版素材。" : "尚未找到游戏安装。可手动选择安装目录，也可继续离线制作。","game");
        else
        {
            paths["游戏目录"] = game;
            try
            {
                if (!GameLibrary.IsInstallation(game)) throw new IOException("此位置缺少游戏的托管配置或原生模块文件。请选择游戏安装根目录。");
                string? executable = Directory.EnumerateFiles(game,"*.exe").Take(64).FirstOrDefault(file => Path.GetFileName(file).Contains("Stronghold",StringComparison.OrdinalIgnoreCase));
                version = executable is null ? "未提供文件版本" : FileVersionInfo.GetVersionInfo(executable).ProductVersion ?? "未提供文件版本";
                string? steamApps = Path.GetDirectoryName(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(game)));
                string manifest = Path.Combine(steamApps ?? game,"appmanifest_3024040.acf");
                if (File.Exists(manifest) && new FileInfo(manifest).Length <= 1024*1024)
                {
                    var match = Regex.Match(File.ReadAllText(manifest),"\"buildid\"\\s+\"([0-9]+)\"",RegexOptions.IgnoreCase,TimeSpan.FromSeconds(1));
                    if (match.Success) build = match.Groups[1].Value;
                }
                Add("game","游戏安装",request.Offline ? EnvironmentCheckState.Notice : EnvironmentCheckState.Good,
                    request.Offline ? "安装文件存在；离线模式暂停读取游戏模板和素材。取消离线工作后生效。" : "游戏所需的两类模块文件存在。","game");
                using var stream = File.OpenRead(GameLibrary.NativeLibrary(game));
                bool verified = Convert.ToHexString(SHA256.HashData(stream)) == GameTemplates.VerifiedNativeHash;
                native = verified ? "匹配已适配模块" : "尚未适配此模块";
                Add("native-templates","默认行为模板",!request.Offline && verified ? EnvironmentCheckState.Good : EnvironmentCheckState.Notice,
                    verified ? (request.Offline ? "模块匹配已适配基线，连接游戏后可读取。" : "模块匹配已适配基线；读取默认行为时仍会复核指纹。") :
                    "此原生模块尚未适配。已有 JSON 和离线示例仍可编辑，请保留版本信息供反馈。","game");
                Add("castle-templates","城堡模板",EnvironmentCheckState.Notice,"检测到模板文件；具体读取能力在打开模板时检查，不以安装路径或 Build 号代替验证。","game");
                string resources = Path.Combine(GameLibrary.GameDataDirectory(game),"resources.assets");
                Add("assets","原版素材",File.Exists(resources) && !request.Offline ? EnvironmentCheckState.Good : EnvironmentCheckState.Notice,
                    File.Exists(resources) ? (request.Offline ? "素材文件存在，当前离线模式暂停读取。" : "检测到素材文件，具体图片按需读取；缺图可使用示意视图。") : "未检测到素材文件，可继续使用示意视图。","game");
            }
            catch (Exception error) when (InspectionError(error))
            { Add(checks.Any(check=>check.Id == "game") ? "game-read" : "game","游戏文件读取",EnvironmentCheckState.Problem,error.Message,"game"); }
        }
        if (request.ConfiguredGame is { Length: > 0 } configured && !string.Equals(configured,request.GameDirectory,StringComparison.OrdinalIgnoreCase))
            Add("configured-game","已保存的游戏位置",EnvironmentCheckState.Notice,"当前检测到的安装与已保存位置不同，请确认是否已移动安装。","game");
        progress?.Report(new("检查目录访问权限"));
        checks.Add(CheckDirectory("data-access","作品输出目录",request.DataDirectory,"data"));
        checks.Add(CheckDirectory("settings-access","设置与日志目录",request.SettingsDirectory,"settings-location"));
        checks.Add(CheckDirectory("cache-access","工作副本目录",request.CacheDirectory,"cache-location"));
        if (request.ConverterPath is { } converter && File.Exists(converter))
        {
            paths["转码程序"] = converter;
            Add("converter","FFmpeg",EnvironmentCheckState.Notice,"已找到程序文件，尚未验证能否运行。转换音频时会检查启动状态及输出格式；标准 PCM WAV 可直接导入。","converter");
        }
        else Add("converter","FFmpeg",EnvironmentCheckState.Notice,request.ConfiguredConverter is null ?
            "未找到 FFmpeg。可直接导入标准 PCM WAV；其他音频格式需要选择 ffmpeg.exe。" : "所选 FFmpeg 路径已失效。请重新选择，或清空以查找系统 PATH。","converter");
        return new(DateTime.UtcNow,RuntimeInformation.OSDescription,RuntimeInformation.FrameworkDescription,
            RuntimeInformation.ProcessArchitecture.ToString(),version,build,native,checks.AsReadOnly(),paths);
    }
    private static bool InspectionError(Exception error) => error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException;
    private static EnvironmentCheck CheckDirectory(string id, string label, string path, string remedy)
    {
        try
        {
            if (!Path.IsPathFullyQualified(path) || File.Exists(path)) throw new IOException("请选择有效的绝对目录，不能使用文件路径。");
            string full = Path.GetFullPath(path);
            string? existing = full;
            while (existing is not null && !Directory.Exists(existing))
            {
                if (File.Exists(existing)) throw new IOException("目录的上级路径被同名文件占用。");
                existing = Path.GetDirectoryName(existing);
            }
            if (existing is null) throw new IOException("找不到可访问的上级目录。");
            WorkspaceStorageService.CheckNoLinks(existing);
            string probe = Path.Combine(existing,".nephren-access-" + Guid.NewGuid().ToString("N") + ".tmp");
            using (var stream = new FileStream(probe,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,4096,FileOptions.DeleteOnClose))
            { stream.WriteByte(1); stream.Flush(true); stream.Position = 0; if (stream.ReadByte() != 1) throw new IOException("读写校验未通过。"); }
            bool exists = Directory.Exists(full);
            return new(id,label,exists ? EnvironmentCheckState.Good : EnvironmentCheckState.Notice,
                exists ? "临时文件的创建、读写及移除检查通过。具体作品文件的占用与外部变更在保存时另行检查。" : "目录尚未创建，上级目录读写检查通过。首次保存时将创建所需目录。",remedy);
        }
        catch (Exception error) when (InspectionError(error)) { return new(id,label,EnvironmentCheckState.Problem,error.Message,remedy); }
    }
}
