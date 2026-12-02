namespace Nephren.Core;

public sealed record UpdateInstallPlan(string InstallDirectory, string StagingDirectory, string Version,
    string InstalledManifestHash, string PreparedDirectory, string BackupDirectory, int ParentProcessId, long ParentStartUtcTicks, string SettingsPath);

public static class UpdateInstaller
{
    public static UpdateInstallPlan CreatePlan(string install, string staging, string version, int processId, long startTicks, string settingsPath)
    {
        install = Path.TrimEndingDirectorySeparator(Path.GetFullPath(install)); staging = Path.GetFullPath(staging);
        string parent = Path.GetDirectoryName(install) ?? throw new IOException("程序目录无效。");
        string name = Path.GetFileName(install), id = Guid.NewGuid().ToString("N");
        return new(install, staging, version, UpdatePackage.Hash(Path.Combine(install, "SHA256SUMS.txt")),
            Path.Combine(parent, name + ".update-" + id), Path.Combine(parent, name + ".previous-" + id), processId, startTicks, settingsPath);
    }
    public static void ValidatePlan(UpdateInstallPlan plan)
    {
        if (!Path.IsPathFullyQualified(plan.InstallDirectory) || !Path.IsPathFullyQualified(plan.StagingDirectory) || !Path.IsPathFullyQualified(plan.PreparedDirectory) ||
            !Path.IsPathFullyQualified(plan.BackupDirectory) || !Path.IsPathFullyQualified(plan.SettingsPath) || !UpdatePackage.IsHash(plan.InstalledManifestHash)) throw new InvalidDataException("更新计划无效。");
        string install = Path.TrimEndingDirectorySeparator(Path.GetFullPath(plan.InstallDirectory));
        string parent = Path.GetDirectoryName(install) ?? throw new IOException("程序目录无效。");
        foreach (string path in new[] { plan.PreparedDirectory, plan.BackupDirectory })
            if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), parent, StringComparison.OrdinalIgnoreCase) ||
                !Path.GetFileName(path).StartsWith(Path.GetFileName(install) + (path == plan.PreparedDirectory ? ".update-" : ".previous-"), StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("更新计划目录不匹配。");
        if (UpdatePackage.IsInside(install, plan.StagingDirectory) || UpdatePackage.IsInside(plan.StagingDirectory, install) || UpdatePackage.IsInside(install, plan.SettingsPath)) throw new InvalidDataException("更新暂存目录与配置必须独立于程序目录。");
        _ = ReleaseVersion.Parse(plan.Version);
    }
    public static void Apply(UpdateInstallPlan plan, Action<string>? checkpoint = null, IProgress<string>? progress = null)
    {
        ValidatePlan(plan);
        UpdatePackage.RejectLinks(plan.InstallDirectory); UpdatePackage.RejectLinks(plan.StagingDirectory);
        progress?.Report("校验当前程序与更新包…");
        if (!UpdatePackage.Hash(Path.Combine(plan.InstallDirectory, "SHA256SUMS.txt")).Equals(plan.InstalledManifestHash, StringComparison.OrdinalIgnoreCase)) throw new IOException("当前程序已变化，请重新检查更新。");
        var oldFiles = UpdatePackage.Verify(plan.InstallDirectory, requireProtocol: false, allowExtraFiles: true);
        var newFiles = UpdatePackage.Verify(plan.StagingDirectory, plan.Version);
        if (Directory.Exists(plan.PreparedDirectory) || File.Exists(plan.PreparedDirectory) || Directory.Exists(plan.BackupDirectory) || File.Exists(plan.BackupDirectory)) throw new IOException("更新目标目录已存在。");
        Directory.CreateDirectory(plan.PreparedDirectory);
        int copied = 0;
        foreach (string relative in newFiles.Keys.Append("SHA256SUMS.txt"))
        { Copy(plan.StagingDirectory, relative); if (++copied % 20 == 0) progress?.Report($"准备更新文件 {copied} / {newFiles.Count + 1}…"); }
        int extras = 0; var extraHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string source in Directory.EnumerateFiles(plan.InstallDirectory, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(plan.InstallDirectory, source).Replace('\\', '/');
            if (oldFiles.ContainsKey(relative) || relative.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase)) continue;
            if (++extras > 10000 || newFiles.ContainsKey(relative)) throw new IOException("程序目录中的额外文件与更新冲突，请使用手动更新。");
            Copy(plan.InstallDirectory, relative);
            extraHashes[relative] = UpdatePackage.Hash(UpdatePackage.FilePath(plan.PreparedDirectory, relative));
        }
        progress?.Report("核对更新文件与保留资料…");
        UpdatePackage.Verify(plan.PreparedDirectory, plan.Version, allowExtraFiles: true);
        checkpoint?.Invoke("prepared");
        UpdatePackage.Verify(plan.InstallDirectory, requireProtocol: false, allowExtraFiles: true);
        if (!UpdatePackage.Hash(Path.Combine(plan.InstallDirectory, "SHA256SUMS.txt")).Equals(plan.InstalledManifestHash, StringComparison.OrdinalIgnoreCase)) throw new IOException("当前程序已变化，请重新检查更新。");
        var currentExtras = Directory.EnumerateFiles(plan.InstallDirectory, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(plan.InstallDirectory, path).Replace('\\', '/'))
            .Where(relative => !oldFiles.ContainsKey(relative) && !relative.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (currentExtras.Length != extraHashes.Count || currentExtras.Any(relative => !extraHashes.TryGetValue(relative, out string? hash) || !UpdatePackage.Hash(UpdatePackage.FilePath(plan.InstallDirectory, relative)).Equals(hash, StringComparison.OrdinalIgnoreCase))) throw new IOException("程序目录中的额外文件已变化，请重试更新。");
        bool moved = false, installed = false;
        try
        {
            progress?.Report("替换程序并保留旧版…");
            Directory.Move(plan.InstallDirectory, plan.BackupDirectory); moved = true;
            checkpoint?.Invoke("previous-moved");
            Directory.Move(plan.PreparedDirectory, plan.InstallDirectory); installed = true;
            checkpoint?.Invoke("installed");
        }
        catch
        {
            if (installed) Directory.Move(plan.InstallDirectory, plan.PreparedDirectory);
            if (moved) Directory.Move(plan.BackupDirectory, plan.InstallDirectory);
            throw;
        }
        void Copy(string directory, string relative)
        {
            string destination = UpdatePackage.FilePath(plan.PreparedDirectory, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(UpdatePackage.FilePath(directory, relative), destination, false);
        }
    }
    public static void RollBack(UpdateInstallPlan plan)
    {
        ValidatePlan(plan); UpdatePackage.RejectLinks(plan.BackupDirectory); UpdatePackage.RejectLinks(plan.InstallDirectory);
        if (Directory.Exists(plan.PreparedDirectory)) throw new IOException("回退暂存目录已占用。");
        Directory.Move(plan.InstallDirectory, plan.PreparedDirectory);
        try { Directory.Move(plan.BackupDirectory, plan.InstallDirectory); }
        catch { Directory.Move(plan.PreparedDirectory, plan.InstallDirectory); throw; }
    }
}
