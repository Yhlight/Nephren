using System.Windows;
using System.Windows.Controls;
using Nephren.Desktop.Workspaces;
using Nephren.Core;

namespace Nephren.Desktop;

public partial class MainWindow
{
    private string projectTabSignature = "";
    private void UpdateProjectTabs()
    {
        var tabs = navigation.Tabs();
        string signature = string.Join('|', tabs.Select(item => $"{item.Id}:{item.Title}:{item.Location}:{item.Active}"));
        if (signature != projectTabSignature)
        {
            ProjectTabs.ItemsSource = tabs; projectTabSignature = signature;
            Dispatcher.BeginInvoke(BringActiveProjectTabIntoView, System.Windows.Threading.DispatcherPriority.Loaded);
        }
        ProjectTabsBar.Visibility = tabs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SaveAllProjectsButton.IsEnabled = navigation.CanSaveAll;
        PersistWorkbench();
    }
    private void ProjectTabsViewportChanged(object sender, SizeChangedEventArgs e) =>
        Dispatcher.BeginInvoke(BringActiveProjectTabIntoView, System.Windows.Threading.DispatcherPriority.Loaded);
    private void BringActiveProjectTabIntoView()
    {
        if (ProjectTabs.Items.OfType<WorkbenchTab>().FirstOrDefault(tab => tab.Active) is { } active &&
            ProjectTabs.ItemContainerGenerator.ContainerFromItem(active) is FrameworkElement element) element.BringIntoView();
    }
    private void ProjectTabClick(object sender, RoutedEventArgs e)
    {
        if(sender is Button { Tag:Guid id } && navigation.Resolve(id) is { } target) ActivateWorkbenchTarget(target);
    }
    private void ProjectCloseClick(object sender, RoutedEventArgs e)
    {
        if(sender is Button { Tag:Guid id } && navigation.Resolve(id) is { } target) Run(()=>CloseWorkbenchTarget(target));
    }
    private void ActivateWorkbenchTarget(WorkbenchTarget target)
    {
        switch(target)
        {
            case DocumentTarget document: Run(()=>ActivateDocument(document.Session)); break;
            case ProjectTarget project:
                Run(()=>{ if(workspace is null && (!ConfirmDiscard(lord) || !ConfirmDiscard(castle))) return; ActivateProject(project.Session); }); break;
            case OriginalTarget original:
                _=RunPreviewAsync(()=>{ ActivateTemplatePreview(original.Session); return LoadTemplatePreview(original.Session); }); break;
            case CreationTarget: ActivateCreation(); break;
        }
    }
    private bool CloseWorkbenchTarget(WorkbenchTarget target)
    {
        switch(target)
        {
            case DocumentTarget document: return CloseDocument(document.Session);
            case ProjectTarget project: return CloseProject(project.Session);
            case OriginalTarget original: CloseTemplatePreview(original.Session); return true;
            case CreationTarget: CloseCreation(); return !creationOpen;
            default: return false;
        }
    }
    private bool CloseProject(ProjectEditSession project, Func<string, WorkspaceLeaveChoice>? choose = null)
    {
        var browsing = activePreview;
        bool wasCreating = creationActive;
        if (project.IsBusy) { Status.Text = "请等待“" + project.Workspace.Name + "”保存完成。"; return false; }
        var bridge = new EditorBridge(this, project);
        if (!workbenchCommands.TryLeaveProject(project,bridge, choose ?? (name => WorkspaceMessageBox.Show(DialogOwner,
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
            var result = await workbenchCommands.SaveAllAsync(SaveProjectAsync,document=>Task.FromResult(SaveDocumentSession(document)),saveAllCancellation.Token);
            var failures=result.Failures; int saved=result.Saved.Count; bool canceled=result.Canceled;
            Status.Text = $"保存所有：成功 {saved}，失败 {failures.Count}" + (canceled ? "，已取消剩余操作" : "") +
                (failures.Count > 0 ? " · " + string.Join("；", failures.Select(failure => failure.Name + "：" + failure.Message)) : "");
            Status.ToolTip = Status.Text;
            return failures.Count == 0 && !canceled;
        }
        finally { saveAllCancellation.Dispose(); saveAllCancellation = null; CancelSaveAllButton.Visibility = Visibility.Collapsed; }
    });
}
