using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Nephren.Core;

public sealed record WorkspaceFile(Guid Id, string Path, string Hash);
public sealed record WorkspaceChange(Guid Id, string Path, string Description);
public sealed record LordWorkspaceSnapshot(Guid Id, string Name, bool IsCustom, IReadOnlyList<WorkspaceFile> Files, string BlobDirectory)
{
    public byte[] Read(WorkspaceFile file)
    {
        if (file.Hash.Length != 64 || !file.Hash.All(char.IsAsciiHexDigit)) throw new InvalidDataException("暂存内容指纹无效。");
        byte[] bytes = File.ReadAllBytes(System.IO.Path.Combine(BlobDirectory, file.Hash));
        if (Convert.ToHexString(SHA256.HashData(bytes)) != file.Hash) throw new InvalidDataException("暂存内容已损坏，请保留工作副本并重新导入原文件。");
        return bytes;
    }
    public string ReadText(WorkspaceFile file)
    {
        using var reader = new StreamReader(new MemoryStream(Read(file)), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }
    internal GameDocument ReadDocument(WorkspaceFile file)
    {
        if (file.Path.EndsWith(".lordjson", StringComparison.OrdinalIgnoreCase)) return LordDocument.Parse(ReadText(file));
        if (!file.Path.EndsWith(".aivjson", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("请选择行为或城堡文件。");
        var castle = CastleDocument.Parse(ReadText(file));
        var companion = Files.FirstOrDefault(item => item.Path.Equals(CastleDocument.CompanionPath(file.Path), StringComparison.OrdinalIgnoreCase));
        if (companion is not null) castle.AttachCompanionBytes(Read(companion));
        return castle;
    }
}
public sealed record WorkspaceRecovery(string Directory, string Name, DateTime UpdatedUtc);
public sealed class WorkspaceReloadEventArgs(bool preserveDrafts,bool reloadPendingState=false) : EventArgs
{
    public bool PreserveDrafts { get; } = preserveDrafts;
    public bool ReloadPendingState { get; } = reloadPendingState;
}

/// <summary>A lord's editable copy. Only WorkspaceCommitService writes back to the source library.</summary>
public sealed partial class LordWorkspaceSession : IDisposable
{
    public const int RecoveryFormatVersion = 3;
    private sealed record RecoveryState(string Name, WorkspaceFile[] Files);
    private sealed record RecoveryExtra(string Path, string Hash);
    private sealed record Checkpoint(int Version, Guid Id, string DataDirectory, string? OriginalName, bool IsCustom,
        string Name, WorkspaceFile[] Baseline, WorkspaceFile[] Files, string PendingState, bool IsNew,
        RecoveryState[]? History = null, int Revision = 0, RecoveryExtra[]? Extras = null, string? WriterVersion = null);
    private RecoveryExtra[] recoveryExtras = [];
    private readonly List<LordWorkspaceSnapshot> history = [];
    private readonly Dictionary<Guid, GameDocument> documents = [];
    private readonly Dictionary<GameDocument, Guid> documentIds = [];
    private readonly Dictionary<string, Guid> fileIds = new(StringComparer.OrdinalIgnoreCase);
    private WorkspaceFile[] baseline = [];
    private int revision;
    private bool restoring;
    private bool disposed;
    private string pendingState = "";
    private readonly FileStream lease;

    private LordWorkspaceSession(string dataDirectory, string name, bool custom, string cacheDirectory)
    {
        DataDirectory = System.IO.Path.GetFullPath(dataDirectory);
        CacheDirectory = System.IO.Path.GetFullPath(cacheDirectory);
        Directory.CreateDirectory(CacheDirectory);
        lease = new FileStream(System.IO.Path.Combine(CacheDirectory, "session.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Delete);
        Name = name;
        IsCustom = custom;
        Id = Guid.NewGuid();
        Directory.CreateDirectory(BlobDirectory);
        WorkingDeployment = new LordDeployment(System.IO.Path.Combine(CacheDirectory, "working"));
        _ = WorkingDeployment.Destination(name, custom);
    }

    public Guid Id { get; private set; }
    public string DataDirectory { get; }
    public string CacheDirectory { get; }
    public string BlobDirectory => System.IO.Path.Combine(CacheDirectory, "blobs");
    public string Name { get; private set; }
    public string? OriginalName { get; private set; }
    public bool IsCustom { get; }
    public bool IsNew { get; private set; }
    public LordDeployment WorkingDeployment { get; }
    public LocalLord Owner => new(Name, IsCustom, WorkingDeployment.Destination(Name, IsCustom));
    public string TargetDirectory => new LordDeployment(DataDirectory).Destination(Name, IsCustom);
    public IReadOnlyList<WorkspaceFile> Baseline => baseline;
    public LordWorkspaceSnapshot Snapshot => CaptureSnapshot();
    public bool CanUndo => HasUnstagedChanges || revision > 0;
    public bool CanRedo => revision + 1 < history.Count;
    public bool IsDirty => HasUnstagedChanges || IsNew || OriginalName is not null && Name != OriginalName || !Equivalent(Current.Files, baseline) || pendingState.Length != 0;
    public string PendingState => pendingState;
    public event EventHandler? Changed;
    public event EventHandler<WorkspaceReloadEventArgs>? Reloaded;
    private LordWorkspaceSnapshot Current => history[revision];

    public static string DefaultCacheRoot => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Nephren", "workspaces");

    public static LordWorkspaceSession Open(string dataDirectory, LocalLord owner, string? cacheRoot = null)
    {
        if (!Directory.Exists(owner.Directory)) throw new DirectoryNotFoundException("领主目录已不存在，请刷新资源库。");
        var session = Make(dataDirectory, owner.Name, owner.IsCustom, cacheRoot);
        session.OriginalName = owner.Name;
        CopyTree(owner.Directory, session.Owner.Directory);
        if (owner.IsCustom)
            CopyTree(new LordDeployment(dataDirectory).MediaDirectory(owner.Name), session.WorkingDeployment.MediaDirectory(owner.Name));
        session.Initialize();
        return session;
    }

    public static LordWorkspaceSession Create(string dataDirectory, string name, LordDocument lord, CastleDocument castle,
        string? avatar = null, string? cacheRoot = null)
    {
        var session = Make(dataDirectory, name, true, cacheRoot);
        session.WorkingDeployment.CreateCustom(name, lord, castle, avatar);
        session.IsNew = true;
        session.Initialize();
        session.baseline = [];
        session.SaveCheckpoint();
        return session;
    }

    public static LordWorkspaceSession CreateExtension(string dataDirectory, LordIdentity identity, string? cacheRoot = null)
    {
        if (!GameLibrary.Lords.Any(lord => lord.Id == identity.Id && lord.Directory == identity.Directory)) throw new InvalidDataException("无法识别原版领主身份。");
        var session = Make(dataDirectory, identity.Directory, false, cacheRoot);
        try
        {
            Directory.CreateDirectory(session.Owner.Directory);
            session.IsNew = true;
            session.Initialize(); session.baseline = []; session.SaveCheckpoint();
            return session;
        }
        catch { session.Dispose(); throw; }
    }

    public static LordWorkspaceSession Import(string dataDirectory, string archive, string? cacheRoot = null)
    {
        string cache = NewCache(cacheRoot);
        var staging = new LordDeployment(System.IO.Path.Combine(cache, "working"));
        string installed = staging.ImportZip(archive);
        var session = new LordWorkspaceSession(dataDirectory, System.IO.Path.GetFileName(installed), true, cache) { IsNew = true };
        session.Initialize();
        session.baseline = [];
        session.SaveCheckpoint();
        return session;
    }

    public static LordWorkspaceSession Clone(string dataDirectory, LordWorkspaceSnapshot snapshot, string name, string? cacheRoot = null)
    {
        var session = Make(dataDirectory, name, true, cacheRoot);
        foreach (var file in snapshot.Files.Where(file => !file.Path.EndsWith(".data", StringComparison.OrdinalIgnoreCase) &&
                     !file.Path.EndsWith(".ldata", StringComparison.OrdinalIgnoreCase)))
            session.WriteWorking(file.Path, snapshot.Read(file));
        session.IsNew = true;
        session.Initialize();
        session.baseline = [];
        session.SaveCheckpoint();
        return session;
    }

    public static LordWorkspaceSession FromArchived(string dataDirectory, ArchivedCustomLord archived, string name, string? cacheRoot = null)
    {
        if (!Guid.TryParseExact(archived.Key, "N", out _)) throw new InvalidDataException("恢复记录无效。");
        _ = new LordDeployment(dataDirectory).Destination(archived.Name,true);
        string source = System.IO.Path.Combine(dataDirectory, ".nephren-trash", archived.Key);
        WorkspaceStorageService.CheckNoLinks(source);
        string lord = System.IO.Path.Combine(source, "CustomLords", archived.Name);
        if (!Directory.Exists(lord)) throw new DirectoryNotFoundException("找不到领主恢复记录。");
        var session = Make(dataDirectory, name, true, cacheRoot);
        try
        {
            CopyTree(lord, session.Owner.Directory);
            CopyTree(System.IO.Path.Combine(source, "CustomMedia", archived.Name), session.WorkingDeployment.MediaDirectory(name));
            session.IsNew = true;
            session.Initialize();
            session.baseline = [];
            session.SaveCheckpoint();
            return session;
        }
        catch { session.lease.Dispose(); WorkspaceStorageService.DeleteTree(session.CacheDirectory,cacheRoot ?? DefaultCacheRoot); throw; }
    }

    private static LordWorkspaceSession Make(string root, string name, bool custom, string? cacheRoot) => new(root, name, custom, NewCache(cacheRoot));
    private static string NewCache(string? root)
    {
        string path = System.IO.Path.Combine(root ?? DefaultCacheRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private void Initialize()
    {
        var snapshot = Scan();
        baseline = snapshot.Files.ToArray();
        history.Add(snapshot);
        SaveCheckpoint();
    }

    public LordWorkspaceSnapshot CaptureSnapshot()
    {
        if (issuedSnapshots.Count == 0 || !issuedSnapshots[^1].TryGetTarget(out var last) || !ReferenceEquals(last, Current))
            issuedSnapshots.Add(new(Current));
        return Current;
    }

    public GameDocument OpenDocument(string path)
    {
        string relative = RelativePath(path);
        if (CastleDocument.IsCompanion(relative)) throw new InvalidDataException("蓝图资料随对应蓝图打开。");
        var file = Current.Files.FirstOrDefault(file => file.Path.Equals(relative, StringComparison.OrdinalIgnoreCase))
            ?? throw new FileNotFoundException("工作副本中没有此文件。", path);
        if (documents.TryGetValue(file.Id, out var existing)) return existing;
        GameDocument document = relative.EndsWith(".lordjson", StringComparison.OrdinalIgnoreCase)
            ? LordDocument.Load(Resolve(relative)) : CastleDocument.Load(Resolve(relative));
        documents.Add(file.Id, document);
        documentIds.Add(document, file.Id);
        document.Changed += DocumentChanged;
        return document;
    }

    public CastleComparisonSnapshot? SavedCastleComparison(string path)
    {
        string relative = RelativePath(path);
        var current = Current.Files.FirstOrDefault(file => file.Path.Equals(relative, StringComparison.OrdinalIgnoreCase));
        var saved = baseline.FirstOrDefault(file => file.Id == current?.Id);
        if (saved is null) return null;
        var document = CastleDocument.Parse(Current.ReadText(saved));
        var companion = baseline.FirstOrDefault(file => file.Path.Equals(CastleDocument.CompanionPath(saved.Path), StringComparison.OrdinalIgnoreCase));
        if (companion is not null) document.AttachCompanion(Current.ReadText(companion));
        return document.CaptureComparison();
    }

    private void DocumentChanged(object? sender, EventArgs e)
    {
        if (restoring || sender is not GameDocument document || !documentIds.TryGetValue(document, out Guid id)) return;
        var file = Current.Files.FirstOrDefault(file => file.Id == id);
        if (file is null) return;
        StageDocument(id);
    }

    public void SetPendingState(string state)
    {
        if (state == pendingState) return;
        pendingState = state;
        try { SaveCheckpoint(); }
        finally { Changed?.Invoke(this, EventArgs.Empty); }
    }

    public void Capture(string description)
    {
        if (restoring || disposed) return;
        RetryStaging();
        Record(Scan(),pendingState.Length>0 ? new(pendingState,pendingState) : null);
    }

    /// <summary>Records known changes without reading unrelated media. Capture performs an explicit full rescan.</summary>
    public void CaptureFiles(IEnumerable<string> relativePaths)=>CaptureFilesCore(relativePaths,false);
    private void CaptureFilesCore(IEnumerable<string> relativePaths,bool includeEditorState)
    {
        if (restoring || disposed) return;
        RetryStaging();
        var files = Current.Files.ToDictionary(file => file.Path, StringComparer.OrdinalIgnoreCase);
        foreach (string relative in relativePaths.Select(path => RelativePath(Resolve(path))).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string fullPath = Resolve(relative);
            files.Remove(relative);
            if (File.Exists(fullPath)) files[relative] = ScanFile(relative, fullPath);
        }
        Record(new(Id, Name, IsCustom, files.Values.OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase).ToArray(), BlobDirectory),includeEditorState ? new(pendingState,pendingState) : null);
    }

    private void Record(LordWorkspaceSnapshot next,EditorTransition? transition=null)
    {
        if (history.Count != 0 && next.Name == Current.Name && Equivalent(next.Files, Current.Files) && (transition is null || transition.Before==transition.After)) return;
        SaveCheckpoint(next,transition);
        history.RemoveRange(revision + 1, Math.Max(0, history.Count - revision - 1));
        history.Add(next);
        if(transition is not null) editorHistory[next]=transition;
        if (history.Count > 65) history.RemoveAt(0);
        revision = history.Count - 1;
        PruneEditorHistory();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public IReadOnlyList<WorkspaceChange> Changes()
    {
        var result = new List<WorkspaceChange>();
        if (IsNew) result.Add(new(Id, Name, "新领主，尚未保存"));
        else if (OriginalName is not null && Name != OriginalName) result.Add(new(Id, Name, $"领主改名：{OriginalName} → {Name}"));
        static bool EditorFile(string path) => CastleDocument.IsCompanion(path) || path.Contains(".nephren-blueprint.unbound-", StringComparison.OrdinalIgnoreCase);
        var before = baseline.Where(file => !EditorFile(file.Path)).ToDictionary(file => file.Id);
        foreach (var file in Current.Files.Where(file => !EditorFile(file.Path)))
        {
            if (!before.Remove(file.Id, out var original)) result.Add(new(file.Id, file.Path, "新增"));
            else if (original.Path != file.Path) result.Add(new(file.Id, file.Path, $"改名：{original.Path} → {file.Path}"));
            else if (original.Hash != file.Hash) result.Add(new(file.Id, file.Path, "修改"));
            else if (file.Path.EndsWith(".aivjson", StringComparison.OrdinalIgnoreCase) &&
                baseline.FirstOrDefault(other => other.Path.Equals(CastleDocument.CompanionPath(original.Path), StringComparison.OrdinalIgnoreCase))?.Hash !=
                Current.Files.FirstOrDefault(other => other.Path.Equals(CastleDocument.CompanionPath(file.Path), StringComparison.OrdinalIgnoreCase))?.Hash)
                result.Add(new(file.Id, file.Path, "施工阶段或书签修改"));
        }
        result.AddRange(before.Values.Select(file => new WorkspaceChange(file.Id, file.Path, "移除")));
        result.AddRange(StagingIssues.Select(issue => new WorkspaceChange(issue.FileId ?? Id, issue.Path, "尚未暂存：" + issue.Message)));
        return result;
    }

    public string AddDocument(GameDocument document, string fileName)
    {
        RetryStaging();
        string extension = document is LordDocument ? ".lordjson" : ".aivjson";
        string leaf = UniqueName("lord/" + EnsureExtension(fileName, extension));
        WritePairedSet(document.StorageFiles(leaf).ToDictionary(pair => pair.Key, pair => (byte[]?)pair.Value));
        return Resolve(leaf);
    }

    public string CopyFile(string path)
    {
        RetryStaging();
        string relative = RelativePath(path);
        string name = System.IO.Path.GetFileNameWithoutExtension(relative) + " 副本" + System.IO.Path.GetExtension(relative);
        string target = UniqueName("lord/" + name);
        var copies = new Dictionary<string, byte[]?> { [target] = File.ReadAllBytes(Resolve(relative)) };
        if (File.Exists(Resolve(CastleDocument.CompanionPath(relative)))) copies[CastleDocument.CompanionPath(target)] = File.ReadAllBytes(Resolve(CastleDocument.CompanionPath(relative)));
        WritePairedSet(copies);
        return Resolve(target);
    }

    public string RenameFile(string path, string name)
    {
        RetryStaging();
        string relative = RelativePath(path);
        if (!relative.StartsWith("lord/", StringComparison.Ordinal)) throw new InvalidDataException("请在媒体槽位管理素材。");
        name = EnsureExtension(name, System.IO.Path.GetExtension(relative));
        string target = "lord/" + name;
        if (relative == target) return Resolve(relative);
        if (!relative.Equals(target, StringComparison.OrdinalIgnoreCase) && File.Exists(Resolve(target)))
            throw new IOException("同名文件已存在。");
        Guid id = fileIds[relative];
        var renamed = new Dictionary<string, byte[]?> { [relative] = null, [target] = File.ReadAllBytes(Resolve(relative)) };
        string oldCompanion = CastleDocument.CompanionPath(relative), newCompanion = CastleDocument.CompanionPath(target);
        if (File.Exists(Resolve(oldCompanion)))
        {
            if (File.Exists(Resolve(newCompanion)) && !oldCompanion.Equals(newCompanion, StringComparison.OrdinalIgnoreCase)) throw new IOException("目标蓝图资料已存在。");
            renamed[oldCompanion] = null; renamed[newCompanion] = File.ReadAllBytes(Resolve(oldCompanion));
        }
        var previousIds = fileIds.ToArray();
        try
        {
            fileIds.Remove(relative); fileIds[target] = id;
            if (fileIds.Remove(oldCompanion, out var companionId)) fileIds[newCompanion] = companionId;
            WritePairedSet(renamed);
        }
        catch { fileIds.Clear(); foreach (var pair in previousIds) fileIds[pair.Key] = pair.Value; throw; }
        if (documents.Remove(id, out var document))
        {
            document.Changed -= DocumentChanged; documentIds.Remove(document);
        }
        Reloaded?.Invoke(this, new(true));
        return Resolve(target);
    }

    public void RemoveFile(string path)
    {
        RetryStaging();
        string relative = RelativePath(path);
        var removed = new Dictionary<string, byte[]?> { [relative] = null };
        if (relative.EndsWith(".aivjson", StringComparison.OrdinalIgnoreCase)) removed[CastleDocument.CompanionPath(relative)] = null;
        WritePairedSet(removed);
        Reloaded?.Invoke(this, new(true));
    }

    public void Rename(string name)
    {
        RetryStaging();
        if (!IsCustom) throw new InvalidDataException("内置领主目录不可改名，请创建自定义副本。");
        _ = WorkingDeployment.Destination(name, true);
        if (Name == name) return;
        MoveWorkingName(name);
        Record(Current with { Name = Name });
        ClearDocuments();
        Reloaded?.Invoke(this, new(true));
    }

    public void RestoreFile(Guid id)
    {
        RetryStaging();
        var original = baseline.FirstOrDefault(file => file.Id == id) ?? throw new InvalidDataException("此项没有已保存版本。");
        var current = Current.Files.FirstOrDefault(file => file.Id == id);
        if (Current.Files.Any(file => file.Id != id && file.Path.Equals(original.Path, StringComparison.OrdinalIgnoreCase)))
            throw new IOException("原文件名已被另一项使用，请先为该项改名。");
        byte[] bytes = Current.Read(original);
        var restored = new Dictionary<string, byte[]?> { [original.Path] = bytes };
        if (current is not null && current.Path != original.Path) { restored[current.Path] = null; restored[CastleDocument.CompanionPath(current.Path)] = null; }
        if (original.Path.EndsWith(".aivjson", StringComparison.OrdinalIgnoreCase))
        {
            var companion = baseline.FirstOrDefault(file => file.Path.Equals(CastleDocument.CompanionPath(original.Path), StringComparison.OrdinalIgnoreCase));
            restored[CastleDocument.CompanionPath(original.Path)] = companion is null ? null : Current.Read(companion);
        }
        fileIds[original.Path] = id;
        WritePairedSet(restored);
        ClearDocuments();
        Reloaded?.Invoke(this, new(true));
    }

    public void PutFile(string relative, ReadOnlySpan<byte> bytes)
    {
        RetryStaging();
        if (relative.EndsWith(".lordjson", StringComparison.OrdinalIgnoreCase) || relative.EndsWith(".aivjson", StringComparison.OrdinalIgnoreCase)) GameDocument.CheckJsonSize(bytes.Length, relative);
        WriteWorking(relative, bytes);
        CaptureFilesCore([relative],includeEditorState:relative.StartsWith("media/",StringComparison.OrdinalIgnoreCase));
        ForgetReplacedDocuments([relative]);
        Reloaded?.Invoke(this, new(true));
    }

    private void WritePairedSet(IReadOnlyDictionary<string, byte[]?> files)
    {
        var before = files.Keys.ToDictionary(path => path, path => File.Exists(Resolve(path)) ? File.ReadAllBytes(Resolve(path)) : null, StringComparer.Ordinal);
        foreach (var (path, bytes) in before)
        {
            var expected = Current.Files.FirstOrDefault(file => file.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
            if (expected is null ? bytes is not null : bytes is null || Convert.ToHexString(SHA256.HashData(bytes)) != expected.Hash)
                throw new IOException("文件已在外部更改，请刷新后重试。\n" + path);
        }
        try
        {
            foreach (var (path, bytes) in files)
            {
                WorkspaceStorageService.CheckNoLinks(Resolve(path));
                if (bytes is null) File.Delete(Resolve(path)); else WriteWorking(path, bytes);
            }
            CaptureFilesCore(files.Keys.Reverse(),includeEditorState:true);
        }
        catch
        {
            foreach (var (path, bytes) in before)
                if (bytes is null) File.Delete(Resolve(path)); else WriteWorking(path, bytes);
            throw;
        }
    }

    /// <summary>Stages a group as one undo step, with disk rollback before accepting its UI state.</summary>
    public Task PutFilesAsync(IReadOnlyDictionary<string, byte[]> files, IProgress<WorkspaceOperationProgress>? progress = null) =>
        PutFileSetAsync(files.ToDictionary(pair => pair.Key, pair => (byte[]?)pair.Value, StringComparer.OrdinalIgnoreCase), progress);

    public async Task PutFileSetAsync(IReadOnlyDictionary<string, byte[]?> files, IProgress<WorkspaceOperationProgress>? progress = null,Func<string,string>? transformPending = null)
    {
        RetryStaging();
        foreach (var (path, bytes) in files)
            if (bytes is not null && (path.EndsWith(".lordjson", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".aivjson", StringComparison.OrdinalIgnoreCase) || CastleDocument.IsCompanion(path))) GameDocument.CheckJsonSize(bytes.Length, path);
        if (files.Count == 0) return;
        Interlocked.Increment(ref backgroundWrites);
        try { await PutFilesCoreAsync(files, progress,transformPending); }
        finally { Interlocked.Decrement(ref backgroundWrites); }
    }

    private async Task PutFilesCoreAsync(IReadOnlyDictionary<string, byte[]?> files, IProgress<WorkspaceOperationProgress>? progress,Func<string,string>? transformPending)
    {
        string previousPending=pendingState;
        string nextPending=transformPending?.Invoke(previousPending) ?? previousPending;
        var originalSnapshot = Current;
        var ids = files.Keys.ToDictionary(path => path, path => fileIds.TryGetValue(path, out var id) ? id : Guid.NewGuid());
        foreach (string path in files.Keys) _ = Resolve(path);
        var before = new Dictionary<string, byte[]?>();
        var written = new List<string>();
        var staged = await Task.Run(() =>
        {
            try
            {
                VerifyWorkingCopy(originalSnapshot);
                foreach (string path in files.Keys) before[path] = File.Exists(Resolve(path)) ? File.ReadAllBytes(Resolve(path)) : null;
                var changed = new List<WorkspaceFile>();
                foreach (var (path, bytes) in files)
                {
                    if (bytes is null) { File.Delete(Resolve(path)); written.Add(path); continue; }
                    string hash = Convert.ToHexString(SHA256.HashData(bytes));
                    string blob = System.IO.Path.Combine(BlobDirectory, hash);
                    if (!File.Exists(blob)) AtomicFile.WriteBytes(blob, bytes);
                    WriteWorking(path, bytes);
                    written.Add(path);
                    changed.Add(new(ids[path], path, hash));
                    progress?.Report(new("暂存文件", written.Count, files.Count));
                }
                return changed;
            }
            catch (Exception error) { Rollback(error); throw; }
        });
        var next = Current with { Files = Current.Files.Where(file => !files.ContainsKey(file.Path)).Concat(staged)
            .OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase).ToArray() };
        try
        {
            foreach (var pair in ids) fileIds[pair.Key] = pair.Value;
            pendingState=nextPending;
            Record(next,new(previousPending,nextPending));
        }
        catch (Exception error)
        {
            if (!ReferenceEquals(Current, next)) { pendingState=previousPending;await Task.Run(() => Rollback(error)); }
            throw;
        }
        ForgetReplacedDocuments(files.Keys);
        Reloaded?.Invoke(this, new(true,transformPending is not null));

        void Rollback(Exception original)
        {
            try
            {
                foreach (string path in written.AsEnumerable().Reverse())
                    if (before[path] is { } bytes) WriteWorking(path, bytes); else File.Delete(Resolve(path));
            }
            catch (Exception error) { throw new IOException("媒体暂存中断，所有可恢复副本仍保留，请保留工作目录。", new AggregateException(original, error)); }
        }
    }

    /// <summary>Full content verification at output boundaries, never on the field-edit hot path.</summary>
    public void VerifyWorkingCopy(LordWorkspaceSnapshot snapshot)
    {
        var expected = snapshot.Files.ToDictionary(file => file.Path, StringComparer.OrdinalIgnoreCase);
        foreach (var (relative, fullPath) in EnumerateWorking())
        {
            if (!expected.Remove(relative, out var file)) throw new IOException("工作副本在外部增加了文件，请先备份工作副本再重新载入。\n" + relative + "\n" + CacheDirectory);
            using var input = File.OpenRead(fullPath);
            if (Convert.ToHexString(SHA256.HashData(input)) != file.Hash)
                throw new IOException("工作副本在外部更改，请先备份工作副本再重新载入。\n" + relative + "\n" + CacheDirectory);
            _ = snapshot.Read(file);
        }
        if (expected.Count != 0) throw new IOException("工作副本中的文件已在外部移除，请先备份工作副本再重新载入。\n" + CacheDirectory);
    }

    public void ReplaceContents(LordWorkspaceSnapshot source)
    {
        RetryStaging();
        var replacement = source with { Id = Id, Name = Name, IsCustom = IsCustom,
            Files = source.Files.Where(file => !file.Path.EndsWith(".data", StringComparison.OrdinalIgnoreCase) &&
                !file.Path.EndsWith(".ldata", StringComparison.OrdinalIgnoreCase)).ToArray() };
        var previous=Current;
        try { Apply(replacement);Record(Scan(),new(pendingState,pendingState));ClearDocuments(); }
        catch(Exception error)
        {
            try { Apply(previous,force:true); }
            catch(Exception rollback) { throw new IOException("替换作品失败且回滚未完成，请保留工作目录。",new AggregateException(error,rollback)); }
            throw;
        }
        Reloaded?.Invoke(this, new(true));
    }

    public void Undo()=>UndoWithEditorState();
    public void Redo()=>RedoWithEditorState();
    public void UndoWithEditorState(Func<string,string,string,string>? mergeEditorState=null) { RetryStaging(); if (revision > 0) Restore(revision - 1,editorHistory.GetValueOrDefault(Current),true,mergeEditorState); }
    public void RedoWithEditorState(Func<string,string,string,string>? mergeEditorState=null) { RetryStaging(); if (CanRedo) Restore(revision + 1,editorHistory.GetValueOrDefault(history[revision+1]),false,mergeEditorState); }
    private void Restore(int index,EditorTransition? transition,bool undo,Func<string,string,string,string>? mergeEditorState)
    {
        int previousRevision=revision;string previousPending=pendingState;var previous=Current;
        string nextPending=transition is null ? "" : mergeEditorState?.Invoke(pendingState,undo ? transition.After : transition.Before,undo ? transition.Before : transition.After)
            ?? (transition.Before==transition.After ? pendingState : undo ? transition.Before : transition.After);
        restoring = true;
        try
        {
            Apply(history[index]);
            revision = index;
            pendingState = nextPending;
            SaveCheckpoint();
            ClearDocuments();
        }
        catch(Exception error)
        {
            revision=previousRevision;pendingState=previousPending;
            try { Apply(previous,force:true); }
            catch(Exception rollback) { throw new IOException("撤销/重做失败且文件回滚未完成，请保留工作目录。",new AggregateException(error,rollback)); }
            throw;
        }
        finally { restoring = false; }
        Reloaded?.Invoke(this, new(false,transition is not null));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    internal void AcceptCommitted(LordWorkspaceSnapshot? saved = null)
    {
        saved ??= Current;
        OriginalName = saved.Name;
        IsNew = false;
        baseline = saved.Files.ToArray();
        if (Name == saved.Name && Equivalent(Current.Files, saved.Files)) pendingState = "";
        foreach (var (id, document) in documents)
            if (saved.Files.FirstOrDefault(file => file.Id == id) is { } original && Current.Files.Any(file => file.Id == id && file.Hash == original.Hash))
                document.AcceptSavedCopy();
        Exception? checkpointError = null;
        try { SaveCheckpoint(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { checkpointError = error; }
        Changed?.Invoke(this, EventArgs.Empty);
        if (checkpointError is not null) throw new IOException("作品已保存，但工作区恢复记录未能更新。请保留工作目录并检查磁盘。", checkpointError);
    }

    public void Discard()
    {
        restoring = true;
        try
        {
            Apply(new(Id, OriginalName ?? Name, IsCustom, baseline, BlobDirectory), force: HasUnstagedChanges);
            ClearDocuments();
            ClearStagingState();
            IsNew = false;
            pendingState = "";
            history.Clear();
            editorHistory.Clear();
            history.Add(Scan());
            revision = 0;
            SaveCheckpoint();
        }
        finally { restoring = false; }
        Reloaded?.Invoke(this, new(false));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public string Resolve(string relative)
    {
        string[] parts = relative.Replace('\\', '/').Split('/');
        if (parts.Length < 2 || parts[0] is not ("lord" or "media") || parts.Skip(1).Any(part => part is "" or "." or ".." || part.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0))
            throw new InvalidDataException("工作文件位置无效。");
        string root = parts[0] == "lord" ? Owner.Directory : WorkingDeployment.MediaDirectory(Name);
        return System.IO.Path.Combine([root, .. parts.Skip(1)]);
    }

    public string RelativePath(string path)
    {
        foreach (var (prefix, root) in new[] { ("lord/", Owner.Directory), ("media/", WorkingDeployment.MediaDirectory(Name)) })
        {
            string relative = System.IO.Path.GetRelativePath(root, System.IO.Path.GetFullPath(path));
            if (!System.IO.Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + System.IO.Path.DirectorySeparatorChar, StringComparison.Ordinal))
                return prefix + relative.Replace('\\', '/');
        }
        throw new InvalidDataException("文件不属于当前工作副本。");
    }

    public bool Owns(string? path)
    {
        if (path is null) return false;
        try { _ = RelativePath(path); return true; }
        catch (InvalidDataException) { return false; }
    }

    public string DisplayPath(string path)
    {
        if (!Owns(path)) return path;
        string relative = RelativePath(path);
        string root = relative.StartsWith("lord/", StringComparison.Ordinal) ? TargetDirectory : new LordDeployment(DataDirectory).MediaDirectory(Name);
        return System.IO.Path.Combine(root, relative[(relative.IndexOf('/') + 1)..]);
    }

    private void Apply(LordWorkspaceSnapshot snapshot, bool force = false)
    {
        var previous = history.Count == 0 ? new Dictionary<string, WorkspaceFile>() : Current.Files.ToDictionary(file => file.Path, StringComparer.OrdinalIgnoreCase);
        var changed = snapshot.Files.Where(file => force || !previous.TryGetValue(file.Path, out var old) || old.Hash != file.Hash || !File.Exists(Resolve(file.Path))).ToArray();
        // Verify changed blobs and collect rollback bytes before touching disk.
        var payloads = changed.ToDictionary(file => file.Path, snapshot.Read, StringComparer.OrdinalIgnoreCase);
        var desired = snapshot.Files.ToDictionary(file => file.Path, StringComparer.OrdinalIgnoreCase);
        var removed = EnumerateWorking().Where(file => !desired.ContainsKey(file.Relative)).Select(file => file.Relative).ToArray();
        var before = changed.Select(file => file.Path).Concat(removed).Distinct(StringComparer.OrdinalIgnoreCase)
            .ToDictionary(path => path, path => File.Exists(Resolve(path)) ? File.ReadAllBytes(Resolve(path)) : null, StringComparer.OrdinalIgnoreCase);
        string previousName = Name;
        var written = new List<string>();
        try
        {
            if (Name != snapshot.Name) MoveWorkingName(snapshot.Name);
            foreach (var (path, bytes) in payloads) { WriteWorking(path, bytes); written.Add(path); }
            foreach (string path in removed) { File.Delete(Resolve(path)); written.Add(path); }
        }
        catch (Exception original)
        {
            try
            {
                foreach (string path in written.AsEnumerable().Reverse())
                    if (before[path] is { } bytes) WriteWorking(path, bytes); else File.Delete(Resolve(path));
                if (Name != previousName) MoveWorkingName(previousName);
            }
            catch (Exception error) { throw new IOException("恢复工作文件失败，请保留工作副本，重启后可从内容块恢复。", new AggregateException(original, error)); }
            throw;
        }
        fileIds.Clear();
        foreach (var file in snapshot.Files) fileIds[file.Path] = file.Id;
    }

    private void MoveWorkingName(string next)
    {
        string previous = Name;
        var moved = new List<(string From, string To)>();
        try
        {
            foreach (var pair in new[] { (WorkingDeployment.Destination(previous, IsCustom), WorkingDeployment.Destination(next, IsCustom)),
                         (WorkingDeployment.MediaDirectory(previous), WorkingDeployment.MediaDirectory(next)) })
            {
                if (!Directory.Exists(pair.Item1)) continue;
                string temporary = pair.Item1 + ".rename-" + Guid.NewGuid().ToString("N");
                Directory.Move(pair.Item1, temporary);
                try { Directory.Move(temporary, pair.Item2); }
                catch { Directory.Move(temporary, pair.Item1); throw; }
                moved.Add((pair.Item1, pair.Item2));
            }
        }
        catch
        {
            foreach (var pair in moved.AsEnumerable().Reverse())
            {
                string temporary = pair.To + ".rollback-" + Guid.NewGuid().ToString("N");
                Directory.Move(pair.To, temporary);
                Directory.Move(temporary, pair.From);
            }
            throw;
        }
        Name = next;
    }

    private LordWorkspaceSnapshot Scan()
    {
        var files = new List<WorkspaceFile>();
        foreach (var (relative, fullPath) in EnumerateWorking())
            files.Add(ScanFile(relative, fullPath));
        return new(Id, Name, IsCustom, files.OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase).ToArray(), BlobDirectory);
    }

    private WorkspaceFile ScanFile(string relative, string fullPath)
    {
        if (File.GetAttributes(fullPath).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("工作文件不能是外部链接。");
        byte[] bytes = File.ReadAllBytes(fullPath);
        string hash = Convert.ToHexString(SHA256.HashData(bytes));
        string blob = System.IO.Path.Combine(BlobDirectory, hash);
        if (!File.Exists(blob)) AtomicFile.WriteBytes(blob, bytes);
        if (!fileIds.TryGetValue(relative, out Guid id)) fileIds[relative] = id = Guid.NewGuid();
        return new(id, relative, hash);
    }

    private IEnumerable<(string Relative, string FullPath)> EnumerateWorking()
    {
        foreach (var (prefix, root) in new[] { ("lord/", Owner.Directory), ("media/", WorkingDeployment.MediaDirectory(Name)) })
        {
            if (!Directory.Exists(root)) continue;
            foreach (string path in SafeFiles(root))
                yield return (prefix + System.IO.Path.GetRelativePath(root, path).Replace('\\', '/'), path);
        }
    }

    internal static IEnumerable<string> SafeFiles(string root)
    {
        if (File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("领主目录不能是外部链接。");
        foreach (string directory in Directory.EnumerateDirectories(root))
            foreach (string file in SafeFiles(directory)) yield return file;
        foreach (string file in Directory.EnumerateFiles(root))
        {
            if (File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("领主文件不能是外部链接。");
            yield return file;
        }
    }

    internal static void CopyTree(string source, string target)
    {
        if (!Directory.Exists(source)) return;
        foreach (string path in SafeFiles(source))
        {
            string destination = System.IO.Path.Combine(target, System.IO.Path.GetRelativePath(source, path));
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(destination)!);
            File.Copy(path, destination, false);
        }
        Directory.CreateDirectory(target);
    }

    private void WriteWorking(string relative, ReadOnlySpan<byte> bytes)
    {
        string path = Resolve(relative);
        for (string? ancestor = System.IO.Path.GetDirectoryName(path); ancestor is not null &&
             (ancestor.Equals(CacheDirectory, StringComparison.OrdinalIgnoreCase) || ancestor.StartsWith(CacheDirectory + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
             ancestor = System.IO.Path.GetDirectoryName(ancestor))
            if (Directory.Exists(ancestor) && File.GetAttributes(ancestor).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("工作目录不能是外部链接。");
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        AtomicFile.WriteBytes(path, bytes, overwrite: true);
    }

    private string UniqueName(string relative)
    {
        string candidate = relative;
        for (int index = 2; File.Exists(Resolve(candidate)); index++)
            candidate = System.IO.Path.ChangeExtension(relative, null) + " " + index + System.IO.Path.GetExtension(relative);
        return candidate;
    }

    private static string EnsureExtension(string name, string extension)
    {
        name = name.Trim();
        if (!name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) name += extension;
        _ = new LordDeployment(System.IO.Path.GetTempPath()).Destination(name, true);
        return name;
    }

    private static bool Equivalent(IReadOnlyList<WorkspaceFile> left, IReadOnlyList<WorkspaceFile> right) =>
        left.Count == right.Count && left.OrderBy(file => file.Path, StringComparer.Ordinal).SequenceEqual(right.OrderBy(file => file.Path, StringComparer.Ordinal));

    private void SaveCheckpoint(LordWorkspaceSnapshot? next = null,EditorTransition? transition=null)
    {
        using var timing=WorkflowTrace.Step("project-checkpoint",Id);
        if (history.Count == 0) return;
        try
        {
            var editor=StageEditorHistory(next,transition);
            string metadata=JsonSerializer.Serialize(CreateCheckpoint(next) with { Extras=editor.Extras });
            if(Encoding.UTF8.GetByteCount(metadata)>MaxRecoveryMetadata) throw new InvalidDataException("工作区恢复清单超过 64 MiB，尚未接纳此操作。");
            AtomicFile.WriteText(System.IO.Path.Combine(CacheDirectory, "workspace.json"), metadata, overwrite: true);
            AcceptEditorHistory(editor.Extras,editor.Path);
            checkpointPending = false;
        }
        catch (Exception error) when (StagingFailure(error))
        {
            checkpointPending = true;
            stagingError = error.Message;
            throw;
        }
    }

    private Checkpoint CreateCheckpoint(LordWorkspaceSnapshot? next = null)
    {
        var states = next is null ? history.ToArray() : history.Take(revision + 1).Append(next).TakeLast(65).ToArray();
        return new(RecoveryFormatVersion,Id,DataDirectory,OriginalName,IsCustom,(next ?? Current).Name,baseline,(next ?? Current).Files.ToArray(),pendingState,IsNew,
            states.Select(state => new RecoveryState(state.Name,state.Files.ToArray())).ToArray(),next is null ? revision : states.Length - 1,recoveryExtras,CurrentWriterVersion);
    }

    public static IReadOnlyList<WorkspaceRecovery> Recoverable(string? cacheRoot = null)
    {
        string root = cacheRoot ?? DefaultCacheRoot;
        if (!Directory.Exists(root)) return [];
        var result = new List<WorkspaceRecovery>();
        foreach (string directory in Directory.EnumerateDirectories(root))
        {
            try
            {
                string path = System.IO.Path.Combine(directory, "workspace.json");
                if (!File.Exists(path)) continue;
                WorkspaceStorageService.CheckNoLinks(directory);
                using var cacheLease = new FileStream(System.IO.Path.Combine(directory, "session.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Delete);
                var value = ReadStorageCheckpoint(directory);
                ValidateRecoveryMetadata(value);
                if (value.IsNew || value.OriginalName is not null && value.Name != value.OriginalName || value.PendingState.Length != 0 || !Equivalent(value.Files, value.Baseline))
                    result.Add(new(directory, value.Name, File.GetLastWriteTimeUtc(path)));
            }
            catch (Exception error) when (RecoveryError(error)) { }
        }
        return result.OrderByDescending(item => item.UpdatedUtc).ToArray();
    }

    public static void CleanupSavedCaches(string? cacheRoot = null)
        => CleanCaches(cacheRoot ?? DefaultCacheRoot, savedCachesOnly: true);

    public static LordWorkspaceSession Recover(string directory)
    {
        var checkpoint = ReadStorageCheckpoint(directory);
        ValidateRecoveryMetadata(checkpoint);
        var session = new LordWorkspaceSession(checkpoint.DataDirectory, checkpoint.Name, checkpoint.IsCustom, directory)
        {
            Id = checkpoint.Id, OriginalName = checkpoint.OriginalName, baseline = checkpoint.Baseline,
            pendingState = checkpoint.PendingState, IsNew = checkpoint.IsNew, recoveryExtras = checkpoint.Extras ?? []
        };
        try
        {
            var snapshot = new LordWorkspaceSnapshot(session.Id, checkpoint.Name, checkpoint.IsCustom, checkpoint.Files, session.BlobDirectory);
            VerifyRecoveryBlocks(directory,checkpoint);
            if (checkpoint.Version == RecoveryFormatVersion)
            {
                session.history.AddRange(checkpoint.History!.Select(state => new LordWorkspaceSnapshot(session.Id,state.Name,checkpoint.IsCustom,state.Files,session.BlobDirectory)));
                session.revision = checkpoint.Revision;
            }
            else
            {
                if (checkpoint.OriginalName is { } original && (original != checkpoint.Name || !Equivalent(checkpoint.Baseline, checkpoint.Files)))
                {
                    session.history.Add(new(session.Id, original, checkpoint.IsCustom, checkpoint.Baseline, session.BlobDirectory));
                    session.revision = 1;
                }
                session.history.Add(snapshot);
            }
            session.LoadEditorHistory();
            session.Apply(snapshot, force: true);
            return session;
        }
        catch { session.lease.Dispose(); throw; }
    }

    private void ClearDocuments()
    {
        foreach (var document in documents.Values) document.Changed -= DocumentChanged;
        documents.Clear();
        documentIds.Clear();
    }
    private void ForgetReplacedDocuments(IEnumerable<string> paths)
    {
        foreach (string path in paths)
            if (fileIds.TryGetValue(path,out Guid id) && documents.Remove(id,out var document))
            { document.Changed -= DocumentChanged; documentIds.Remove(document); }
    }

    public void Dispose()
    {
        if (disposed) return;
        RetryStaging();
        SaveCheckpoint();
        ClearDocuments();
        lease.Dispose();
        disposed = true;
    }
}

