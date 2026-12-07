using System.Text.Json;

namespace Nephren.Core;

public sealed record WorkspaceCacheEntry(string Directory, string Name, long StoredBytes, long ReclaimableBytes, bool CanDelete, string Status);
public sealed record WorkspaceCacheUsage(long StoredBytes, long ReclaimableBytes, IReadOnlyList<WorkspaceCacheEntry> Entries);

public sealed partial class LordWorkspaceSession
{
    private static Dictionary<string, LordWorkspaceSession> OpenCaches(LordWorkspaceSession? active,
        IReadOnlyList<LordWorkspaceSession>? openSessions) => (openSessions ?? []).Concat(active is null ? [] : [active])
        .Distinct().ToDictionary(session => System.IO.Path.GetFullPath(session.CacheDirectory), StringComparer.OrdinalIgnoreCase);
    private readonly List<WeakReference<LordWorkspaceSnapshot>> issuedSnapshots = [];
    private int backgroundWrites;
    private static bool CacheError(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException or NullReferenceException;
    private static Checkpoint ReadStorageCheckpoint(string directory)
    {
        WorkspaceStorageService.CheckNoLinks(directory);
        string path = WorkspaceStorageService.Child(directory, "workspace.json");
        var checkpoint = JsonSerializer.Deserialize<Checkpoint>(ReadCheckpointText(directory));
        if (checkpoint is not { Version: 1 or 2 or 3 } || checkpoint.Files is null || checkpoint.Baseline is null || checkpoint.PendingState is null ||
            !System.IO.Path.IsPathFullyQualified(checkpoint.DataDirectory)) throw new InvalidDataException("工作区恢复记录无效。");
        _ = new LordDeployment(checkpoint.DataDirectory).Destination(checkpoint.Name, checkpoint.IsCustom);
        return checkpoint;
    }
    private static string WorkingPath(string directory, Checkpoint checkpoint, WorkspaceFile file)
    {
        string[] parts = file.Path.Split('/', 2);
        if (parts.Length != 2 || parts[0] is not ("lord" or "media")) throw new InvalidDataException("工作区文件路径无效。");
        var deployment = new LordDeployment(System.IO.Path.Combine(directory, "working"));
        string root = parts[0] == "lord" ? deployment.Destination(checkpoint.Name, checkpoint.IsCustom) : deployment.MediaDirectory(checkpoint.Name);
        return WorkspaceStorageService.Child(root, parts[1]);
    }
    private static HashSet<string> ValidateCache(string directory, Checkpoint checkpoint, IEnumerable<WorkspaceFile>? extra = null)
    {
        ValidateRecoveryMetadata(checkpoint);
        var refs = RecoveryReferences(checkpoint).Concat(extra ?? []).ToArray();
        foreach (var file in refs) _ = WorkingPath(directory, checkpoint, file);
        var live = refs.Select(file => file.Hash).ToHashSet(StringComparer.OrdinalIgnoreCase);
        live.UnionWith((checkpoint.Extras ?? []).Select(item=>item.Hash));
        foreach (string hash in live)
        {
            if (!WorkspaceStorageService.IsHash(hash)) throw new InvalidDataException("工作区内容指纹无效。");
            string block = WorkspaceStorageService.Child(System.IO.Path.Combine(directory, "blobs"), hash);
            if (WorkspaceStorageService.HashFile(block) != hash) throw new InvalidDataException("工作区内容损坏，已保护此工作区。");
        }
        var expected = checkpoint.Files.ToDictionary(file => WorkingPath(directory, checkpoint, file), file => file.Hash, StringComparer.OrdinalIgnoreCase);
        string working = WorkspaceStorageService.Child(directory, "working");
        if (Directory.Exists(working))
            foreach (string file in SafeFiles(working))
            {
                string relative = System.IO.Path.GetRelativePath(working, file).Replace('\\', '/');
                // WorkingDeployment may leave a publication lock after creating a new custom lord.
                if (relative == ".nephren-publish.lock" && new FileInfo(file).Length == 0) continue;
                if (!expected.Remove(file, out string? hash) || WorkspaceStorageService.HashFile(file) != hash)
                    throw new IOException("工作副本含未记录的更改，已保护此工作区。");
            }
        if (expected.Count != 0) throw new IOException("工作副本文件缺失，已保护此工作区。");
        foreach (string file in SafeFiles(directory))
        {
            string relative = System.IO.Path.GetRelativePath(directory, file).Replace('\\', '/');
            if (relative is "workspace.json" or "session.lock" || relative.StartsWith("working/", StringComparison.Ordinal)) continue;
            if (relative.StartsWith("blobs/", StringComparison.Ordinal) && !relative[6..].Contains('/') && WorkspaceStorageService.IsHash(relative[6..])) continue;
            if ((checkpoint.Extras ?? []).Any(item => relative == "recovery-material/" + item.Path && WorkspaceStorageService.HashFile(file) == item.Hash)) continue;
            throw new IOException("缓存含未知文件，已保护此工作区。\n" + relative);
        }
        return live;
    }
    private static bool CanDeleteCache(string directory, Checkpoint checkpoint)
    {
        if (File.GetLastWriteTimeUtc(System.IO.Path.Combine(directory, "workspace.json")) > DateTime.UtcNow.AddDays(-7) || checkpoint.IsNew ||
            checkpoint.PendingState.Length != 0 || checkpoint.OriginalName is null || checkpoint.Name != checkpoint.OriginalName || !Equivalent(checkpoint.Files, checkpoint.Baseline)) return false;
        if (checkpoint.History is { Length: > 1 } || checkpoint.Extras is { Length: > 0 }) return false;
        if (Directory.Exists(System.IO.Path.Combine(checkpoint.DataDirectory, ".nephren-workspace-pending")) || Directory.Exists(System.IO.Path.Combine(checkpoint.DataDirectory, ".nephren-pending"))) return false;
        foreach (string block in Directory.EnumerateFiles(System.IO.Path.Combine(directory, "blobs")))
            if (WorkspaceStorageService.HashFile(block) != System.IO.Path.GetFileName(block)) return false;
        var deployment = new LordDeployment(checkpoint.DataDirectory);
        var expected = checkpoint.Baseline.ToDictionary(file => file.Path, file => file.Hash, StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(deployment.Destination(checkpoint.Name, checkpoint.IsCustom))) return false;
        foreach (var (prefix, path) in new[] { ("lord/", deployment.Destination(checkpoint.Name, checkpoint.IsCustom)), ("media/", deployment.MediaDirectory(checkpoint.Name)) })
        {
            if (!checkpoint.IsCustom && prefix == "media/" || !Directory.Exists(path)) continue;
            WorkspaceStorageService.CheckNoLinks(path);
            foreach (string file in SafeFiles(path))
                if (!expected.Remove(prefix + System.IO.Path.GetRelativePath(path, file).Replace('\\', '/'), out string? hash) || WorkspaceStorageService.HashFile(file) != hash) return false;
        }
        return expected.Count == 0;
    }
    private IEnumerable<WorkspaceFile> MaintenanceRoots()
    {
        if (disposed || Volatile.Read(ref backgroundWrites) != 0) throw new IOException("工作区正在写入或已经关闭，请稍后重试。");
        issuedSnapshots.RemoveAll(reference => !reference.TryGetTarget(out _));
        return history.SelectMany(snapshot => snapshot.Files).Concat(baseline)
            .Concat(issuedSnapshots.SelectMany(reference => reference.TryGetTarget(out var snapshot) ? snapshot.Files : [])).ToArray();
    }
    public StorageCleanupResult CollectUnusedBlobs()
    {
        var roots = MaintenanceRoots();
        var checkpoint = ReadStorageCheckpoint(CacheDirectory);
        var live = ValidateCache(CacheDirectory, checkpoint, roots);
        return WorkspaceStorageService.CollectBlocks(BlobDirectory, live);
    }
    public static WorkspaceCacheUsage InspectCaches(string cacheRoot, LordWorkspaceSession? active = null,
        IReadOnlyList<LordWorkspaceSession>? openSessions = null)
    {
        var opened = OpenCaches(active, openSessions);
        var entries = new List<WorkspaceCacheEntry>();
        if (!Directory.Exists(cacheRoot)) return new(0, 0, entries);
        WorkspaceStorageService.CheckNoLinks(cacheRoot);
        foreach (string directory in Directory.EnumerateDirectories(cacheRoot))
        {
            string name = System.IO.Path.GetFileName(directory);
            long size = 0;
            try
            {
                WorkspaceStorageService.CheckNoLinks(directory);
                size = SafeFiles(directory).Where(file => System.IO.Path.GetFileName(file) != "session.lock").Sum(file => new FileInfo(file).Length);
                if (!Guid.TryParseExact(name, "N", out _)) throw new IOException("未知缓存目录，保留");
                bool current = opened.TryGetValue(System.IO.Path.GetFullPath(directory), out var owner);
                using var cacheLease = current ? null : new FileStream(System.IO.Path.Combine(directory, "session.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.Delete);
                var checkpoint = ReadStorageCheckpoint(directory);
                var live = ValidateCache(directory, checkpoint, owner?.MaintenanceRoots());
                bool canDelete = !current && CanDeleteCache(directory, checkpoint);
                long reclaimable = canDelete ? size : UnusedBytes(System.IO.Path.Combine(directory, "blobs"), live);
                entries.Add(new(directory, checkpoint.Name, size, reclaimable, canDelete, current ? "已打开作品：保留草稿、基准、撤销记录与持有快照" : canDelete ? "已保存超过 7 天，可清理" : "保留工作副本及恢复数据"));
            }
            catch (Exception error) when (CacheError(error)) { entries.Add(new(directory, name, size, 0, false, "已保护：" + error.Message)); }
        }
        return new(entries.Sum(entry => entry.StoredBytes), entries.Sum(entry => entry.ReclaimableBytes), entries);
    }
    private static long UnusedBytes(string directory, HashSet<string> live)
    {
        if (!Directory.Exists(directory)) return 0;
        return Directory.EnumerateFiles(directory).Where(file => !live.Contains(System.IO.Path.GetFileName(file)) && WorkspaceStorageService.IsHash(System.IO.Path.GetFileName(file)) &&
            WorkspaceStorageService.HashFile(file) == System.IO.Path.GetFileName(file)).Sum(file => new FileInfo(file).Length);
    }
    public static StorageCleanupResult CleanCaches(string cacheRoot, LordWorkspaceSession? active = null,
        IProgress<WorkspaceOperationProgress>? progress = null, bool savedCachesOnly = false,
        IReadOnlyList<LordWorkspaceSession>? openSessions = null)
    {
        var opened = OpenCaches(active, openSessions);
        if (!Directory.Exists(cacheRoot)) return new(0, 0, []);
        WorkspaceStorageService.CheckNoLinks(cacheRoot);
        long reclaimed = 0;
        int count = 0;
        var protectedItems = new List<string>();
        foreach (string directory in Directory.EnumerateDirectories(cacheRoot))
        {
            if (!Guid.TryParseExact(System.IO.Path.GetFileName(directory), "N", out _)) { protectedItems.Add(directory + "：未知缓存目录"); continue; }
            try
            {
                progress?.Report(new("检查并清理缓存", count));
                if (opened.TryGetValue(System.IO.Path.GetFullPath(directory), out var owner))
                {
                    if (savedCachesOnly) continue;
                    var collected = owner.CollectUnusedBlobs();
                    reclaimed += collected.ReclaimedBytes;
                    count += collected.RemovedFiles;
                    protectedItems.AddRange(collected.Protected);
                    continue;
                }
                WorkspaceStorageService.CheckNoLinks(directory);
                if (savedCachesOnly && File.GetLastWriteTimeUtc(System.IO.Path.Combine(directory, "workspace.json")) > DateTime.UtcNow.AddDays(-7)) continue;
                using var cacheLease = new FileStream(System.IO.Path.Combine(directory, "session.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.Delete);
                var checkpoint = ReadStorageCheckpoint(directory);
                var live = ValidateCache(directory, checkpoint);
                bool savedCandidate = !checkpoint.IsNew && checkpoint.PendingState.Length == 0 && checkpoint.OriginalName == checkpoint.Name &&
                    Equivalent(checkpoint.Files, checkpoint.Baseline) && File.GetLastWriteTimeUtc(System.IO.Path.Combine(directory, "workspace.json")) <= DateTime.UtcNow.AddDays(-7);
                using var sourceLock = savedCandidate && Directory.Exists(checkpoint.DataDirectory) ? new LordDeployment(checkpoint.DataDirectory).AcquireStorageLock() : null;
                if (sourceLock is not null && CanDeleteCache(directory, checkpoint))
                {
                    long size = SafeFiles(directory).Where(file => System.IO.Path.GetFileName(file) != "session.lock").Sum(file => new FileInfo(file).Length);
                    WorkspaceStorageService.DeleteTree(directory, cacheRoot);
                    reclaimed += size;
                    count++;
                }
                else if (!savedCachesOnly)
                {
                    var collected = WorkspaceStorageService.CollectBlocks(System.IO.Path.Combine(directory, "blobs"), live);
                    reclaimed += collected.ReclaimedBytes;
                    count += collected.RemovedFiles;
                    protectedItems.AddRange(collected.Protected);
                }
            }
            catch (Exception error) when (CacheError(error)) { protectedItems.Add(System.IO.Path.GetFileName(directory) + "：" + error.Message); }
        }
        return new(reclaimed, count, protectedItems);
    }
}
