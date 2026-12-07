using System.IO;
using System.Windows;
using Nephren.Core;
using Nephren.Desktop.Workspaces;

namespace Nephren.Desktop;

public partial class MainWindow
{
    private WorkbenchResumeStore? resumeStore;
    private bool restoringWorkbench=true,resumeWriteFailed;
    private readonly List<WorkbenchResumeItem> deferredResume=[];
    private readonly HashSet<Guid> excludedResume=[];
    private void InitializeWorkbenchResume() => resumeStore=new(Path.Combine(Path.GetDirectoryName(settingsPath)!,"workbench-v1.json"));
    private void PersistWorkbench()
    {
        if(restoringWorkbench || bindingWorkspace || closingMainWindow || resumeStore is null || resumeWriteFailed) return;
        try
        {
            var items=workbench.Sessions.Where(project=>!excludedResume.Contains(project.Id)).Select(project=>new WorkbenchResumeItem(project.Id,"project",
                Cache:project.Workspace.CacheDirectory,Data:project.Workspace.DataDirectory,Name:project.Workspace.OriginalName ?? project.Workspace.Name,
                Custom:project.Workspace.IsCustom,Page:project.Editors.Page))
                .Concat(workbench.Documents.Where(document=>!excludedResume.Contains(document.Id)).Select(document=>new WorkbenchResumeItem(document.Id,"document",document.CacheDirectory,document.SourcePath,Page:document.Editors.Page)))
                .Concat(templatePreviews.Select(preview=>new WorkbenchResumeItem(preview.Id,preview.Resource is OriginalBehaviorResource ? "behavior" : preview.Resource is OriginalCastleResource ? "castle" : "original",
                    Source:preview.Catalog.SourceKey,Name:preview.Identity.Directory,Page:preview.Page,Castle:GameLibrary.Templates(preview.Identity).ToList().IndexOf(preview.SelectedCastle))))
                .ToArray();
            var known=items.Select(item=>item.Id).ToHashSet();
            Guid? active=activePreview?.Id ?? workbench.ActiveDocument?.Id ?? workbench.Active?.Id;
            resumeStore.Save(new(items.Concat(deferredResume.Where(item=>!known.Contains(item.Id))).ToArray(),active));
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or InvalidDataException)
        { resumeWriteFailed=true; DiagnosticLog.Error("保存工作区标签",error); Status.ToolTip="工作区标签未保存，当前编辑仍保留："+error.Message; }
    }
    private static bool OwnedResumeCache(string? path,string root)
    {
        if(path is null || !Path.IsPathFullyQualified(path)) return false;
        return ProjectEditSession.SameDirectory(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path))!,root) &&
            Guid.TryParseExact(Path.GetFileName(Path.TrimEndingDirectorySeparator(path)),"N",out _);
    }
    private async Task RestoreWorkbench()
    {
        if(!restoringWorkbench) return;
        if(workbench.Sessions.Count>0 || workbench.Documents.Count>0) { restoringWorkbench=false; PersistWorkbench(); return; }
        var saved=resumeStore?.Read() ?? new WorkbenchResume([],null);
        var restored=new Dictionary<Guid,object>(); var failures=new List<string>();
        try
        {
            foreach(var item in saved.Items)
            {
                try
                {
                    if(item.Kind=="project")
                    {
                        if(item.Data is null || !ProjectEditSession.SameDirectory(item.Data,deployment.DataDirectory) || !OwnedResumeCache(item.Cache,WorkspaceCacheRoot))
                            throw new InvalidDataException("作品位置变化或缓存路径无效");
                        var workspace=LordWorkspaceSession.Recover(item.Cache!);
                        if(!CanReadRecoveredDraft(workspace.PendingState)) { workspace.Dispose(); throw new InvalidDataException("原始输入需要在恢复中心核对"); }
                        var project=RegisterWorkspace(workspace); project.Editors.Page=item.Page; restored[item.Id]=project;
                    }
                    else if(item.Kind=="document")
                    {
                        if(!OwnedResumeCache(item.Cache,DocumentCacheRoot) || item.Source is null || !Path.IsPathFullyQualified(item.Source)) throw new InvalidDataException("文件缓存路径无效");
                        var document=DocumentEditSession.Recover(item.Cache!,item.Source,item.Id);
                        string raw=document.Editors.Drafts.GetValueOrDefault(document.DraftKey,"");
                        if(raw.Length>0 && !(document.Document is LordDocument ? LordEditor.CanReadRecoveryDraft(raw) : CastleEditor.CanReadRecoveryDraft(raw)))
                        { document.Dispose(); throw new InvalidDataException("原始输入需要兼容版本核对"); }
                        try { workbench.AddDocument(document); } catch { document.Dispose(); throw; }
                        document.Changed+=StandaloneChanged; document.Editors.Page=item.Page; restored[item.Id]=document;
                    }
                    else if(item.Kind is "original" or "behavior" or "castle")
                    {
                        var catalog=CurrentTemplateCatalog;
                        var identity=GameLibrary.Lords.FirstOrDefault(lord=>lord.Directory==item.Name);
                        if(catalog is null || identity is null || !string.Equals(item.Source,catalog.SourceKey,StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("原版来源尚未连接");
                        var templates=GameLibrary.Templates(identity).ToArray();
                        if(item.Castle<0 || item.Castle>=templates.Length) throw new InvalidDataException("原版城堡索引无效");
                        GameResource resource=item.Kind=="behavior" ? new OriginalBehaviorResource(identity) : item.Kind=="castle" ? new OriginalCastleResource(templates[item.Castle]) : new OriginalLordResource(identity);
                        var preview=new TemplatePreviewSession(resource,catalog) { Page=item.Page,SelectedCastle=templates[item.Castle] };
                        templatePreviews.Add(preview); restored[item.Id]=preview;
                    }
                    else throw new InvalidDataException("工作区标签类型需要兼容版本");
                }
                catch(Exception error) when(error is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException or InvalidOperationException or ArgumentException)
                { deferredResume.Add(item); failures.Add((item.Name ?? Path.GetFileName(item.Source) ?? "作品")+"："+error.Message); }
            }
            object? active=saved.Active is { } id ? restored.GetValueOrDefault(id) : null;
            active ??= restored.Values.LastOrDefault();
            switch(active)
            {
                case ProjectEditSession project: ActivateProject(project); break;
                case DocumentEditSession document: ActivateDocument(document); break;
                case TemplatePreviewSession preview: ActivateTemplatePreview(preview); await LoadTemplatePreview(preview); break;
            }
        }
        finally { restoringWorkbench=false; }
        if(resumeStore?.Error is null && deferredResume.Count==0)
            LordWorkspaceSession.CleanCaches(WorkspaceCacheRoot,savedCachesOnly:true,openSessions:workbench.Sessions.Select(project=>project.Workspace).ToArray());
        PersistWorkbench(); UpdateState();
        if(resumeStore?.Error is { } errorText) Status.Text="工作区标签记录已保护："+errorText;
        else if(failures.Count>0) { Status.Text=$"已恢复 {restored.Count} 个标签，{failures.Count} 项保留待核对"; Status.ToolTip=string.Join("\n",failures); }
    }
}
