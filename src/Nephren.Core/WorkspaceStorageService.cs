using System.Security.Cryptography;
using System.Text.Json;

namespace Nephren.Core;

public sealed record WorkspaceHistoryEntry(string Key, string Name, DateTime SavedUtc, int FileCount,
    long LogicalBytes, long StoredBytes, bool Shared, string Fingerprint)
{
    public override string ToString() => $"{SavedUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} · {Name} · {FileCount} 个文件 · {(Shared ? "共享存储" : "旧格式")}";
}
public sealed record WorkspaceHistoryUsage(long StoredBytes, long LogicalBytes, long ReclaimableBytes,
    IReadOnlyList<WorkspaceHistoryEntry> Entries, IReadOnlyList<string> Protected);
public sealed record StorageCleanupResult(long ReclaimedBytes, int RemovedFiles, IReadOnlyList<string> Protected);

/// <summary>Complete historical inventories backed by immutable, verified content blocks.</summary>
public sealed class WorkspaceStorageService
{
    private sealed record Content(string Path, string Hash);
    private sealed record Manifest(string Name, string? OriginalName, bool Custom, DateTime SavedUtc,
        WorkspaceCommitService.Target[] Targets, int Version = 1, Content[]? Files = null);
    private sealed record Deletion(bool Committed, string[] Keys, Dictionary<string, Dictionary<string, string>> Inventory);
    private sealed record Revision(string Directory, Manifest Manifest, Content[] Files, WorkspaceHistoryEntry Entry);
    private const string HistoryName = ".nephren-revisions";
    public Action<int>? MaintenanceStep { get; set; }
    private static string History(string root) => Path.Combine(Path.GetFullPath(root), HistoryName);
    private static string Pool(string root) => Path.Combine(History(root), "blobs");
    internal static bool IsHash(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);
    internal static string HashFile(string path)
    {
        CheckNoLinks(path);
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
    internal static void CheckNoLinks(string path)
    {
        for (string? part = Path.GetFullPath(path); part is not null; part = Path.GetDirectoryName(part))
            if ((Directory.Exists(part) || File.Exists(part)) && File.GetAttributes(part).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("存储路径不能包含外部链接。\n" + part);
    }
    internal static string Child(string root, string relative)
    {
        string[] parts = relative.Replace('\\', '/').Split('/');
        if (parts.Any(part => string.IsNullOrEmpty(part) || part is "." or ".." || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new InvalidDataException("存储记录包含无效路径。");
        string fullRoot = Path.GetFullPath(root);
        string result = Path.GetFullPath(Path.Combine([fullRoot, .. parts]));
        if (!result.StartsWith(fullRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("存储路径越界。");
        CheckNoLinks(result);
        return result;
    }
    private static string RevisionPath(string root, string key)
    {
        if (!Guid.TryParseExact(key, "N", out _)) throw new InvalidDataException("历史标识无效。");
        return Child(History(root), key);
    }
    private static string Block(string root, string hash)
    {
        if (!IsHash(hash)) throw new InvalidDataException("历史内容指纹无效。");
        return Child(Pool(root), hash);
    }
    private static void ValidateContent(Content item)
    {
        if (item.Path is null || !(item.Path.StartsWith("lord/", StringComparison.Ordinal) || item.Path.StartsWith("media/", StringComparison.Ordinal)) || !IsHash(item.Hash))
            throw new InvalidDataException("历史文件记录无效。");
    }
    private static Revision ReadRevision(string root, string key, bool verify)
    {
        string directory = RevisionPath(root, key);
        string path = Child(directory, "revision.json");
        string fingerprint = HashFile(path);
        var manifest = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(path)) ?? throw new InvalidDataException("历史清单无效。");
        if (manifest.Version is not (1 or 2) || string.IsNullOrWhiteSpace(manifest.Name) || manifest.Targets is null || manifest.Targets.Length is < 1 or > 2 || manifest.Targets.Any(target => target is null) ||
            manifest.Targets.Select(target => target.Slot).Distinct().Count() != manifest.Targets.Length)
            throw new InvalidDataException("历史清单版本或槽位无效。");
        foreach (var target in manifest.Targets)
        {
            if (target.Slot is not ("lord" or "media") || target.After is null) throw new InvalidDataException("历史槽位无效。");
            foreach (var after in target.After)
            {
                _ = Child(directory, target.Slot + "/" + after.Key);
                if (!IsHash(after.Value)) throw new InvalidDataException("历史目标指纹无效。");
            }
        }
        var files = manifest.Version == 2 ? manifest.Files ?? throw new InvalidDataException("历史文件清单缺失。") : ScanBefore(directory, manifest.Targets);
        if (files.Any(file => file is null)) throw new InvalidDataException("历史文件记录为空。");
        if (files.Select(file => file.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != files.Length) throw new InvalidDataException("历史文件路径重复。");
        long logical = 0;
        foreach (var file in files)
        {
            ValidateContent(file);
            if (!manifest.Targets.Any(target => file.Path.StartsWith(target.Slot + "/", StringComparison.Ordinal))) throw new InvalidDataException("历史文件槽位不匹配。");
            string content = manifest.Version == 2 ? Block(root, file.Hash) : Child(Path.Combine(directory, "before"), file.Path);
            if (verify && HashFile(content) != file.Hash) throw new InvalidDataException("历史内容已损坏。\n" + content);
            logical += new FileInfo(content).Length;
        }
        // Unknown material is protected rather than silently removed with a known revision.
        foreach (string file in LordWorkspaceSession.SafeFiles(directory))
        {
            string relative = Path.GetRelativePath(directory, file).Replace('\\', '/');
            if (relative != "revision.json" && !files.Any(item => relative == "before/" + item.Path && (!verify || HashFile(file) == item.Hash)))
                throw new InvalidDataException("历史目录包含清单外文件。\n" + file);
        }
        long stored = LordWorkspaceSession.SafeFiles(directory).Sum(file => new FileInfo(file).Length);
        return new(directory, manifest, files, new(key, manifest.Name, manifest.SavedUtc, files.Length, logical, stored, manifest.Version == 2, fingerprint));
    }
    private static Content[] ScanBefore(string directory, WorkspaceCommitService.Target[] targets)
    {
        var files = new List<Content>();
        foreach (var target in targets)
        {
            string before = Child(directory, "before/" + target.Slot);
            if (!Directory.Exists(before)) continue;
            foreach (string file in LordWorkspaceSession.SafeFiles(before))
                files.Add(new(target.Slot + "/" + Path.GetRelativePath(before, file).Replace('\\', '/'), HashFile(file)));
        }
        return files.OrderBy(file => file.Path, StringComparer.Ordinal).ToArray();
    }
    private static void EnsureBlock(string root, string hash, string source)
    {
        string output = Block(root, hash);
        if (File.Exists(output))
        {
            if (HashFile(output) != hash) throw new InvalidDataException("共享历史内容损坏，请保留原副本。\n" + output);
            return;
        }
        byte[] bytes = File.ReadAllBytes(source);
        if (Convert.ToHexString(SHA256.HashData(bytes)) != hash) throw new IOException("原副本在整理期间发生变化。");
        Directory.CreateDirectory(Pool(root));
        AtomicFile.WriteBytes(output, bytes);
    }
    internal static void Archive(string root, string key, string name, string? originalName, bool custom,
        DateTime savedUtc, WorkspaceCommitService.Target[] targets, string before)
    {
        string directory = RevisionPath(root, key);
        string path = Child(directory, "revision.json");
        Content[] files = ScanBefore(Path.GetDirectoryName(before)!, targets);
        if (File.Exists(path))
        {
            var existing = ReadRevision(root, key, verify: true);
            if (existing.Manifest.Version != 2 || existing.Manifest.Name != name || existing.Manifest.OriginalName != originalName || existing.Manifest.Custom != custom ||
                existing.Manifest.SavedUtc != savedUtc || JsonSerializer.Serialize(existing.Manifest.Targets) != JsonSerializer.Serialize(targets) ||
                files.Any(file => !existing.Files.Contains(file))) throw new IOException("历史归档记录发生冲突，请保留事务目录。");
            return; // A retry after committed cleanup may have only part of before left.
        }
        foreach (var file in files) EnsureBlock(root, file.Hash, Child(before, file.Path));
        Directory.CreateDirectory(directory);
        AtomicFile.WriteText(path, JsonSerializer.Serialize(new Manifest(name, originalName, custom, savedUtc, targets, 2, files)));
    }
    internal static IReadOnlyList<ArchivedWorkspaceFile> ArchivedFiles(string root, string owner)
    {
        var result = new List<ArchivedWorkspaceFile>();
        if (!Directory.Exists(History(root))) return result;
        CheckNoLinks(History(root));
        foreach (string directory in Directory.EnumerateDirectories(History(root)))
        {
            string key = Path.GetFileName(directory);
            if (!Guid.TryParseExact(key, "N", out _)) continue;
            try
            {
                var revision = ReadRevision(root, key, verify: false);
                if (revision.Manifest.Name != owner && revision.Manifest.OriginalName != owner) continue;
                foreach (var file in revision.Files)
                {
                    string[] parts = file.Path.Split('/', 2);
                    var target = revision.Manifest.Targets.Single(target => target.Slot == parts[0]);
                    if (target.After.GetValueOrDefault(parts[1]) == file.Hash) continue;
                    result.Add(new(key, owner, file.Path, revision.Manifest.Version == 2 ? Block(root, file.Hash) : Child(Path.Combine(directory, "before"), file.Path), revision.Manifest.SavedUtc, file.Hash));
                }
            }
            catch (Exception error) when (StorageError(error)) { /* Storage inspection lists protected records; other recoverable versions remain available. */ }
        }
        return result.OrderByDescending(file => file.SavedUtc).ToArray();
    }
    public static IReadOnlyList<ArchivedWorkspaceFile> RevisionFiles(string root,WorkspaceHistoryEntry entry)
    {
        var revision = ReadRevision(root,entry.Key,verify:true);
        if (revision.Entry.Fingerprint != entry.Fingerprint) throw new IOException("历史记录已变化，请刷新后重试。");
        return revision.Files.Select(file=>new ArchivedWorkspaceFile(entry.Key,revision.Manifest.Name,file.Path,
            revision.Manifest.Version == 2 ? Block(root,file.Hash) : Child(Path.Combine(revision.Directory,"before"),file.Path),revision.Manifest.SavedUtc,file.Hash)).ToArray();
    }
    private static bool StorageError(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException or NullReferenceException;
    public static WorkspaceHistoryUsage InspectHistory(string root)
    {
        string history = History(root);
        if (!Directory.Exists(history)) return new(0, 0, 0, [], []);
        CheckNoLinks(history);
        var entries = new List<WorkspaceHistoryEntry>();
        var protectedItems = new List<string>();
        var live = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string directory in Directory.EnumerateDirectories(history))
        {
            string key = Path.GetFileName(directory);
            if (key == "blobs") continue;
            try
            {
                var revision = ReadRevision(root, key, verify: true);
                entries.Add(revision.Entry);
                if (revision.Manifest.Version == 2) live.UnionWith(revision.Files.Select(file => file.Hash));
            }
            catch (Exception error) when (StorageError(error)) { protectedItems.Add(key + "：" + error.Message); }
        }
        foreach (string file in Directory.EnumerateFiles(history)) protectedItems.Add(Path.GetFileName(file) + "：历史目录中的未知文件");
        long reclaimable = 0;
        if (protectedItems.Count == 0 && Directory.Exists(Pool(root)))
        {
            try
            {
                foreach (string file in Directory.EnumerateFileSystemEntries(Pool(root)))
                {
                    if (Directory.Exists(file) || !IsHash(Path.GetFileName(file))) { protectedItems.Add(Path.GetFileName(file) + "：未知历史内容"); continue; }
                    if (HashFile(file) != Path.GetFileName(file)) { protectedItems.Add(Path.GetFileName(file) + "：历史内容损坏"); continue; }
                    if (!live.Contains(Path.GetFileName(file))) reclaimable += new FileInfo(file).Length;
                }
            }
            catch (Exception error) when (StorageError(error)) { protectedItems.Add(error.Message); }
            if (protectedItems.Count > 0) reclaimable = 0;
        }
        long stored;
        try { stored = LordWorkspaceSession.SafeFiles(history).Sum(file => new FileInfo(file).Length); }
        catch (Exception error) when (StorageError(error)) { stored = entries.Sum(entry => entry.StoredBytes); protectedItems.Add(error.Message); reclaimable = 0; }
        return new(stored, entries.Sum(entry => entry.LogicalBytes), reclaimable, entries.OrderByDescending(entry => entry.SavedUtc).ToArray(), protectedItems);
    }
    public StorageCleanupResult OptimizeHistory(string root, IProgress<WorkspaceOperationProgress>? progress = null)
    {
        if (!Directory.Exists(History(root))) return new(0, 0, []);
        using var handle = new LordDeployment(root).AcquireStorageLock();
        RecoverDeletion(root);
        long before = InspectHistory(root).StoredBytes;
        int count = 0;
        foreach (string directory in Directory.EnumerateDirectories(History(root)))
        {
            string key = Path.GetFileName(directory);
            if (!Guid.TryParseExact(key, "N", out _)) continue;
            var revision = ReadRevision(root, key, verify: true);
            progress?.Report(new("优化旧历史", ++count));
            foreach (var file in revision.Files)
                if (revision.Manifest.Version == 1) EnsureBlock(root, file.Hash, Child(Path.Combine(directory, "before"), file.Path));
            if (revision.Manifest.Version == 1)
                AtomicFile.WriteText(Child(directory, "revision.json"), JsonSerializer.Serialize(revision.Manifest with { Version = 2, Files = revision.Files }), overwrite: true);
            MaintenanceStep?.Invoke(count);
            string old = Child(directory, "before");
            if (Directory.Exists(old))
            {
                // Includes a retry after the v2 manifest committed but the legacy tree was not removed.
                foreach (string file in LordWorkspaceSession.SafeFiles(old))
                {
                    string relative = Path.GetRelativePath(old, file).Replace('\\', '/');
                    if (!revision.Files.Any(item => item.Path == relative && item.Hash == HashFile(file))) throw new IOException("旧历史副本已变化，停止清理。");
                }
                DeleteTree(old, directory);
            }
        }
        var cleanup = Sweep(root);
        return cleanup with { ReclaimedBytes = Math.Max(0, before - InspectHistory(root).StoredBytes) };
    }
    public StorageCleanupResult DeleteHistory(string root, IReadOnlyList<WorkspaceHistoryEntry> selected, IProgress<WorkspaceOperationProgress>? progress = null)
    {
        if (selected.Count == 0) return new(0, 0, []);
        using var handle = new LordDeployment(root).AcquireStorageLock();
        RecoverDeletion(root);
        string stage = Child(History(root), ".deleting");
        if (selected.Select(entry => entry.Key).Distinct().Count() != selected.Count) throw new InvalidDataException("历史选择重复。");
        foreach (var entry in selected)
            if (ReadRevision(root, entry.Key, verify: true).Entry.Fingerprint != entry.Fingerprint) throw new IOException("历史记录在预览后已变化，请刷新列表后重试。");
        long before = InspectHistory(root).StoredBytes;
        var inventory = selected.ToDictionary(entry => entry.Key, entry => LordWorkspaceSession.SafeFiles(RevisionPath(root, entry.Key))
            .ToDictionary(file => Path.GetRelativePath(RevisionPath(root, entry.Key), file).Replace('\\', '/'), HashFile));
        var journal = new Deletion(false, selected.Select(entry => entry.Key).ToArray(), inventory);
        Directory.CreateDirectory(stage);
        AtomicFile.WriteText(Child(stage, "deletion.json"), JsonSerializer.Serialize(journal));
        try
        {
            int step = 0;
            foreach (var entry in selected)
            {
                progress?.Report(new("移除选中历史", step, selected.Count));
                Directory.Move(RevisionPath(root, entry.Key), Child(stage, entry.Key));
                MaintenanceStep?.Invoke(++step);
            }
            AtomicFile.WriteText(Child(stage, "deletion.json"), JsonSerializer.Serialize(journal with { Committed = true }), overwrite: true);
            MaintenanceStep?.Invoke(selected.Count + 1);
        }
        catch { RecoverDeletion(root); throw; }
        RecoverDeletion(root);
        var cleanup = Sweep(root);
        return cleanup with { ReclaimedBytes = Math.Max(0, before - InspectHistory(root).StoredBytes), RemovedFiles = selected.Count };
    }
    public static long EstimateHistoryDeletion(string root, IReadOnlyList<WorkspaceHistoryEntry> selected)
    {
        var usage = InspectHistory(root);
        foreach (var entry in selected)
            if (!usage.Entries.Any(current => current.Key == entry.Key && current.Fingerprint == entry.Fingerprint))
                throw new IOException("历史记录在预览后已变化，请刷新列表。");
        long bytes = selected.Sum(entry => entry.StoredBytes);
        if (usage.Protected.Count != 0) return bytes;
        var keys = selected.Select(entry => entry.Key).ToHashSet();
        var remaining = usage.Entries.Where(entry => !keys.Contains(entry.Key)).SelectMany(entry => ReadRevision(root, entry.Key, false).Files)
            .Select(file => file.Hash).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var removed = selected.SelectMany(entry => ReadRevision(root, entry.Key, false).Files).Select(file => file.Hash).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (string hash in removed.Where(hash => !remaining.Contains(hash)))
            if (File.Exists(Block(root, hash))) bytes += new FileInfo(Block(root, hash)).Length;
        return bytes;
    }
    public StorageCleanupResult CleanHistoryBlocks(string root)
    {
        if (!Directory.Exists(History(root))) return new(0, 0, []);
        using var handle = new LordDeployment(root).AcquireStorageLock();
        RecoverDeletion(root);
        return Sweep(root);
    }
    private static StorageCleanupResult Sweep(string root)
    {
        var usage = InspectHistory(root);
        if (usage.Protected.Count > 0) return new(0, 0, usage.Protected);
        var live = usage.Entries.SelectMany(entry => ReadRevision(root, entry.Key, verify: true).Files).Select(file => file.Hash).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return CollectBlocks(Pool(root), live);
    }
    internal static StorageCleanupResult CollectBlocks(string directory, HashSet<string> live)
    {
        long bytes = 0;
        int count = 0;
        var protectedItems = new List<string>();
        if (!Directory.Exists(directory)) return new(0, 0, []);
        CheckNoLinks(directory);
        foreach (string path in Directory.EnumerateFileSystemEntries(directory))
        {
            string name = Path.GetFileName(path);
            if (live.Contains(name)) continue;
            try
            {
                if (!IsHash(name) || Directory.Exists(path) || HashFile(path) != name) { protectedItems.Add(name + "：未知或损坏的内容"); continue; }
                // Exclusive access prevents deleting a block another reader has open.
                long length;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Delete)) length = stream.Length;
                File.Delete(path);
                bytes += length;
                count++;
            }
            catch (Exception error) when (StorageError(error)) { protectedItems.Add(name + "：" + error.Message); }
        }
        return new(bytes, count, protectedItems);
    }
    private static void RecoverDeletion(string root)
    {
        string stage = Child(History(root), ".deleting");
        if (!Directory.Exists(stage)) return;
        string path = Child(stage, "deletion.json");
        if (!File.Exists(path) && !Directory.EnumerateFileSystemEntries(stage).Any()) { Directory.Delete(stage); return; }
        var journal = JsonSerializer.Deserialize<Deletion>(File.ReadAllText(path)) ?? throw new InvalidDataException("历史清理记录无效，请保留目录。");
        if (journal.Keys is null || journal.Inventory is null || journal.Keys.Distinct().Count() != journal.Keys.Length || journal.Inventory.Count != journal.Keys.Length)
            throw new InvalidDataException("历史清理记录无效。");
        foreach (string key in journal.Keys)
        {
            _ = RevisionPath(root, key);
            if (!journal.Inventory.TryGetValue(key, out var inventory) || !inventory.ContainsKey("revision.json")) throw new InvalidDataException("历史清理文件清单缺失。");
            string staged = Child(stage, key);
            foreach (var file in inventory)
                if (!IsHash(file.Value)) throw new InvalidDataException("历史清理文件指纹无效。"); else _ = Child(staged, file.Key);
            if (!Directory.Exists(staged)) continue;
            foreach (string file in LordWorkspaceSession.SafeFiles(staged))
                if (!inventory.TryGetValue(Path.GetRelativePath(staged, file).Replace('\\', '/'), out string? hash) || HashFile(file) != hash)
                    throw new IOException("历史清理副本已被外部修改，保留全部副本。\n" + file);
            if (!journal.Committed && inventory.Keys.Any(relative => !File.Exists(Child(staged, relative))))
                throw new IOException("历史回滚副本不完整，保留清理目录。");
        }
        foreach (string item in Directory.EnumerateFileSystemEntries(stage))
            if (Path.GetFileName(item) != "deletion.json" && !journal.Keys.Contains(Path.GetFileName(item))) throw new IOException("历史清理目录包含未知内容。");
        if (!journal.Committed)
            foreach (string key in journal.Keys)
            {
                string staged = Child(stage, key);
                if (!Directory.Exists(staged)) continue;
                string original = RevisionPath(root, key);
                if (Directory.Exists(original)) throw new IOException("历史回滚遇到冲突，请保留清理目录。");
                Directory.Move(staged, original);
            }
        else
            foreach (string key in journal.Keys)
            {
                string staged = Child(stage, key);
                if (Directory.Exists(staged)) DeleteTree(staged, stage);
            }
        File.Delete(path);
        Directory.Delete(stage);
    }
    internal static void DeleteTree(string directory, string parent)
    {
        string full = Path.GetFullPath(directory);
        if (!full.StartsWith(Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("清理路径越界。");
        CheckNoLinks(full);
        _ = LordWorkspaceSession.SafeFiles(full).ToArray();
        Directory.Delete(full, recursive: true);
    }
}
