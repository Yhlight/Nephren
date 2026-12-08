using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Nephren.Core;

public sealed record WorkspaceBackupInfo(string Name,string DataDirectory,DateTime CreatedUtc,string Writer,int SourceFormat,
    int FileCount,int UndoCount,int RedoCount,bool HasDraft,int ExtraCount,long ContentBytes,string Fingerprint,string? OriginalName = null,bool IsCustom = true);

public sealed partial class LordWorkspaceSession
{
    private const long MaxBackupBytes = 4L*1024*1024*1024;
    private sealed record BackupBlock(string Hash,long Length);
    private sealed record BackupManifest(string Kind,int Version,int MinimumRecoveryReader,DateTime CreatedUtc,string Writer,int SourceFormat,
        Checkpoint Workspace,BackupBlock[] Blocks);
    private sealed record BackupSource(string? Path,byte[]? Bytes,long Length);
    private static bool IsInside(string path,string directory) => System.IO.Path.GetFullPath(path).StartsWith(
        System.IO.Path.GetFullPath(directory).TrimEnd(System.IO.Path.DirectorySeparatorChar)+System.IO.Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);

    public void ExportBackup(string path,IProgress<WorkspaceOperationProgress>? progress = null)
    {
        RetryStaging();
        _ = MaintenanceRoots();
        ExportBackupCore(CacheDirectory,CreateCheckpoint(),ReadCheckpointText(CacheDirectory),path,progress);
    }
    public static void ExportRecoveryBackup(WorkspaceRecoveryEntry entry,string path,IProgress<WorkspaceOperationProgress>? progress = null)
    {
        WorkspaceStorageService.CheckNoLinks(entry.Directory);
        using var handle = new FileStream(System.IO.Path.Combine(entry.Directory,"session.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.Delete);
        if (WorkspaceStorageService.HashFile(System.IO.Path.Combine(entry.Directory,"workspace.json")) != entry.Fingerprint) throw new IOException("恢复记录已变化，请刷新后重新备份。");
        ExportBackupCore(entry.Directory,ReadStorageCheckpoint(entry.Directory),ReadCheckpointText(entry.Directory),path,progress);
    }
    private static void ExportBackupCore(string directory,Checkpoint checkpoint,string sourceRecord,string path,IProgress<WorkspaceOperationProgress>? progress)
    {
        if (IsInside(path,directory)) throw new InvalidDataException("请将备份保存到工作副本目录之外。");
        VerifyRecoveryBlocks(directory,checkpoint);
        var sources = new Dictionary<string,BackupSource>(StringComparer.Ordinal);
        var extras = (checkpoint.Extras ?? []).ToDictionary(extra=>extra.Path,StringComparer.OrdinalIgnoreCase);
        void Add(string hash,string? file,byte[]? bytes = null)
        {
            long size = bytes?.LongLength ?? new FileInfo(file!).Length;
            if (size > MaxBackupBytes) throw new InvalidDataException("单个备份内容超过 4 GiB。");
            sources.TryAdd(hash,new(file,bytes,size));
        }
        foreach (string hash in RecoveryReferences(checkpoint).Select(file=>file.Hash).Distinct()) Add(hash,System.IO.Path.Combine(directory,"blobs",hash));
        var working = checkpoint.Files.ToDictionary(file=>WorkingPath(directory,checkpoint,file),file=>file.Hash,StringComparer.OrdinalIgnoreCase);
        foreach (string file in SafeFiles(directory))
        {
            string relative = System.IO.Path.GetRelativePath(directory,file).Replace('\\','/');
            if (relative is "workspace.json" or "session.lock") continue;
            if (relative == "working/.nephren-publish.lock" && new FileInfo(file).Length == 0) continue;
            string hash = WorkspaceStorageService.HashFile(file);
            Add(hash,file);
            if (relative.StartsWith("blobs/",StringComparison.Ordinal) && relative[6..] == hash) continue;
            if (working.TryGetValue(file,out string? expected) && expected == hash) continue;
            if (relative.StartsWith("recovery-material/",StringComparison.Ordinal) && extras.TryGetValue(relative[18..],out var known) && known.Hash == hash) continue;
            ValidateRecoveryPath(relative,false);
            string extraPath = relative;
            for (int number = 2; extras.TryGetValue(extraPath,out var old) && old.Hash != hash; number++) extraPath = "additional-"+number+"/"+relative;
            extras[extraPath] = new(extraPath,hash);
        }
        byte[] raw = Encoding.UTF8.GetBytes(sourceRecord);
        string rawHash = Convert.ToHexString(SHA256.HashData(raw));
        Add(rawHash,null,raw);
        string recordPath = "source-records/"+rawHash+".json";
        extras[recordPath] = new(recordPath,rawHash);
        var states = RecoveryStates(checkpoint);
        var canonical = checkpoint with { Version = RecoveryFormatVersion, History = states,
            Revision = checkpoint.Version == RecoveryFormatVersion ? checkpoint.Revision : states.Length - 1, Extras = extras.Values.ToArray(), WriterVersion = CurrentWriterVersion };
        ValidateRecoveryMetadata(canonical);
        if (sources.Count > 20000 || sources.Values.Sum(source=>source.Length) > MaxBackupBytes) throw new InvalidDataException("工作区备份超过 4 GiB 或 20000 个内容块，请保留原工作副本并减少需要归档的历史。");
        var manifest = new BackupManifest("NephrenWorkspaceBackup",1,RecoveryFormatVersion,DateTime.UtcNow,CurrentWriterVersion,checkpoint.Version,
            canonical,sources.Select(pair=>new BackupBlock(pair.Key,pair.Value.Length)).ToArray());
        byte[] metadata = JsonSerializer.SerializeToUtf8Bytes(manifest);
        if (metadata.Length > MaxRecoveryMetadata) throw new InvalidDataException("备份清单超过 64 MiB。");
        string full = System.IO.Path.GetFullPath(path);
        WorkspaceStorageService.CheckNoLinks(full);
        string temporary = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(full)!,".nephren-backup-"+Guid.NewGuid().ToString("N")+".tmp");
        try
        {
            using (var output = new FileStream(temporary,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None))
            {
                using (var archive = new ZipArchive(output,ZipArchiveMode.Create,true))
                {
                    using (var entry = archive.CreateEntry("manifest.json").Open()) entry.Write(metadata);
                    int index = 0;
                    foreach (var (hash,source) in sources)
                    {
                        using var target = archive.CreateEntry("objects/"+hash,CompressionLevel.Optimal).Open();
                        using Stream input = source.Bytes is { } bytes ? new MemoryStream(bytes,false) : File.OpenRead(source.Path!);
                        CopyVerified(input,target,hash,source.Length);
                        progress?.Report(new("备份工作区内容",++index,sources.Count));
                    }
                }
                output.Flush(true);
            }
            File.Move(temporary,full,true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    private static void CopyVerified(Stream input,Stream output,string hash,long expected)
    {
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[64*1024];
        long total = 0;
        int count;
        while ((count = input.Read(buffer)) > 0)
        {
            total += count;
            if (total > expected) throw new InvalidDataException("备份内容长度超出清单，操作已停止。");
            digest.AppendData(buffer,0,count); output.Write(buffer,0,count);
        }
        if (total != expected || Convert.ToHexString(digest.GetHashAndReset()) != hash) throw new InvalidDataException("备份内容已变化或损坏，原数据已保留。");
    }
    private static BackupManifest ReadBackupManifest(ZipArchive archive)
    {
        var metadata = archive.GetEntry("manifest.json") ?? throw new InvalidDataException("这不是工作区备份。普通领主 ZIP 请使用领主导入入口。");
        if (metadata.Length > MaxRecoveryMetadata) throw new InvalidDataException("备份清单超出容量。");
        byte[] buffer = new byte[metadata.Length];
        using (var input = metadata.Open()) { input.ReadExactly(buffer); if (input.ReadByte() != -1) throw new InvalidDataException("备份清单长度无效。"); }
        var value = JsonSerializer.Deserialize<BackupManifest>(buffer) ?? throw new InvalidDataException("备份清单无效。");
        if (value.Kind != "NephrenWorkspaceBackup" || value.Version != 1 || value.MinimumRecoveryReader is < 1 or > RecoveryFormatVersion || value.SourceFormat is < 1 or > RecoveryFormatVersion)
            throw new InvalidDataException("此备份需要较新版本，原文件已保留。");
        if (value.Workspace is null || value.Workspace.Version != RecoveryFormatVersion || value.Blocks is null || value.Blocks.Length is < 1 or > 20000 || value.Blocks.Any(block=>block is null || !WorkspaceStorageService.IsHash(block.Hash) ||
            block.Hash != block.Hash.ToUpperInvariant() || block.Length < 0 || block.Length > MaxBackupBytes) || value.Blocks.Select(block=>block.Hash).Distinct().Count() != value.Blocks.Length)
            throw new InvalidDataException("备份内容清单无效。");
        ValidateRecoveryMetadata(value.Workspace);
        if (value.Blocks.Sum(block=>block.Length) > MaxBackupBytes) throw new InvalidDataException("备份展开后超过 4 GiB。");
        var expected = value.Blocks.ToDictionary(block=>"objects/"+block.Hash,StringComparer.Ordinal);
        if (archive.Entries.Count != expected.Count+1 || archive.Entries.Select(entry=>entry.FullName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != archive.Entries.Count)
            throw new InvalidDataException("备份条目重复或包含清单外内容。");
        foreach (var entry in archive.Entries)
        {
            if (((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000 || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("备份不能包含链接。");
            if (entry.FullName == "manifest.json") continue;
            if (!expected.TryGetValue(entry.FullName,out var block) || entry.Length != block.Length) throw new InvalidDataException("备份路径或长度与清单不符。");
        }
        var hashes = value.Blocks.Select(block=>block.Hash).ToHashSet();
        if (RecoveryReferences(value.Workspace).Any(file=>!hashes.Contains(file.Hash)) || (value.Workspace.Extras ?? []).Any(extra=>!hashes.Contains(extra.Hash)))
            throw new InvalidDataException("备份缺少恢复所需内容。");
        return value;
    }
    private static string BackupFingerprint(FileStream stream)
    {
        if (stream.Length > MaxBackupBytes+MaxRecoveryMetadata) throw new InvalidDataException("备份文件超过容量限制。");
        string hash = Convert.ToHexString(SHA256.HashData(stream)); stream.Position = 0; return hash;
    }
    public static WorkspaceBackupInfo InspectBackup(string path,IProgress<WorkspaceOperationProgress>? progress = null)
    {
        using var stream = File.OpenRead(path);
        string fingerprint = BackupFingerprint(stream);
        using var archive = new ZipArchive(stream,ZipArchiveMode.Read,true);
        var manifest = ReadBackupManifest(archive);
        int index = 0;
        foreach (var block in manifest.Blocks)
        {
            using var input = archive.GetEntry("objects/"+block.Hash)!.Open();
            CopyVerified(input,Stream.Null,block.Hash,block.Length);
            progress?.Report(new("校验工作区备份",++index,manifest.Blocks.Length));
        }
        var record = manifest.Workspace;
        return new(record.Name,record.DataDirectory,manifest.CreatedUtc,manifest.Writer,manifest.SourceFormat,record.Files.Length,record.Revision,
            record.History!.Length-record.Revision-1,record.PendingState.Length>0,record.Extras?.Length ?? 0,manifest.Blocks.Sum(block=>block.Length),fingerprint,record.OriginalName,record.IsCustom);
    }
    public static LordWorkspaceSession RestoreBackup(string path,string expectedFingerprint,string dataDirectory,string name,bool continueOriginal = false,
        string? cacheRoot = null,IProgress<WorkspaceOperationProgress>? progress = null)
    {
        using var stream = File.OpenRead(path);
        if (BackupFingerprint(stream) != expectedFingerprint) throw new IOException("备份在预览后已变化，请重新选择并核验。");
        using var archive = new ZipArchive(stream,ZipArchiveMode.Read,true);
        var manifest = ReadBackupManifest(archive);
        var saved = manifest.Workspace;
        if (continueOriginal && !string.Equals(System.IO.Path.GetFullPath(dataDirectory),System.IO.Path.GetFullPath(saved.DataDirectory),StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("当前作品目录与原保存位置不同，请恢复为副本或先在设置中确认原目录。");
        bool custom = !continueOriginal || saved.IsCustom;
        string restoredName = continueOriginal ? saved.Name : name;
        var deployment = new LordDeployment(dataDirectory);
        string target = deployment.Destination(restoredName,custom);
        if (!continueOriginal && (Directory.Exists(target) || File.Exists(target) || Directory.Exists(deployment.MediaDirectory(restoredName)) || File.Exists(deployment.MediaDirectory(restoredName))))
            throw new IOException("恢复名称已存在，请使用其他名称。现有作品保持不变。");
        string cache = NewCache(cacheRoot);
        LordWorkspaceSession? session = null;
        try
        {
            session = new(dataDirectory,restoredName,custom,cache) { OriginalName = continueOriginal ? saved.OriginalName : null,
                IsNew = !continueOriginal || saved.IsNew, baseline = saved.Baseline, pendingState = saved.PendingState, recoveryExtras = saved.Extras ?? [] };
            int index = 0;
            foreach (var block in manifest.Blocks)
            {
                using var input = archive.GetEntry("objects/"+block.Hash)!.Open();
                using var output = new FileStream(System.IO.Path.Combine(session.BlobDirectory,block.Hash),FileMode.CreateNew,FileAccess.Write,FileShare.None);
                CopyVerified(input,output,block.Hash,block.Length); output.Flush(true);
                progress?.Report(new("还原工作区内容",++index,manifest.Blocks.Length));
            }
            session.history.AddRange(saved.History!.Select(state=>new LordWorkspaceSnapshot(session.Id,continueOriginal ? state.Name : restoredName,custom,state.Files,session.BlobDirectory)));
            session.revision = saved.Revision;
            session.Apply(session.Current,force:true);
            foreach (var extra in session.recoveryExtras)
            {
                string output = WorkspaceStorageService.Child(System.IO.Path.Combine(cache,"recovery-material"),extra.Path);
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(output)!);
                File.Copy(System.IO.Path.Combine(session.BlobDirectory,extra.Hash),output,false);
            }
            session.LoadEditorHistory();
            session.SaveCheckpoint();
            return session;
        }
        catch
        {
            session?.lease.Dispose();
            WorkspaceStorageService.DeleteTree(cache,cacheRoot ?? DefaultCacheRoot);
            throw;
        }
    }
    public static LordWorkspaceSession MigrateRecovery(WorkspaceRecoveryEntry entry,string dataDirectory,string name,bool continueOriginal = false,
        string? cacheRoot = null,IProgress<WorkspaceOperationProgress>? progress = null)
    {
        string temporary = System.IO.Path.Combine(System.IO.Path.GetTempPath(),"nephren-migrate-"+Guid.NewGuid().ToString("N")+".nephren-backup");
        try
        {
            ExportRecoveryBackup(entry,temporary,progress);
            var info = InspectBackup(temporary,progress);
            return RestoreBackup(temporary,info.Fingerprint,dataDirectory,name,continueOriginal,cacheRoot,progress);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
