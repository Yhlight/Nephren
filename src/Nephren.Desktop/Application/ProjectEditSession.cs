using System.Text.Json;
using System.IO;
using Nephren.Core;

namespace Nephren.Desktop.Workspaces;

public enum WorkspacePage { Overview, Behavior, Castle, Assets }
public sealed record WorkspaceDraft(Dictionary<string, string> Editors, Guid? Lord, Guid? Castle, WorkspacePage? Page = null);
public sealed record WorkspaceRelated(string Label, string Path, Guid? FileId);
public sealed record WorkspaceDiagnostic(string Message, string Location, string Path, Guid? FileId, string? FilePath,
    DocumentSeverity Severity, IReadOnlyList<WorkspaceRelated>? Related = null);
public sealed record LordViewState(string? Category, string Search, bool OnlyChanged, bool ShowHelp, double Scroll,int? VoiceLord=null);
public sealed record CastleViewState(int Step, int Preview, int Insertion, int[] Steps, int[] Markers,
    Dictionary<int, int[]> PartialCells, double Zoom, double CenterX, double CenterY, bool Future, bool ShowMarkers);

/// <summary>Editor data belongs to a work, independently of the controls currently displaying it.</summary>
public sealed class ProjectEditorState
{
    public Dictionary<string, string> Drafts { get; } = [];
    public Dictionary<Guid, CastleEditingSession> CastleSessions { get; } = [];
    public Dictionary<Guid, (LordDocument Document, string Label, bool Custom)> Comparisons { get; } = [];
    public Dictionary<Guid, LordViewState> LordViews { get; } = [];
    public LordViewState? OwnerView { get; set; }
    public Dictionary<Guid, CastleViewState> CastleViews { get; } = [];
    public List<WorkspaceDiagnostic> Diagnostics { get; } = [];
    public IndustryReport? Industry { get; set; }
    public string IssueSummary { get; set; } = "点击检查以查看当前作品。";
    public Guid? Lord { get; set; }
    public Guid? Castle { get; set; }
    public WorkspacePage Page { get; set; }
    public bool HasPendingInput { get; set; }
}

public sealed class ProjectEditSession : IDisposable
{
    // Optional UI fields stay inside PendingState; the outer recovery format remains version 3.
    public LordWorkspaceSession Workspace { get; }
    public WorkspaceWorkflow Workflow { get; }
    public ProjectEditorState Editors { get; } = new();
    public Guid Id => Workspace.Id;
    public bool IsBusy { get; internal set; }
    public string? CheckpointError { get; internal set; }
    public bool SourceChanged { get; internal set; }
    public bool IsDirty => Workspace.IsDirty || Editors.Drafts.Count > 0 || Editors.HasPendingInput;

    public ProjectEditSession(LordWorkspaceSession workspace, WorkspaceCommitService? commitService = null)
    {
        Workspace = workspace;
        Workflow = new(workspace, commitService);
        if (workspace.PendingState.Length > 0 && JsonSerializer.Deserialize<WorkspaceDraft>(workspace.PendingState) is { } draft)
        {
            foreach (var pair in draft.Editors) Editors.Drafts[pair.Key] = pair.Value;
            Editors.Lord = draft.Lord;
            Editors.Castle = draft.Castle;
            if (draft.Page is { } page && Enum.IsDefined(page)) Editors.Page = page;
        }
    }

