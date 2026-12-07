using System.IO;
using System.Text.Json;
using Nephren.Core;

namespace Nephren.Desktop.Workspaces;

internal sealed record WorkbenchEnvironment(string Data,string Projects,string Documents);
internal sealed record ResumeFailure(WorkbenchResumeItem Item,string Message);
internal sealed record ResumeResult(IReadOnlyList<WorkbenchTarget> Opened,IReadOnlyList<ResumeFailure> Failures,WorkbenchTarget? Active);
internal sealed record RecoveryResult(ProjectEditSession? Project,IReadOnlyList<string> Warnings);

/// <summary>Owns target checks, staging, adoption and failure cleanup. Views supply only draft readers and decisions.</summary>
internal sealed class WorkbenchLifecycle(WorkbenchSessionManager manager,WorkbenchNavigation navigation,
    Func<string,bool> readLordDraft,Func<string,bool> readCastleDraft)
{
    internal ProjectEditSession Adopt(LordWorkspaceSession workspace)
    {
        try { return manager.Add(workspace); }
        catch { workspace.Dispose();throw; }
    }
    internal bool CanReadDraft(string source) => CanReadDraft(source,readLordDraft,readCastleDraft);
    internal static bool CanReadDraft(string source,Func<string,bool> readLordDraft,Func<string,bool> readCastleDraft)
    {
        if(source.Length==0) return true;
        try
        {
            if(JsonSerializer.Deserialize<WorkspaceDraft>(source) is not { Editors:{ } editors } draft || draft.Page is { } page && !Enum.IsDefined(page)) return false;
            return editors.All(pair=>pair.Value is not null && (pair.Value.Length==0 ||
                (pair.Key.StartsWith("lord:",StringComparison.Ordinal) ? readLordDraft(pair.Value) : pair.Key.StartsWith("castle:",StringComparison.Ordinal) && readCastleDraft(pair.Value))));
        }
        catch(Exception error) when(error is JsonException or InvalidDataException or ArgumentException) { return false; }
    }
    private void CheckCreation(LordCreationRequest request,WorkbenchEnvironment environment)
    {
        if(!ProjectEditSession.SameDirectory(request.DataDirectory,environment.Data)) throw new InvalidOperationException("保存位置已在设置中变化，请重新打开创建页后确认。");
        var deployment=new LordDeployment(environment.Data);string target=deployment.Destination(request.Name,true);
        if(manager.Find(target) is not null || Directory.Exists(target) || File.Exists(target) || Directory.Exists(deployment.MediaDirectory(request.Name)))
            throw new IOException("此名称已经存在或已在工作区打开。");
    }
    internal async Task<ProjectEditSession> CreateAsync(LordCreationRequest request,WorkbenchEnvironment environment)
    {
        CheckCreation(request,environment);
        var workspace=await Task.Run(()=>
        {
            var staged=LordWorkspaceSession.Create(environment.Data,request.Name,request.Behavior,request.Castle,cacheRoot:environment.Projects);
            try
            {
                if(request.Avatar is { } avatar) { staged.WorkingDeployment.SaveAvatar(staged.Name,avatar,overwrite:false);staged.CaptureFiles(["lord/Avatar.png"]); }
                return staged;
            }
            catch { staged.Discard();staged.Dispose();throw; }
        });
        try { CheckCreation(request,environment); }
        catch { workspace.Discard();workspace.Dispose();throw; }
        return Adopt(workspace);
    }
    internal void CheckRecoveryTarget(RecoveryRequest request,WorkbenchEnvironment environment)
    {
        string name=request.Name;string? original=null;bool custom=true;
        if(request.ContinueOriginal && request.Entry is { } entry) { name=entry.Name;original=entry.OriginalName;custom=entry.IsCustom; }
        else if(request.ContinueOriginal && request.Backup is { } backup) { name=backup.Name;original=backup.OriginalName;custom=backup.IsCustom; }
        var deployment=new LordDeployment(environment.Data);
        if(new[]{deployment.Destination(name,custom)}.Concat(original is null ? [] : new[]{deployment.Destination(original,custom)}).Any(path=>manager.Find(path) is not null))
            throw new InvalidOperationException("此保存目标或原始目录已在另一个作品中打开，请切换到已有作品，或恢复为新作品。");
    }
    internal async Task<RecoveryResult> RecoverAsync(RecoveryRequest request,WorkbenchEnvironment environment,Func<Task<bool>> preserveUnreadable,
        IProgress<WorkspaceOperationProgress>? progress=null)
    {
        if(manager.Sessions.Any(project=>project.IsBusy)) throw new InvalidOperationException("请等待作品保存完成后恢复。");
        CheckRecoveryTarget(request,environment);
        var workspace=await Task.Run(()=>request.Kind switch
        {
            "record" when request.Entry is { } entry=>LordWorkspaceSession.MigrateRecovery(entry,environment.Data,request.Name,request.ContinueOriginal,environment.Projects,progress),
            "backup" when request.Backup is { } backup && request.BackupPath is { } path=>LordWorkspaceSession.RestoreBackup(path,backup.Fingerprint,environment.Data,request.Name,request.ContinueOriginal,environment.Projects,progress),
            "history" when request.History is { } history=>LordWorkspaceSession.FromHistory(environment.Data,history,request.Name,environment.Projects),
            "deleted" when request.Deleted is { } deleted=>LordWorkspaceSession.FromArchived(environment.Data,deleted,request.Name,environment.Projects),
            _=>throw new InvalidOperationException("恢复操作无效。")
        });
        ProjectEditSession project;
        try
        {
            if(!CanReadDraft(workspace.PendingState))
            {
                if(!await preserveUnreadable()) { workspace.Dispose();return new(null,[]); }
                workspace.PreservePendingInput();
            }
            CheckRecoveryTarget(request,environment);project=Adopt(workspace);
        }
        catch { if(!manager.Sessions.Any(item=>ReferenceEquals(item.Workspace,workspace))) workspace.Dispose();throw; }
        var warnings=new List<string>();
        if(request.Kind=="record" && request.Entry is { } original)
            try { warnings.AddRange(LordWorkspaceSession.SetRecoveryReminders([original],environment.Projects,true).Failures); }
            catch(Exception error) when(error is IOException or InvalidDataException or UnauthorizedAccessException) { warnings.Add(error.Message); }
        return new(project,warnings);
    }
    internal async Task RestoreFileAsync(ProjectEditSession project,ArchivedWorkspaceFile file,IProgress<WorkspaceOperationProgress>? progress)
    {
        if(!manager.Sessions.Contains(project) || project.IsBusy) throw new InvalidOperationException("目标作品已关闭或正在保存。");
        var files=await Task.Run(()=>WorkspaceCommitService.ReadArchivedFileSet(project.Workspace.DataDirectory,file));
        if(!manager.Sessions.Contains(project) || project.IsBusy) throw new InvalidOperationException("目标作品已关闭或正在保存。");
        await project.Workspace.PutFileSetAsync(files,progress);
    }
    private static bool OwnedCache(string? path,string root) => path is not null && Path.IsPathFullyQualified(path) &&
        ProjectEditSession.SameDirectory(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path))!,root) && Guid.TryParseExact(Path.GetFileName(Path.TrimEndingDirectorySeparator(path)),"N",out _);
    internal async Task<ResumeResult> ResumeAsync(WorkbenchResume saved,WorkbenchEnvironment environment,TemplateCatalog? catalog)
    {
        var opened=new Dictionary<Guid,WorkbenchTarget>();var failures=new List<ResumeFailure>();
        foreach(var item in saved.Items)
        {
            try
            {
                WorkbenchTarget target;
                if(item.Kind=="project")
                {
                    if(item.Data is null || !ProjectEditSession.SameDirectory(item.Data,environment.Data) || !OwnedCache(item.Cache,environment.Projects)) throw new InvalidDataException("作品位置变化或缓存路径无效");
                    var workspace=await Task.Run(()=>LordWorkspaceSession.Recover(item.Cache!));
                    try { if(!CanReadDraft(workspace.PendingState)) throw new InvalidDataException("原始输入需要在恢复中心核对");var project=Adopt(workspace);project.Editors.Page=item.Page;target=new ProjectTarget(project); }
                    catch { if(!manager.Sessions.Any(project=>ReferenceEquals(project.Workspace,workspace))) workspace.Dispose();throw; }
                }
                else if(item.Kind=="document")
                {
                    if(!OwnedCache(item.Cache,environment.Documents) || item.Source is null || !Path.IsPathFullyQualified(item.Source)) throw new InvalidDataException("文件缓存路径无效");
                    var document=await Task.Run(()=>DocumentEditSession.Recover(item.Cache!,item.Source,item.Id));
                    try
                    {
                        string raw=document.Editors.Drafts.GetValueOrDefault(document.DraftKey,"");
                        if(raw.Length>0 && !(document.Document is LordDocument ? readLordDraft(raw) : readCastleDraft(raw))) throw new InvalidDataException("原始输入需要兼容版本核对");
                        manager.AddDocument(document);document.Editors.Page=item.Page;target=new DocumentTarget(document);
                    }
                    catch { document.ReleaseUnchanged();throw; }
                }
                else if(item.Kind is "original" or "behavior" or "castle")
                {
                    var identity=GameLibrary.Lords.FirstOrDefault(lord=>lord.Directory==item.Name);
                    if(catalog is null || identity is null || !string.Equals(item.Source,catalog.SourceKey,StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("原版来源尚未连接");
                    var templates=GameLibrary.Templates(identity).ToArray();
                    if(item.Castle<0 || item.Castle>=templates.Length) throw new InvalidDataException("原版城堡索引无效");
                    GameResource resource=item.Kind=="behavior" ? new OriginalBehaviorResource(identity) : item.Kind=="castle" ? new OriginalCastleResource(templates[item.Castle]) : new OriginalLordResource(identity);
                    var preview=new TemplatePreviewSession(resource,catalog) { Page=item.Page,SelectedCastle=templates[item.Castle] };navigation.Previews.Add(preview);target=new OriginalTarget(preview);
                }
                else throw new InvalidDataException("工作区标签类型需要兼容版本");
                opened[item.Id]=target;
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or InvalidOperationException or ArgumentException)
            { failures.Add(new(item,error.Message)); }
        }
        var active=saved.Active is { } id ? opened.GetValueOrDefault(id) : null;
        return new(opened.Values.ToArray(),failures,active ?? opened.Values.LastOrDefault());
    }
    internal WorkbenchResume Capture(IReadOnlyList<WorkbenchResumeItem> deferred,IReadOnlySet<Guid> excluded)
    {
        var items=manager.Sessions.Where(project=>!excluded.Contains(project.Id)).Select(project=>new WorkbenchResumeItem(project.Id,"project",Cache:project.Workspace.CacheDirectory,
            Data:project.Workspace.DataDirectory,Name:project.Workspace.OriginalName ?? project.Workspace.Name,Custom:project.Workspace.IsCustom,Page:project.Editors.Page))
            .Concat(manager.Documents.Where(document=>!excluded.Contains(document.Id)).Select(document=>new WorkbenchResumeItem(document.Id,"document",document.CacheDirectory,document.SourcePath,Page:document.Editors.Page)))
            .Concat(navigation.Previews.Where(preview=>!preview.Closed).Select(preview=>new WorkbenchResumeItem(preview.Id,preview.Resource is OriginalBehaviorResource ? "behavior" : preview.Resource is OriginalCastleResource ? "castle" : "original",
                Source:preview.Catalog.SourceKey,Name:preview.Identity.Directory,Page:preview.Page,Castle:GameLibrary.Templates(preview.Identity).ToList().IndexOf(preview.SelectedCastle)))).ToArray();
        var known=items.Select(item=>item.Id).ToHashSet();
        return new(items.Concat(deferred.Where(item=>!known.Contains(item.Id))).ToArray(),navigation.ActivePreview?.Id ?? manager.ActiveDocument?.Id ?? manager.Active?.Id);
    }
}
