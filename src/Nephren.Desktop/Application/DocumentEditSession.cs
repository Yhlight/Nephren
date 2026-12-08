using System.IO;
using System.Text.Json;
using Nephren.Core;

namespace Nephren.Desktop.Workspaces;

public sealed record DocumentDraft(string Raw,WorkspacePage Page,LordViewState? LordView=null,CastleViewState? CastleView=null);

/// <summary>One external document owns its history, raw inputs, view and durable checkpoint.</summary>
public sealed class DocumentEditSession : IDisposable
{
    private readonly DocumentSessionStore store;
    private bool disposed;
    private long checkpointVersion;
    private sealed record CheckpointState(long Version,string? Path,string Title,string Pending);
    private CheckpointState? checkpointState;
    internal bool Preparing { get; set; }
    public Guid Id { get; }
    public string SourcePath { get; private set; }
    public string CacheDirectory => store.DirectoryPath;
    public GameDocument Document { get; }
    public ProjectEditorState Editors { get; } = new();
    public string? CheckpointError { get; private set; }
    public bool SourceChanged { get; set; }
    public bool IsDirty => Document.IsDirty || Editors.Drafts.Count>0 || Editors.HasPendingInput;
    public string DraftKey => (Document is LordDocument ? "lord:" : "castle:")+Id;
    public event EventHandler? Changed;
    public DocumentEditSession(GameDocument document,string sourcePath,string cacheRoot) : this(document,sourcePath,
        Path.Combine(cacheRoot,Guid.NewGuid().ToString("N")),Guid.NewGuid(),null) { }
    private DocumentEditSession(GameDocument document,string sourcePath,string cache,Guid id,DocumentSessionStore? existing)
    {
        Document=document; SourcePath=Path.GetFullPath(sourcePath); Id=id; store=existing ?? new(cache);
        if(document is LordDocument) { Editors.Lord=id; Editors.Page=WorkspacePage.Behavior; }
        else { Editors.Castle=id; Editors.Page=WorkspacePage.Castle; }
        document.Changed+=DocumentChanged;
    }
    public static DocumentEditSession Recover(string directory,string sourcePath,Guid id)
    {
        var store=new DocumentSessionStore(directory);
        try
        {
            var saved=store.Read();
            var session=new DocumentEditSession(saved.Document,sourcePath,directory,id,store);
            if(saved.Pending.Length>0)
            {
                var draft=JsonSerializer.Deserialize<DocumentDraft>(saved.Pending) ?? throw new InvalidDataException("文件草稿无效。");
                if(draft.Raw is null || !Enum.IsDefined(draft.Page)) throw new InvalidDataException("文件草稿版本无效。");
                if(draft.Raw.Length>0) session.Editors.Drafts[session.DraftKey]=draft.Raw;
                session.Editors.Page=draft.Page;
                if(draft.LordView is { } view) session.Editors.LordViews[id]=view;
                if(draft.CastleView is { } castle) session.Editors.CastleViews[id]=castle;
            }
            return session;
        }
        catch { store.Dispose(); throw; }
    }
    private void DocumentChanged(object? sender,EventArgs e)
    {
        checkpointVersion++;
        if(Document.FilePath is { } path) SourcePath=path;
        try { if(!Preparing) Checkpoint(); }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or InvalidDataException) { CheckpointError=error.Message; }
        Changed?.Invoke(this,EventArgs.Empty);
    }
    private CheckpointState CaptureCheckpoint() => new(checkpointVersion,Document.FilePath,Document.Title,
        JsonSerializer.Serialize(new DocumentDraft(Editors.Drafts.GetValueOrDefault(DraftKey,""),Editors.Page,
            Editors.LordViews.GetValueOrDefault(Id),Editors.CastleViews.GetValueOrDefault(Id))));
    public void Checkpoint() => WriteCheckpoint(CaptureCheckpoint());
    internal void CheckpointIfChanged()
    {
        ObjectDisposedException.ThrowIf(disposed,this);
        var next=CaptureCheckpoint();
        if(CheckpointError is null && next==checkpointState)
        { using var current=WorkflowTrace.Step("document-checkpoint-current",Id);return; }
        WriteCheckpoint(next);
    }
    private void WriteCheckpoint(CheckpointState next)
    {
        try
        {
            store.Write(Document,next.Pending);
            checkpointState=next;
            CheckpointError=null;
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or InvalidDataException) { CheckpointError=error.Message; throw; }
    }
    public void Discard()
    {
        Editors.Drafts.Clear(); Editors.HasPendingInput=false; Document.DiscardChanges(); Checkpoint();
    }
    public void Dispose()
    {
        if(disposed) return;
        Checkpoint(); Document.Changed-=DocumentChanged; store.Dispose();
        Editors.Drafts.Clear(); Editors.CastleSessions.Clear(); Editors.LordViews.Clear(); Editors.CastleViews.Clear();
        Editors.Diagnostics.Clear(); Editors.Comparisons.Clear(); disposed=true;
    }
    // Rejected recovery must release its lease without rewriting evidence it cannot interpret.
    internal void ReleaseUnchanged()
    {
        if(disposed) return;
        Document.Changed-=DocumentChanged;store.Dispose();disposed=true;
    }
    internal void ForgetCache()
    {
        try { store.Forget(); }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or InvalidOperationException)
        { DiagnosticLog.Error("清理已关闭文档缓存",error); }
    }
}

