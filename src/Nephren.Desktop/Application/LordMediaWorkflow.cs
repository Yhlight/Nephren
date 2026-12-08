using System.IO;
using Nephren.Core;

namespace Nephren.Desktop.Workspaces;

/// <summary>One work owns media commands, their busy lifetime and atomic staging. Views own dialogs and playback.</summary>
public sealed class LordMediaWorkflow(LordWorkspaceSession workspace)
{
    private int busy;
    public LordWorkspaceSession Workspace { get; } = workspace;
    public bool IsBusy => Volatile.Read(ref busy) != 0;
    private async Task<T> Execute<T>(Func<Task<T>> action)
    {
        if (Interlocked.CompareExchange(ref busy, 1, 0) != 0) throw new InvalidOperationException("请等待当前媒体操作完成。");
        try
        {
            if (!Workspace.IsCustom) throw new InvalidOperationException("请选择自定义领主作品。");
            return await action();
        }
        finally { Volatile.Write(ref busy, 0); }
    }
    private Task Execute(Func<Task> action) => Execute(async () => { await action(); return true; });
    private static string Slot(string slot)
    {
        if (!CustomLordMedia.Audio.Concat(CustomLordMedia.Video).Contains(slot, StringComparer.Ordinal)) throw new InvalidDataException("无效的领主媒体槽位。");
        return "media/" + slot;
    }
    private void CheckSnapshot(LordWorkspaceSnapshot before)
    {
        if (!ReferenceEquals(before, Workspace.Snapshot)) throw new IOException("作品在读取素材期间已更改，尚未应用，请重试。");
    }
    public Task ApplyOriginalAsync(OriginalSpeechLibrary library, OriginalLordMediaPlan plan, IProgress<WorkspaceOperationProgress>? progress = null) => Execute(() =>
    {
        var before = Workspace.Snapshot;
        return new OriginalLordMediaLibrary(library).ApplyAsync(Workspace, plan, progress, pending => { CheckSnapshot(before); return LordEditor.WithoutSubtitleDrafts(pending); });
    });
    public Task ClearSpeechAsync(IProgress<WorkspaceOperationProgress>? progress = null) => Execute(() => OriginalLordMediaLibrary.ClearSpeechAsync(Workspace, progress));
    public Task<int> ReuseOriginalAsync(OriginalSpeechLibrary library, OriginalSpeechPlan plan, string slot, IProgress<WorkspaceOperationProgress>? progress = null) =>
        Execute(() => { Slot(slot); return library.StageAsync(Workspace, plan, [slot], overwrite: true, progress); });
    public Task<(int Added, int Existing)> ImportSpeechAsync(string directory, string? converter, IProgress<WorkspaceOperationProgress>? progress = null) => Execute(async () =>
    {
        var before = Workspace.Snapshot;
        var names = CustomLordMedia.Audio.ToDictionary(file => file, StringComparer.OrdinalIgnoreCase);
        var candidates = Directory.EnumerateFiles(directory).Where(path => names.ContainsKey(Path.GetFileName(path))).ToArray();
        if (candidates.Length == 0) throw new InvalidDataException("没有找到按游戏事件命名的 WAV。");
        var replacements = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var existingSlots = before.Files.Select(file => file.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int existing = 0; long total = 0;
        foreach (string path in candidates)
        {
            string slot = names[Path.GetFileName(path)];
            if (existingSlots.Contains(Slot(slot))) { existing++; continue; }
            progress?.Report(new("读取或转换语音", replacements.Count, candidates.Length));
            byte[] bytes = await VoiceImport.ReadNormalizedAsync(path, converter);
            if ((total += bytes.Length) > CustomLordMedia.MaxAssetBytes) throw new InvalidDataException("批量语音合计超过 128 MiB，尚未修改任何槽位。");
            if (!replacements.TryAdd(Slot(slot), bytes)) throw new InvalidDataException("多个文件对应同一语音槽位：" + slot);
        }
        CheckSnapshot(before);
        if (replacements.Count > 0) await Workspace.PutFilesAsync(replacements, progress);
        return (replacements.Count, existing);
    });
    public Task AssignAsync(string slot, string source, string? converter, IProgress<WorkspaceOperationProgress>? progress = null) => Execute(async () =>
    {
        string relative = Slot(slot); var before = Workspace.Snapshot;
        byte[] bytes = CustomLordMedia.Video.Contains(slot) ? await Task.Run(() => ReadAsset(source)) : await VoiceImport.ReadNormalizedAsync(source, converter);
        CustomLordMedia.ValidateAsset(slot, bytes, requireStandardWave: true);
        CheckSnapshot(before);
        await Workspace.PutFilesAsync(new Dictionary<string, byte[]> { [relative] = bytes }, progress);
    });
    public Task NormalizeAsync(string slot, string? converter, IProgress<WorkspaceOperationProgress>? progress = null)
    {
        if (!CustomLordMedia.Audio.Contains(slot)) throw new InvalidDataException("只能规范化语音槽位。");
        return AssignAsync(slot, Workspace.Resolve(Slot(slot)), converter, progress);
    }
    public Task RemoveAsync(string slot) => Execute(() => { Workspace.RemoveFile(Workspace.Resolve(Slot(slot))); return Task.CompletedTask; });
    public Task<bool> RestoreAsync(string slot) => Execute(() =>
    {
        string relative = Slot(slot);
        var baseline = Workspace.Baseline.FirstOrDefault(file => file.Path.Equals(relative, StringComparison.OrdinalIgnoreCase));
        if (baseline is not null) Workspace.RestoreFile(baseline.Id);
        else if (WorkspaceCommitService.ArchivedFiles(Workspace.DataDirectory, Workspace.OriginalName ?? Workspace.Name)
            .FirstOrDefault(file => file.Path.Equals(relative, StringComparison.OrdinalIgnoreCase)) is { } archived)
            Workspace.PutFile(relative, WorkspaceCommitService.ReadArchivedFile(archived));
        else return Task.FromResult(false);
        return Task.FromResult(true);
    });
    internal static byte[] ReadAsset(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("素材来源不能是链接。");
        using var stream = File.OpenRead(path);
        if (stream.Length > CustomLordMedia.MaxAssetBytes) throw new InvalidDataException("领主素材超过 128 MiB。");
        byte[] bytes = new byte[checked((int)stream.Length)]; stream.ReadExactly(bytes); return bytes;
    }
}
