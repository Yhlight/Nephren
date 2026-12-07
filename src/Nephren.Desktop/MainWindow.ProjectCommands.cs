using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Threading;
using Nephren.Core;
using Nephren.Desktop.Workspaces;

namespace Nephren.Desktop;

public partial class MainWindow
{
    private void CaptureProjectDrafts(ProjectEditSession project)
    {
        if (ReferenceEquals(workbench.Active, project)) StoreEditorDrafts();
        else { CaptureDetachedDraft(project); project.Checkpoint(); }
    }
    private sealed class ProjectProgress(MainWindow window, ProjectEditSession project) : IProgress<WorkspaceOperationProgress>
    {
        public void Report(WorkspaceOperationProgress value) => window.Dispatcher.BeginInvoke(() =>
        {
            if (project.IsBusy) window.Status.Text = project.Workspace.Name + " · " + value.Phase;
        });
    }
    private async Task<bool> SaveProjectAsync(ProjectEditSession project)
    {
        using var timing=WorkflowTrace.Step("save-project",project.Id);
        Dispatcher.VerifyAccess();
        if (!workbench.Sessions.Contains(project)) throw new InvalidOperationException("作品已经关闭。");
        if (project.IsBusy || OperationWindow.IsBusy) throw new InvalidOperationException("请等待当前保存完成。");
        if (ReferenceEquals(workbench.Active, project)) CaptureActiveProject();
        using(WorkflowTrace.Step("prepare-project",project.Id))
            if (!project.Workflow.Prepare(new EditorBridge(this, project))) return false;
        project.IsBusy = true;
        if (ReferenceEquals(workbench.Active, project)) LordPane.StopMediaPreview();
        string previousLibraryKey = LibraryKey(project.Workspace);
        UpdateState();
        using var log = new DiagnosticLog.Scope("保存作品 · " + project.Workspace.Name);
        try
        {
            await workbench.WriteGate.WaitAsync();
            try
            {
                // Enter Core on the owning Dispatcher so its completion events also return there.
                using(WorkflowTrace.Step("commit-project",project.Id))
                    await Dispatcher.InvokeAsync(() => project.Workflow.SavePreparedAsync(new ProjectProgress(this, project))).Task.Unwrap();
            }
            finally { workbench.WriteGate.Release(); }
            await Dispatcher.InvokeAsync(() =>
            {
                using var refreshTiming=WorkflowTrace.Step("saved-project-refresh",project.Id);
                RenameLibraryOrder(previousLibraryKey, LibraryKey(project.Workspace));
                foreach (var file in project.Workspace.Snapshot.Files.Where(file => file.Path.EndsWith(".lordjson", StringComparison.OrdinalIgnoreCase)))
                    if (!project.Editors.Comparisons.TryGetValue(file.Id, out var state) || !state.Custom)
                        project.Editors.Comparisons[file.Id] = (LordDocument.Parse(project.Workspace.Snapshot.ReadText(file)), "上次保存的值", false);
                if (ReferenceEquals(workbench.Active, project)) { RebindWorkspace(); RestoreProjectView(); RememberWorkspaceSelection(); }
                SaveSettings(configuredGamePath, deployment.DataDirectory, artworkBindings, ffmpegPath, workOffline);
                RefreshLibrary();
                project.SourceChanged = false;
                UpdateProjectTabs();
                Status.Text = "已保存作品 · " + project.Workspace.Name;
                Status.ToolTip = project.Workspace.TargetDirectory;
            });
            return true;
        }
        catch (Exception error)
        {
            project.SourceChanged = WorkspaceCommitService.HasExternalChanges(project.Workspace);
            log.Fail(error); throw;
        }
        finally
        {
            await Dispatcher.InvokeAsync(() => { project.IsBusy = false; UpdateState(); });
        }
    }
    private T WaitForUiTask<T>(Func<Task<T>> action)
    {
        T? result = default; ExceptionDispatchInfo? failure = null;
        var frame = new DispatcherFrame();
        Dispatcher.BeginInvoke(new Action(async () =>
        {
            try { result = await action(); }
            catch (Exception error) { failure = ExceptionDispatchInfo.Capture(error); }
            finally { frame.Continue = false; }
        }));
        Dispatcher.PushFrame(frame);
        failure?.Throw();
        return result!;
    }
    private void UpdateProjectAvailability()
    {
        bool busy = workbench.Active?.IsBusy == true;
        LordPane.IsEnabled = CastlePane.IsEnabled = !busy;
        if (busy) SaveButton.IsEnabled = SaveAsButton.IsEnabled = UndoButton.IsEnabled = RedoButton.IsEnabled = DeployButton.IsEnabled = ValidationButton.IsEnabled = false;
        blueprintWindow?.SetBusy(detachedDocument is not null ? false : detachedProject?.IsBusy ?? busy);
    }
    private bool ConfirmAllWorkspaces(Func<IReadOnlyList<ProjectEditSession>, MessageBoxResult>? choose = null)
    {
        if (workbench.Sessions.Any(project => project.IsBusy)) return false;
        CaptureActiveProject();
        CaptureActiveDocument();
        foreach (var project in workbench.Sessions)
            try { CaptureProjectDrafts(project); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { project.CheckpointError = error.Message; DiagnosticLog.Error("退出前草稿检查点", error); }
        var dirty = workbench.Sessions.Where(project => project.IsDirty).ToArray();
        var files=workbench.Documents.Where(document=>document.IsDirty).ToArray();
        if (dirty.Length+files.Length == 0) return true;
        var answer = choose?.Invoke(dirty) ?? WorkspaceMessageBox.Show(DialogOwner, "以下作品或文件有未保存修改：\n" + string.Join("\n", dirty.Select(project => "• " + project.Workspace.Name).Concat(files.Select(document=>"• "+document.Document.Title))) +
            "\n\n是：保存所有后继续\n否：舍弃这些作品的修改\n取消：返回工作区", "未保存的作品", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
        if (answer == MessageBoxResult.Yes) return SaveAllProjects();
        if (answer != MessageBoxResult.No) return false;
        foreach (var project in dirty) { project.Workspace.Discard(); project.Editors.Drafts.Clear(); }
        foreach(var document in files) document.Discard();
        foreach(var project in dirty.Where(project=>project.Workspace.IsNew)) excludedResume.Add(project.Id);
        foreach(var document in files.Where(document=>document.Document.FilePath is null)) excludedResume.Add(document.Id);
        return true;
    }
}
