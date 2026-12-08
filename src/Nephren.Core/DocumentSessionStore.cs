using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nephren.Core;

/// <summary>Separate from game files and lord recovery: bounded, leased standalone editing checkpoints.</summary>
public sealed class DocumentSessionStore : IDisposable
{
    internal sealed record Frame(string Data, string? Editor);
    internal sealed record Record(int Version,string Kind,string? Path,string Title,string SavedSource,string SavedContent,
        string? SavedEditor,Frame[] History,int Revision,string? Storage,string? Pending);
    private readonly FileStream lease;
    private readonly Dictionary<string,string> textBlocks = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<string> capturedText = new(ReferenceEqualityComparer.Instance);
    private HashSet<string> live = [];
    private bool disposed;
    private string? lastMetadata;
    private string? lastPending;
    public string DirectoryPath { get; }
    private string Blocks => Path.Combine(DirectoryPath,"blobs");
    private string Metadata => Path.Combine(DirectoryPath,"document.json");
    public DocumentSessionStore(string directory)
    {
        DirectoryPath=Path.GetFullPath(directory); WorkspaceStorageService.CheckNoLinks(DirectoryPath);
        Directory.CreateDirectory(DirectoryPath);
        lease=new FileStream(Path.Combine(DirectoryPath,"session.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.Delete);
        try { Directory.CreateDirectory(Blocks); WorkspaceStorageService.CheckNoLinks(Blocks); }
        catch { lease.Dispose(); throw; }
    }
    private string Put(string value)
    {
        capturedText.Add(value);
        if(!textBlocks.TryGetValue(value,out var hash))
        {
            byte[] bytes=Encoding.UTF8.GetBytes(value);
            if(bytes.LongLength>128L*1024*1024) throw new InvalidDataException("文档恢复内容过大，当前内容仍保留在内存中。");
            hash=Convert.ToHexString(SHA256.HashData(bytes));
            string path=WorkspaceStorageService.Child(Blocks,hash);
            if(File.Exists(path)) { if(WorkspaceStorageService.HashFile(path)!=hash) throw new InvalidDataException("文档恢复内容块损坏，原缓存已保留。"); }
            else AtomicFile.WriteBytes(path,bytes);
            textBlocks[value]=hash;
        }
        live.Add(hash); return hash;
    }
    private string Get(string hash)
    {
        if(hash is null || !WorkspaceStorageService.IsHash(hash)) throw new InvalidDataException("文档恢复内容指纹无效。");
        string path=WorkspaceStorageService.Child(Blocks,hash);
        if(new FileInfo(path).Length>128L*1024*1024 || WorkspaceStorageService.HashFile(path)!=hash) throw new InvalidDataException("文档恢复内容缺失或损坏，原缓存已保留。");
        return File.ReadAllText(path,new UTF8Encoding(false,true));
    }
    public void Write(GameDocument document,string pending="")
    {
        using var timing=WorkflowTrace.Step("document-checkpoint");
        ObjectDisposedException.ThrowIf(disposed,this);
        if(document.IsReadOnly) throw new InvalidDataException("只读资料不建立独立编辑缓存。");
        // The view serializes a new string on each checkpoint. Reuse equal pending text
        // without retaining each allocation or repeatedly reading the same content block.
        if(lastPending==pending) pending=lastPending!; else lastPending=pending;
        live=[];
        capturedText.Clear();Record record;
        try { record=document.CaptureSession(Put) with { Pending=pending.Length==0 ? null : Put(pending) }; }
        finally
        {
            // Equal content can have different string identities after saving or editor-only history.
            // Retain only the current captured references, including on a failed capture.
            foreach(var key in textBlocks.Keys.Where(key=>!capturedText.Contains(key)).ToArray()) textBlocks.Remove(key);
        }
        string metadata=JsonSerializer.Serialize(record);
        foreach(string hash in live)
            // HashFile checks every ancestor for links; Child would repeat that walk.
            if(!WorkspaceStorageService.IsHash(hash) || WorkspaceStorageService.HashFile(Path.Combine(Blocks,hash))!=hash) throw new InvalidDataException("文档恢复内容块损坏，原缓存已保留。");
        if(metadata==lastMetadata && File.Exists(Metadata))
        {
            WorkspaceStorageService.CheckNoLinks(Metadata);
            if(File.ReadAllText(Metadata)==metadata)
            {
                using var skipped=WorkflowTrace.Step("document-checkpoint-unchanged");return;
            }
        }
        using var writeTiming=WorkflowTrace.Step("document-checkpoint-write");
        AtomicFile.WriteText(Metadata,metadata,overwrite:true);
        lastMetadata=metadata;
        // Only verified hash-named orphan blocks in this leased cache can be collected.
        WorkspaceStorageService.CollectBlocks(Blocks,live);
    }
    public (GameDocument Document,string Pending) Read()
    {
        ObjectDisposedException.ThrowIf(disposed,this);
        if(new FileInfo(Metadata).Length>1024*1024) throw new InvalidDataException("文档恢复清单过大。");
        WorkspaceStorageService.CheckNoLinks(Metadata);
        var record=JsonSerializer.Deserialize<Record>(File.ReadAllText(Metadata)) ?? throw new InvalidDataException("文档恢复清单无效。");
        if(record.Version!=1 || record.History is not { Length: >0 and <=64 } || record.Revision<0 || record.Revision>=record.History.Length || record.Title is null)
            throw new InvalidDataException("文档恢复版本或历史无效；保留原缓存供兼容版本处理。");
        if(record.History.Any(frame=>frame is null)) throw new InvalidDataException("文档恢复历史条目无效。");
        return (GameDocument.RestoreSession(record,Get),record.Pending is null ? "" : Get(record.Pending));
    }
    public void Dispose() { if(disposed) return; lease.Dispose(); textBlocks.Clear(); capturedText.Clear(); lastPending=null; disposed=true; }
    public void Forget()
    {
        if(!disposed || !Guid.TryParseExact(Path.GetFileName(DirectoryPath),"N",out _)) throw new InvalidOperationException("只清理已关闭且具有明确身份的文档缓存。");
        WorkspaceStorageService.CheckNoLinks(DirectoryPath);
        using var handle=new FileStream(Path.Combine(DirectoryPath,"session.lock"),FileMode.Open,FileAccess.ReadWrite,FileShare.Delete);
        using var metadata=JsonDocument.Parse(File.ReadAllText(Metadata));
        if(metadata.RootElement.GetProperty("Version").GetInt32()!=1) throw new InvalidDataException("文档缓存版本变化，保留该目录。");
        WorkspaceStorageService.DeleteTree(DirectoryPath,Path.GetDirectoryName(DirectoryPath)!);
    }
}

public abstract partial class GameDocument
{
    protected virtual string? CaptureSessionStorage() => null;
    protected virtual void RestoreSessionStorage(string? value) { if(value is not null) throw new InvalidDataException("文档恢复存储上下文无效。"); }
    protected virtual void ValidateSessionEditor(string? value) { if(value is not null) throw new InvalidDataException("文档编辑状态无效。"); }
    internal DocumentSessionStore.Record CaptureSession(Func<string,string> put) => new(1,this is LordDocument ? "lord" : "castle",FilePath,Title,
        put(savedSource),put(savedContent),savedEditor is null ? null : put(savedEditor),
        history.Select(frame=>new DocumentSessionStore.Frame(put(frame.Data),frame.Editor is null ? null : put(frame.Editor))).ToArray(),revision,CaptureSessionStorage(),null);
    internal static GameDocument RestoreSession(DocumentSessionStore.Record record,Func<string,string> get)
    {
        if(record.Kind is not ("lord" or "castle") || record.Path is { } path && (!Path.IsPathFullyQualified(path) ||
            !Path.GetExtension(path).Equals(record.Kind=="lord" ? ".lordjson" : ".aivjson",StringComparison.OrdinalIgnoreCase))) throw new InvalidDataException("文档恢复类型或路径无效。");
        string source=get(record.SavedSource);
        GameDocument document=record.Kind=="lord" ? LordDocument.Parse(source) : CastleDocument.Parse(source);
        string saved=get(record.SavedContent);
        if(!JsonNode.DeepEquals(ParseObject(source),ParseObject(saved,checkSize:false))) throw new InvalidDataException("文档保存基准无效。");
        document.history.Clear();
        long total=0;
        foreach(var frame in record.History)
        {
            string data=get(frame.Data); string? editor=frame.Editor is null ? null : get(frame.Editor);
            total+=data.Length+(editor?.Length ?? 0);
            if(total>256L*1024*1024) throw new InvalidDataException("文档恢复历史超过容量限制。");
            document.Root=ParseObject(data,checkSize:false); document.ValidateSessionEditor(editor);
            document.history.Add(new(data,editor));
        }
        document.revision=record.Revision; document.savedSource=source; document.savedContent=saved;
        document.savedEditor=record.SavedEditor is null ? null : get(record.SavedEditor);
        document.Root=ParseObject(saved,checkSize:false); document.ValidateSessionEditor(document.savedEditor);
        document.Root=ParseObject(document.history[document.revision].Data,checkSize:false);
        document.RestoreEditorState(document.history[document.revision].Editor);
        document.FilePath=record.Path; document.Title=record.Title;
        document.RestoreSessionStorage(record.Storage);
        return document;
    }
    public bool SourceChanged()
    {
        if(FilePath is null) return false;
        try { if(!File.Exists(FilePath) || ReadFile(FilePath)!=savedSource) return true; CheckCompanionSave(FilePath); return false; }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or InvalidDataException) { return true; }
    }
    public void DiscardChanges()
    {
        EnsureEditable(); Root=ParseObject(savedContent,checkSize:false); RestoreEditorState(savedEditor);
        history.Clear(); history.Add(new(savedContent,savedEditor)); revision=0; ContentVersion++;
        Changed?.Invoke(this,EventArgs.Empty);
    }
}