    public void Checkpoint()
    {
        try
        {
            if (CheckpointError is not null) Workspace.RetryStaging();
            Workspace.SetPendingState(Editors.Drafts.Count == 0 ? "" :
                JsonSerializer.Serialize(new WorkspaceDraft(Editors.Drafts, Editors.Lord, Editors.Castle, Editors.Page)));
            CheckpointError = null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { CheckpointError = error.Message; throw; }
    }

    public bool Matches(string directory) => SameDirectory(directory, Workspace.Owner.Directory) ||
        SaveDirectories.Any(path => SameDirectory(directory, path));
    internal IEnumerable<string> SaveDirectories => new[] { Workspace.TargetDirectory }.Concat(Workspace.OriginalName is { } original
        ? [new LordDeployment(Workspace.DataDirectory).Destination(original, Workspace.IsCustom)] : []);

    internal static bool SameDirectory(string first, string second) => string.Equals(
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(first)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(second)),
        StringComparison.OrdinalIgnoreCase);
    public void Dispose()
    {
        // A staging failure must leave the entire session available for retry.
        try { Workspace.Dispose(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { CheckpointError = error.Message; throw; }
        Editors.Drafts.Clear(); Editors.CastleSessions.Clear(); Editors.Comparisons.Clear();
        Editors.LordViews.Clear(); Editors.CastleViews.Clear(); Editors.Diagnostics.Clear();
        Editors.OwnerView = null; Editors.Industry = null; Editors.HasPendingInput = false;
    }
}

/// <summary>Opening, activation and closing have separate lifetimes. Activation never disposes a work.</summary>
public sealed record ProjectSaveFailure(Guid Id, string Name, string Message);
public sealed record ProjectSaveBatchResult(IReadOnlyList<Guid> Saved, IReadOnlyList<ProjectSaveFailure> Failures, bool Canceled);

public sealed class WorkbenchSessionManager(WorkspaceCommitService? commitService = null) : IDisposable
{
    private readonly List<ProjectEditSession> sessions = [];
    private readonly List<DocumentEditSession> documents = [];
    private bool disposed;
    public IReadOnlyList<ProjectEditSession> Sessions => sessions;
    public ProjectEditSession? Active { get; private set; }
    public IReadOnlyList<DocumentEditSession> Documents => documents;
    public DocumentEditSession? ActiveDocument { get; private set; }
    internal SemaphoreSlim WriteGate { get; } = new(1, 1);
    public ProjectEditSession? Find(string directory) => sessions.FirstOrDefault(item => item.Matches(directory));
    public ProjectEditSession Add(LordWorkspaceSession workspace)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (sessions.FirstOrDefault(item => ReferenceEquals(item.Workspace, workspace)) is { } same) return same;
        var project = new ProjectEditSession(workspace, commitService);
        if (project.SaveDirectories.Any(path => Find(path) is not null))
            throw new InvalidOperationException("此保存目标或原始目录已在另一个作品中打开，请切换到已有作品，或恢复为新作品。");
        sessions.Add(project);
        return project;
    }
    public void Activate(ProjectEditSession? project)
    {
        if (project is not null && !sessions.Contains(project)) throw new InvalidOperationException("作品尚未打开。");
        Active = project;
        ActiveDocument = null;
    }
    public DocumentEditSession? FindDocument(string path) => documents.FirstOrDefault(item=>ProjectEditSession.SameDirectory(item.SourcePath,path));
    public DocumentEditSession AddDocument(DocumentEditSession document)
    {
        ObjectDisposedException.ThrowIf(disposed,this);
        if(documents.Contains(document)) return document;
        if(FindDocument(document.SourcePath) is not null) throw new InvalidOperationException("此文件已在另一个标签打开。");
        documents.Add(document); return document;
    }
    public void ActivateDocument(DocumentEditSession document)
    {
        if(!documents.Contains(document)) throw new InvalidOperationException("文件尚未打开。");
        Active=null; ActiveDocument=document;
    }
    public void CloseDocument(DocumentEditSession document,bool retainCache=false)
    {
        if(!documents.Contains(document)) return;
        document.Dispose(); documents.Remove(document);
        if(ReferenceEquals(ActiveDocument,document)) ActiveDocument=null;
        if(!retainCache) document.ForgetCache();
    }
    public void CheckDocumentDestination(DocumentEditSession document,string path)
    {
        if(FindDocument(path) is { } other && !ReferenceEquals(other,document)) throw new IOException("目标文件已在另一个标签打开，请使用其他名称。");
        if(sessions.Any(project=>project.SaveDirectories.Any(directory=>ProjectEditSession.SameDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!,directory))))
            throw new IOException("目标属于已打开的领主作品，请在该作品中导入文件副本。");
    }
    public void Close(ProjectEditSession project)
    {
        if (project.IsBusy) throw new InvalidOperationException("请等待此作品保存完成。");
        if (!sessions.Contains(project)) return;
        project.Dispose();
        sessions.Remove(project);
        if (ReferenceEquals(Active, project)) Active = null;
    }
    public string? RenameProblem(ProjectEditSession project, string name)
    {
        string target = new LordDeployment(project.Workspace.DataDirectory).Destination(name, project.Workspace.IsCustom);
        return sessions.Any(other => !ReferenceEquals(other, project) && other.Matches(target)) ? "此名称的保存目标已在另一个作品中打开。" : null;
    }
    public void Rename(ProjectEditSession project, string name)
    {
        if (!sessions.Contains(project) || project.IsBusy) throw new InvalidOperationException("作品未打开或正在保存。");
        if (RenameProblem(project, name) is { } problem) throw new InvalidOperationException(problem);
        project.Workspace.Rename(name);
    }
    public void Clear(bool retainDocumentCaches=false)
    {
        if (sessions.Any(project => project.IsBusy)) throw new InvalidOperationException("请等待作品保存完成。");
        foreach (var project in sessions.ToArray()) Close(project);
        foreach (var document in documents.ToArray()) CloseDocument(document,retainDocumentCaches);
    }
    public void Dispose()
    {
        if (disposed) return;
        Clear(retainDocumentCaches:true); WriteGate.Dispose(); disposed = true;
    }
    public async Task<ProjectSaveBatchResult> SaveAllAsync(Func<ProjectEditSession, Task<bool>> save, CancellationToken cancellation = default)
    {
        var saved = new List<Guid>(); var failures = new List<ProjectSaveFailure>();
        foreach (var project in sessions.ToArray())
        {
            if (cancellation.IsCancellationRequested) return new(saved, failures, true);
            if (!sessions.Contains(project)) continue;
            try
            {
                if (!await save(project)) return new(saved, failures, true);
                saved.Add(project.Id);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return new(saved, failures, true); }
            catch (Exception error) { failures.Add(new(project.Id, project.Workspace.Name, error.Message)); }
        }
        return new(saved, failures, cancellation.IsCancellationRequested);
    }
}
