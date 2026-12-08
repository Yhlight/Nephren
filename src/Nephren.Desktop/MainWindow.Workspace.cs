using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using Nephren.Core;
using Nephren.Desktop.Workspaces;

namespace Nephren.Desktop;

public partial class MainWindow
{
    private readonly WorkbenchSessionManager workbench;
    private readonly WorkbenchNavigation navigation;
    private readonly WorkbenchCommands workbenchCommands;
    private readonly WorkbenchLifecycle lifecycle;
    private WorkbenchEnvironment WorkbenchEnvironment => new(deployment.DataDirectory,WorkspaceCacheRoot,DocumentCacheRoot);
    private readonly ProjectEditorState standaloneEditors = new();
    private ProjectEditorState editorState => workbench.ActiveDocument?.Editors ?? workbench.Active?.Editors ?? standaloneEditors;
    private LordWorkspaceSession? workspace => workbench.Active?.Workspace;
    private readonly WorkspaceCommitService workspaceCommit = new();
    private Dictionary<string, string> editorDrafts => editorState.Drafts;
    private Dictionary<Guid, CastleEditingSession> castleEditingSessions => editorState.CastleSessions;
    private Dictionary<Guid, (LordDocument Document, string Label, bool Custom)> comparisons => editorState.Comparisons;
    private Dictionary<string, string[]> workspaceSelections = [];
    private Guid? activeLordFile { get => editorState.Lord; set => editorState.Lord = value; }
    private Guid? activeCastleFile { get => editorState.Castle; set => editorState.Castle = value; }
    private bool bindingWorkspace;
    private bool updatingWorkspace;
    private DispatcherTimer? draftTimer;
    private List<WorkspaceDiagnostic> diagnostics => editorState.Diagnostics;
    private string WorkspaceCacheRoot => Path.Combine(Path.GetDirectoryName(settingsPath)!, "workspaces");

    private void InitializeWorkspace()
    {
        OverviewPane.Command += async (_, command) => await OverviewCommand(command);
        OverviewPane.FileCommand += (_, command) => Run(() => WorkspaceFileCommand(command.Command, command.Path));
        LordPane.PendingChanged += (_, _) => EditorPendingChanged();
        LordPane.ComparisonChanged += (_, _) =>
        {
            if (activeLordFile is { } id && LordPane.Comparison is { Document: { } document, Label: var label })
                comparisons[id] = (document, label, true);
        };
        CastlePane.PendingChanged += CastlePendingChanged;
        draftTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        draftTimer.Tick += (_, _) =>
        {
            draftTimer.Stop();
            Run(StoreEditorDrafts);
        };
    }

    private void EditorPendingChanged()
    {
        if (bindingWorkspace || !initialized) return;
        editorState.HasPendingInput = LordPane.HasPendingEdits || CastlePane.HasPendingEdits;
        draftTimer?.Stop();
        draftTimer?.Start();
        UpdateState();
    }

    private void StoreEditorDrafts()
    {
        if (workbench.ActiveDocument is { } document) { CaptureDocumentDraft(document); return; }
        if (bindingWorkspace || workspace is null || workbench.Active!.IsBusy) return;
        Store("lord:" + (activeLordFile?.ToString() ?? "owner"), LordPane.CaptureDraft());
        if (activeCastleFile is { } castleId) Store("castle:" + castleId, CastlePane.CaptureDraft());
        CaptureDetachedDraft(workbench.Active!);
        editorState.HasPendingInput = false;
        workbench.Active!.Checkpoint();

        void Store(string key, string value)
        {
            if (value.Length == 0) editorDrafts.Remove(key);
            else editorDrafts[key] = value;
        }
    }

    internal void CheckpointBeforeOperation() => CheckpointOperationInputs(forceInactive:true);
    internal void CheckpointCurrentInputs() => CheckpointOperationInputs(forceInactive:false);
    private void CheckpointOperationInputs(bool forceInactive)
    {
        draftTimer?.Stop();
        StoreEditorDrafts();
        foreach (var project in workbench.Sessions.Where(project => !ReferenceEquals(project, workbench.Active)))
            CaptureProjectDrafts(project);
        foreach (var document in workbench.Documents.Where(document=>!ReferenceEquals(document,workbench.ActiveDocument)))
        { CaptureDetachedDocumentDraft(document); if(forceInactive) document.Checkpoint(); else document.CheckpointIfChanged(); }
        PersistWorkbench();
    }

    private bool ConfirmWorkspaceLeave()
    {
        if (workspace is null) return true;
        if (LordPane.IsMediaBusy) { Status.Text = "请等待媒体导入完成。"; return false; }
        return Workflow.TryLeave(WorkspaceEditors, name => WorkspaceMessageBox.Show(DialogOwner, $"“{name}”有尚未保存的作品修改。\n是否保存全部后继续？",
            "未保存的作品", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) switch
            { MessageBoxResult.Yes => WorkspaceLeaveChoice.Save, MessageBoxResult.No => WorkspaceLeaveChoice.Discard, _ => WorkspaceLeaveChoice.Cancel }, SaveWorkspace);
    }

    private bool DiscardWorkspace()
    {
        return Workflow.Discard(WorkspaceEditors);
    }

    private void AdoptWorkspace(LordWorkspaceSession session, bool overview = true)
    {
        var project = RegisterWorkspace(session);
        ActivateProject(project, overview ? WorkspacePage.Overview : CurrentPage);
    }
    private ProjectEditSession RegisterWorkspace(LordWorkspaceSession session)
    {
        return lifecycle.Adopt(session);
    }

