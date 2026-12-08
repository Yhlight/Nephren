using System.Windows;
using System.Windows.Automation;
using System.IO;
using Nephren.Core;
using Nephren.Desktop.Workspaces;

namespace Nephren.Desktop;

public partial class MainWindow
{
    private BlueprintWindow? blueprintWindow;
    private WorkbenchTarget? detachedTarget;
    private ProjectEditSession? detachedProject => (detachedTarget as ProjectTarget)?.Session;
    private DocumentEditSession? detachedDocument => (detachedTarget as DocumentTarget)?.Session;
    private Guid? detachedFile;
    private CastleEditor? detachedEditor;
    private CastleEditor? dockedEditor;
    private void SetCastleArtwork(CastleArtwork? artwork)
    {
        foreach (var editor in new[] { CastlePane, detachedEditor, dockedEditor }.OfType<CastleEditor>().Distinct()) editor.SetArtwork(artwork);
    }
    private bool closingMainWindow;
    private Window DialogOwner => blueprintWindow?.IsActive == true ? blueprintWindow : this;

    private bool? libraryBeforeBlueprintFocus;
    private void InitializeBlueprintWindow()
    {
        InitializeCastleHost(CastlePane);
    }
    private void InitializeCastleHost(CastleEditor editor)
    {
        editor.FocusModeChanged+=(_,focused)=>
        {
            if(focused && blueprintWindow is null) { libraryBeforeBlueprintFocus=libraryPane.IsExpanded; libraryPane.SetExpanded(false); }
            else if(!focused && libraryBeforeBlueprintFocus is bool previous) { libraryPane.SetExpanded(previous); libraryBeforeBlueprintFocus=null; }
        };
        editor.WindowModeRequested += (_, _) => Run(() =>
        {
            if (ReferenceEquals(editor, detachedEditor)) blueprintWindow?.Close();
            else DetachCastle();
        });
    }

    private void WorkspaceInfoToggleClick(object sender, RoutedEventArgs e) => SetWorkspaceInfoCollapsed(WorkspaceInfo.Visibility == Visibility.Visible);
    private void SetWorkspaceInfoCollapsed(bool collapsed)
    {
        WorkspaceInfo.Visibility = WorkspaceInfoToggle.Visibility = Visibility.Collapsed;
        WorkspaceInfoToggle.Content = collapsed ? "+ 信息" : "− 信息";
        WorkspaceInfoToggle.ToolTip = collapsed ? "展开作品名称、保存路径与当前文件" : "收起作品信息，扩大编辑区域";
        AutomationProperties.SetName(WorkspaceInfoToggle, collapsed ? "展开作品信息" : "收起作品信息");
    }

    private void DetachCastle(bool showWindow = true)
    {
        if (blueprintWindow is not null)
        {
            if (!ReferenceEquals(detachedProject, workbench.Active) || detachedFile != activeCastleFile)
                Status.Text = "已有独立蓝图窗口：" + (detachedProject?.Workspace.Name ?? "独立文件") + "。请先停靠该窗口，再打开另一份蓝图。";
            ShowBlueprintWindow(); return;
        }
        var window = new BlueprintWindow();
        detachedTarget = navigation.Editable;
        if(detachedDocument is { } documentOwner) documentOwner.Changed+=DetachedDocumentChanged;
        detachedFile = activeCastleFile;
        detachedEditor = CastlePane;
        if (detachedProject is { } owner)
        {
            owner.Workspace.Reloaded += DetachedWorkspaceReloaded;
            owner.Workspace.Changed += DetachedWorkspaceChanged;
        }
        CastleDock.Children.Remove(CastlePane);
        window.Host(CastlePane);
        blueprintWindow = window;
        DetachedCastlePlaceholder.Visibility = Visibility.Visible;
        CastlePane.SetDetached(true);
        window.Command += BlueprintCommandRequested;
        window.SizeChanged += (_, e) => detachedEditor?.UseCompactLayout(e.NewSize.Height < 625);
        window.Closed += (_, _) => AttachCastle(window);
        window.Closing += (_, e) => { if (WorkspaceMessageBox.IsShowing || detachedProject?.IsBusy == true) e.Cancel = true; };
        window.AllowDrop = true;
        window.PreviewDragOver += WindowDragOver;
        window.PreviewDrop += WindowDrop;
        UpdateBlueprintWindowState();
        if (showWindow)
        {
            window.WindowState = WindowState.Maximized;
            window.Show();
            window.Activate();
        }
    }

