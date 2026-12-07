using System.IO;
using Nephren.Core;

namespace Nephren.Desktop.Workspaces;

public sealed class CreationContext
{
    public Guid Id { get; set; }
    public bool Open { get; set; }
    public bool Active { get; set; }
}
public abstract record WorkbenchTarget(Guid Id);
public sealed record ProjectTarget(ProjectEditSession Session) : WorkbenchTarget(Session.Id);
public sealed record DocumentTarget(DocumentEditSession Session) : WorkbenchTarget(Session.Id);
public sealed record OriginalTarget(TemplatePreviewSession Session) : WorkbenchTarget(Session.Id);
public sealed record CreationTarget(CreationContext Session) : WorkbenchTarget(Session.Id);
public sealed record WorkbenchTab(Guid Id,string Title,string Location,bool Active);

/// <summary>Typed navigation and tab projection, independent of WPF controls and window focus.</summary>
public sealed class WorkbenchNavigation(WorkbenchSessionManager manager)
{
    public List<TemplatePreviewSession> Previews { get; }=[];
    public TemplatePreviewSession? ActivePreview { get; set; }
    public CreationContext Creation { get; }=new();
    public WorkbenchTarget? Resolve(Guid id)
    {
        if(manager.Sessions.FirstOrDefault(session=>session.Id==id) is { } project) return new ProjectTarget(project);
        if(manager.Documents.FirstOrDefault(session=>session.Id==id) is { } document) return new DocumentTarget(document);
        if(Previews.FirstOrDefault(session=>session.Id==id && !session.Closed) is { } original) return new OriginalTarget(original);
        return Creation.Open && Creation.Id==id ? new CreationTarget(Creation) : null;
    }
    public WorkbenchTarget? Editable => manager.ActiveDocument is { } document ? new DocumentTarget(document)
        : manager.Active is { } project ? new ProjectTarget(project) : null;
    public WorkbenchTarget? Current => Creation is { Open:true,Active:true } ? new CreationTarget(Creation)
        : ActivePreview is { Closed:false } original ? new OriginalTarget(original) : Editable;
    public bool CanSaveAll => manager.Sessions.Count+manager.Documents.Count>0 && !manager.Sessions.Any(session=>session.IsBusy);
    public static string ProjectName(ProjectEditSession project) => LordContextResolver.Resolve(project.Workspace.Owner,false,false).Name;
    public IReadOnlyList<WorkbenchTab> Tabs()
    {
        Guid? active=Current?.Id;
        return manager.Sessions.Select(project=>new WorkbenchTab(project.Id,
            ProjectName(project)+(project.IsDirty ? " ●" : "")+(project.IsBusy ? " · 保存中" : "")+(project.SourceChanged ? " · 外部已更改" : "")+(project.CheckpointError is null ? "" : " · 草稿未备份"),
            project.Workspace.Name+"\n"+project.Workspace.TargetDirectory+(project.SourceChanged ? "\n原作品已在外部更改；当前草稿保留，可重新载入或克隆为新领主。" : "")+
            (project.CheckpointError is null ? "" : "\n草稿检查点未完成："+project.CheckpointError),project.Id==active))
            .Concat(manager.Documents.Select(document=>new WorkbenchTab(document.Id,
                (document.Document.FilePath is { } path ? Path.GetFileName(path) : document.Document.Title)+(document.IsDirty ? " ●" : "")+
                (document.SourceChanged ? " · 外部已更改" : "")+(document.CheckpointError is null ? "" : " · 草稿未备份"),document.Document.FilePath ?? "尚未保存",document.Id==active)))
            .Concat(Previews.Where(preview=>!preview.Closed).Select(preview=>new WorkbenchTab(preview.Id,preview.Label+"〔只读〕",preview.Catalog.SourceKey,preview.Id==active)))
            .Concat(Creation.Open ? [new WorkbenchTab(Creation.Id,"新建领主","创建工作副本",Creation.Id==active)] : Array.Empty<WorkbenchTab>()).ToArray();
    }
}
