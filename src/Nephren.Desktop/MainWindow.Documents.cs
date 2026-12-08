using System.IO;
using System.Windows;
using Microsoft.Win32;
using Nephren.Core;
using Nephren.Desktop.Workspaces;

namespace Nephren.Desktop;

public partial class MainWindow
{
    private string DocumentCacheRoot => Path.Combine(Path.GetDirectoryName(settingsPath)!,"documents");
    private DocumentMaintenance DocumentMaintenance() => new(DocumentCacheRoot,()=>Workspaces.DocumentMaintenance.Protection(
        Path.Combine(Path.GetDirectoryName(settingsPath)!,"workbench-v1.json"),workbench.Documents.Select(document=>document.CacheDirectory).ToArray(),
        deferredResume.Where(item=>item.Cache is not null).Select(item=>item.Cache!).ToArray()));
    private void OpenNewDocument()
    {
        var blueprint=CastleDocument.New(); blueprint.Title="新蓝图";
        var session=new DocumentEditSession(blueprint,Path.Combine(DocumentCacheRoot,Guid.NewGuid().ToString("N")+".aivjson"),DocumentCacheRoot);
        session.Checkpoint(); workbench.AddDocument(session); session.Changed+=StandaloneChanged; ActivateDocument(session);
    }
    private async Task<DocumentEditSession> OpenDocumentSession(string path,bool activate=true)
    {
        if(workbench.FindDocument(path) is { } existing) { if(activate) ActivateDocument(existing); return existing; }
        var document=await Task.Run(()=>WorkbenchOpenService.Load(path));
        var session=new DocumentEditSession(document,path,DocumentCacheRoot);
        try { session.Checkpoint(); workbench.AddDocument(session); }
        catch { session.Dispose(); throw; }
        session.Changed+=StandaloneChanged; PersistWorkbench(); if(activate) ActivateDocument(session); return session;
    }
    private void StandaloneChanged(object? sender,EventArgs e) { UpdateState(); PersistWorkbench(); }
    private void CaptureActiveDocument()
    {
        if(workbench.ActiveDocument is { } document)
            try { CaptureDocumentDraft(document); }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or InvalidDataException) { DiagnosticLog.Error("文件草稿检查点",error); }
    }
    private void CaptureDocumentDraft(DocumentEditSession session)
    {
        if(bindingWorkspace) return;
        if(ReferenceEquals(workbench.ActiveDocument,session))
        {
            if(activePreview is null && !creationActive) { session.Editors.Page=CurrentPage; CaptureProjectView(); }
            string raw=session.Document is LordDocument ? LordPane.CaptureDraft() :
                FindDetachedDocumentEditor(session)?.CaptureDraft() ?? CastlePane.CaptureDraft();
            if(raw.Length==0) session.Editors.Drafts.Remove(session.DraftKey); else session.Editors.Drafts[session.DraftKey]=raw;
            session.Editors.HasPendingInput=false;
        }
        CaptureDetachedDocumentDraft(session); session.Checkpoint();
    }
    private void ActivateDocument(DocumentEditSession session)
    {
        using var timing=WorkflowTrace.Step("activate-document",session.Id);
        if(LordPane.IsMediaBusy) throw new InvalidOperationException("请等待媒体导入完成。");
        CaptureActiveDocument(); CaptureActiveProject();
        HideCreation(); ExitTemplatePreview();
        if(workspace is { } previous) { previous.Changed-=WorkspaceChanged; previous.Reloaded-=WorkspaceReloaded; }
        draftTimer?.Stop(); LordPane.StopMediaPreview(); bindingWorkspace=true;
        try
        {
            workbench.ActivateDocument(session); session.SourceChanged=session.Document.SourceChanged();
            RebindDocument(session); RestoreProjectView(); RestoreDiagnosticsView(); SelectPage(session.Editors.Page);
        }
        finally { bindingWorkspace=false; }
        RefreshLibraryView(); UpdateState(); PersistWorkbench();
        Status.Text="当前文件 · "+session.Document.Title+(session.SourceChanged ? " · 外部已更改，可另存副本" : "");
    }
    private void RebindDocument(DocumentEditSession session)
    {
        using var timing=WorkflowTrace.Step("bind-document",session.Id);
        if(!ReferenceEquals(workbench.ActiveDocument,session)) return;
        bool before=bindingWorkspace; bindingWorkspace=true;
        try
        {
            LordPane.ResetProfile();
            SetLord(session.Document as LordDocument,session.Document is LordDocument ? (LordDocument)session.Document.CreateSavedCopy() : null,activate:false);
            SetCastle(session.Document as CastleDocument,activate:false);
            if(session.Document is LordDocument) LordPane.RestoreDraft(session.Editors.Drafts.GetValueOrDefault(session.DraftKey));
            else CastlePane.RestoreDraft(session.Editors.Drafts.GetValueOrDefault(session.DraftKey));
        }
        finally { bindingWorkspace=before; }
    }
    private sealed class DocumentEditorBridge(MainWindow window,DocumentEditSession session) : IDocumentEditors
    {
        public void Capture() => window.CaptureDocumentDraft(session);
        public bool Apply()
        {
            if(session.Document is LordDocument lord)
            {
                if(ReferenceEquals(window.workbench.ActiveDocument,session)) window.LordPane.ApplyPending();
                else if(session.Editors.Drafts.TryGetValue(session.DraftKey,out var raw)) LordEditor.ApplyDraftToDocument(lord,raw);
                return true;
            }
            CastleEditor? scratch=null;
            var editor=window.FindDetachedDocumentEditor(session);
            if(editor is null && ReferenceEquals(window.workbench.ActiveDocument,session)) editor=window.CastlePane;
            if(editor is null)
            {
                if(!session.Editors.Drafts.TryGetValue(session.DraftKey,out var pending) || pending.Length==0) return true;
                scratch=editor=new CastleEditor { DraftOwner=window.DialogOwner,DraftContext=session.Document.Title };
                if(!session.Editors.CastleSessions.TryGetValue(session.Id,out var editing)) session.Editors.CastleSessions[session.Id]=editing=new();
                ((CastleDocument)session.Document).UseEditingSession(editing);
                editor.ShowDocument((CastleDocument)session.Document); editor.RestoreDraft(session.Editors.Drafts.GetValueOrDefault(session.DraftKey));
            }
            try { if(!editor.ResolveBrushDraft()) return false; editor.ApplyPending(); return true; }
            finally { scratch?.ShowDocument(null); }
        }
        public void Rebind()
        {
            if(ReferenceEquals(window.workbench.ActiveDocument,session)) { window.RebindDocument(session); window.RestoreProjectView(); }
        }
    }
    private bool SaveDocumentSession(DocumentEditSession session,bool saveAs=false)
    {
        using var timing=WorkflowTrace.Step("save-document",session.Id);
        if(!workbench.Documents.Contains(session)) throw new InvalidOperationException("文件已经关闭。");
        string? path=session.Document.FilePath;
        if(path is null || saveAs)
        {
            string extension=session.Document is LordDocument ? ".lordjson" : ".aivjson";
            var picker=new SaveFileDialog { Title="保存文件 · "+session.Document.Title,Filter="游戏文件|*"+extension,DefaultExt=extension,AddExtension=true,FileName=session.Document.Title };
            if(WorkspaceMessageBox.ShowDialog(picker,DialogOwner)!=true) return false;
            path=picker.FileName;
            if(!Path.GetExtension(path).Equals(extension,StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("文件扩展名需要是 "+extension);
        }
        workbench.CheckDocumentDestination(session,path);
        var workflow=new DocumentWorkflow(session);
        if(!workflow.Prepare(new DocumentEditorBridge(this,session))) return false;
        try
        {
            OperationWindow.Run(DialogOwner,"保存文件 · "+session.Document.Title,_=>workflow.SavePreparedAsync(path,(document,target)=>deployment.SaveDocumentAsync(document,target)));
            if(ReferenceEquals(workbench.ActiveDocument,session)) { RebindDocument(session); RestoreProjectView(); }
            Status.Text="已保存文件 · "+session.Document.Title; PersistWorkbench(); UpdateState(); return true;
        }
        catch { session.SourceChanged=session.Document.SourceChanged(); UpdateState(); throw; }
    }
    private bool CloseDocument(DocumentEditSession session,Func<string,WorkspaceLeaveChoice>? choose=null)
    {
        if(!workbenchCommands.TryLeaveDocument(session,new DocumentEditorBridge(this,session),choose ?? (name=>(WorkspaceMessageBox.Show(DialogOwner,"“"+name+"”有未保存的修改。是否保存后关闭？","关闭文件",
                MessageBoxButton.YesNoCancel,MessageBoxImage.Question,MessageBoxResult.Cancel) switch
            { MessageBoxResult.Yes=>WorkspaceLeaveChoice.Save,MessageBoxResult.No=>WorkspaceLeaveChoice.Discard,_=>WorkspaceLeaveChoice.Cancel })),()=>SaveDocumentSession(session))) return false;
        var preview=activePreview; bool creating=creationActive;
        bool active=ReferenceEquals(workbench.ActiveDocument,session);
        if(ReferenceEquals(detachedDocument,session)) blueprintWindow?.Close();
        workbench.CloseDocument(session); session.Changed-=StandaloneChanged;
        if(active)
        {
            bindingWorkspace=true;
            try { SetLord(null,null,activate:false); SetCastle(null,activate:false); }
            finally { bindingWorkspace=false; }
            if(workbench.Documents.LastOrDefault() is { } document) ActivateDocument(document);
            else if(workbench.Sessions.LastOrDefault() is { } project) ActivateProject(project);
        }
        if(preview is { Closed:false }) ActivateTemplatePreview(preview); else if(creating && creationOpen) ActivateCreation();
        UpdateState(); PersistWorkbench(); return true;
    }
}