public interface IDocumentEditors
{
    void Capture();
    bool Apply();
    void Rebind();
}
public sealed class DocumentWorkflow(DocumentEditSession session)
{
    public bool Prepare(IDocumentEditors editors)
    {
        using var timing=WorkflowTrace.Step("prepare-document",session.Id);
        editors.Capture();
        session.Preparing=true;
        try
        {
            if(!editors.Apply()) return false;
            session.Editors.Drafts.Clear(); session.Editors.HasPendingInput=false;
            session.Checkpoint(); editors.Rebind(); return true;
        }
        finally { session.Preparing=false; }
    }
    public async Task SavePreparedAsync(string path,Func<GameDocument,string,Task> save)
    {
        using var timing=WorkflowTrace.Step("write-document",session.Id);
        await save(session.Document,path);
        session.SourceChanged=false; session.Checkpoint();
    }
}

public abstract record WorkbenchOpenItem(string Path);
public sealed record OpenProjectFile(string File,LocalLord Owner) : WorkbenchOpenItem(File);
public sealed record OpenStandaloneFile(string File) : WorkbenchOpenItem(File);
public sealed record OpenLordArchive(string File) : WorkbenchOpenItem(File);
public static class WorkbenchOpenService
{
    public static bool Supports(IReadOnlyList<string> paths) => paths.Count is >0 and <=512 &&
        (paths.Count==1 && Path.GetExtension(paths[0]).Equals(".zip",StringComparison.OrdinalIgnoreCase) ||
         paths.All(path=>Path.GetExtension(path).ToLowerInvariant() is ".lordjson" or ".aivjson" or ".aiv"));
    public static IReadOnlyList<WorkbenchOpenItem> Plan(IReadOnlyList<string> paths,IReadOnlyList<LocalLord> owners)
    {
        if(!Supports(paths)) throw new InvalidDataException("可同时打开多份行为或蓝图；ZIP 请单独导入。");
        return paths.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).Select(path=>
        {
            if(Path.GetExtension(path).Equals(".zip",StringComparison.OrdinalIgnoreCase)) return (WorkbenchOpenItem)new OpenLordArchive(path);
            var owner=owners.FirstOrDefault(owner=>ProjectEditSession.SameDirectory(Path.GetDirectoryName(path)!,owner.Directory) &&
                Path.GetExtension(path).ToLowerInvariant() is ".lordjson" or ".aivjson");
            return owner is null ? new OpenStandaloneFile(path) : new OpenProjectFile(path,owner);
        }).ToArray();
    }
    public static GameDocument Load(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    { ".lordjson"=>LordDocument.Load(path),".aivjson"=>CastleDocument.Load(path),".aiv"=>LegacyCastleImport.Load(path),_=>throw new InvalidDataException("文件类型不受支持。") };
}
