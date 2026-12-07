using System.IO;
using System.Windows;
using System.Windows.Input;
using Nephren.Core;
using Nephren.Desktop.Workspaces;

namespace Nephren.Desktop;

public partial class MainWindow
{
    private bool creationOpen, creationActive;
    private Guid creationId;
    private bool? creationReviewOpen;
    private TemplatePreviewSession? creationReturnPreview;
    private Guid? creationReturnProject;
    private Guid? creationReturnDocument;
    private void NewLordClick(object? sender, EventArgs e) => Run(OpenCreation);
    private void OpenCreation()
    {
        if (LordPane.IsMediaBusy) throw new InvalidOperationException("请等待媒体导入完成。");
        if (!creationOpen)
        {
            creationId = Guid.NewGuid(); creationOpen = true;
            var selected = activePreview?.Identity ?? SelectedEntry?.Identity;
            CreationPane.Configure(deployment, TemplatesAvailable, selected, activePreview is null ? SelectedEntry?.Local : null, gamePath,
                async source => source.Path is { } path ? await Task.Run(() => LordDocument.Load(path))
                    : LordDocument.Parse(await ReadCreationTemplate(new OriginalBehaviorResource(source.Identity!))),
                async source => source.Path is { } path ? await Task.Run(() => CastleDocument.Load(path))
                    : source.Template is { } template ? CastleDocument.Parse(await ReadCreationTemplate(new OriginalCastleResource(template))) : CastleDocument.New(),
                source => source.Identity is { } identity ? OriginalPortrait(identity) : source.Local is { } owner ? CastleArtwork.CustomLordPortrait(owner) : null,
                path => workbench.Find(path) is not null, castleArtwork);
        }
        ActivateCreation();
    }
    private async Task<string> ReadCreationTemplate(GameResource resource)
    {
        var catalog = CurrentTemplateCatalog ?? throw new InvalidOperationException("请先连接游戏，或选择本地模板。");
        var snapshot = await catalog.ReadAsync(resource, retry: catalog.Peek(resource).State == TemplateLoadState.Failed);
        return snapshot.Json ?? throw new InvalidDataException(snapshot.Error ?? "模板未读取。");
    }
    private void ActivateCreation()
    {
        if (!creationOpen) return;
        if (!creationActive)
        {
            creationReturnPreview = activePreview; creationReturnProject = workbench.Active?.Id;
            creationReturnDocument=workbench.ActiveDocument?.Id; CaptureActiveDocument();
            if (activePreview is not null) ExitTemplatePreview(); else CaptureActiveProject();
            creationReviewOpen = ReviewPane.Visibility == Visibility.Visible;
        }
        creationActive = true; ApplyCreationPresentation(); UpdateProjectTabs();
        AssetsPane.StopPlayback();
        Status.Text = "新建领主 · 尚未创建工作副本";
    }
    private void HideCreation()
    {
        if (!creationActive) return;
        creationActive = false; CreationPane.Visibility = Visibility.Collapsed;
        bool review = creationReviewOpen == true; creationReviewOpen = null; SetReview(review); ReviewToggle.IsEnabled = true;
        SetTemplatePage(editorState.Page); ApplyWorkspacePageVisibility(); UpdateState();
        Status.Text = workbench.Active is { } project ? "当前作品 · " + ProjectDisplayName(project) : "就绪";
    }
    private void CloseCreation(bool restore = true, bool force = false)
    {
        if (!creationOpen || CreationPane.IsCreating && !force) return;
        bool wasActive = creationActive;
        HideCreation(); creationOpen = false; CreationPane.Close();
        if (restore && wasActive)
        {
            if (creationReturnPreview is { Closed:false } preview) ActivateTemplatePreview(preview);
            else if (workbench.Sessions.FirstOrDefault(project => project.Id == creationReturnProject) is { } project) ActivateProject(project);
            else if(workbench.Documents.FirstOrDefault(document=>document.Id==creationReturnDocument) is { } document) ActivateDocument(document);
        }
        creationReturnPreview = null; creationReturnProject = null; creationReturnDocument=null; UpdateState();
    }
    private void ApplyCreationPresentation()
    {
        if (!initialized || !creationActive) return;
        LordPane.Visibility = CastleDock.Visibility = AssetsPane.Visibility = OverviewPane.Visibility = TemplatePane.Visibility = Visibility.Collapsed;
        CreationPane.Visibility = Visibility.Visible; SetReview(false); ReviewToggle.IsEnabled = false; ReviewToggle.Content = "新建领主";
        SaveButton.IsEnabled = SaveAsButton.IsEnabled = UndoButton.IsEnabled = RedoButton.IsEnabled = DeployButton.IsEnabled = ValidationButton.IsEnabled = false;
    }
    private async Task CreateLordDraft(LordCreationRequest request)
    {
        if (!string.Equals(Path.GetFullPath(request.DataDirectory),Path.GetFullPath(deployment.DataDirectory),StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("保存位置已在设置中变化，请重新打开创建页后确认。");
        string target = deployment.Destination(request.Name,true);
        if (workbench.Find(target) is not null || Directory.Exists(target) || File.Exists(target) || Directory.Exists(deployment.MediaDirectory(request.Name)))
            throw new IOException("此名称已经存在或已在工作区打开。");
        if (workspace is null && (!ConfirmDiscard(lord) || !ConfirmDiscard(castle))) return;
        if (loading || OperationWindow.IsBusy) throw new InvalidOperationException("请等待当前操作完成后再创建。");
        loading = true; blueprintWindow?.SetBusy(true);
        try
        {
            string cacheRoot = WorkspaceCacheRoot;
            var session = await Task.Run(() =>
            {
                var work = LordWorkspaceSession.Create(request.DataDirectory,request.Name,request.Behavior,request.Castle,cacheRoot:cacheRoot);
                try
                {
                    if (request.Avatar is { } image) { work.WorkingDeployment.SaveAvatar(work.Name,image,overwrite:false); work.CaptureFiles(["lord/Avatar.png"]); }
                    return work;
                }
                catch { work.Discard(); work.Dispose(); throw; }
            });
            CloseCreation(restore:false,force:true); AdoptWorkspace(session);
            Status.Text = "已创建“" + request.Name + "”的工作副本，保存作品后写入目标目录。";
        }
        finally { loading = false; blueprintWindow?.SetBusy(false); }
    }
    private bool HandleCreationKey(Key key, ModifierKeys modifiers)
    {
        if (!creationActive) return false;
        if (modifiers == ModifierKeys.Control && key == Key.W) { CloseCreation(); return true; }
        if (modifiers.HasFlag(ModifierKeys.Control) && key is Key.S or Key.N) return true;
        if (modifiers.HasFlag(ModifierKeys.Control) && key is Key.Z or Key.Y && Keyboard.FocusedElement is not System.Windows.Controls.TextBox) return true;
        return false;
    }
    private async Task CopyLibraryTemplate(GameResource resource, ProjectEditSession target)
    {
        var catalog = CurrentTemplateCatalog ?? throw new InvalidOperationException("请先连接游戏。");
        var snapshot = await catalog.ReadAsync(resource);
        if (!workbench.Sessions.Contains(target)) throw new InvalidOperationException("目标作品已关闭。");
        var source = new TemplatePreviewSession(resource,catalog);
        if (resource is OriginalCastleResource) source.Castle = snapshot; else source.Behavior = snapshot;
        CopyTemplateToProject(source,target,resource is OriginalCastleResource);
    }
}