    private void ActivateProject(ProjectEditSession project, WorkspacePage? requestedPage = null)
    {
        using var timing=WorkflowTrace.Step("activate-project",project.Id);
        CaptureActiveDocument();
        CheckProjectSource(project);
        HideCreation();
        ExitTemplatePreview();
        if (ReferenceEquals(workbench.Active, project))
        {
            if (requestedPage is { } requested) SelectPage(requested);
            return;
        }
        if (LordPane.IsMediaBusy) throw new InvalidOperationException("请等待当前媒体导入完成后切换作品。");
        CaptureActiveProject();
        if (workspace is { } previous)
        {
            previous.Changed -= WorkspaceChanged;
            previous.Reloaded -= WorkspaceReloaded;
        }
        draftTimer?.Stop(); LordPane.StopMediaPreview();
        bindingWorkspace = true;
        try
        {
            workbench.Activate(project);
            project.Workspace.Changed += WorkspaceChanged;
            project.Workspace.Reloaded += WorkspaceReloaded;
            ChooseWorkspaceFiles();
            RebindWorkspace();
            RestoreProjectView();
            RestoreDiagnosticsView();
            RefreshLibraryView();
            SelectPage(requestedPage ?? editorState.Page);
        }
        finally { bindingWorkspace = false; }
        UpdateState();
        PersistWorkbench();
    }