    private void AttachCastle(BlueprintWindow window)
    {
        if (!ReferenceEquals(blueprintWindow, window)) return;
        var editor = detachedEditor!;
        var project = detachedProject;
        if(detachedDocument is { } documentOwner)
        {
            CaptureDetachedDocumentDraft(documentOwner);
            try { documentOwner.Checkpoint(); } catch(Exception error) when(error is IOException or UnauthorizedAccessException) { DiagnosticLog.Error("独立窗口草稿",error); }
            documentOwner.Changed-=DetachedDocumentChanged;
        }
        bool displayingDetachedFile = ReferenceEquals(CastlePane, editor);
        if (project is not null)
        {
            CaptureDetachedDraft(project);
            try { project.Checkpoint(); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { project.CheckpointError = error.Message; }
            project.Workspace.Reloaded -= DetachedWorkspaceReloaded;
            project.Workspace.Changed -= DetachedWorkspaceChanged;
        }
        window.Command -= BlueprintCommandRequested;
        window.ReleaseEditor();
        blueprintWindow = null;
        detachedEditor = null; detachedTarget=null; detachedFile = null;
        DetachedCastlePlaceholder.Visibility = Visibility.Collapsed;
        if (displayingDetachedFile)
        {
            dockedEditor?.ShowDocument(null);
            if (dockedEditor is not null) CastleDock.Children.Remove(dockedEditor);
            dockedEditor = null;
            CastlePane = editor;
            CastleDock.Children.Insert(0, editor);
        }
        else editor.ShowDocument(null);
        editor.SetDetached(false);
        editor.UseCompactLayout(ActualHeight > 0 ? ActualHeight < 625 : Height < 625);
        if (!closingMainWindow && displayingDetachedFile)
        {
            CastleTab.IsChecked = true;
            if (IsVisible) ShowMainWindow();
        }
        UpdateState();
    }

    private CastleEditor? FindDetachedEditor(ProjectEditSession project, Guid file) =>
        ReferenceEquals(detachedProject, project) && detachedFile == file ? detachedEditor : null;

    private void CaptureDetachedDraft(ProjectEditSession project)
    {
        if (!ReferenceEquals(detachedProject, project) || detachedEditor is null || detachedFile is not { } id || project.IsBusy) return;
        string draft = detachedEditor.CaptureDraft();
        if (draft.Length == 0) project.Editors.Drafts.Remove("castle:" + id); else project.Editors.Drafts["castle:" + id] = draft;
        project.Editors.CastleViews[id] = detachedEditor.CaptureView();
    }
    private void CastlePendingChanged(object? sender, EventArgs e)
    {
        if (bindingWorkspace) return;
        if(ReferenceEquals(sender,detachedEditor) && detachedDocument is { } document)
        {
            CaptureDetachedDocumentDraft(document);
            try { document.Checkpoint(); } catch(Exception error) when(error is IOException or UnauthorizedAccessException) { DiagnosticLog.Error("独立文件草稿",error); }
            UpdateState(); return;
        }
        if (ReferenceEquals(sender, detachedEditor) && detachedProject is { } owning) CaptureDetachedDraft(owning);
        if (ReferenceEquals(sender, detachedEditor) && detachedProject is { } owner && !ReferenceEquals(workbench.Active, owner))
        {
            CaptureDetachedDraft(owner);
            try { owner.Checkpoint(); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { owner.CheckpointError = error.Message; }
            UpdateState();
        }
        else EditorPendingChanged();
    }
    private void SelectCastleHost(ProjectEditSession? project, Guid? file)
    {
        if (detachedEditor is null) return;
        if (detachedProject is null && detachedDocument is null && project is not null) { blueprintWindow?.Close(); return; }
        bool pinned = detachedDocument is { } document ? project is null && ReferenceEquals(workbench.ActiveDocument,document)
            : ReferenceEquals(project, detachedProject) && file == detachedFile;
        CastleEditor next;
        if (pinned) next = detachedEditor;
        else
        {
            if (dockedEditor is null)
            {
                dockedEditor = new CastleEditor();
                dockedEditor.SetArtwork(castleArtwork);
                dockedEditor.SetDisplayOptions(detachedEditor.DisplayOptions);
                dockedEditor.SetEditorPreferences(detachedEditor.EditorPreferences);
                dockedEditor.SetFragmentLibrary(new CastleFragmentLibrary(Path.Combine(Path.GetDirectoryName(settingsPath)!, "blueprint-fragments")));
                dockedEditor.NewRequested += NewCastleClick;
                dockedEditor.OpenRequested += OpenClick;
                dockedEditor.SaveRequested += SaveBlueprintClick;
                dockedEditor.Message += EditorMessage;
                dockedEditor.PendingChanged += CastlePendingChanged;
                InitializeCastleHost(dockedEditor);
                CastleDock.Children.Insert(0, dockedEditor);
            }
            next = dockedEditor;
        }
        if (!ReferenceEquals(CastlePane, next) && !ReferenceEquals(CastlePane, detachedEditor)) CastlePane.ShowDocument(null);
        CastlePane = next;
        if (dockedEditor is not null) dockedEditor.Visibility = pinned ? Visibility.Collapsed : Visibility.Visible;
        DetachedCastlePlaceholder.Visibility = pinned ? Visibility.Visible : Visibility.Collapsed;
    }
    private void DetachedWorkspaceChanged(object? sender, EventArgs e) => UpdateState();
    private void DetachedWorkspaceReloaded(object? sender, WorkspaceReloadEventArgs e)
    {
        if (detachedProject is not { } owner || detachedEditor is null || detachedFile is not { } id) return;
        if (ReferenceEquals(workbench.Active, owner) && activeCastleFile == id) return;
        var file = owner.Workspace.Snapshot.Files.FirstOrDefault(item => item.Id == id);
        if (file is null) { blueprintWindow?.Close(); return; }
        var view = detachedEditor.CaptureView();
        if (e.PreserveDrafts) CaptureDetachedDraft(owner); else owner.Editors.Drafts.Clear();
        var document = (CastleDocument)owner.Workspace.OpenDocument(owner.Workspace.Resolve(file.Path));
        if (owner.Editors.CastleSessions.TryGetValue(id, out var editing)) document.UseEditingSession(editing);
        detachedEditor.ShowDocument(document);
        detachedEditor.RestoreDraft(owner.Editors.Drafts.GetValueOrDefault("castle:" + id));
        detachedEditor.RestoreView(view);
        UpdateState();
    }

    private void ShowBlueprintWindowClick(object sender, RoutedEventArgs e) => ShowBlueprintWindow();
    private void DockBlueprintClick(object sender, RoutedEventArgs e) => blueprintWindow?.Close();
    private void ShowBlueprintWindow()
    {
        if (blueprintWindow is not { } window) return;
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        if (!window.IsVisible) window.Show();
        window.Activate();
    }

    private void FocusCastleEditor()
    {
        CastleTab.IsChecked = true;
        if (ReferenceEquals(CastlePane, detachedEditor)) ShowBlueprintWindow();
    }

    private void ShowMainWindow()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        if (!IsVisible) Show();
        Activate();
    }

    private async void BlueprintCommandRequested(object? sender, BlueprintCommand command)
    {
        if (loading) return;
        if (command == BlueprintCommand.Shortcuts) { ShortcutReference.Show(blueprintWindow, "blueprint"); return; }
        if (command == BlueprintCommand.FeatureGuide) { FeatureGuide.Show(blueprintWindow, "blueprint"); return; }
        if (command == BlueprintCommand.Help) { await ShowSupportAsync("start"); return; }
        if (command == BlueprintCommand.Open) { await RunAsync(OpenDialog); return; }
        Run(() => ExecuteBlueprintCommand(command));
    }

    private void ExecuteBlueprintCommand(BlueprintCommand command)
    {
        if(detachedDocument is { } document) { ExecuteOwnedDocumentCommand(document,command); return; }
        if (detachedProject is { } owner)
        {
            if (owner.IsBusy) return;
            if (!ReferenceEquals(workbench.Active, owner) || activeCastleFile != detachedFile)
            {
                ExecuteOwnedBlueprintCommand(owner, command);
                return;
            }
        }
        switch (command)
        {
            case BlueprintCommand.Save: Save(castle); break;
            case BlueprintCommand.SaveCopy: Save(castle, true); break;
            case BlueprintCommand.New: NewCastleClick(this, EventArgs.Empty); break;
            case BlueprintCommand.Undo:
                if (workspace is not null) Undo();
                else if (CastlePane.HasPlacementDraft) CastlePane.CancelWorkspaceDraft();
                else { CastlePane.ApplyPending(); castle?.Undo(); }
                break;
            case BlueprintCommand.Redo:
                if (workspace is not null) RedoWorkspace();
                else { CastlePane.ApplyPending(); castle?.Redo(); }
                break;
            case BlueprintCommand.Check: CheckWorkspace(); ShowMainWindow(); break;
            case BlueprintCommand.ShowMain: ShowMainWindow(); break;
            case BlueprintCommand.Dock: blueprintWindow?.Close(); break;
        }
        UpdateState();
    }

    private void ExecuteOwnedBlueprintCommand(ProjectEditSession owner, BlueprintCommand command)
    {
        if (detachedFile is not { } id || detachedEditor is null) return;
        var file = owner.Workspace.Snapshot.Files.FirstOrDefault(item => item.Id == id);
        if (file is null) return;
        switch (command)
        {
            case BlueprintCommand.Save: WaitForUiTask(() => SaveProjectAsync(owner)); break;
            case BlueprintCommand.SaveCopy:
                if (!owner.Workflow.Prepare(new EditorBridge(this, owner))) return;
                var picker = new Microsoft.Win32.SaveFileDialog { Title = "另存蓝图副本 · " + owner.Workspace.Name, Filter = "城堡蓝图|*.aivjson", DefaultExt = ".aivjson", FileName = Path.GetFileName(file.Path) };
                if (WorkspaceMessageBox.ShowDialog(picker, blueprintWindow) == true)
                    OperationWindow.Run(blueprintWindow, "另存蓝图副本", _ => owner.Workflow.SaveFileCopyAsync(owner.Workspace.Resolve(file.Path), picker.FileName));
                break;
            case BlueprintCommand.Undo:
                if (detachedEditor.HasPlacementDraft) { detachedEditor.CancelWorkspaceDraft(); CaptureDetachedDraft(owner); owner.Checkpoint(); }
                else if (!TryEditorHistory(owner,redo:false) && owner.Workflow.Prepare(new EditorBridge(this, owner))) owner.Workspace.Undo();
                break;
            case BlueprintCommand.Redo: if (!TryEditorHistory(owner,redo:true) && owner.Workflow.Prepare(new EditorBridge(this, owner))) owner.Workspace.Redo(); break;
            case BlueprintCommand.New: ActivateProject(owner, WorkspacePage.Castle); NewCastleClick(this, EventArgs.Empty); break;
            case BlueprintCommand.Check:
            case BlueprintCommand.ShowMain:
                ActivateProject(owner, WorkspacePage.Castle); OpenWorkspaceFile(owner.Workspace.Resolve(file.Path));
                if (command == BlueprintCommand.Check) CheckWorkspace();
                ShowMainWindow(); break;
            case BlueprintCommand.Dock: blueprintWindow?.Close(); break;
        }
        UpdateState();
    }

    private void UpdateBlueprintWindowState()
    {
        if (blueprintWindow is null) return;
        var source = detachedProject?.Workspace;
        var blueprint=detachedDocument?.Document as CastleDocument ?? castle;
        bool pending = detachedEditor?.HasPendingEdits == true;
        var file = source?.Snapshot.Files.FirstOrDefault(file => file.Id == detachedFile);
        bool dirty = pending || (source is null ? blueprint?.IsDirty == true : file is not null && source.Baseline.FirstOrDefault(saved => saved.Id == file.Id) != file);
        bool busy = detachedProject?.IsBusy == true;
        bool canUndo = source is null ? blueprint?.CanUndo == true || pending : source.CanUndo || pending || detachedProject!.Editors.Drafts.Count > 0;
        blueprintWindow.UpdateEditorState(source?.Name ?? "独立文件", file is null ? blueprint?.Title ?? "城堡蓝图" : Path.GetFileNameWithoutExtension(file.Path), dirty,
            !busy && canUndo, !busy && (source?.CanRedo ?? blueprint?.CanRedo == true));
    }
    private void DetachedDocumentChanged(object? sender,EventArgs e) => UpdateState();
    private CastleEditor? FindDetachedDocumentEditor(DocumentEditSession session) => ReferenceEquals(detachedDocument,session) ? detachedEditor : null;
    private void CaptureDetachedDocumentDraft(DocumentEditSession session)
    {
        if(!ReferenceEquals(detachedDocument,session) || detachedEditor is null) return;
        string raw=detachedEditor.CaptureDraft();
        if(raw.Length==0) session.Editors.Drafts.Remove(session.DraftKey); else session.Editors.Drafts[session.DraftKey]=raw;
        session.Editors.CastleViews[session.Id]=detachedEditor.CaptureView();
    }
    private void ExecuteOwnedDocumentCommand(DocumentEditSession session,BlueprintCommand command)
    {
        var workflow=new DocumentWorkflow(session);
        switch(command)
        {
            case BlueprintCommand.Save: SaveDocumentSession(session); break;
            case BlueprintCommand.SaveCopy: SaveDocumentSession(session,true); break;
            case BlueprintCommand.Undo:
                if(detachedEditor?.HasPlacementDraft==true) { detachedEditor.CancelWorkspaceDraft(); CaptureDetachedDocumentDraft(session); session.Checkpoint(); }
                else if(workflow.Prepare(new DocumentEditorBridge(this,session))) session.Document.Undo();
                break;
            case BlueprintCommand.Redo: if(workflow.Prepare(new DocumentEditorBridge(this,session))) session.Document.Redo(); break;
            case BlueprintCommand.New: OpenNewDocument(); ShowMainWindow(); break;
            case BlueprintCommand.Check: ActivateDocument(session); CheckWorkspace(); ShowMainWindow(); break;
            case BlueprintCommand.ShowMain: ActivateDocument(session); ShowMainWindow(); break;
            case BlueprintCommand.Dock: blueprintWindow?.Close(); break;
        }
        UpdateState();
    }
}
