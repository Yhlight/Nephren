using System.Windows;
using System.Windows.Controls;
using Nephren.Desktop.Workspaces;
using Nephren.Core;

namespace Nephren.Desktop;

public partial class MainWindow
{
    private sealed record ProjectTab(Guid Id, string Title, string Location, bool Active);
    private string projectTabSignature = "";
    private void UpdateProjectTabs()
    {
        var tabs = workbench.Sessions.Select(project => new ProjectTab(project.Id,
            ProjectDisplayName(project) + (project.IsDirty ? " ●" : "") + (project.IsBusy ? " · 保存中" : "") + (project.SourceChanged ? " · 外部已更改" : "") + (project.CheckpointError is null ? "" : " · 草稿未备份"),
            project.Workspace.Name + "\n" + project.Workspace.TargetDirectory + (project.SourceChanged ? "\n原作品已在外部更改；当前草稿保留，可重新载入或克隆为新领主。" : "") + (project.CheckpointError is null ? "" : "\n草稿检查点未完成：" + project.CheckpointError),
            !creationActive && activePreview is null && ReferenceEquals(project, workbench.Active)))
            .Concat(templatePreviews.Select(preview => new ProjectTab(preview.Id, preview.Label + "〔只读〕", preview.Catalog.SourceKey, ReferenceEquals(preview, activePreview))))
            .Concat(creationOpen ? [new ProjectTab(creationId,"新建领主","创建工作副本",creationActive)] : Array.Empty<ProjectTab>()).ToArray();
        string signature = string.Join('|', tabs.Select(item => $"{item.Id}:{item.Title}:{item.Location}:{item.Active}"));
        if (signature != projectTabSignature)
        {
            ProjectTabs.ItemsSource = tabs; projectTabSignature = signature;
            Dispatcher.BeginInvoke(BringActiveProjectTabIntoView, System.Windows.Threading.DispatcherPriority.Loaded);
        }
        ProjectTabsBar.Visibility = tabs.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        SaveAllProjectsButton.IsEnabled = workbench.Sessions.Count > 0 && !workbench.Sessions.Any(project => project.IsBusy);
    }
    private void ProjectTabsViewportChanged(object sender, SizeChangedEventArgs e) =>
        Dispatcher.BeginInvoke(BringActiveProjectTabIntoView, System.Windows.Threading.DispatcherPriority.Loaded);
    private void BringActiveProjectTabIntoView()
    {
        if (ProjectTabs.Items.OfType<ProjectTab>().FirstOrDefault(tab => tab.Active) is { } active &&
            ProjectTabs.ItemContainerGenerator.ContainerFromItem(active) is FrameworkElement element) element.BringIntoView();
    }
    private void ProjectTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag:Guid creation } && creationOpen && creation == creationId) { ActivateCreation(); return; }
        if (sender is Button { Tag: Guid previewId } && templatePreviews.FirstOrDefault(item => item.Id == previewId) is { } preview)
        { _ = RunPreviewAsync(() => { ActivateTemplatePreview(preview); return LoadTemplatePreview(preview); }); return; }
        if (sender is Button { Tag: Guid id } && workbench.Sessions.FirstOrDefault(project => project.Id == id) is { } project)
            Run(() => { if (workspace is null && (!ConfirmDiscard(lord) || !ConfirmDiscard(castle))) return; ActivateProject(project); });
    }
    private void ProjectCloseClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag:Guid creation } && creationOpen && creation == creationId) { CloseCreation(); return; }
        if (sender is Button { Tag: Guid previewId } && templatePreviews.FirstOrDefault(item => item.Id == previewId) is { } preview)
        { CloseTemplatePreview(preview); return; }
        if (sender is Button { Tag: Guid id } && workbench.Sessions.FirstOrDefault(project => project.Id == id) is { } project)
            Run(() => CloseProject(project));
    }
    private bool CloseProject(ProjectEditSession project, Func<string, WorkspaceLeaveChoice>? choose = null)
    {
        var browsing = activePreview;
        bool wasCreating = creationActive;
        if (project.IsBusy) { Status.Text = "请等待“" + project.Workspace.Name + "”保存完成。"; return false; }
        var bridge = new EditorBridge(this, project);
        if (!project.Workflow.TryLeave(bridge, choose ?? (name => WorkspaceMessageBox.Show(DialogOwner,
            "“" + name + "”有未保存的修改。是否保存后关闭？", "关闭作品", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) switch
            { MessageBoxResult.Yes => WorkspaceLeaveChoice.Save, MessageBoxResult.No => WorkspaceLeaveChoice.Discard, _ => WorkspaceLeaveChoice.Cancel }),
            () => WaitForUiTask(() => SaveProjectAsync(project)))) return false;
        if (ReferenceEquals(workbench.Active, project))
        {
            ReleaseWorkspace();
            if (workbench.Sessions.LastOrDefault() is { } remaining) ActivateProject(remaining);
        }
        else
        {
            if (ReferenceEquals(detachedProject, project)) blueprintWindow?.Close();
            workbench.Close(project); RefreshLibrary();
        }
        UpdateState();
        if (browsing is not null && !browsing.Closed) ActivateTemplatePreview(browsing);
        else if (wasCreating && creationOpen) ActivateCreation();
        return true;
    }
    private CancellationTokenSource? saveAllCancellation;
    private void CancelSaveAllClick(object sender, RoutedEventArgs e) => saveAllCancellation?.Cancel();
    private void SaveAllProjectsClick(object sender, RoutedEventArgs e) => Run(() => SaveAllProjects());
    private bool SaveAllProjects() => WaitForUiTask(async () =>
    {
        if (saveAllCancellation is not null) throw new InvalidOperationException("正在保存所有作品。");
        saveAllCancellation = new();
        CancelSaveAllButton.Visibility = Visibility.Visible;
        try
        {
            CaptureActiveProject();
            var result = await workbench.SaveAllAsync(SaveProjectAsync, saveAllCancellation.Token);
            Status.Text = $"保存所有：成功 {result.Saved.Count}，失败 {result.Failures.Count}" + (result.Canceled ? "，已取消剩余操作" : "") +
                (result.Failures.Count > 0 ? " · " + string.Join("；", result.Failures.Select(failure => failure.Name + "：" + failure.Message)) : "");
            Status.ToolTip = Status.Text;
            return result.Failures.Count == 0 && !result.Canceled;
        }
        finally { saveAllCancellation.Dispose(); saveAllCancellation = null; CancelSaveAllButton.Visibility = Visibility.Collapsed; }
    });
}
