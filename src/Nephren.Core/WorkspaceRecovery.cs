using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Nephren.Core;

public sealed record WorkspaceRecoveryEntry(string Directory,string Name,DateTime UpdatedUtc,int Format,string Writer,
    string DataDirectory,int FileCount,int UndoCount,int RedoCount,bool HasDraft,bool Active,bool CanRestore,bool CanContinue,bool CanBackup,bool CanRemove,
    string Status,string Fingerprint,IReadOnlyList<WorkspaceChange> Changes,bool Ignored = false,string? OriginalName = null,bool IsCustom = true)
{
    public override string ToString() => $"{Name} · {UpdatedUtc.ToLocalTime():yyyy-MM-dd HH:mm} · {(Ignored ? "已忽略提醒 · " : "")}{Status}";
}

public sealed partial class LordWorkspaceSession
{
    private const int MaxRecoveryMetadata = 64*1024*1024;
    private static string CurrentWriterVersion => typeof(LordWorkspaceSession).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
    private static string ReadCheckpointText(string directory)
    {
        string path = WorkspaceStorageService.Child(directory,"workspace.json");
        if (new FileInfo(path).Length > MaxRecoveryMetadata) throw new InvalidDataException("恢复记录超过 64 MiB，请保留目录并使用支持该记录的版本处理。");
        return File.ReadAllText(path);
    }
    private static void ValidateRecoveryPath(string relative,bool workspaceFile)
    {
        if (relative is null || relative.Contains('\\') || relative.Length > 1024) throw new InvalidDataException("恢复文件路径无效。");
        var parts = relative.Split('/');
        if (workspaceFile && (parts.Length < 2 || parts[0] is not ("lord" or "media"))) throw new InvalidDataException("恢复文件槽位无效。");
        foreach (string part in parts)
            if (part is "" or "." or ".." || part.EndsWith('.') || part.EndsWith(' ') || part.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0 ||
                Regex.IsMatch(part,@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)",RegexOptions.IgnoreCase,TimeSpan.FromSeconds(1)))
                throw new InvalidDataException("恢复记录包含不能安全创建的文件名。");
    }
    private static void ValidateRecoveryMetadata(Checkpoint value)
    {
        if (value.Version is not (1 or 2 or 3)) throw new InvalidDataException($"恢复格式 {value.Version} 尚不支持，请使用较新版本；原记录已保留。");
        if (value.Id == Guid.Empty || value.Files is null || value.Baseline is null || value.PendingState is null || !System.IO.Path.IsPathFullyQualified(value.DataDirectory))
            throw new InvalidDataException("恢复记录的基本信息不完整。");
        var deployment = new LordDeployment(value.DataDirectory);
        _ = deployment.Destination(value.Name,value.IsCustom);
        if (value.OriginalName is not null) _ = deployment.Destination(value.OriginalName,value.IsCustom);
        void ValidateFiles(IReadOnlyList<WorkspaceFile> files)
        {
            if (files.Count > 4096 || files.Any(file=>file is null) || files.Select(file=>file.Id).Distinct().Count() != files.Count || files.Select(file=>file.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != files.Count)
                throw new InvalidDataException("恢复文件数量、标识或路径无效。");
            foreach (var file in files)
            {
                ValidateRecoveryPath(file.Path,true);
                if (file.Id == Guid.Empty || !WorkspaceStorageService.IsHash(file.Hash) || file.Hash != file.Hash.ToUpperInvariant()) throw new InvalidDataException("恢复文件指纹或标识无效。");
            }
        }
        ValidateFiles(value.Files); ValidateFiles(value.Baseline);
        if (value.Version == RecoveryFormatVersion)
        {
            if (value.History is not { Length: > 0 and <= 65 } || value.Revision < 0 || value.Revision >= value.History.Length) throw new InvalidDataException("恢复记录的撤销历史无效。");
            foreach (var state in value.History)
            {
                if (state is null || state.Files is null) throw new InvalidDataException("恢复历史缺少文件清单。");
                _ = deployment.Destination(state.Name,value.IsCustom); ValidateFiles(state.Files);
            }
            if (value.History[value.Revision].Name != value.Name || !Equivalent(value.Files,value.History[value.Revision].Files)) throw new InvalidDataException("恢复历史与当前版本不一致。");
        }
        var extras = value.Extras ?? [];
        if (extras.Length > 20000 || extras.Any(extra=>extra is null) || extras.Select(extra=>extra.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != extras.Length)
            throw new InvalidDataException("额外恢复资料清单无效。");
        foreach (var extra in extras)
        {
            ValidateRecoveryPath(extra.Path,false);
            if (!WorkspaceStorageService.IsHash(extra.Hash) || extra.Hash != extra.Hash.ToUpperInvariant()) throw new InvalidDataException("额外恢复资料指纹无效。");
        }
    }
    private static IEnumerable<WorkspaceFile> RecoveryReferences(Checkpoint value) => value.Files.Concat(value.Baseline)
        .Concat(value.Version == RecoveryFormatVersion ? value.History!.SelectMany(state=>state.Files) : []);
    private static void VerifyRecoveryBlocks(string directory,Checkpoint value)
    {
        ValidateRecoveryMetadata(value);
        foreach (string hash in RecoveryReferences(value).Select(file=>file.Hash).Distinct())
        {
            string block = WorkspaceStorageService.Child(System.IO.Path.Combine(directory,"blobs"),hash);
            if (WorkspaceStorageService.HashFile(block) != hash) throw new InvalidDataException("恢复所需内容已损坏，请保留原目录。");
        }
        foreach (var extra in value.Extras ?? [])
        {
            string path = WorkspaceStorageService.Child(System.IO.Path.Combine(directory,"recovery-material"),extra.Path);
            if (WorkspaceStorageService.HashFile(path) != extra.Hash) throw new InvalidDataException("额外恢复资料缺失或损坏，请保留原目录。");
        }
    }
    private static RecoveryState[] RecoveryStates(Checkpoint value)
    {
        if (value.Version == RecoveryFormatVersion) return value.History!;
        return value.OriginalName is { } original && (original != value.Name || !Equivalent(value.Baseline,value.Files))
            ? [new(original,value.Baseline),new(value.Name,value.Files)] : [new(value.Name,value.Files)];
    }
    private static bool RecoveryError(Exception error) => error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or ArgumentException or NullReferenceException;
    public static IReadOnlyList<WorkspaceRecoveryEntry> InspectRecoveries(string cacheRoot,LordWorkspaceSession? active = null,
        IReadOnlyList<LordWorkspaceSession>? openSessions = null)
    {
        var opened = OpenCaches(active, openSessions);
        if (!Directory.Exists(cacheRoot)) return [];
        WorkspaceStorageService.CheckNoLinks(cacheRoot);
        var result = new List<WorkspaceRecoveryEntry>();
        foreach (string directory in Directory.EnumerateDirectories(cacheRoot))
        {
            string name = System.IO.Path.GetFileName(directory), fingerprint = "";
            int format = 0;
            bool current = opened.ContainsKey(System.IO.Path.GetFullPath(directory));
            try
            {
                if (!Guid.TryParseExact(name,"N",out _)) throw new InvalidDataException("来源不明的目录，已保护。");
                WorkspaceStorageService.CheckNoLinks(directory);
                using var cacheLease = current ? null : new FileStream(System.IO.Path.Combine(directory,"session.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.Delete);
                string raw = ReadCheckpointText(directory);
                using (var header = JsonDocument.Parse(raw))
                {
                    if (header.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException("恢复记录不是对象。");
                    if (header.RootElement.TryGetProperty("Name",out var title) && title.ValueKind == JsonValueKind.String) name = title.GetString() ?? name;
                    if (header.RootElement.TryGetProperty("Version",out var version) && version.ValueKind == JsonValueKind.Number && version.TryGetInt32(out int number)) format = number;
                }
                fingerprint = WorkspaceStorageService.HashFile(System.IO.Path.Combine(directory,"workspace.json"));
                var checkpoint = JsonSerializer.Deserialize<Checkpoint>(raw) ?? throw new InvalidDataException("恢复记录无法读取。");
                VerifyRecoveryBlocks(directory,checkpoint);
                _ = SafeFiles(directory).ToArray();
                bool consistent = true;
                string status = current ? "已打开作品" : checkpoint.Version < RecoveryFormatVersion ? "旧格式，可迁移（保留源记录）" : "可恢复";
                try { _ = ValidateCache(directory,checkpoint); }
                catch (Exception error) when (RecoveryError(error)) { consistent = false; status = "可恢复副本；原始资料需核对："+error.Message; }
                var before = checkpoint.Baseline.ToDictionary(file=>file.Id);
                var changes = new List<WorkspaceChange>();
                foreach (var file in checkpoint.Files)
                {
                    if (!before.Remove(file.Id,out var original)) changes.Add(new(file.Id,file.Path,"新增"));
                    else if (original.Path != file.Path || original.Hash != file.Hash) changes.Add(new(file.Id,file.Path,"修改或改名"));
                }
                changes.AddRange(before.Values.Select(file=>new WorkspaceChange(file.Id,file.Path,"移除")));
                var states = RecoveryStates(checkpoint);
                int index = checkpoint.Version == RecoveryFormatVersion ? checkpoint.Revision : states.Length - 1;
                result.Add(new(directory,checkpoint.Name,File.GetLastWriteTimeUtc(System.IO.Path.Combine(directory,"workspace.json")),checkpoint.Version,
                    checkpoint.WriterVersion ?? "旧版（未记录版本）",checkpoint.DataDirectory,checkpoint.Files.Length,index,states.Length-index-1,checkpoint.PendingState.Length>0,current,
                    !current,consistent && !current,true,consistent && !current,status,fingerprint,changes,OriginalName:checkpoint.OriginalName,IsCustom:checkpoint.IsCustom));
            }
            catch (Exception error) when (RecoveryError(error))
            { result.Add(new(directory,name,Directory.GetLastWriteTimeUtc(directory),format,"未知","",0,0,0,false,current,false,false,false,false,"已保护："+error.Message,fingerprint,[])); }
        }
        var ignored=IgnoredRecoveries(cacheRoot);
        return result.Select(item=>item with { Ignored=IgnoredRecovery(ignored,item.Directory,item.Fingerprint) }).OrderByDescending(item=>item.Active).ThenByDescending(item=>item.UpdatedUtc).ToArray();
    }
    public static void RemoveRecovery(WorkspaceRecoveryEntry entry,string cacheRoot)
    {
        string parent = System.IO.Path.GetFullPath(cacheRoot), directory = RecoveryDirectory(entry,cacheRoot);
        using var cacheLease = new FileStream(System.IO.Path.Combine(directory,"session.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.Delete);
        if (WorkspaceStorageService.HashFile(System.IO.Path.Combine(directory,"workspace.json")) != entry.Fingerprint) throw new IOException("恢复记录在预览后已变化，请刷新后重试。");
        var checkpoint = ReadStorageCheckpoint(directory);
        _ = ValidateCache(directory,checkpoint);
        WorkspaceStorageService.DeleteTree(directory,parent);
    }
    public string PreservePendingInput()
    {
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(pendingState);
        string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
        string relative = "editor-draft/"+hash+".txt";
        string output = WorkspaceStorageService.Child(System.IO.Path.Combine(CacheDirectory,"recovery-material"),relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(output)!);
        AtomicFile.WriteBytes(output,bytes,overwrite:true);
        string block = System.IO.Path.Combine(BlobDirectory,hash);
        if (!File.Exists(block)) AtomicFile.WriteBytes(block,bytes);
        else if (WorkspaceStorageService.HashFile(block) != hash) throw new InvalidDataException("草稿暂存块已损坏，原输入已保留。");
        if (!recoveryExtras.Any(extra=>extra.Path == relative)) recoveryExtras = [..recoveryExtras,new(relative,hash)];
        pendingState = ""; SaveCheckpoint(); Changed?.Invoke(this,EventArgs.Empty); return output;
    }
    public static LordWorkspaceSession FromHistory(string dataDirectory,WorkspaceHistoryEntry entry,string name,string? cacheRoot = null)
    {
        using var handle = new LordDeployment(dataDirectory).AcquireStorageLock();
        var files = WorkspaceStorageService.RevisionFiles(dataDirectory,entry);
        var session = Make(dataDirectory,name,true,cacheRoot);
        try
        {
            foreach (var file in files) session.WriteWorking(file.Path,WorkspaceCommitService.ReadArchivedFile(file));
            session.IsNew = true; session.Initialize(); session.baseline = []; session.SaveCheckpoint(); return session;
        }
        catch { session.lease.Dispose(); WorkspaceStorageService.DeleteTree(session.CacheDirectory,cacheRoot ?? DefaultCacheRoot); throw; }
    }
}
