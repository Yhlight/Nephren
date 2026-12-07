using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Nephren.Core;

public sealed record WorkspaceWrite(string Source, string Target, string Action);
public sealed record ArchivedWorkspaceFile(string Key, string Owner, string Path, string ContentPath, DateTime SavedUtc, string? Hash = null);
public sealed record WorkspaceOperationProgress(string Phase, int Completed = 0, int Total = 0);
public sealed record WorkspaceAudioIssue(WorkspaceFile File, WaveInspection Inspection);

/// <summary>Recoverable directory replacement. The journal is shared by all Nephren publishers.</summary>
public sealed class WorkspaceCommitService
{
    internal sealed record Target(string? Source, string Destination, string Slot, Dictionary<string, string> After);
    private sealed record Journal(int Version, string Name, string? OriginalName, bool Custom, bool Committed, Target[] Targets,
        string? ArchiveKey = null, DateTime? SavedUtc = null);
    private const string PendingName = ".nephren-workspace-pending";
    public Action<int>? CommitStep { get; set; }
    private sealed record CommitRequest(string DataDirectory, string? OriginalName, string Name, bool IsCustom,
        LordWorkspaceSnapshot Snapshot, IReadOnlyList<WorkspaceFile> Baseline);

    public IReadOnlyList<WorkspaceWrite> Preview(LordWorkspaceSession session) => session.Changes().Select(change =>
        new WorkspaceWrite(change.Path, TargetPath(session, change.Path), change.Description)).ToArray();

    private static string TargetPath(LordWorkspaceSession session, string relative)
    {
        if (!relative.StartsWith("lord/", StringComparison.Ordinal) && !relative.StartsWith("media/", StringComparison.Ordinal)) return session.TargetDirectory;
        string root = relative.StartsWith("lord/", StringComparison.Ordinal) ? session.TargetDirectory : new LordDeployment(session.DataDirectory).MediaDirectory(session.Name);
        return Path.Combine(root, relative[(relative.IndexOf('/') + 1)..]);
    }

    public void Commit(LordWorkspaceSession session, string? expectedTargetFingerprint = null)
    {
        var request = PrepareCommit(session);
        if (request is null) return;
        session.VerifyWorkingCopy(request.Snapshot);
        CompleteCommit(session, request, CommitPrepared(request, expectedTargetFingerprint, null));
    }

    public async Task CommitAsync(LordWorkspaceSession session, string? expectedTargetFingerprint = null,
        IProgress<WorkspaceOperationProgress>? progress = null)
    {
        var request = PrepareCommit(session);
        if (request is null) return;
        var cleanupError = await Task.Run(() =>
        {
            progress?.Report(new("核对工作副本"));
            session.VerifyWorkingCopy(request.Snapshot);
            return CommitPrepared(request, expectedTargetFingerprint, progress);
        });
        // Await resumes on the caller's context. No UI-facing session notifications occur on the worker.
        CompleteCommit(session, request, cleanupError);
    }

    private static CommitRequest? PrepareCommit(LordWorkspaceSession session)
    {
        session.RetryStaging();
        if (session.PendingState.Length != 0) throw new InvalidOperationException("请先处理尚未提交的输入或绘图草稿。");
        return !session.IsDirty ? null : new(session.DataDirectory, session.OriginalName, session.Name, session.IsCustom,
            session.CaptureSnapshot() with { Files = Array.AsReadOnly(session.Snapshot.Files.ToArray()) }, session.Baseline.ToArray());
    }

    private static void CompleteCommit(LordWorkspaceSession session, CommitRequest request, Exception? cleanupError)
    {
        session.AcceptCommitted(request.Snapshot);
        if (cleanupError is not null) throw new IOException("作品已保存，但旧版本整理未完成。请保留事务记录，下次写入时将重试整理。", cleanupError);
    }

