using System.Security.Cryptography;

namespace Nephren.Core;

public sealed record WorkspaceStagingIssue(Guid? FileId, string Path, string Message);

public sealed partial class LordWorkspaceSession
{
    private readonly HashSet<Guid> unstagedDocuments = [];
    private readonly Dictionary<Guid, string> attemptedWorkingHashes = [];
    private string? stagingError;
    private bool checkpointPending;
    public bool HasUnstagedChanges => unstagedDocuments.Count != 0 || checkpointPending;
    public IReadOnlyList<WorkspaceStagingIssue> StagingIssues => unstagedDocuments.Select(id =>
        new WorkspaceStagingIssue(id, Current.Files.First(file => file.Id == id).Path, stagingError ?? "修改尚未暂存。"))
        .Concat(checkpointPending ? [new WorkspaceStagingIssue(null, "workspace.json", stagingError ?? "恢复记录尚未更新。")] : []).ToArray();

    private static bool StagingFailure(Exception error) => error is IOException or UnauthorizedAccessException or InvalidDataException;

    /// <summary>Retries accepted in-memory edits, never replays the editing command.</summary>
    public void RetryStaging()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!HasUnstagedChanges) return;
        try
        {
            var files = Current.Files.ToDictionary(file => file.Id);
            // Check all pending paths before writing any of them. Only our last attempted
            // write or the last recorded version may be replaced, never an external edit.
            var payloads = unstagedDocuments.SelectMany(id => documents[id].StorageFiles(files[id].Path))
                .Select(pair => (File: files.Values.FirstOrDefault(file => file.Path.Equals(pair.Key, StringComparison.OrdinalIgnoreCase)) ??
                    new WorkspaceFile(fileIds.TryGetValue(pair.Key, out var known) ? known : Guid.NewGuid(), pair.Key, ""), Bytes: pair.Value)).ToArray();
            foreach (var (file, _) in payloads)
            {
                string path = Resolve(file.Path);
                WorkspaceStorageService.CheckNoLinks(path);
                string actual = File.Exists(path) ? WorkspaceStorageService.HashFile(path) : "";
                if (actual != file.Hash && actual != attemptedWorkingHashes.GetValueOrDefault(file.Id))
                    throw new IOException("未暂存文件已被外部修改，请保留当前编辑并核对工作副本。\n" + file.Path);
            }
            foreach (var (file, bytes) in payloads)
            {
                string hash = Convert.ToHexString(SHA256.HashData(bytes));
                string blob = System.IO.Path.Combine(BlobDirectory, hash);
                WorkspaceStorageService.CheckNoLinks(blob);
                if (File.Exists(blob))
                {
                    if (WorkspaceStorageService.HashFile(blob) != hash) throw new InvalidDataException("暂存内容块已损坏，请保留工作副本。\n" + file.Path);
                }
                else AtomicFile.WriteBytes(blob, bytes);
                files[file.Id] = file with { Hash = hash };
            }
            AtomicFile.WriteSet(payloads.ToDictionary(item => Resolve(item.File.Path), item => item.Bytes));
            foreach (var (file, bytes) in payloads)
            {
                attemptedWorkingHashes[file.Id] = files[file.Id].Hash;
                fileIds[file.Path] = file.Id;
            }
            var next = Current with { Files = files.Values.OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase).ToArray() };
            if (Equivalent(next.Files, Current.Files)) SaveCheckpoint();
            else Record(next);
            unstagedDocuments.Clear();
            attemptedWorkingHashes.Clear();
            checkpointPending = false;
            stagingError = null;
        }
        catch (Exception error) when (StagingFailure(error))
        {
            stagingError = error.Message;
            Changed?.Invoke(this, EventArgs.Empty);
            throw;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void StageDocument(Guid id)
    {
        unstagedDocuments.Add(id);
        try { RetryStaging(); }
        catch (Exception error) when (StagingFailure(error))
        {
            // The edit was accepted in memory. Complete editor notifications so raw
            // input/brush commands are not accidentally applied a second time.
        }
    }

    private void ClearStagingState()
    {
        unstagedDocuments.Clear();
        attemptedWorkingHashes.Clear();
        checkpointPending = false;
        stagingError = null;
    }
}
