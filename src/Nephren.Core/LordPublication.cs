using System.Security.Cryptography;
using System.Text.Json;

namespace Nephren.Core;

public sealed partial class LordDeployment
{
    internal FileStream AcquireWorkspaceLock() => BeginPublication();
    internal FileStream AcquireStorageLock()
    {
        if (!Directory.Exists(DataDirectory)) throw new DirectoryNotFoundException("数据目录尚不存在。");
        string lockPath = Path.Combine(DataDirectory, ".nephren-publish.lock");
        WorkspaceStorageService.CheckNoLinks(lockPath);
        var handle = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        if (Directory.Exists(PublicationStage) || Directory.Exists(Path.Combine(DataDirectory, ".nephren-workspace-pending")) || Directory.Exists(Path.Combine(DataDirectory, ".nephren-behavior-pending")))
        {
            handle.Dispose();
            throw new IOException("仍有写入事务需要恢复。请先重新保存作品，再整理历史。");
        }
        return handle;
    }
    private sealed record PublicationTarget(string Directory, IReadOnlyDictionary<string, byte[]> Files, bool RequireNew = false);
    private sealed record PublicationDirectory(string RelativePath, bool IsNew, Dictionary<string, string> Hashes);

    private string PublicationStage => Path.Combine(DataDirectory, ".nephren-pending");
    private string PublicationOwner => Path.Combine(PublicationStage, "nephren");
    private string PublicationManifest => Path.Combine(PublicationStage, "publication.json");

    private void WritePublication(PublicationTarget[] targets)
    {
        PublicationDirectory[] directories = targets.Select(PlanDirectory).ToArray();
        try
        {
            Directory.CreateDirectory(PublicationStage);
            using (File.Open(PublicationOwner, FileMode.CreateNew)) { }
            for (int index = 0; index < targets.Length; index++)
            {
                string staged = StagedDirectory(index);
                Directory.CreateDirectory(staged);
                foreach (var (name, contents) in targets[index].Files)
                    AtomicFile.WriteBytes(Path.Combine(staged, name), contents);
            }
            AtomicFile.WriteText(PublicationManifest, JsonSerializer.Serialize(directories));

            for (int index = 0; index < targets.Length; index++)
            {
                string target = targets[index].Directory;
                string staged = StagedDirectory(index);
                if (directories[index].IsNew)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    Directory.Move(staged, target);
                }
                else
                {
                    foreach (string name in targets[index].Files.Keys)
                        File.Move(Path.Combine(staged, name), Path.Combine(target, name));
                }
            }
            // A journal exists until all writes have committed. After this point only staging needs cleanup.
            File.Delete(PublicationManifest);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            try { RecoverPublication(); }
            catch (IOException recovery)
            {
                throw new IOException($"写入失败。{error.Message}\n{recovery.Message}", recovery);
            }
            throw;
        }

        try { ClearPublicationStage(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The next publication can retry cleanup without rolling back a successful write.
        }
    }