    private Exception? CommitPrepared(CommitRequest session, string? expectedTargetFingerprint, IProgress<WorkspaceOperationProgress>? progress)
    {
        var snapshot = session.Snapshot;
        progress?.Report(new("检查文件与输出目标"));
        ValidateDocuments(snapshot, complete: false);
        var deployment = new LordDeployment(session.DataDirectory);
        using var publicationLock = deployment.AcquireWorkspaceLock();
        if (expectedTargetFingerprint is not null && TargetFingerprint(session.DataDirectory, session.Name) != expectedTargetFingerprint)
            throw new IOException("输出目标在预览后已变化，请重新打开输出预览。当前作品仍保留。");
        CheckBaseline(session.DataDirectory, session.OriginalName, session.IsCustom, session.Baseline);
        string pending = Path.Combine(session.DataDirectory, PendingName);
        if (Directory.Exists(pending)) throw new IOException("仍有上次写入需要恢复。");
        var targets = new List<Target>();
        foreach (string kind in session.IsCustom ? new[] { "lord", "media" } : new[] { "lord" })
        {
            string root = kind == "lord" ? session.IsCustom ? "CustomLords" : "ExtendedLords" : "CustomMedia";
            string? source = session.OriginalName is null ? null : root + "/" + session.OriginalName;
            string destination = root + "/" + session.Name;
            string path = ResolveTarget(session.DataDirectory, destination);
            if ((source is null || !source.Equals(destination, StringComparison.OrdinalIgnoreCase)) && (Directory.Exists(path) || File.Exists(path)))
                throw new IOException($"目标名称已经存在，请为作品选择另一个名称。\n{path}");
            var files = snapshot.Files.Where(file => file.Path.StartsWith(kind + "/", StringComparison.Ordinal)).ToDictionary(
                file => file.Path[(kind.Length + 1)..], file => file.Hash, StringComparer.OrdinalIgnoreCase);
            targets.Add(new(source, destination, kind, files));
        }
        var journal = new Journal(2, session.Name, session.OriginalName, session.IsCustom, false, targets.ToArray());
        try
        {
            Directory.CreateDirectory(pending);
            AtomicFile.WriteText(Path.Combine(pending, "owner"), "Nephren workspace v2");
            int prepared = 0;
            foreach (var target in targets)
            {
                string after = Path.Combine(pending, "after", target.Slot);
                Directory.CreateDirectory(after);
                foreach (var (relative, hash) in target.After)
                {
                    string output = SafeChild(after, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                    AtomicFile.WriteBytes(output, snapshot.Read(new(Guid.Empty, target.Slot + "/" + relative, hash)));
                    progress?.Report(new("准备文件", ++prepared, snapshot.Files.Count));
                }
            }
            WriteJournal(pending, journal);
            int step = 0;
            foreach (var target in targets)
            {
                progress?.Report(new("提交目录", step, targets.Count * 2));
                string? original = target.Source is null ? null : ResolveTarget(session.DataDirectory, target.Source);
                string before = Path.Combine(pending, "before", target.Slot);
                if (original is not null && Directory.Exists(original))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(before)!);
                    Directory.Move(original, before);
                }
                CommitStep?.Invoke(++step);
                string destination = ResolveTarget(session.DataDirectory, target.Destination);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                Directory.Move(Path.Combine(pending, "after", target.Slot), destination);
                CommitStep?.Invoke(++step);
            }
            journal = journal with { Committed = true, ArchiveKey = Guid.NewGuid().ToString("N"), SavedUtc = DateTime.UtcNow };
            WriteJournal(pending, journal);
        }
        catch
        {
            RecoverUnderLock(session.DataDirectory);
            throw;
        }
        try { RecoverUnderLock(session.DataDirectory); }
        catch (Exception cleanupError) { return cleanupError; }
        progress?.Report(new("保存完成"));
        return null;
    }

    private static void CheckBaseline(LordWorkspaceSession session) => CheckBaseline(session.DataDirectory, session.OriginalName, session.IsCustom, session.Baseline);

    private static void CheckBaseline(string dataDirectory, string? originalName, bool custom, IReadOnlyList<WorkspaceFile> baseline)
    {
        if (originalName is null) return;
        var deployment = new LordDeployment(dataDirectory);
        foreach (string kind in custom ? new[] { "lord", "media" } : new[] { "lord" })
        {
            string directory = kind == "lord" ? deployment.Destination(originalName, custom) : deployment.MediaDirectory(originalName);
            var expected = baseline.Where(file => file.Path.StartsWith(kind + "/", StringComparison.Ordinal))
                .ToDictionary(file => file.Path[(kind.Length + 1)..], file => file.Hash, StringComparer.OrdinalIgnoreCase);
            if (kind == "lord" && !Directory.Exists(directory) || !SameHashes(Hashes(directory), expected))
                throw new IOException($"原作品已在外部更改。当前修改仍在工作副本中，请重新载入或另存为新领主。\n{directory}");
        }
    }

    public static bool HasExternalChanges(LordWorkspaceSession session)
    {
        try
        {
            CheckBaseline(session);
            if (session.OriginalName is null || !session.Name.Equals(session.OriginalName,StringComparison.OrdinalIgnoreCase))
            {
                string media = new LordDeployment(session.DataDirectory).MediaDirectory(session.Name);
                return Directory.Exists(session.TargetDirectory) || File.Exists(session.TargetDirectory) ||
                    session.IsCustom && (Directory.Exists(media) || File.Exists(media));
            }
            return false;
        }
        catch (IOException) { return true; }
    }

    public static void Recover(string dataDirectory)
    {
        using var publicationLock = new LordDeployment(dataDirectory).AcquireWorkspaceLock();
    }

    internal static void RecoverUnderLock(string root)
    {
        string pending = Path.Combine(root, PendingName);
        if (!Directory.Exists(pending)) return;
        if (File.GetAttributes(pending).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("写入暂存目录不能指向外部位置。");
        string manifest = Path.Combine(pending, "transaction.json");
        if (!File.Exists(Path.Combine(pending, "owner"))) throw new IOException("写入暂存目录来源不明，请保留目录并检查。");
        if (!File.Exists(manifest)) { DeleteOwnedTree(pending, root); return; }
        var journal = JsonSerializer.Deserialize<Journal>(File.ReadAllText(manifest)) ?? throw new InvalidDataException("作品写入记录无效。");
        if (journal.Version != 2 || journal.Targets.Length is < 1 or > 2) throw new InvalidDataException("作品写入记录版本或目标无效。");
        foreach (var target in journal.Targets)
        {
            _ = ResolveTarget(root, target.Destination);
            if (target.Source is not null) _ = ResolveTarget(root, target.Source);
            if (target.Slot is not ("lord" or "media")) throw new InvalidDataException("作品写入记录的槽位无效。");
            foreach (var pair in target.After)
            {
                _ = SafeChild(pending, pair.Key);
                if (pair.Value.Length != 64 || !pair.Value.All(char.IsAsciiHexDigit)) throw new InvalidDataException("作品写入记录的指纹无效。");
            }
        }
        if (journal.Committed)
        {
            string before = Path.Combine(pending, "before");
            if (Directory.Exists(before))
            {
                if (journal.ArchiveKey is null)
                {
                    journal = journal with { ArchiveKey = Guid.NewGuid().ToString("N"), SavedUtc = File.GetLastWriteTimeUtc(manifest) };
                    WriteJournal(pending, journal);
                }
                WorkspaceStorageService.Archive(root, journal.ArchiveKey, journal.Name, journal.OriginalName,
                    journal.Custom, journal.SavedUtc ?? DateTime.UtcNow, journal.Targets, before);
            }
        }
        else
        {
            foreach (var target in journal.Targets.Reverse())
            {
                string destination = ResolveTarget(root, target.Destination);
                string after = Path.Combine(pending, "after", target.Slot);
                string before = Path.Combine(pending, "before", target.Slot);
                if (!Directory.Exists(after) && Directory.Exists(destination))
                {
                    if (!SameHashes(Hashes(destination), target.After))
                        throw new IOException($"中断写入的目标已被外部修改，恢复已停止，所有副本仍保留。\n{destination}\n{pending}");
                    Directory.CreateDirectory(Path.GetDirectoryName(after)!);
                    Directory.Move(destination, after);
                }
                if (Directory.Exists(before) && target.Source is { } source)
                {
                    string original = ResolveTarget(root, source);
                    if (Directory.Exists(original) || File.Exists(original)) throw new IOException("恢复原目录时遇到同名冲突，请保留暂存目录。\n" + original);
                    Directory.Move(before, original);
                }
            }
        }
        DeleteOwnedTree(pending, root);
    }

    public void ExportZip(LordWorkspaceSnapshot snapshot, string path)
    {
        if (!snapshot.IsCustom) throw new InvalidDataException("请先创建自定义领主，再导出完整领主 ZIP。");
        ValidateDocuments(snapshot, complete: true);
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            long total = 0;
            int count = 0;
            foreach (var file in snapshot.Files)
            {
                string[] parts = file.Path.Split('/');
                if (parts.Length != 2 || !(parts[0] == "lord" ? IsGameLordFile(parts[1]) || CastleDocument.IsCompanion(parts[1]) : CustomLordMedia.IsMediaFile(parts[1]))) continue;
                byte[] bytes = snapshot.Read(file);
                if (++count > 512 || (total += bytes.Length) > 128 * 1024 * 1024) throw new InvalidDataException("领主 ZIP 超出容量。");
                string prefix = parts[0] == "lord" ? "CustomLords" : "CustomMedia";
                using var output = zip.CreateEntry($"{prefix}/{snapshot.Name}/{parts[1]}", CompressionLevel.Optimal).Open();
                output.Write(bytes);
            }
        }
        AtomicFile.WriteBytes(path, memory.GetBuffer().AsSpan(0, (int)memory.Length), overwrite: true);
    }

    public Task ExportZipAsync(LordWorkspaceSnapshot snapshot, string path, IProgress<WorkspaceOperationProgress>? progress = null) => Task.Run(() =>
    {
        progress?.Report(new("检查并压缩作品"));
        ExportZip(snapshot, path);
        progress?.Report(new("导出完成"));
    });

    public Task<string> DeployAsync(LordWorkspaceSnapshot snapshot, string dataDirectory, string name, bool replaceExisting = false,
        string? expectedTargetFingerprint = null, IProgress<WorkspaceOperationProgress>? progress = null) => Task.Run(() =>
    {
        progress?.Report(new("检查并输出领主"));
        string destination = Deploy(snapshot, dataDirectory, name, replaceExisting, expectedTargetFingerprint);
        progress?.Report(new("输出完成"));
        return destination;
    });

    public static IReadOnlyList<WorkspaceAudioIssue> InspectAudio(LordWorkspaceSnapshot snapshot) => snapshot.Files
        .Where(file => file.Path.StartsWith("media/", StringComparison.Ordinal) && CustomLordMedia.Audio.Contains(file.Path[6..], StringComparer.OrdinalIgnoreCase))
        .Select(file => new WorkspaceAudioIssue(file, WaveInspection.Inspect(snapshot.Read(file))))
        .Where(issue => issue.Inspection.Status != WaveStatus.Standard).ToArray();

    public string Deploy(LordWorkspaceSnapshot snapshot, string dataDirectory, string name, bool replaceExisting = false, string? expectedTargetFingerprint = null)
    {
        snapshot = snapshot with { Files = snapshot.Files.Where(file => !CastleDocument.IsCompanion(file.Path)).ToArray() };
        ValidateForPublication(snapshot);
        var deployment = new LordDeployment(dataDirectory);
        string destination = deployment.Destination(name, true);
        string temporary=Directory.CreateTempSubdirectory("nephren-output-").FullName;
        bool clean=false;
        try
        {
            if (Directory.Exists(destination) && replaceExisting)
            {
                using var target = LordWorkspaceSession.Open(dataDirectory, new(name, true, destination),temporary);
                try { target.ReplaceContents(snapshot); Commit(target, expectedTargetFingerprint); clean=true; }
                catch { target.Discard(); clean=true; throw; }
                return destination;
            }
            using var copy = LordWorkspaceSession.Clone(dataDirectory, snapshot, name,temporary);
            try { ValidateDocuments(copy.CaptureSnapshot(), complete: true); Commit(copy, expectedTargetFingerprint); clean=true; }
            catch { copy.Discard(); clean=true; throw; }
            return copy.TargetDirectory;
        }
        finally
        {
            if(clean)
                try { WorkspaceStorageService.DeleteTree(temporary,System.IO.Path.GetTempPath()); }
                catch(Exception error) when(error is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.TraceWarning("清理输出临时工作区："+error.Message); }
        }
    }

    public static string TargetFingerprint(string root, string name)
    {
        var deployment = new LordDeployment(root);
        var parts = new List<string>();
        foreach (string directory in new[] { deployment.Destination(name, true), deployment.MediaDirectory(name) })
        {
            parts.Add(Directory.Exists(directory) ? "directory" : File.Exists(directory) ? "file" : "missing");
            parts.AddRange(Hashes(directory).OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase).Select(pair => pair.Key + ":" + pair.Value));
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", parts))));
    }

    public static IReadOnlyList<ArchivedWorkspaceFile> ArchivedFiles(string root, string owner)
        => WorkspaceStorageService.ArchivedFiles(root, owner);

    public static byte[] ReadArchivedFile(ArchivedWorkspaceFile file)
    {
        WorkspaceStorageService.CheckNoLinks(file.ContentPath);
        byte[] bytes = File.ReadAllBytes(file.ContentPath);
        if (file.Hash is not null && Convert.ToHexString(SHA256.HashData(bytes)) != file.Hash)
            throw new InvalidDataException("历史文件已损坏，恢复已停止。请保留历史目录。");
        return bytes;
    }

    public static IReadOnlyDictionary<string, byte[]?> ReadArchivedFileSet(string dataRoot, ArchivedWorkspaceFile file, string? targetPath = null)
    {
        targetPath ??= file.Path;
        var files = new Dictionary<string, byte[]?> { [targetPath] = ReadArchivedFile(file) };
        if (!file.Path.EndsWith(".aivjson", StringComparison.OrdinalIgnoreCase)) return files;
        var entry = WorkspaceStorageService.InspectHistory(dataRoot).Entries.FirstOrDefault(entry => entry.Key == file.Key)
            ?? throw new IOException("历史版本已变化，请刷新后重试。");
        var companion = WorkspaceStorageService.RevisionFiles(dataRoot, entry).FirstOrDefault(other => other.Path.Equals(CastleDocument.CompanionPath(file.Path), StringComparison.OrdinalIgnoreCase));
        files[CastleDocument.CompanionPath(targetPath)] = companion is null ? null : ReadArchivedFile(companion);
        return files;
    }

    public static void ValidateForPublication(LordWorkspaceSnapshot snapshot) => ValidateDocuments(snapshot, complete: true);

    internal static void ValidateDocuments(LordWorkspaceSnapshot snapshot, bool complete)
    {
        int lords = 0, castles = 0;
        foreach (var file in snapshot.Files)
        {
            if (file.Path.StartsWith("lord/", StringComparison.Ordinal))
            {
                if (CastleDocument.IsCompanion(file.Path))
                {
                    if (!snapshot.Files.Any(other => other.Path.Equals(file.Path[..^CastleDocument.CompanionExtension.Length], StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidDataException("蓝图资料缺少对应蓝图。\n" + file.Path);
                    GameDocument.CheckJsonSize(snapshot.Read(file).Length, file.Path);
                    continue;
                }
                if (file.Path.EndsWith(".lordjson", StringComparison.OrdinalIgnoreCase) || file.Path.EndsWith(".aivjson", StringComparison.OrdinalIgnoreCase))
                {
                    if (!WorkspaceStorageService.IsHash(file.Hash)) throw new InvalidDataException("暂存内容指纹无效。");
                    GameDocument.CheckJsonSize(new FileInfo(Path.Combine(snapshot.BlobDirectory, file.Hash)).Length, file.Path);
                }
                if (file.Path.EndsWith(".lordjson", StringComparison.OrdinalIgnoreCase)) { LordDocument.Parse(snapshot.ReadText(file)).EnsurePublishable(file.Path); lords++; }
                else if (file.Path.EndsWith(".aivjson", StringComparison.OrdinalIgnoreCase)) { CastleDocument.Parse(snapshot.ReadText(file)).EnsurePublishable(file.Path); castles++; }
                else if (file.Path.Equals("lord/Avatar.png", StringComparison.OrdinalIgnoreCase))
                    _ = LordDeployment.ReadAvatar(Path.Combine(snapshot.BlobDirectory, file.Hash));
            }
            else if (file.Path.StartsWith("media/", StringComparison.Ordinal) && CustomLordMedia.IsMediaFile(file.Path[6..]))
                CustomLordMedia.ValidateAsset(file.Path[6..], snapshot.Read(file), requireStandardWave: complete);
        }
        if (complete && (lords == 0 || castles == 0)) throw new InvalidDataException("完整领主至少需要一份有效行为配置和一份有效蓝图。");
    }

    private static bool IsGameLordFile(string name) => name.EndsWith(".lordjson", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".aivjson", StringComparison.OrdinalIgnoreCase) || name.Equals("Avatar.png", StringComparison.OrdinalIgnoreCase);

    private static Dictionary<string, string> Hashes(string directory)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(directory)) return result;
        foreach (string file in LordWorkspaceSession.SafeFiles(directory))
        {
            using var input = File.OpenRead(file);
            result.Add(Path.GetRelativePath(directory, file).Replace('\\', '/'), Convert.ToHexString(SHA256.HashData(input)));
        }
        return result;
    }

    private static bool SameHashes(Dictionary<string, string> left, Dictionary<string, string> right) =>
        left.Count == right.Count && left.All(pair => right.GetValueOrDefault(pair.Key) == pair.Value);

    private static string ResolveTarget(string root, string relative)
    {
        string[] parts = relative.Split('/');
        if (parts.Length != 2 || parts[0] is not ("CustomLords" or "ExtendedLords" or "CustomMedia")) throw new InvalidDataException("写入目标目录无效。");
        var deployment = new LordDeployment(root);
        return parts[0] == "CustomMedia" ? deployment.MediaDirectory(parts[1]) : deployment.Destination(parts[1], parts[0] == "CustomLords");
    }

    private static string SafeChild(string root, string relative)
    {
        string[] parts = relative.Replace('\\', '/').Split('/');
        if (parts.Any(part => part is "" or "." or ".." || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)) throw new InvalidDataException("文件路径无效。");
        return Path.Combine([root, .. parts]);
    }

    private static void WriteJournal(string pending, Journal journal) => AtomicFile.WriteText(Path.Combine(pending, "transaction.json"), JsonSerializer.Serialize(journal), overwrite: true);

    private static void DeleteOwnedTree(string directory, string root)
    {
        string full = Path.GetFullPath(directory);
        string relative = Path.GetRelativePath(Path.GetFullPath(root), full);
        if (relative != PendingName) throw new IOException("拒绝清理不属于此提交的目录。");
        // Validate links before recursively removing only this transaction's staging directory.
        _ = LordWorkspaceSession.SafeFiles(full).ToArray();
        Directory.Delete(full, recursive: true);
    }
}
