using System.IO;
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
        try { resumeStore.Save(lifecycle.Capture(deferredResume,excludedResume)); }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or InvalidDataException)
        { resumeWriteFailed=true;DiagnosticLog.Error("保存工作区标签",error);Status.ToolTip="工作区标签未保存，当前编辑仍保留："+error.Message; }
    }
    private async Task RestoreWorkbench()
    {
        if(!restoringWorkbench) return;
        if(workbench.Sessions.Count>0 || workbench.Documents.Count>0) { restoringWorkbench=false;PersistWorkbench();return; }
        ResumeResult result;
        try
        {
            result=await lifecycle.ResumeAsync(resumeStore?.Read() ?? new([],null),WorkbenchEnvironment,CurrentTemplateCatalog);
            deferredResume.AddRange(result.Failures.Select(failure=>failure.Item));
            foreach(var document in result.Opened.OfType<DocumentTarget>()) document.Session.Changed+=StandaloneChanged;
            if(result.Active is OriginalTarget original) { ActivateTemplatePreview(original.Session);await LoadTemplatePreview(original.Session); }
            else if(result.Active is { } target) ActivateWorkbenchTarget(target);
        }
        finally { restoringWorkbench=false; }
        if(resumeStore?.Error is null && deferredResume.Count==0)
            LordWorkspaceSession.CleanCaches(WorkspaceCacheRoot,savedCachesOnly:true,openSessions:workbench.Sessions.Select(project=>project.Workspace).ToArray());
        PersistWorkbench();UpdateState();
        if(resumeStore?.Error is { } error) Status.Text="工作区标签记录已保护："+error;
        else if(result.Failures.Count>0)
        {
            Status.Text=$"已恢复 {result.Opened.Count} 个标签，{result.Failures.Count} 项保留待核对";
            Status.ToolTip=string.Join("\n",result.Failures.Select(failure=>(failure.Item.Name ?? Path.GetFileName(failure.Item.Source) ?? "作品")+"："+failure.Message));
        }
    }
}
