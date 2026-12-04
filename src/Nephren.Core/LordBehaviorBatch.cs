using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Nephren.Core;

public sealed record LordBatchPreview(string Path, IReadOnlyList<LordPresetChange> Changes);
public sealed record LordBatchBackup(Guid Id, string Name, DateTime SavedUtc, int Files);
public sealed class LordBatchPlan
{
    internal sealed record Target(string Relative, string BeforeHash, byte[] Before, byte[] After);
    internal readonly Target[] Targets;
    internal string Root { get; }
    internal string Name { get; }
    public IReadOnlyList<LordBatchPreview> Files { get; }
    internal LordBatchPlan(string root, string name, Target[] targets, LordBatchPreview[] previews) { Root = root; Name = name; Targets = targets; Files = Array.AsReadOnly(previews); }
}

public sealed class LordBehaviorBatch
{
    private const string Pending = ".nephren-behavior-pending", History = ".nephren-behavior-history", Owner = "Nephren behavior batch 1";
    private sealed record Entry(string Path, string BeforeHash, string AfterHash);
    private sealed record Manifest(int Version, Guid Id, string Name, DateTime SavedUtc, bool Committed, Entry[] Files);
    public Action<int>? WriteStep { get; set; }
    public IReadOnlyList<string> ReadProblems { get; private set; } = [];
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static byte[] ReadChecked(string path) { WorkspaceStorageService.CheckNoLinks(path); GameDocument.CheckJsonSize(new FileInfo(path).Length, "行为文件或批量备份"); return File.ReadAllBytes(path); }
    private static string Resolve(string root, string relative)
    {
        string[] parts = relative.Replace('\\', '/').Split('/');
        if (parts.Length != 3 || parts[0] is not ("CustomLords" or "ExtendedLords") || parts.Any(part => string.IsNullOrWhiteSpace(part) || part is "." or ".." || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) || !parts[2].EndsWith(".lordjson", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("批量行为目标需要是领主目录内的行为文件。");
        string path = Path.GetFullPath(Path.Combine(root, Path.Combine(parts))); WorkspaceStorageService.CheckNoLinks(path); return path;
    }
    public LordBatchPlan Preview(string dataDirectory, IEnumerable<string> paths, LordBehaviorPreset preset)
    {
        string root = Path.GetFullPath(dataDirectory); var targets = new List<LordBatchPlan.Target>(); var previews = new List<LordBatchPreview>(); long total = 0;
        var requested = paths.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (requested.Length is < 1 or > 256) throw new InvalidDataException("请选择 1–256 份行为文件。");
        foreach (string path in requested)
        {
            string relative = Path.GetRelativePath(root, path).Replace('\\', '/'); string target = Resolve(root, relative);
            var before = ReadChecked(target);
            total += before.Length; if (total > 256L * 1024 * 1024) throw new InvalidDataException("本次批量文件合计超过 256 MiB，请分批应用。");
            var document = LordDocument.Parse(Decode(before)); var diff = preset.Preview(document); if (diff.Count == 0) continue;
            preset.Apply(document); document.EnsurePublishable(relative);
            targets.Add(new(relative, Hash(before), before, Encoding.UTF8.GetBytes(document.ToJson()))); previews.Add(new(relative, diff));
        }
        return new(root, preset.Name, targets.ToArray(), previews.ToArray());
    }
    private static string Decode(byte[] bytes) { using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, true); return reader.ReadToEnd(); }
    public Guid Apply(LordBatchPlan plan)
    {
        if (plan.Targets.Length == 0) throw new InvalidDataException("所选文件已经使用这些参数。");
        using var lease = new LordDeployment(plan.Root).AcquireWorkspaceLock();
        foreach (var target in plan.Targets)
            if (WorkspaceStorageService.HashFile(Resolve(plan.Root, target.Relative)) != target.BeforeHash) throw new IOException("文件在预览后已变化，请重新预览：" + target.Relative);
        var manifest = new Manifest(1, Guid.NewGuid(), plan.Name, DateTime.UtcNow, false, plan.Targets.Select(target => new Entry(target.Relative, target.BeforeHash, Hash(target.After))).ToArray());
        string pending = Path.Combine(plan.Root, Pending); WorkspaceStorageService.CheckNoLinks(pending);
        try
        {
            Directory.CreateDirectory(pending); AtomicFile.WriteText(Path.Combine(pending, "owner"), Owner);
            for (int index = 0; index < plan.Targets.Length; index++)
            {
                AtomicFile.WriteBytes(Path.Combine(pending, index + ".before"), plan.Targets[index].Before);
                AtomicFile.WriteBytes(Path.Combine(pending, index + ".after"), plan.Targets[index].After);
            }
            WriteManifest(pending, manifest);
            for (int index = 0; index < plan.Targets.Length; index++)
            {
                var target = plan.Targets[index]; string path = Resolve(plan.Root, target.Relative);
                if (WorkspaceStorageService.HashFile(path) != target.BeforeHash) throw new IOException("应用期间文件已变化：" + target.Relative);
                AtomicFile.WriteBytes(path, target.After, overwrite: true); WriteStep?.Invoke(index + 1);
            }
            manifest = manifest with { Committed = true }; WriteManifest(pending, manifest);
        }
        catch { RecoverUnderLock(plan.Root); throw; }
        try { RecoverUnderLock(plan.Root); }
        catch (IOException error) { throw new IOException("行为已应用，批量备份仍在暂存目录中；下次写入会继续整理。" + Environment.NewLine + pending, error); }
        return manifest.Id;
    }
    public IReadOnlyList<LordBatchBackup> Backups(string dataDirectory)
    {
        string root = Path.GetFullPath(dataDirectory), history = Path.Combine(root, History); WorkspaceStorageService.CheckNoLinks(history);
        ReadProblems = []; if (!Directory.Exists(history)) return [];
        var items = new List<LordBatchBackup>(); var errors = new List<string>();
        foreach (string path in Directory.EnumerateDirectories(history))
        {
            if (!Guid.TryParseExact(Path.GetFileName(path), "N", out var id)) continue;
            try { var data = ReadManifest(root, path); if (data.Id != id || !data.Committed) throw new InvalidDataException("批量备份身份无效。"); items.Add(new(data.Id, data.Name, data.SavedUtc, data.Files.Length)); }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException) { errors.Add(Path.GetFileName(path) + "：" + error.Message); }
        }
        ReadProblems = errors; return items.OrderByDescending(item => item.SavedUtc).ToArray();
    }
    public LordBatchPlan PreviewUndo(string dataDirectory, Guid id)
    {
        string root = Path.GetFullPath(dataDirectory), directory = Path.Combine(root, History, id.ToString("N")); var data = ReadManifest(root, directory);
        var targets = data.Files.Select((file, index) =>
        {
            byte[] current = ReadChecked(Resolve(root, file.Path)); if (Hash(current) != file.AfterHash) throw new IOException("批量应用后的文件已变化，请先核对：" + file.Path);
            byte[] before = ReadChecked(Path.Combine(directory, index + ".before")); if (Hash(before) != file.BeforeHash) throw new IOException("批量备份校验失败：" + file.Path);
            return new LordBatchPlan.Target(file.Path, file.AfterHash, current, before);
        }).ToArray();
        return new(root, "撤销 · " + data.Name, targets, targets.Select(target => new LordBatchPreview(target.Relative, [new("", "恢复批量应用前的完整行为文件", "当前文件", "备份文件")])).ToArray());
    }
    internal static void RecoverUnderLock(string dataDirectory)
    {
        string root = Path.GetFullPath(dataDirectory), pending = Path.Combine(root, Pending); WorkspaceStorageService.CheckNoLinks(pending);
        if (!Directory.Exists(pending)) return;
        if (!File.Exists(Path.Combine(pending, "owner")) || File.ReadAllText(Path.Combine(pending, "owner")) != Owner) throw new IOException("批量行为暂存目录来源不明。");
        if (!File.Exists(Path.Combine(pending, "transaction.json"))) { DeletePending(pending); return; }
        var data = ReadManifest(root, pending);
        if (data.Committed)
        {
            string history = Path.Combine(root, History); WorkspaceStorageService.CheckNoLinks(history); Directory.CreateDirectory(history);
            Directory.Move(pending, Path.Combine(history, data.Id.ToString("N"))); return;
        }
        var problems = new List<string>();
        for (int index = data.Files.Length - 1; index >= 0; index--)
        {
            var file = data.Files[index]; string path = Resolve(root, file.Path); string current = File.Exists(path) ? WorkspaceStorageService.HashFile(path) : "";
            if (current == file.BeforeHash) continue;
            if (current != file.AfterHash) { problems.Add(file.Path); continue; }
            var before = ReadChecked(Path.Combine(pending, index + ".before")); if (Hash(before) != file.BeforeHash) { problems.Add(file.Path); continue; }
            AtomicFile.WriteBytes(path, before, overwrite: true);
        }
        if (problems.Count > 0) throw new IOException("部分文件在应用期间被外部修改，已保留批量备份，请核对：" + string.Join("、", problems));
        DeletePending(pending);
    }
    private static void DeletePending(string pending)
    {
        foreach (string path in Directory.EnumerateFileSystemEntries(pending, "*", SearchOption.AllDirectories)) WorkspaceStorageService.CheckNoLinks(path);
        Directory.Delete(pending, true);
    }
    private static Manifest ReadManifest(string root, string directory)
    {
        WorkspaceStorageService.CheckNoLinks(directory);
        foreach (string child in Directory.EnumerateFileSystemEntries(directory)) WorkspaceStorageService.CheckNoLinks(child);
        string path = Path.Combine(directory, "transaction.json"); GameDocument.CheckJsonSize(new FileInfo(path).Length, "批量操作记录");
        Manifest data; try { data = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(path)) ?? throw new InvalidDataException("批量记录为空。"); } catch (JsonException error) { throw new InvalidDataException("批量记录无法读取。", error); }
        if (data.Version != 1 || data.Id == Guid.Empty || data.Files is null || data.Files.Length is < 1 or > 256 || data.Files.Any(file => file is null || string.IsNullOrEmpty(file.Path) || file.BeforeHash?.Length != 64 || file.AfterHash?.Length != 64 || !file.BeforeHash.All(char.IsAsciiHexDigit) || !file.AfterHash.All(char.IsAsciiHexDigit)) || data.Files.Select(file => file.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != data.Files.Length) throw new InvalidDataException("批量操作记录无效。");
        foreach (var file in data.Files) _ = Resolve(root, file.Path);
        return data;
    }
    private static void WriteManifest(string directory, Manifest data) => AtomicFile.WriteText(Path.Combine(directory, "transaction.json"), JsonSerializer.Serialize(data), overwrite: true);
}