    private void CaptureActiveProject()
    {
        if (workbench.Active is not { } project) return;
        if (activePreview is null && !creationActive)
        {
            editorState.Page = CurrentPage;
            CaptureProjectView();
        }
        try { StoreEditorDrafts(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { project.CheckpointError = error.Message; DiagnosticLog.Error("保存作品草稿检查点", error); }
    }

    private void RestoreProjectView()
    {
        if (activeLordFile is { } lordId && editorState.LordViews.TryGetValue(lordId, out var lordView)) LordPane.RestoreView(lordView);
        else if (activeLordFile is null && editorState.OwnerView is { } ownerView) LordPane.RestoreView(ownerView);
        if (activeCastleFile is { } castleId && editorState.CastleViews.TryGetValue(castleId, out var castleView)) CastlePane.RestoreView(castleView);
    }
    private void CaptureProjectView()
    {
        if (activeLordFile is { } lordId) editorState.LordViews[lordId] = LordPane.CaptureView();
        else editorState.OwnerView = LordPane.CaptureView();
        if (activeCastleFile is { } castleId) editorState.CastleViews[castleId] = CastlePane.CaptureView();
    }

    private WorkspacePage CurrentPage => CastleTab.IsChecked == true ? WorkspacePage.Castle : LordTab.IsChecked == true ? WorkspacePage.Behavior
        : AssetsTab.IsChecked == true ? WorkspacePage.Assets : WorkspacePage.Overview;
    private void SelectPage(WorkspacePage page)
    {
        (page switch { WorkspacePage.Behavior => LordTab, WorkspacePage.Castle => CastleTab, WorkspacePage.Assets => AssetsTab, _ => OverviewTab }).IsChecked = true;
        if (activePreview is { } preview) preview.Page = page;
        else editorState.Page = page;
    }

    private string SelectionKey => workspace is null ? "" : Workflow.SelectionKey;
    private void ChooseWorkspaceFiles()
    {
        if (workspace is null) return;
        var selected = Workflow.ChooseFiles(new(activeLordFile, activeCastleFile), workspaceSelections.GetValueOrDefault(SelectionKey));
        activeLordFile = selected.Lord;
        activeCastleFile = selected.Castle;
    }

    private void RebindWorkspace()
    {
        using var timing=WorkflowTrace.Step("bind-project",workbench.Active?.Id);
        if (workspace is null) return;
        bool before = bindingWorkspace;
        bindingWorkspace = true;
        try
        {
            SelectCastleHost(workbench.Active, activeCastleFile);
            LordPane.ResetProfile();
            var lordFile = workspace.Snapshot.Files.FirstOrDefault(file => file.Id == activeLordFile);
            var castleFile = workspace.Snapshot.Files.FirstOrDefault(file => file.Id == activeCastleFile);
            if (lordFile is null) activeLordFile = null;
            if (castleFile is null) activeCastleFile = null;
            BindWorkspaceLord(lordFile, false);
            SetCastle(castleFile is null ? null : (CastleDocument)workspace.OpenDocument(workspace.Resolve(castleFile.Path)), activate: false);
            UpdateLordProfile();
            LordPane.RestoreDraft(editorDrafts.GetValueOrDefault("lord:" + (activeLordFile?.ToString() ?? "owner")));
            if (activeCastleFile is { } id) CastlePane.RestoreDraft(editorDrafts.GetValueOrDefault("castle:" + id));
        }
        finally { bindingWorkspace = before; }
    }

    private void WorkspaceChanged(object? sender, EventArgs e)
    {
        if (!bindingWorkspace)
        {
            UpdateState();
            if (diagnostics.Count > 0) IssueSummary.Text = editorState.IssueSummary = "内容已更改，重新检查可更新结果。";
        }
    }

    private void BindWorkspaceLord(WorkspaceFile? file, bool activate)
    {
        if (workspace is null || file is null) { SetLord(null, null, activate: false); return; }
        var document = (LordDocument)workspace.OpenDocument(workspace.Resolve(file.Path));
        if (!comparisons.TryGetValue(file.Id, out var state))
        {
            var saved = workspace.Baseline.FirstOrDefault(item => item.Id == file.Id);
            state = (LordDocument.Parse(saved is null ? document.ToJson() : workspace.Snapshot.ReadText(saved)), saved is null ? "创建时的值" : "上次保存的值", false);
            comparisons[file.Id] = state;
        }
        SetLord(document, state.Document, state.Label, activate: activate);
    }

    private void WorkspaceReloaded(object? sender, WorkspaceReloadEventArgs e)
    {
        CaptureProjectView();
        if(e.ReloadPendingState)
        {
            ReloadProjectInputs(workbench.Active!);
        }
        else if (e.PreserveDrafts) StoreEditorDrafts();
        else editorDrafts.Clear();
        ChooseWorkspaceFiles();
        RebindWorkspace();
        RestoreProjectView();
        RefreshLibraryView();
    }

    private void OpenWorkspaceFile(string path)
    {
        ExitTemplatePreview();
        if (workspace is null || !workspace.Owns(path)) throw new InvalidOperationException("请先打开文件所属的领主工作区。");
        if (workbench.Active!.IsBusy) throw new InvalidOperationException("此作品正在保存，请稍后切换文件。");
        CaptureProjectView();
        var selection = Workflow.SelectFile(WorkspaceEditors, path);
        var file = workspace.Snapshot.Files.First(item => item.Path.Equals(workspace.RelativePath(path), StringComparison.OrdinalIgnoreCase));
        bindingWorkspace = true;
        try
        {
            if (IsLordPath(path))
            {
                activeLordFile = selection.Lord;
                BindWorkspaceLord(file, true);
                LordPane.RestoreDraft(editorDrafts.GetValueOrDefault("lord:" + file.Id));
            }
            else
            {
                activeCastleFile = selection.Castle;
                SetCastle((CastleDocument)workspace.OpenDocument(path), activate: true);
                CastlePane.RestoreDraft(editorDrafts.GetValueOrDefault("castle:" + file.Id));
            }
        }
        finally { bindingWorkspace = false; }
        RestoreProjectView();
        RememberWorkspaceSelection();
        UpdateState();
    }

    private void RememberWorkspaceSelection()
    {
        if (workspace is null) return;
        workspaceSelections[SelectionKey] = Workflow.RememberSelection(new(activeLordFile, activeCastleFile));
    }

    private void RefreshWorkspaceLibrary()
    {
        foreach(var document in workbench.Documents) document.SourceChanged=document.Document.SourceChanged();
        foreach (var project in workbench.Sessions.Where(project => !project.IsBusy)) CheckProjectSource(project);
        if (workspace is { IsNew: false, OriginalName: { } original } && workbench.Active!.SourceChanged)
        {
            StoreEditorDrafts();
            if (workspace.IsDirty)
            {
                RefreshLibrary();
                Status.Text = "源目录已在外部更改。当前草稿已保留；可从总览重新载入，或克隆为新领主。";
                return;
            }
            RememberWorkspaceSelection();
            var source = new LordDeployment(workspace.DataDirectory);
            ReplaceActiveWorkspace(LordWorkspaceSession.Open(workspace.DataDirectory, new(original, workspace.IsCustom, source.Destination(original, workspace.IsCustom)), WorkspaceCacheRoot));
        }
        else
        {
            RefreshLibrary();
            var changed = workbench.Sessions.Where(project => project.SourceChanged).Select(project => project.Workspace.Name)
                .Concat(workbench.Documents.Where(document=>document.SourceChanged).Select(document=>document.Document.Title)).ToArray();
            if (changed.Length > 0) Status.Text = "原作品已在外部更改，工作副本保留：" + string.Join("、", changed);
        }
    }

    private void CheckProjectSource(ProjectEditSession project)
    {
        if (project.IsBusy) return;
        project.SourceChanged = WorkspaceCommitService.HasExternalChanges(project.Workspace);
    }

    private bool PrepareWorkspaceSnapshot() => workspace is null || Workflow.Prepare(WorkspaceEditors);

    private bool TryEditorHistory(ProjectEditSession project,bool redo)
    {
        if(!(redo ? project.Workspace.CanRedoEditorState : project.Workspace.CanUndoEditorState)) return false;
        CaptureProjectDrafts(project);
        if(redo) project.Workspace.RedoWithEditorState(WorkspaceEditorHistory.Merge);
        else project.Workspace.UndoWithEditorState(WorkspaceEditorHistory.Merge);
        if(!ReferenceEquals(workbench.Active,project)) ReloadProjectInputs(project);
        return true;
    }
    private static void ReloadProjectInputs(ProjectEditSession project)
    {
        var draft=JsonSerializer.Deserialize<WorkspaceDraft>(project.Workspace.PendingState.Length==0 ? "{\"Editors\":{}}" : project.Workspace.PendingState)!;
        project.Editors.Drafts.Clear();foreach(var pair in draft.Editors) project.Editors.Drafts[pair.Key]=pair.Value;
        project.Editors.HasPendingInput=false;
    }

    private bool SaveWorkspace()
    {
        if(workbench.ActiveDocument is { } document) return SaveDocumentSession(document);
        if (workspace is null) return Save(ActiveDocument);
        var project = workbench.Active!;
        return WaitForUiTask(() => SaveProjectAsync(project));
    }

    private bool SaveWorkspaceFileAs(GameDocument? document)
    {
        if (document is null || !PrepareWorkspaceSnapshot()) return false;
        string extension = document is LordDocument ? ".lordjson" : ".aivjson";
        var picker = new SaveFileDialog { Title = "另存当前文件副本", Filter = "游戏文件|*" + extension, DefaultExt = extension, FileName = document.Title };
        if (WorkspaceMessageBox.ShowDialog(picker, DialogOwner) != true) return false;
        OperationWindow.Run(DialogOwner, "另存文件副本", _ => Workflow.SaveFileCopyAsync(document.FilePath!, picker.FileName));
        Status.Text = "已另存副本";
        return true;
    }

    private void RedoWorkspace()
    {
        if(workbench.ActiveDocument is { } document)
        { if(new DocumentWorkflow(document).Prepare(new DocumentEditorBridge(this,document))) document.Document.Redo(); return; }
        if (workbench.Active?.IsBusy == true) return;
        if (workspace is not null)
        {
            if(TryEditorHistory(workbench.Active!,redo:true)) return;
            if (!PrepareWorkspaceSnapshot()) return;
            workspace.Redo();
        }
        else ActiveDocument?.Redo();
    }

    private void ReleaseWorkspace()
    {
        if (workspace is null) return;
        var previous = workspace;
        var project = workbench.Active!;
        if (ReferenceEquals(detachedProject, project)) blueprintWindow?.Close();
        workbench.Close(project);
        previous.Changed -= WorkspaceChanged;
        previous.Reloaded -= WorkspaceReloaded;
        bindingWorkspace = true;
        try { SetLord(null, null, activate: false); SetCastle(null, activate: false); LordPane.ResetProfile(); }
        finally { bindingWorkspace = false; }
        RestoreDiagnosticsView();
        RefreshLibrary();
    }

    private void ReleaseAllWorkspaces()
    {
        CloseCreation(restore:false,force:true);
        ClearTemplatePreviews();
        blueprintWindow?.Close();
        ReleaseWorkspace();
        workbench.Clear();
        bindingWorkspace=true;
        try { SetLord(null,null,activate:false); SetCastle(null,activate:false); LordPane.ResetProfile(); }
        finally { bindingWorkspace=false; }
        RestoreDiagnosticsView(); UpdateState();
        PersistWorkbench();
    }

    private void ReplaceActiveWorkspace(LordWorkspaceSession session)
    {
        var page = CurrentPage;
        ReleaseWorkspace();
        var project = RegisterWorkspace(session);
        ActivateProject(project, page);
    }

    private void UpdateWorkspaceState()
    {
        if (updatingWorkspace) return;
        updatingWorkspace = true;
        try
        {
            var context = CurrentLordContext();
            bool inputs = LordPane.HasPendingEdits || CastlePane.HasPendingEdits;
            bool dirty = workspace?.IsDirty == true || inputs || (workspace is null && (lord?.IsDirty == true || castle?.IsDirty == true));
            WorkspaceTitle.Text = workspace is null ? lord is not null || castle is not null ? "独立文件工作区" : "领主工作区"
                : (context?.Name ?? workspace.Name) + (dirty ? "  ●" : "");
            WorkspaceSubtitle.Text = workspace is null ? "打开或创建领主以统一管理属性、蓝图和媒体。" : "保存到 " + workspace.TargetDirectory;
            WorkspaceFilesLabel.Text = $"行为 · {lord?.Title ?? "未选择"}    蓝图 · {castle?.Title ?? "未选择"}";
            LordTab.Content = "属性与行为" + (LordPane.HasPendingEdits || FileDirty(activeLordFile) ? "  ●" : "");
            CastleTab.Content = "城堡蓝图" + (CastlePane.HasPendingEdits || (workspace is null ? castle?.IsDirty == true : FileDirty(activeCastleFile)) ? "  ●" : "");
            SaveButton.IsEnabled = workspace is not null || workbench.ActiveDocument is not null || ActiveDocument is not null;
            UndoButton.IsEnabled = workspace is not null ? workspace.CanUndo || inputs || editorDrafts.Count > 0 :
                workbench.ActiveDocument is { } looseSession ? looseSession.Document.CanUndo || looseSession.IsDirty : ActiveDocument?.CanUndo == true;
            RedoButton.IsEnabled = workspace?.CanRedo ?? (workbench.ActiveDocument?.Document ?? ActiveDocument)?.CanRedo == true;
            DeployButton.IsEnabled = ValidationButton.IsEnabled = workspace is not null || lord is not null || castle is not null;
            var changes = workspace?.Changes().ToList() ?? [];
            if (inputs || editorDrafts.Count > 0) changes.Insert(0, new(Guid.Empty, "未提交的输入或绘图", "保存全部时应用"));
            WorkspaceChanges.ItemsSource = changes;
            PendingSummary.Text = workspace?.HasUnstagedChanges == true ? "部分修改尚未暂存，仅保留在内存中；请解除文件占用或磁盘故障后重试保存。"
                : dirty ? $"{changes.Count} 项未保存变更" : "全部修改已保存";
            ReviewToggle.Content = $"改动 {changes.Count} · 问题 {diagnostics.Count}";
            OverviewPane.ShowWorkspace(workspace, lord is not null || castle is not null, context,
                context?.Identity is { } identity ? OriginalPortrait(identity) : workspace is null ? null : WorkspacePortrait(workspace));
            if(workbench.ActiveDocument is { } independent) OverviewPane.ShowStandalone(independent.Document);
            UpdateProjectTabs();
            if (workspace is not null)
            {
                LordPane.SetSaveLocation("保存全部到 " + workspace.Name, workspace.TargetDirectory);
                CastlePane.SetSaveLocation("保存全部到 " + workspace.Name, workspace.TargetDirectory);
            }
        }
        finally { updatingWorkspace = false; }

        bool FileDirty(Guid? id)
        {
            if (workspace is null) return lord?.IsDirty == true;
            if (workspace.StagingIssues.Any(issue => issue.FileId == id)) return true;
            var current = workspace.Snapshot.Files.FirstOrDefault(file => file.Id == id);
            return current is not null && workspace.Baseline.FirstOrDefault(file => file.Id == id) != current;
        }
    }

    private async Task OverviewCommand(string command)
    {
        if (command == "view-default-behavior" && CurrentLordContext()?.Identity is { } identity)
        { await RunPreviewAsync(() => OpenDefaultLord(identity)); return; }
        if (command == "open") { await RunAsync(OpenDialog); return; }
        if (command == "sample") { await RunAsync(OpenDemoWorkspace); return; }
        if (command == "support") { await ShowSupportAsync("start"); return; }
        if (command == "recovery") { await ShowRecoveryAsync(); return; }
        if (command == "new-lord") { NewLordClick(this, EventArgs.Empty); return; }
        if (command == "import") { ImportBundleClick(this, new RoutedEventArgs()); return; }
        if (command == "new-behavior") { await RunAsync(AddBehavior); return; }
        Run(() =>
        {
            switch (command)
            {
                case "profile": LordTab.IsChecked = true; LordPane.OpenProfile(); break;
                case "media": LordTab.IsChecked = true; LordPane.OpenMedia(); break;
                case "avatar": if (workspace?.IsCustom == true) EditAvatar(workspace.Owner); break;
                case "remove-avatar": RemoveWorkspaceAvatar(); break;
                case "restore-avatar": RestoreWorkspaceAvatar(); break;
                case "new-castle": NewCastleClick(this, EventArgs.Empty); break;
                case "import-file": ImportWorkspaceFile(); break;
                case "rename-lord": RenameWorkspace(); break;
                case "recover-file": RecoverWorkspaceFile(); break;
                case "clone": CloneCurrentWorkspace(); break;
                case "export": ExportCurrentWorkspace(); break;
                case "deploy": DeployClick(this, new RoutedEventArgs()); break;
                case "changes": SetReview(true, 0); break;
                case "reload":
                    if (workspace is { IsNew: false } && ConfirmWorkspaceLeave() && workspace.OriginalName is { } original)
                    {
                        var source = new LordDeployment(workspace.DataDirectory);
                        var session = LordWorkspaceSession.Open(workspace.DataDirectory, new(original, workspace.IsCustom, source.Destination(original, workspace.IsCustom)), WorkspaceCacheRoot);
                        ReplaceActiveWorkspace(session);
                    }
                    break;
                case "open-selected": break;
                case "save-as": Save(ActiveDocument, true); break;
            }
        });
    }

    private void WorkspaceFileCommand(string command, string path)
    {
        if (workspace is null || !workspace.Owns(path)) return;
        StoreEditorDrafts();
        switch (command)
        {
            case "open": OpenWorkspaceFile(path); break;
            case "open-detached": OpenWorkspaceFile(path); DetachCastle(); break;
            case "open-directory": OpenSavedFileDirectory(workspace.DisplayPath(path)); break;
            case "copy-path": Clipboard.SetText(workspace.DisplayPath(path)); Status.Text = "已复制保存路径"; break;
            case "recover": RecoverWorkspaceFile(workspace.RelativePath(path)); break;
            case "save-as":
                OpenWorkspaceFile(path);
                SaveWorkspaceFileAs(IsLordPath(path) ? lord : castle);
                break;
            case "copy":
                if (!PrepareWorkspaceSnapshot()) return;
                OpenWorkspaceFile(workspace.CopyFile(path));
                break;
            case "rename":
                var dialog = new WorkspaceNameWindow("文件重命名", "文件名", Path.GetFileNameWithoutExtension(path), ValidateLeaf) { Owner = DialogOwner };
                if (dialog.ShowDialog() == true) { if (!PrepareWorkspaceSnapshot()) return; OpenWorkspaceFile(workspace.RenameFile(path, dialog.Value)); }
                break;
            case "delete":
                if (WorkspaceMessageBox.Show(DialogOwner, $"将“{Path.GetFileName(path)}”标为待移除？\n保存前可以撤销，保存后可以从恢复记录找回。", "移除工作文件",
                        MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                if (!PrepareWorkspaceSnapshot()) return;
                workspace.RemoveFile(path);
                break;
        }
        RefreshLibrary();
    }

    private async Task ExecuteLibraryFileCommand(string command, LibraryFile file)
    {
        if (file.Path is null) return;
        if (workspace?.Owns(file.Path) == true) { WorkspaceFileCommand(command, file.Path); return; }
        if (command == "open-directory") { OpenSavedFileDirectory(file.Path); return; }
        if (command == "copy-path") { Clipboard.SetText(file.Path); Status.Text = "已复制保存路径"; return; }
        var entry = library.FirstOrDefault(entry => entry.Local is { } local && SamePath(local.Directory, Path.GetDirectoryName(file.Path)));
        if (entry is null) return;
        await OpenLordFiles(entry);
        if (workspace is not null && (workspace.Name == entry.Local!.Name || workspace.OriginalName == entry.Local.Name))
            WorkspaceFileCommand(command, workspace.Resolve("lord/" + Path.GetFileName(file.Path)));
    }

    private static void OpenSavedFileDirectory(string path)
    {
        string directory = Path.GetDirectoryName(path) ?? throw new IOException("保存目录无效。");
        if (!Directory.Exists(directory)) throw new DirectoryNotFoundException("保存目录尚不存在，请先保存全部。");
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(directory) { UseShellExecute = true });
    }

    private async void RenameSelectedLordClick(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (SelectedEntry is not { Local: { IsCustom: true } } entry) return;
        await OpenLordFiles(entry);
        if (workspace is not null && (workspace.Name == entry.Local!.Name || workspace.OriginalName == entry.Local.Name)) RenameWorkspace();
    });

    private static string? ValidateLeaf(string value)
    {
        try { _ = new LordDeployment(Path.GetTempPath()).Destination(value, true); return null; }
        catch (InvalidDataException error) { return error.Message; }
    }

    private void RenameWorkspace()
    {
        if (workspace is not { IsCustom: true }) return;
        var project = workbench.Active!;
        var dialog = new WorkspaceNameWindow("领主重命名", "新领主名称", workspace.Name,
            value => ValidateLeaf(value) ?? workbench.RenameProblem(project, value)) { Owner = DialogOwner };
        if (dialog.ShowDialog() != true || !PrepareWorkspaceSnapshot()) return;
        workbench.Rename(project, dialog.Value);
        RefreshLibrary();
    }

    private async Task AddBehavior()
    {
        if (workspace is null) return;
        if (!PrepareWorkspaceSnapshot()) return;
        LordDocument? template = lord;
        if (template is null && workspace.Owner.Files(".lordjson").FirstOrDefault() is { } existing) template = (LordDocument)workspace.OpenDocument(existing);
        if (template is null)
        {
            var picker = new OpenFileDialog { Title = "选择新行为的模板", Filter = "领主行为|*.lordjson" };
            if (WorkspaceMessageBox.ShowDialog(picker, DialogOwner) != true) return;
            template = await Task.Run(() => LordDocument.Load(picker.FileName));
        }
        OpenWorkspaceFile(workspace.AddDocument(LordDocument.Parse(template.ToJson()), "行为配置"));
        RefreshLibrary();
    }

    private void ImportWorkspaceFile()
    {
        if (workspace is null) return;
        var picker = new OpenFileDialog { Title = "导入文件副本到当前领主", Filter = "领主配置与蓝图|*.lordjson;*.aivjson;*.aiv" };
        if (WorkspaceMessageBox.ShowDialog(picker, DialogOwner) != true || !PrepareWorkspaceSnapshot()) return;
        GameDocument document = IsLordPath(picker.FileName) ? LordDocument.Load(picker.FileName) : Path.GetExtension(picker.FileName).Equals(".aiv", StringComparison.OrdinalIgnoreCase)
            ? LegacyCastleImport.Load(picker.FileName) : CastleDocument.Load(picker.FileName);
        OpenWorkspaceFile(workspace.AddDocument(document, Path.GetFileNameWithoutExtension(picker.FileName)));
        RefreshLibrary();
    }

    private void CloneCurrentWorkspace()
    {
        if (workspace is null || !PrepareWorkspaceSnapshot()) return;
        var dialog = new WorkspaceNameWindow("克隆当前作品", "新领主名称", workspace.Name + " 副本", ValidateLeaf) { Owner = DialogOwner };
        if (dialog.ShowDialog() != true) return;
        var snapshot = workspace.CaptureSnapshot();
        AdoptWorkspace(LordWorkspaceSession.Clone(deployment.DataDirectory, snapshot, dialog.Value, WorkspaceCacheRoot));
    }

    private void ExportCurrentWorkspace()
    {
        if (workspace is null || !PrepareWorkspaceSnapshot()) return;
        var picker = new SaveFileDialog { Title = "导出当前作品快照", Filter = "领主 ZIP|*.zip", FileName = workspace.Name + ".zip", DefaultExt = ".zip" };
        if (WorkspaceMessageBox.ShowDialog(picker, DialogOwner) != true) return;
        if (!PreparePublicationAudio()) return;
        var snapshot = Workflow.CaptureOutputSnapshot();
        OperationWindow.Run(DialogOwner, "导出领主 ZIP", progress => Workflow.ExportZipAsync(snapshot, picker.FileName, progress));
        Status.Text = "已导出当前作品 · " + Path.GetFileName(picker.FileName);
    }

    private bool PreparePublicationAudio()
    {
        if (workspace is null) return true;
        var snapshot = workspace.CaptureSnapshot();
        var issues = OperationWindow.Run(DialogOwner, "检查音频格式", _ => Task.Run(() =>
        {
            workspace.VerifyWorkingCopy(snapshot);
            return WorkspaceCommitService.InspectAudio(snapshot);
        }));
        if (issues.Count == 0) return true;
        if (issues.Any(issue => issue.Inspection.Status == WaveStatus.Invalid))
            throw new InvalidDataException("以下音频结构损坏，请在媒体页替换或移除：\n" + string.Join("\n", issues.Select(issue => issue.File.Path + " · " + issue.Inspection.Description)));
        if (WorkspaceMessageBox.Show(DialogOwner, "以下音频需要转换为游戏使用的 PCM 格式。\n" +
                string.Join("\n", issues.Select(issue => issue.File.Path)) + "\n\n是否转换后继续？转换会暂存为一次可撤销的作品修改。",
                "规范化音频", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return false;
        LordPane.StopMediaPreview();
        StoreEditorDrafts();
        OperationWindow.Run(DialogOwner, "规范化音频", async progress =>
        {
            var replacements = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var issue in issues)
            {
                progress.Report(new("转换语音", replacements.Count, issues.Count));
                replacements.Add(issue.File.Path, await VoiceImport.ReadNormalizedAsync(workspace.Resolve(issue.File.Path), ffmpegPath));
            }
            await workspace.PutFilesAsync(replacements, progress);
        });
        return true;
    }

    private void RemoveWorkspaceAvatar()
    {
        if (workspace is not { IsCustom: true }) return;
        string path = Path.Combine(workspace.Owner.Directory, "Avatar.png");
        if (!File.Exists(path)) return;
        if (!PrepareWorkspaceSnapshot()) return;
        workspace.RemoveFile(path);
        UpdateLordProfile();
    }

    private void RestoreWorkspaceAvatar()
    {
        if (workspace is not { IsCustom: true }) return;
        var original = workspace.Baseline.FirstOrDefault(file => file.Path.Equals("lord/Avatar.png", StringComparison.OrdinalIgnoreCase));
        if (original is not null) workspace.RestoreFile(original.Id);
        else RecoverWorkspaceFile("lord/Avatar.png");
    }

    private WorkspaceChoice[] WorkspaceRecoveryChoices(string? filter) => workspace is null ? [] :
        workspace.Baseline.Where(file => !CastleDocument.IsCompanion(file.Path) && !file.Path.Contains(".nephren-blueprint.unbound-", StringComparison.OrdinalIgnoreCase) && !workspace.Snapshot.Files.Any(current => current.Id == file.Id) && (filter is null || file.Path.Equals(filter, StringComparison.OrdinalIgnoreCase)))
            .Select(file => new WorkspaceChoice("尚未保存的移除 · " + file.Path, file))
            .Concat(WorkspaceCommitService.ArchivedFiles(workspace.DataDirectory, workspace.OriginalName ?? workspace.Name)
                .Where(file => !CastleDocument.IsCompanion(file.Path) && !file.Path.Contains(".nephren-blueprint.unbound-", StringComparison.OrdinalIgnoreCase) && (filter is null || file.Path.Equals(filter, StringComparison.OrdinalIgnoreCase)))
                .Select(file => new WorkspaceChoice($"{file.SavedUtc.ToLocalTime():g} · {file.Path}", file))).ToArray();

    private void RecoverWorkspaceFile(string? filter = null)
    {
        if (workspace is null || !PrepareWorkspaceSnapshot()) return;
        var choices = WorkspaceRecoveryChoices(filter);
        if (choices.Length == 0) { Status.Text = "此作品没有可恢复的文件或素材。"; return; }
        var dialog = new WorkspaceChoiceWindow("恢复文件或素材", choices) { Owner = DialogOwner };
        if (dialog.ShowDialog() != true) return;
        if (dialog.Selection is WorkspaceFile baseline) { castleEditingSessions.Remove(baseline.Id); workspace.RestoreFile(baseline.Id); }
        else if (dialog.Selection is ArchivedWorkspaceFile archived)
        {
            string relative = archived.Path;
            if (File.Exists(workspace.Resolve(relative)) && relative.StartsWith("media/", StringComparison.Ordinal))
            {
                if (WorkspaceMessageBox.Show(DialogOwner, "将旧版本恢复到该媒体槽位？当前版本可通过撤销恢复，保存全部后生效。", "恢复媒体", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            }
            else if (File.Exists(workspace.Resolve(relative)))
            {
                var name = new WorkspaceNameWindow("恢复到其他名称", "当前名称已存在，请输入新名称", Path.GetFileNameWithoutExtension(relative) + " 恢复", ValidateLeaf) { Owner = DialogOwner };
                if (name.ShowDialog() != true) return;
                relative = "lord/" + name.Value + Path.GetExtension(relative);
                if (File.Exists(workspace.Resolve(relative))) throw new IOException("恢复名称仍然存在，请使用其他名称。");
            }
            OperationWindow.Run(DialogOwner, "恢复文件", async progress =>
            {
                var files = await Task.Run(() => WorkspaceCommitService.ReadArchivedFileSet(workspace.DataDirectory, archived, relative));
                await workspace.PutFileSetAsync(files, progress);
            });
        }
        RefreshLibrary();
    }

    private void RestoreChangeClick(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (workspace is null || WorkspaceChanges.SelectedItem is not WorkspaceChange change || change.Id == Guid.Empty) return;
        if (!PrepareWorkspaceSnapshot()) return;
        if (change.Id == workspace.Id)
        {
            if (workspace.OriginalName is { } original) workspace.Rename(original);
        }
        else if (workspace.Baseline.Any(file => file.Id == change.Id)) { castleEditingSessions.Remove(change.Id); workspace.RestoreFile(change.Id); }
        else if (workspace.Snapshot.Files.FirstOrDefault(file => file.Id == change.Id) is { } file) workspace.RemoveFile(workspace.Resolve(file.Path));
        RefreshLibrary();
    });

    private void ReviewToggleClick(object sender, RoutedEventArgs e) => SetReview(ReviewPane.Visibility != Visibility.Visible);
    private void SetReview(bool open, int? tab = null)
    {
        if (open && ActualWidth < 1250) libraryPane.SetExpanded(false);
        ReviewPane.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        ReviewColumn.Width = new GridLength(open ? 280 : 0);
        if (tab is int index) ReviewTabs.SelectedIndex = index;
    }

    private void CheckWorkspace()
    {
        if (workspace is not null && !PrepareWorkspaceSnapshot()) return;
        if (workspace is null) { ApplyPending(lord); ApplyPending(castle); }
        diagnostics.Clear();
        editorState.Industry = null;
        IndustryPreviews.Children.Clear();
        if (workspace is not null)
        {
            if (workspace.IsCustom)
            {
                if (!workspace.Snapshot.Files.Any(file => file.Path.EndsWith(".lordjson", StringComparison.OrdinalIgnoreCase)))
                    diagnostics.Add(new("缺少行为配置。可在总览中新增或导入。", "作品完整性", "", null, null, DocumentSeverity.Error));
                if (!workspace.Snapshot.Files.Any(file => file.Path.EndsWith(".aivjson", StringComparison.OrdinalIgnoreCase)))
                    diagnostics.Add(new("缺少城堡蓝图。可在总览中新建或导入。", "作品完整性", "", null, null, DocumentSeverity.Error));
            }
            foreach (var file in workspace.Snapshot.Files.Where(file => file.Path.EndsWith(".lordjson", StringComparison.OrdinalIgnoreCase) || file.Path.EndsWith(".aivjson", StringComparison.OrdinalIgnoreCase)))
            {
                try
                {
                    var document = workspace.OpenDocument(workspace.Resolve(file.Path));
                    diagnostics.AddRange(document.Validate().Select(issue => new WorkspaceDiagnostic(issue.Message, Path.GetFileName(file.Path) + " · " + issue.Path,
                        issue.Path, file.Id, workspace.Resolve(file.Path), issue.Severity)));
                }
                catch (Exception error) when (error is InvalidDataException or JsonException)
                {
                    diagnostics.Add(new(error.Message, file.Path, "", file.Id, null, DocumentSeverity.Error));
                }
            }
        }
        else
        {
            if (lord is not null) Add(lord.Validate(), "领主配置", true);
            if (castle is not null) Add(castle.Validate(), "城堡蓝图", false);
        }
        if (lord is not null && castle is not null) Add(LordDeployment.CheckPair(lord, castle), "联动检查", null);
        if (workspace is not null)
        {
            var audio = OperationWindow.Run(DialogOwner, "检查媒体", _ => Task.Run(() => WorkspaceCommitService.InspectAudio(workspace.CaptureSnapshot())));
            diagnostics.AddRange(audio.Select(issue => new WorkspaceDiagnostic(issue.Inspection.Description, issue.File.Path,
                "", issue.File.Id, null, issue.Inspection.Status == WaveStatus.Invalid ? DocumentSeverity.Error : DocumentSeverity.Warning)));
        }
        if (lord is not null)
        {
            var report = IndustryAnalysis.Analyze(lord, castle);
            editorState.Industry = report;
            Add(report.Issues, "产业检查", null);
        }
        WorkspaceIssues.ItemsSource = diagnostics.OrderByDescending(item => item.Severity).ToArray();
        IssueSummary.Text = $"{diagnostics.Count(item => item.Severity == DocumentSeverity.Error)} 个错误 · {diagnostics.Count(item => item.Severity == DocumentSeverity.Warning)} 条提示\n双击或按 Enter 定位，修复后可重新检查。";
        editorState.IssueSummary = IssueSummary.Text;
        RestoreDiagnosticsView();
        SetReview(true, 1);
        UpdateState();

        void Add(IEnumerable<DocumentIssue> issues, string source, bool? behavior)
        {
            foreach (var issue in issues)
            {
                bool targetLord = behavior ?? issue.Path.StartsWith("lord.", StringComparison.Ordinal);
                diagnostics.Add(new(issue.Message, source + " · " + issue.Path, issue.Path, targetLord ? activeLordFile : activeCastleFile,
                    targetLord ? lord?.FilePath : castle?.FilePath, issue.Severity,
                    issue.RelatedPaths?.Select(path => new WorkspaceRelated("相关 · " + path, path,
                        path.StartsWith("lord.", StringComparison.Ordinal) ? activeLordFile : activeCastleFile)).ToArray()));
            }
        }
    }

    private void RestoreDiagnosticsView()
    {
        WorkspaceIssues.ItemsSource = diagnostics.OrderByDescending(item => item.Severity).ToArray();
        IssueSummary.Text = editorState.IssueSummary;
        IndustryPreviews.Children.Clear();
        if (editorState.Industry is not { } report) return;
        var owner = workbench.Active;
        IndustryPreviews.Children.Add(new TextBlock { Text = "产业建设条件", Style = (Style)FindResource("MutedLabel") });
        foreach (var preview in report.Previews)
        {
            var button = new Button { Content = preview.Name + " · " + preview.Summary, Style = (Style)FindResource("QuietButton"), HorizontalContentAlignment = HorizontalAlignment.Left,
                ToolTip = preview.Detail + "\n" + preview.HopsDetail };
            button.Click += (_, _) => { if (!ReferenceEquals(owner, workbench.Active)) return; LordTab.IsChecked = true; LordPane.Locate(preview.Path); };
            IndustryPreviews.Children.Add(button);
        }
    }

    private void IssueDoubleClick(object sender, MouseButtonEventArgs e) => Run(LocateWorkspaceIssue);
    private void IssueKeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) { e.Handled = true; Run(LocateWorkspaceIssue); } }
    private void LocateWorkspaceIssue()
    {
        if (WorkspaceIssues.SelectedItem is not WorkspaceDiagnostic issue) return;
        if (issue.Path.Length == 0) { OverviewTab.IsChecked = true; return; }
        if (workspace is not null && workspace.Snapshot.Files.FirstOrDefault(file => file.Id == issue.FileId) is { } file) OpenWorkspaceFile(workspace.Resolve(file.Path));
        if (issue.Path.StartsWith("lord.", StringComparison.Ordinal)) { LordTab.IsChecked = true; LordPane.Locate(issue.Path); }
        else { FocusCastleEditor(); CastlePane.Locate(issue.Path); }
    }

    private void RelatedIssueClick(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (sender is not FrameworkElement { DataContext: WorkspaceRelated related }) return;
        if (workspace is not null && workspace.Snapshot.Files.FirstOrDefault(file => file.Id == related.FileId) is { } file) OpenWorkspaceFile(workspace.Resolve(file.Path));
        if (related.Path.StartsWith("lord.", StringComparison.Ordinal)) { LordTab.IsChecked = true; LordPane.Locate(related.Path); }
        else { FocusCastleEditor(); CastlePane.Locate(related.Path); }
    });

    private async Task TryRecoverWorkspace()
    {
        var recoveries = LordWorkspaceSession.PendingRecoveryReminders(WorkspaceCacheRoot);
        if (recoveries.Count == 0 || startupPath is not null) return;
        await ShowRecoveryAsync();
    }
}
