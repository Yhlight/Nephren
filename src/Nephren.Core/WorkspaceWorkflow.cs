namespace Nephren.Core;

public sealed record WorkspaceSelection(Guid? Lord, Guid? Castle);
public enum WorkspaceLeaveChoice { Save, Discard, Cancel }
public sealed record WorkspaceOutputTarget(string DataDirectory, string Name, bool ReplaceExisting = false, string? Fingerprint = null);

/// <summary>UI-specific editing only. Work ordering, saving and output rules live in WorkspaceWorkflow.</summary>
public interface IWorkspaceEditors
{
    bool IsBusy { get; }
    WorkspaceSelection Selection { get; set; }
    IReadOnlyDictionary<string, string> Drafts { get; }
    void CaptureDrafts();
    void ApplyLordDraft(WorkspaceFile file, string draft);
    bool ApplyCastleDraft(WorkspaceFile file);
    bool ApplyCurrentEdits();
    void SaveMediaText();
    void ClearDrafts();
    void Rebind();
}

/// <summary>Application commands with no dependency on WPF, dialogs or window state.</summary>
public sealed class WorkspaceWorkflow(LordWorkspaceSession session, WorkspaceCommitService? commitService = null)
{
    private readonly WorkspaceCommitService commit = commitService ?? new();
    public LordWorkspaceSession Session { get; } = session;
    public string SelectionKey => Session.DataDirectory + "|" + (Session.OriginalName ?? Session.Name);

