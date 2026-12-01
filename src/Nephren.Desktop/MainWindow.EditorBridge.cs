using Nephren.Core;

namespace Nephren.Desktop;

public partial class MainWindow
{
    private WorkspaceWorkflow? workspaceWorkflow;
    private WorkspaceWorkflow Workflow => workspaceWorkflow is { } current && ReferenceEquals(current.Session, workspace) ? current
        : workspaceWorkflow = new(workspace ?? throw new InvalidOperationException("请先打开领主工作区。"), workspaceCommit);
    private IWorkspaceEditors WorkspaceEditors => new EditorBridge(this);

    private sealed class EditorBridge(MainWindow window) : IWorkspaceEditors
    {
        public bool IsBusy => window.LordPane.IsMediaBusy;
        public WorkspaceSelection Selection
        {
            get => new(window.activeLordFile, window.activeCastleFile);
            set { window.activeLordFile = value.Lord; window.activeCastleFile = value.Castle; }
        }
        public IReadOnlyDictionary<string, string> Drafts => window.editorDrafts;
        public void CaptureDrafts() => window.StoreEditorDrafts();
        public void ApplyLordDraft(WorkspaceFile file, string draft)
        {
            string path = window.workspace!.Resolve(file.Path);
            try { LordEditor.ApplyDraftToDocument((LordDocument)window.workspace.OpenDocument(path), draft); }
            catch (FormatException) { window.OpenWorkspaceFile(path); throw; }
        }
        public bool ApplyCastleDraft(WorkspaceFile file)
        {
            if (window.activeCastleFile != file.Id) window.OpenWorkspaceFile(window.workspace!.Resolve(file.Path));
            if (!window.CastlePane.ResolveBrushDraft()) return false;
            window.CastlePane.ApplyPending();
            return true;
        }
        public bool ApplyCurrentEdits()
        {
            window.LordPane.ApplyPending();
            window.LordPane.SaveMediaText();
            if (!window.CastlePane.ResolveBrushDraft()) return false;
            window.CastlePane.ApplyPending();
            return true;
        }
        public void SaveMediaText() => window.LordPane.SaveMediaText();
        public void ClearDrafts() => window.editorDrafts.Clear();
        public void Rebind() => window.RebindWorkspace();
    }
}
