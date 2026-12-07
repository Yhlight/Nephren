using System.Text;
using System.Text.Json;
using System.Security.Cryptography;

namespace Nephren.Core;

public sealed record DocumentCacheProtection(IReadOnlyList<string> Active,IReadOnlyList<string> Resume,bool ProtectAll=false);
public sealed record DocumentCacheEntry(string Directory,string Name,long StoredBytes,long ReclaimableBytes,bool CanDelete,string Status,string Fingerprint);
public sealed record DocumentCacheUsage(string Root,long StoredBytes,long ReclaimableBytes,IReadOnlyList<DocumentCacheEntry> Entries);

/// <summary>Read-only plans and lease-checked collection for independent document checkpoints.</summary>
public static class DocumentCacheStorage
{
    private sealed record Inventory(DocumentCacheEntry Entry,HashSet<string> Live);
    private static bool Error(Exception error)=>error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or ArgumentException or InvalidOperationException or KeyNotFoundException;
    private static bool Contains(IReadOnlyList<string> paths,string path)=>paths.Any(value=>string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(value)),Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)),StringComparison.OrdinalIgnoreCase));
    private static string[] Files(string directory)=>LordWorkspaceSession.SafeFiles(directory).Where(path=>Path.GetFileName(path)!="session.lock").Order(StringComparer.Ordinal).ToArray();
    private static string Fingerprint(string directory,IReadOnlyList<string> files)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n',
        files.Select(path=>Path.GetRelativePath(directory,path)+":"+WorkspaceStorageService.HashFile(path)+":"+File.GetLastWriteTimeUtc(path).Ticks)))));
    private static Inventory Examine(string directory,DocumentCacheProtection protection,Func<string,bool> hasPendingDraft)
    {
        string name=Path.GetFileName(directory);long size=0;
        try
        {
            WorkspaceStorageService.CheckNoLinks(directory);var files=Files(directory);size=files.Sum(path=>new FileInfo(path).Length);
            if(!Guid.TryParseExact(name,"N",out _)) throw new InvalidDataException("未知文档缓存目录，保留");
            if(protection.ProtectAll) return new(new(directory,name,size,0,false,"标签记录不可读取，保留全部文档缓存",""),[]);
            if(Contains(protection.Active,directory)) return new(new(directory,name,size,0,false,"已打开文件：保留原始输入、保存基准和撤销历史",""),[]);
            if(!File.Exists(Path.Combine(directory,"document.json")) || !File.Exists(Path.Combine(directory,"session.lock")) || !System.IO.Directory.Exists(Path.Combine(directory,"blobs")))
                throw new InvalidDataException("文档缓存清单或租约文件缺失");
            using var store=new DocumentSessionStore(directory);
            return InspectLeased(directory,files,size,protection,hasPendingDraft,store);
        }
        catch(Exception error) when(Error(error)) { return new(new(directory,name,size,0,false,"已保护："+error.Message,""),[]); }
    }
    private static Inventory InspectLeased(string directory,string[] files,long size,DocumentCacheProtection protection,Func<string,bool> hasPendingDraft,DocumentSessionStore store)
    {
        string metadata=Path.Combine(directory,"document.json");
        if(new FileInfo(metadata).Length>1024*1024) throw new InvalidDataException("文档恢复清单过大");
        string text=File.ReadAllText(metadata);using var json=JsonDocument.Parse(text);
        string[] fields=["Version","Kind","Path","Title","SavedSource","SavedContent","SavedEditor","History","Revision","Storage","Pending"];
        if(json.RootElement.ValueKind!=JsonValueKind.Object || json.RootElement.EnumerateObject().Any(property=>!fields.Contains(property.Name)) || json.RootElement.EnumerateObject().Select(property=>property.Name).Distinct().Count()!=json.RootElement.EnumerateObject().Count())
            throw new InvalidDataException("文档清单含未知或重复字段，保留供兼容版本核对");
        var restored=store.Read();var record=JsonSerializer.Deserialize<DocumentSessionStore.Record>(text)!;
        var live=new[]{record.SavedSource,record.SavedContent,record.SavedEditor,record.Pending}.Concat(record.History.SelectMany(frame=>new[]{frame.Data,frame.Editor})).OfType<string>().ToHashSet(StringComparer.Ordinal);
        foreach(string file in files)
        {
            string relative=Path.GetRelativePath(directory,file).Replace('\\','/');
            if(relative=="document.json") continue;
            if(!relative.StartsWith("blobs/",StringComparison.Ordinal) || relative[6..].Contains('/') || !WorkspaceStorageService.IsHash(relative[6..]) || WorkspaceStorageService.HashFile(file)!=relative[6..])
                throw new InvalidDataException("文档缓存含未知文件或损坏内容："+relative);
        }
        // Unknown directories are evidence even when empty; do not recursively discard them.
        foreach(string child in System.IO.Directory.EnumerateDirectories(directory))
        {
            WorkspaceStorageService.CheckNoLinks(child);
            if(child!=Path.Combine(directory,"blobs") || System.IO.Directory.EnumerateDirectories(child).Any()) throw new InvalidDataException("文档缓存含未知子目录");
        }
        bool resumed=Contains(protection.Resume,directory);
        bool deletable=!resumed && restored.Document.FilePath is not null && record.History.Length==1 && !restored.Document.IsDirty && !hasPendingDraft(restored.Pending) &&
            File.GetLastWriteTimeUtc(metadata)<=DateTime.UtcNow.AddDays(-7) && !restored.Document.SourceChanged();
        long orphan=files.Where(file=>Path.GetDirectoryName(file)==Path.Combine(directory,"blobs") && !live.Contains(Path.GetFileName(file))).Sum(file=>new FileInfo(file).Length);
        string status=resumed ? "工作区续接引用：保留检查点及全部历史" : deletable ? "未被引用且已保存超过 7 天，可清理" : "保留草稿、撤销历史或近期检查点";
        return new(new(directory,record.Title,size,deletable ? size : orphan,deletable,status,Fingerprint(directory,files)),live);
    }
    public static DocumentCacheUsage Inspect(string root,DocumentCacheProtection protection,Func<string,bool>? hasPendingDraft=null)
    {
        root=Path.GetFullPath(root);if(!Directory.Exists(root)) return new(root,0,0,[]);
        WorkspaceStorageService.CheckNoLinks(root);var entries=new List<DocumentCacheEntry>();
        foreach(string directory in Directory.EnumerateDirectories(root)) entries.Add(Examine(directory,protection,hasPendingDraft ?? (pending=>pending.Length>0)).Entry);
        foreach(string file in Directory.EnumerateFiles(root))
        {
            long bytes=0;try { WorkspaceStorageService.CheckNoLinks(file);bytes=new FileInfo(file).Length; } catch(Exception error) when(Error(error)) { }
            entries.Add(new(file,Path.GetFileName(file),bytes,0,false,"未知根目录文件，保留",""));
        }
        return new(root,entries.Sum(entry=>entry.StoredBytes),entries.Sum(entry=>entry.ReclaimableBytes),entries);
    }
    public static StorageCleanupResult Clean(DocumentCacheUsage plan,DocumentCacheProtection protection,Func<string,bool>? hasPendingDraft=null,IProgress<WorkspaceOperationProgress>? progress=null)
    {
        string root=Path.GetFullPath(plan.Root);WorkspaceStorageService.CheckNoLinks(root);
        long bytes=0;int count=0;var retained=new List<string>();
        foreach(var entry in plan.Entries.Where(entry=>entry.ReclaimableBytes>0))
        {
            try
            {
                string directory=WorkspaceStorageService.Child(root,Path.GetFileName(entry.Directory));
                if(!string.Equals(directory,Path.GetFullPath(entry.Directory),StringComparison.OrdinalIgnoreCase) || !Guid.TryParseExact(Path.GetFileName(directory),"N",out _)) throw new IOException("文档清理路径无效");
                if(protection.ProtectAll || Contains(protection.Active,directory)) throw new IOException("文档目前正在使用或续接记录已保护");
                if(!File.Exists(Path.Combine(directory,"session.lock")) || !File.Exists(Path.Combine(directory,"document.json")) || !Directory.Exists(Path.Combine(directory,"blobs"))) throw new IOException("文档缓存已变化");
                using var store=new DocumentSessionStore(directory);
                var files=Files(directory);var current=InspectLeased(directory,files,files.Sum(path=>new FileInfo(path).Length),protection,hasPendingDraft ?? (pending=>pending.Length>0),store);
                if(current.Entry.Fingerprint!=entry.Fingerprint) throw new IOException("预览之后文档缓存已变化，请刷新");
                progress?.Report(new("清理独立文档缓存",count));
                if(entry.CanDelete && current.Entry.CanDelete)
                { WorkspaceStorageService.DeleteTree(directory,root);bytes+=current.Entry.StoredBytes;count++; }
                else if(!entry.CanDelete)
                {
                    var collected=WorkspaceStorageService.CollectBlocks(Path.Combine(directory,"blobs"),current.Live);
                    bytes+=collected.ReclaimedBytes;count+=collected.RemovedFiles;retained.AddRange(collected.Protected);
                }
                else retained.Add(entry.Name+"：现在有续接引用，保留");
            }
            catch(Exception error) when(Error(error)) { retained.Add(entry.Name+"："+error.Message); }
        }
        return new(bytes,count,retained);
    }
}
