using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Nephren.Core;
using Nephren.Desktop.Workspaces;

namespace Nephren.Desktop;

public partial class MainWindow
{
    private List<TemplatePreviewSession> templatePreviews => navigation.Previews;
    private TemplatePreviewSession? activePreview { get=>navigation.ActivePreview; set=>navigation.ActivePreview=value; }
    private bool settingTemplatePage;
    private bool? previewReviewOpen;
    private bool WorkspaceReviewOpen => creationReviewOpen ?? previewReviewOpen ?? ReviewPane.Visibility == Visibility.Visible;
    private bool WorkspaceInformationCollapsed => true;
    private TemplateCatalog? templateCatalog;
    private IGameTemplateSource? templateSourceOverride = null;
    private bool TemplatesAvailable => templateSourceOverride is not null || gamePath is not null;
    private TemplateCatalog? CurrentTemplateCatalog
    {
        get
        {
            var key = templateSourceOverride?.SourceKey ?? gamePath;
            if (key is null) return null;
            if (templateCatalog is null || !string.Equals(templateCatalog.SourceKey, key, StringComparison.OrdinalIgnoreCase))
                templateCatalog = new(templateSourceOverride ?? new InstalledTemplateSource(key));
            return templateCatalog;
        }
    }
    private async Task RunPreviewAsync(Func<Task> action)
    {
        if (OperationWindow.IsBusy) return;
        try { await action(); }
        catch (Exception error) { Status.Text = "原版资料 · " + error.Message; Status.ToolTip = error.Message; }
    }
    private async Task OpenTemplatePreview(GameResource resource, WorkspacePage? page = null, Guid? copyTarget = null)
    {
        var catalog = CurrentTemplateCatalog;
        if (catalog is null) { Status.Text = "请先在设置中连接游戏，再查看原版资料。"; return; }
        var session = templatePreviews.FirstOrDefault(item => item.Resource == resource && ReferenceEquals(item.Catalog, catalog));
        if (session is null)
        {
            session = new(resource, catalog) { CopyTarget = copyTarget ?? workbench.Active?.Id };
            templatePreviews.Add(session);
        }
        var requested = page ?? (resource is OriginalBehaviorResource ? WorkspacePage.Behavior : resource is OriginalCastleResource ? WorkspacePage.Castle : WorkspacePage.Overview);
        session.Page = requested == WorkspacePage.Assets ? WorkspacePage.Overview : requested;
        if (resource is OriginalCastleResource explicitCastle) session.SelectedCastle = explicitCastle.Template;
        ActivateTemplatePreview(session);
        await LoadTemplatePreview(session);
    }
    private void ActivateTemplatePreview(TemplatePreviewSession session)
    {
        HideCreation();
        if (session.Closed) return;
        if (LordPane.IsMediaBusy) throw new InvalidOperationException("请等待媒体导入完成后再切换。");
        if (activePreview is null) { CaptureActiveDocument(); CaptureActiveProject(); previewReviewOpen = ReviewPane.Visibility == Visibility.Visible; }
        activePreview = session;
        SetTemplatePage(session.Page);
        ApplyTemplatePresentation();
        UpdateProjectTabs();
        Status.Text = "当前查看 · " + session.Identity.Name + "（原版只读）";
    }
    private void SetTemplatePage(WorkspacePage page)
    {
        settingTemplatePage = true;
        try { SelectPage(page); }
        finally { settingTemplatePage = false; }
    }
    private async Task LoadTemplatePreview(TemplatePreviewSession session, bool retry = false)
    {
        long revision = ++session.Revision;
        var behavior = new OriginalBehaviorResource(session.Identity);
        var castle = new OriginalCastleResource(session.SelectedCastle);
        Task<TemplateSnapshot>? readBehavior = null, readCastle = null;
        if (session.Page is WorkspacePage.Overview or WorkspacePage.Behavior or WorkspacePage.Castle)
        { session.Behavior = !retry && session.Catalog.Peek(behavior) is { State: TemplateLoadState.Ready } cached ? cached : new(behavior, TemplateLoadState.Loading); readBehavior = session.Catalog.ReadAsync(behavior, retry || session.Catalog.Peek(behavior).State == TemplateLoadState.Failed); }
        if (session.Page is WorkspacePage.Overview or WorkspacePage.Castle)
        { session.Castle = !retry && session.Catalog.Peek(castle) is { State: TemplateLoadState.Ready } cached ? cached : new(castle, TemplateLoadState.Loading); readCastle = session.Catalog.ReadAsync(castle, retry || session.Catalog.Peek(castle).State == TemplateLoadState.Failed); }
        if (ReferenceEquals(activePreview, session)) ApplyTemplatePresentation();
        await Task.WhenAll(new[] { readBehavior, readCastle }.OfType<Task<TemplateSnapshot>>());
        if (session.Closed || session.Revision != revision) return;
        if (readBehavior is not null) session.Behavior = await readBehavior;
        if (readCastle is not null) session.Castle = await readCastle;
        if (ReferenceEquals(activePreview, session)) ApplyTemplatePresentation();
        RefreshLibraryView();
    }
    private void ApplyTemplatePresentation()
    {
        if (!initialized || activePreview is not { } session) return;
        LordPane.Visibility = CastleDock.Visibility = AssetsPane.Visibility = OverviewPane.Visibility = Visibility.Collapsed;
        TemplatePane.Visibility = Visibility.Visible;
        WorkspaceInfo.Visibility = WorkspaceInfoToggle.Visibility = Visibility.Collapsed;
        SetReview(false); ReviewToggle.IsEnabled = false; ReviewToggle.Content = "原版只读";
        TemplatePane.Show(session, OriginalPortrait(session.Identity), castleArtwork);
        WorkspaceTitle.Text = session.Identity.Name + " · 原版只读";
        WorkspaceSubtitle.Text = "查看不会新增作品文件；编辑前请明确复制到目标作品。";
        WorkspaceFilesLabel.Text = session.Label;
        SaveButton.IsEnabled = SaveAsButton.IsEnabled = UndoButton.IsEnabled = RedoButton.IsEnabled = DeployButton.IsEnabled = ValidationButton.IsEnabled = false;
    }
    private string ProjectDisplayName(ProjectEditSession project) => WorkbenchNavigation.ProjectName(project);
    private BitmapSource? OriginalPortrait(LordIdentity identity) => castleArtwork?.LordPortrait(identity) ?? library.FirstOrDefault(entry => entry.Identity == identity)?.Portrait;
    private void ExitTemplatePreview(bool restorePage = true)
    {
        if (activePreview is null) return;
        activePreview = null;
        bool review = previewReviewOpen == true; previewReviewOpen = null;
        SetReview(review); ReviewToggle.IsEnabled = true;
        SetWorkspaceInfoCollapsed(true);
        TemplatePane.Visibility = Visibility.Collapsed;
        if (restorePage) SetTemplatePage(editorState.Page);
        ApplyWorkspacePageVisibility();
        UpdateState();
        Status.Text = workbench.Active is { } project ? "当前作品 · " + ProjectDisplayName(project) : "就绪";
    }
    private void CloseTemplatePreview(TemplatePreviewSession session)
    {
        session.Closed = true; session.Revision++; templatePreviews.Remove(session);
        if (ReferenceEquals(activePreview, session))
        {
            ExitTemplatePreview();
            if(workbench.Active is null && workbench.ActiveDocument is null)
            {
                if(workbench.Documents.LastOrDefault() is { } document) ActivateDocument(document);
                else if(workbench.Sessions.LastOrDefault() is { } previous) ActivateProject(previous);
            }
        }
        UpdateState();
        if (templatePreviews.Count == 0) TemplatePane.Clear();
    }
    private void ClearTemplatePreviews()
    {
        foreach (var session in templatePreviews) { session.Closed = true; session.Revision++; }
        templatePreviews.Clear(); ExitTemplatePreview(); templateCatalog = null; TemplatePane.Clear();
    }
    private async void TemplateCommand(object? sender, string command) => await RunPreviewAsync(() => ExecuteTemplateCommand(command));
    private async Task ExecuteTemplateCommand(string command, Func<bool>? confirmStandalone = null)
    {
        if (activePreview is not { } session) return;
        if (command == "retry") { await LoadTemplatePreview(session, true); return; }
        if (command is "behavior" or "castle")
        {
            if (command == "castle" && session.Resource is not OriginalLordResource && TemplatePane.ChosenCastle is { } other)
            { await OpenTemplatePreview(new OriginalCastleResource(other), WorkspacePage.Castle, session.CopyTarget); return; }
            if (command == "castle" && TemplatePane.ChosenCastle is { } chosen) session.SelectedCastle = chosen;
            SetTemplatePage(command == "castle" ? WorkspacePage.Castle : WorkspacePage.Behavior);
            // TabChanged owns loading after an actual page change; explicit same-page choices also load.
            await LoadTemplatePreview(session); return;
        }
        // Standalone files still have a single editing host. Browsing is harmless, but replacing
        // that host with an editable work must retain its existing save/discard protection.
        if (workspace is null && (command is "create-extension" or "copy-behavior" or "copy-castle") &&
            !(confirmStandalone?.Invoke() ?? (ConfirmDiscard(lord) && ConfirmDiscard(castle)))) return;
        if (command == "create-extension")
        {
            if ((session.Page == WorkspacePage.Castle ? session.Castle : session.Behavior)?.State != TemplateLoadState.Ready)
                throw new InvalidOperationException("请先成功读取当前模板。");
            var identity = session.Identity;
            string destination = deployment.Destination(identity.Directory, false);
            var target = workbench.Find(destination);
            if (target is null)
            {
                var work = Directory.Exists(destination)
                    ? LordWorkspaceSession.Open(deployment.DataDirectory, new(identity.Directory, false, destination), WorkspaceCacheRoot)
                    : LordWorkspaceSession.CreateExtension(deployment.DataDirectory, identity, WorkspaceCacheRoot);
                target = RegisterWorkspace(work);
            }
            CopyTemplateToProject(session, target, session.Page == WorkspacePage.Castle);
            return;
        }
        if (command is "copy-behavior" or "copy-castle")
        {
            var target = workbench.Sessions.FirstOrDefault(project => project.Id == session.CopyTarget) ?? throw new InvalidOperationException("请先打开目标作品。");
            CopyTemplateToProject(session, target, command == "copy-castle");
        }
    }
    private string CopyTemplateToProject(TemplatePreviewSession source, ProjectEditSession target, bool castleTemplate)
    {
        if (target.IsBusy) throw new InvalidOperationException("目标作品正在保存，请稍后复制。");
        var snapshot = castleTemplate ? source.Castle : source.Behavior;
        if (snapshot is not { State: TemplateLoadState.Ready, Json: { } text }) throw new InvalidOperationException("模板尚未成功读取，不能复制。");
        CaptureProjectDrafts(target);
        GameDocument document = castleTemplate ? CastleDocument.Parse(text) : LordDocument.Parse(text);
        string name = castleTemplate ? source.Identity.Name + " " + source.SelectedCastle.Name : source.Identity.Name + " 默认行为";
        string path = target.Workspace.AddDocument(document, name);
        ActivateProject(target, castleTemplate ? WorkspacePage.Castle : WorkspacePage.Behavior);
        OpenWorkspaceFile(path); RefreshLibrary();
        Status.Text = "已复制到“" + target.Workspace.Name + "”的工作副本，保存当前作品后才写入目标目录。";
        return path;
    }
    private LordViewContext? CurrentLordContext()
    {
        if (workspace is null) return null;
        bool localBehavior = workspace.Snapshot.Files.Any(file => file.Path.EndsWith(".lordjson", StringComparison.OrdinalIgnoreCase));
        var identity = workspace.IsCustom ? null : GameLibrary.Lords.FirstOrDefault(item => item.Directory.Equals(workspace.Name, StringComparison.OrdinalIgnoreCase));
        var state = identity is null ? TemplateLoadState.Unavailable : CurrentTemplateCatalog?.Peek(new OriginalBehaviorResource(identity)).State ?? TemplateLoadState.Unavailable;
        return LordContextResolver.Resolve(workspace.Owner, localBehavior, TemplatesAvailable, state);
    }
    private void ApplyWorkspacePageVisibility()
    {
        LordPane.Visibility = LordTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        CastleDock.Visibility = CastleTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        AssetsPane.Visibility = AssetsTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        OverviewPane.Visibility = OverviewTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }
    private bool HandleTemplateKey(Key key, ModifierKeys modifiers)
    {
        if (activePreview is null) return false;
        if (key is Key.Z or Key.Y && Keyboard.FocusedElement is System.Windows.Controls.TextBox { IsReadOnly: false }) return false;
        if (key == Key.W && modifiers == ModifierKeys.Control)
        { CloseTemplatePreview(activePreview); return true; }
        if (modifiers == ModifierKeys.Control && key is Key.D0 or Key.NumPad0 or Key.D1 or Key.NumPad1 or Key.D2 or Key.NumPad2)
        { SelectPage(key is Key.D1 or Key.NumPad1 ? WorkspacePage.Behavior : key is Key.D2 or Key.NumPad2 ? WorkspacePage.Castle : WorkspacePage.Overview); return true; }
        if (modifiers.HasFlag(ModifierKeys.Control) && key is Key.S or Key.Z or Key.Y or Key.N)
        { Status.Text = "当前为原版只读预览；请先复制到明确的作品后编辑。"; return true; }
        return false;
    }
}