    private FileStream BeginPublication()
    {
        Directory.CreateDirectory(DataDirectory);
        FileStream publicationLock;
        try
        {
            publicationLock = new FileStream(Path.Combine(DataDirectory, ".nephren-publish.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException error)
        {
            throw new IOException($"无法锁定领主数据目录。请检查目录访问权限，或等待正在进行的写入后重试。\n{DataDirectory}", error);
        }
        try
        {
            RecoverPublication();
            WorkspaceCommitService.RecoverUnderLock(DataDirectory);
            LordBehaviorBatch.RecoverUnderLock(DataDirectory);
            return publicationLock;
        }
        catch
        {
            publicationLock.Dispose();
            throw;
        }
    }

    private PublicationDirectory PlanDirectory(PublicationTarget target)
    {
        bool exists = Directory.Exists(target.Directory);
        if (File.Exists(target.Directory) || target.RequireNew && exists)
            throw new IOException($"目标领主名称已经存在。\n{target.Directory}");
        foreach (string name in target.Files.Keys)
        {
            ValidateName(name);
            string path = Path.Combine(target.Directory, name);
            if (File.Exists(path) || Directory.Exists(path))
                throw new IOException($"目标已经有 {name}。请使用另一个文件名，或打开原文件后直接保存。\n{path}");
        }
        string relativePath = Path.GetRelativePath(DataDirectory, target.Directory).Replace(Path.DirectorySeparatorChar, '/');
        var hashes = target.Files.ToDictionary(file => file.Key, file => Convert.ToHexString(SHA256.HashData(file.Value)));
        return new PublicationDirectory(relativePath, !exists, hashes);
    }

    private string StagedDirectory(int index) => Path.Combine(PublicationStage, index.ToString(System.Globalization.CultureInfo.InvariantCulture));

    private void RecoverPublication()
    {
        try
        {
            if (!Directory.Exists(PublicationStage))
                return;
            if (File.GetAttributes(PublicationStage).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("暂存目录指向外部位置。");
            if (!File.Exists(PublicationOwner))
            {
                Directory.Delete(PublicationStage);
                return;
            }
            if (File.Exists(PublicationManifest))
            {
                var directories = JsonSerializer.Deserialize<PublicationDirectory[]>(File.ReadAllText(PublicationManifest));
                if (directories is null || directories.Length is < 1 or > 2)
                    throw new InvalidDataException("写入记录缺少目标目录。");
                string[] destinations = directories.Select(ValidatePublicationDirectory).ToArray();
                for (int index = directories.Length - 1; index >= 0; index--)
                    RollBackDirectory(directories[index], destinations[index], StagedDirectory(index));
                File.Delete(PublicationManifest);
            }
            ClearPublicationStage();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            throw new IOException($"无法恢复上次的领主写入。请检查目录权限或占用后重试。暂存位置\n{PublicationStage}\n{error.Message}", error);
        }
    }

    private string ValidatePublicationDirectory(PublicationDirectory? directory)
    {
        if (directory?.RelativePath is null || directory.Hashes is null)
            throw new InvalidDataException("写入记录缺少目标目录或文件。");
        string[] parts = directory.RelativePath.Split('/');
        if (parts.Length != 2 || parts[0] is not ("CustomLords" or "ExtendedLords" or "CustomMedia"))
            throw new InvalidDataException("写入记录包含无法识别的目标。");
        ValidateName(parts[1]);
        foreach (var (name, hash) in directory.Hashes)
        {
            ValidateName(name);
            if (!(parts[0] == "CustomMedia" ? CustomLordMedia.IsMediaFile(name) : IsLordFile(name)))
                throw new InvalidDataException("写入记录包含无法识别的目标文件。");
            if (hash is null || hash.Length != 64 || !hash.All(char.IsAsciiHexDigit))
                throw new InvalidDataException("写入记录包含无效的文件指纹。");
        }
        return Path.Combine(DataDirectory, parts[0], parts[1]);
    }

    private static void RollBackDirectory(PublicationDirectory directory, string target, string staged)
    {
        if (!Directory.Exists(target) || directory.IsNew && Directory.Exists(staged))
            return;
        foreach (var (name, hash) in directory.Hashes)
        {
            string committed = Path.Combine(target, name);
            if (File.Exists(Path.Combine(staged, name)) || !File.Exists(committed))
                continue;
            using var input = new FileStream(committed, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (Convert.ToHexString(SHA256.HashData(input)) == hash)
                File.Delete(committed);
        }
        if (directory.IsNew && !Directory.EnumerateFileSystemEntries(target).Any())
            Directory.Delete(target);
    }

    private void ClearPublicationStage()
    {
        foreach (string path in Directory.EnumerateDirectories(PublicationStage))
        {
            if (Path.GetFileName(path) is not ("0" or "1") || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException($"暂存目录含有无法识别的项目。\n{path}");
            foreach (string file in Directory.EnumerateFiles(path))
                File.Delete(file);
            Directory.Delete(path);
        }
        foreach (string file in Directory.EnumerateFiles(PublicationStage, ".nephren-*.tmp"))
            File.Delete(file);
        if (Directory.EnumerateFileSystemEntries(PublicationStage).Any(path => path != PublicationOwner))
            throw new IOException($"暂存目录含有无法识别的项目。\n{PublicationStage}");
        File.Delete(PublicationOwner);
        Directory.Delete(PublicationStage);
    }
}
