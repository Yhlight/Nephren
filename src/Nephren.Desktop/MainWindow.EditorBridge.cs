using Nephren.Core;
using Nephren.Desktop.Workspaces;

namespace Nephren.Desktop;

public partial class MainWindow
{
    private WorkspaceWorkflow Workflow => workbench.Active?.Workflow ?? throw new InvalidOperationException("请先打开领主工作区。");
    private IWorkspaceEditors WorkspaceEditors => new EditorBridge(this, workbench.Active ?? throw new InvalidOperationException("请先打开领主工作区。"));

    private sealed class EditorBridge(MainWindow window, ProjectEditSession project) : IWorkspaceEditors
    {
        private bool Visible => ReferenceEquals(window.workbench.Active, project);
        public bool IsBusy => project.IsBusy || Visible && window.LordPane.IsMediaBusy;
        public WorkspaceSelection Selection
        {
            get => new(project.Editors.Lord, project.Editors.Castle);
            set { project.Editors.Lord = value.Lord; project.Editors.Castle = value.Castle; }
        }
        public IReadOnlyDictionary<string, string> Drafts => project.Editors.Drafts;
        public void CaptureDrafts() => window.CaptureProjectDrafts(project);
        public void ApplyLordDraft(WorkspaceFile file, string draft)
        {
            string path = project.Workspace.Resolve(file.Path);
            try { LordEditor.ApplyDraftToDocument((LordDocument)project.Workspace.OpenDocument(path), draft); }
            catch (FormatException error)
            {
                if (Visible) window.OpenWorkspaceFile(path);
                throw new FormatException(project.Workspace.Name + " / " + file.Path + "：" + error.Message, error);
            }
        }
        public bool ApplyCastleDraft(WorkspaceFile file)
        {
            CastleEditor? scratch = null;
            CastleEditor editor;
            if (window.FindDetachedEditor(project, file.Id) is { } detached) editor = detached;
            else if (Visible && project.Editors.Castle == file.Id) editor = window.CastlePane;
            else
            {
                scratch = editor = new CastleEditor { DraftOwner = window.DialogOwner, DraftContext = project.Workspace.Name + " / " + file.Path };
                var document = (CastleDocument)project.Workspace.OpenDocument(project.Workspace.Resolve(file.Path));
                if (!project.Editors.CastleSessions.TryGetValue(file.Id, out var session)) project.Editors.CastleSessions[file.Id] = session = new();
                document.UseEditingSession(session);
                editor.ShowDocument(document);
                editor.RestoreDraft(project.Editors.Drafts.GetValueOrDefault("castle:" + file.Id));
                if (project.Editors.CastleViews.TryGetValue(file.Id, out var view)) editor.RestoreView(view);
            }
            try
            {
                if (!editor.ResolveBrushDraft()) return false;
                editor.ApplyPending();
                return true;
            }
            finally { scratch?.ShowDocument(null); }
        }
        public bool ApplyCurrentEdits()
        {
            LordEditor.ApplyDraftMedia(project.Workspace, project.Editors.Drafts.Values);
            if (!Visible) return true;
            window.LordPane.ApplyPending();
            window.LordPane.SaveMediaText();
            if (!window.CastlePane.ResolveBrushDraft()) return false;
            window.CastlePane.ApplyPending();
            return true;
        }
        public void SaveMediaText()
        {
            if (Visible) window.LordPane.SaveMediaText();
            else LordEditor.ApplyDraftMedia(project.Workspace, project.Editors.Drafts.Values);
        }
        public void ClearDrafts() { project.Editors.Drafts.Clear(); project.Editors.HasPendingInput = false; }
        public void Rebind() { if (Visible) { window.RebindWorkspace(); window.RestoreProjectView(); } }
    }
}
