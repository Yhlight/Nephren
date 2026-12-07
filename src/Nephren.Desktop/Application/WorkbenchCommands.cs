using Nephren.Core;

namespace Nephren.Desktop.Workspaces;

/// <summary>Lifecycle decisions use the captured session. The shell supplies dialogs and editor adapters.</summary>
public sealed class WorkbenchCommands(WorkbenchSessionManager manager)
{
    public bool TryLeaveProject(ProjectEditSession project,IWorkspaceEditors editors,Func<string,WorkspaceLeaveChoice> choose,Func<bool> save)
    {
        if(!manager.Sessions.Contains(project)) throw new InvalidOperationException("作品已经关闭。");
        return !project.IsBusy && project.Workflow.TryLeave(editors,choose,save);
    }
    public bool TryLeaveDocument(DocumentEditSession document,IDocumentEditors editors,Func<string,WorkspaceLeaveChoice> choose,Func<bool> save)
    {
        if(!manager.Documents.Contains(document)) throw new InvalidOperationException("文件已经关闭。");
        editors.Capture();
        if(!document.IsDirty) return true;
        return choose(document.Document.Title) switch
        {
            WorkspaceLeaveChoice.Save=>save(),
            WorkspaceLeaveChoice.Discard=>Discard(document),
            _=>false
        };
    }
    private static bool Discard(DocumentEditSession document) { document.Discard(); return true; }
    public async Task<ProjectSaveBatchResult> SaveAllAsync(Func<ProjectEditSession,Task<bool>> saveProject,Func<DocumentEditSession,Task<bool>> saveDocument,CancellationToken cancellation)
    {
        var documents=manager.Documents.ToArray();
        var result=await manager.SaveAllAsync(saveProject,cancellation);
        var saved=result.Saved.ToList(); var failures=result.Failures.ToList();
        if(result.Canceled) return result;
        foreach(var document in documents)
        {
            if(cancellation.IsCancellationRequested) return new(saved,failures,true);
            if(!manager.Documents.Contains(document)) continue;
            try
            {
                if(!await saveDocument(document)) return new(saved,failures,true);
                saved.Add(document.Id);
            }
            catch(OperationCanceledException) when(cancellation.IsCancellationRequested) { return new(saved,failures,true); }
            catch(Exception error) { failures.Add(new(document.Id,document.Document.Title,error.Message)); }
        }
        return new(saved,failures,cancellation.IsCancellationRequested);
    }
}