    public WorkspaceSelection ChooseFiles(WorkspaceSelection current, IReadOnlyList<string>? remembered = null)
    {
        var files = Session.Snapshot.Files;
        Guid? Choose(Guid? selected, string extension, string? preferred)
        {
            var candidates = files.Where(file => file.Path.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                .OrderBy(file => Path.GetFileName(file.Path), StringComparer.CurrentCultureIgnoreCase).ToArray();
            return candidates.FirstOrDefault(file => file.Id == selected)?.Id
                ?? candidates.FirstOrDefault(file => file.Path == preferred)?.Id ?? candidates.FirstOrDefault()?.Id;
        }
        return new(Choose(current.Lord, ".lordjson", remembered?.ElementAtOrDefault(0)), Choose(current.Castle, ".aivjson", remembered?.ElementAtOrDefault(1)));
    }

    public string[] RememberSelection(WorkspaceSelection selection) =>
        [Session.Snapshot.Files.FirstOrDefault(file => file.Id == selection.Lord)?.Path ?? "", Session.Snapshot.Files.FirstOrDefault(file => file.Id == selection.Castle)?.Path ?? ""];

    public WorkspaceSelection SelectFile(IWorkspaceEditors editors, string path)
    {
        if (!Session.Owns(path)) throw new InvalidOperationException("请先打开文件所属的领主工作区。");
        var file = Session.Snapshot.Files.FirstOrDefault(file => file.Path.Equals(Session.RelativePath(path), StringComparison.OrdinalIgnoreCase))
            ?? throw new FileNotFoundException("工作区中没有此文件。", path);
        bool lord = file.Path.EndsWith(".lordjson", StringComparison.OrdinalIgnoreCase);
        if (!lord && !file.Path.EndsWith(".aivjson", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("请选择行为或城堡文件。");
        editors.SaveMediaText();
        Session.CaptureFiles(["media/text.txt"]);
        editors.CaptureDrafts();
        return lord ? editors.Selection with { Lord = file.Id } : editors.Selection with { Castle = file.Id };
    }

    public bool Prepare(IWorkspaceEditors editors)
    {
        if (editors.IsBusy) throw new InvalidOperationException("请等待媒体导入完成。");
        editors.CaptureDrafts();
        var selected = editors.Selection;
        foreach (var (key, draft) in editors.Drafts.ToArray())
            if (key.StartsWith("lord:", StringComparison.Ordinal) && Guid.TryParse(key[5..], out Guid id) && Session.Snapshot.Files.FirstOrDefault(file => file.Id == id) is { } file)
                editors.ApplyLordDraft(file, draft);
        foreach (var key in editors.Drafts.Keys.ToArray())
            if (key.StartsWith("castle:", StringComparison.Ordinal) && Guid.TryParse(key[7..], out Guid id) && Session.Snapshot.Files.FirstOrDefault(file => file.Id == id) is { } file && !editors.ApplyCastleDraft(file)) return false;
        if (!editors.ApplyCurrentEdits()) return false;
        Session.CaptureFiles(["media/text.txt"]);
        Session.RetryStaging();
        // Do not discard editor buffers until the clear checkpoint is durable.
        Session.SetPendingState("");
        editors.ClearDrafts();
        editors.Selection = selected;
        editors.Rebind();
        return true;
    }

    public bool TryLeave(IWorkspaceEditors editors, Func<string, WorkspaceLeaveChoice> choose, Func<bool> save)
    {
        if (editors.IsBusy) return false;
        editors.CaptureDrafts();
        if (!Session.IsDirty) return true;
        return choose(Session.Name) switch
        {
            WorkspaceLeaveChoice.Save => save(),
            WorkspaceLeaveChoice.Discard => Discard(editors),
            _ => false
        };
    }

    public bool Discard(IWorkspaceEditors editors)
    {
        Session.Discard();
        editors.ClearDrafts();
        return true;
    }

    public async Task<bool> SaveAsync(IWorkspaceEditors editors, IProgress<WorkspaceOperationProgress>? progress = null)
    {
        if (!Prepare(editors)) return false;
        await SavePreparedAsync(progress);
        return true;
    }

    public Task SavePreparedAsync(IProgress<WorkspaceOperationProgress>? progress = null)
    {
        EnsurePrepared();
        return commit.CommitAsync(Session, progress: progress);
    }

    public LordWorkspaceSnapshot CaptureOutputSnapshot()
    {
        EnsurePrepared();
        return Session.CaptureSnapshot();
    }

    public async Task SaveFileCopyAsync(string source, string destination)
    {
        var snapshot = CaptureOutputSnapshot();
        if (!Session.Owns(source)) throw new InvalidOperationException("文件不属于当前作品。");
        var file = snapshot.Files.First(file => file.Path.Equals(Session.RelativePath(source), StringComparison.OrdinalIgnoreCase));
        GameDocument copy = file.Path.EndsWith(".lordjson", StringComparison.OrdinalIgnoreCase) ? LordDocument.Parse(snapshot.ReadText(file))
            : file.Path.EndsWith(".aivjson", StringComparison.OrdinalIgnoreCase) ? CastleDocument.Parse(snapshot.ReadText(file)) : throw new InvalidDataException("请选择行为或城堡文件。");
        await new LordDeployment(Session.DataDirectory).SaveDocumentAsync(copy, destination);
    }

    public async Task ExportZipAsync(LordWorkspaceSnapshot snapshot, string path, IProgress<WorkspaceOperationProgress>? progress = null)
    {
        EnsureCurrent(snapshot);
        await Task.Run(() => Session.VerifyWorkingCopy(snapshot));
        await commit.ExportZipAsync(snapshot, path, progress);
    }

    public Task<string> DeployAsync(LordWorkspaceSnapshot snapshot, WorkspaceOutputTarget target, IProgress<WorkspaceOperationProgress>? progress = null)
    {
        EnsureCurrent(snapshot);
        return DeployVerifiedAsync();
        async Task<string> DeployVerifiedAsync()
        {
            await Task.Run(() => Session.VerifyWorkingCopy(snapshot));
            return await commit.DeployAsync(snapshot, target.DataDirectory, target.Name, target.ReplaceExisting, target.Fingerprint, progress);
        }
    }

    private void EnsurePrepared()
    {
        Session.RetryStaging();
        if (Session.PendingState.Length != 0) throw new InvalidOperationException("请先处理尚未提交的输入或绘图草稿。");
    }
    private void EnsureCurrent(LordWorkspaceSnapshot snapshot)
    {
        var current = CaptureOutputSnapshot();
        if (snapshot.Id != current.Id || snapshot.Name != current.Name || snapshot.IsCustom != current.IsCustom || snapshot.BlobDirectory != current.BlobDirectory || !snapshot.Files.SequenceEqual(current.Files))
            throw new IOException("作品在输出预览后已变化，请重新准备输出。当前修改仍保留。");
    }
}
