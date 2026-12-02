using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Nephren.Core;

public static class UpdatePackage
{
    public static bool IsHash(string value) => value.Length == 64 && value.All(char.IsAsciiHexDigit);
    public static string Hash(string path) { using var file = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(file)); }
    public static bool IsInside(string directory, string path) => Path.GetFullPath(path).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)).Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)), StringComparison.OrdinalIgnoreCase);
    public static string FilePath(string directory, string relative)
    {
        if (string.IsNullOrEmpty(relative) || relative.Contains('\\') || relative.Split('/').Any(part => part is "" or "." or ".." || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || part.EndsWith('.') || part.EndsWith(' ')) || Path.IsPathRooted(relative))
            throw new InvalidDataException("更新包路径无效。");
        foreach (string part in relative.Split('/'))
        {
            string stem = part.Split('.')[0].ToUpperInvariant();
            if (stem is "CON" or "PRN" or "AUX" or "NUL" || stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) && stem[3] is >= '1' and <= '9') throw new InvalidDataException("更新包包含设备路径。");
        }
        string path = Path.GetFullPath(Path.Combine(directory, relative));
        if (!IsInside(directory, path)) throw new InvalidDataException("更新包路径越界。");
        return path;
    }
    public static void RejectLinks(string directory)
    {
        for (var current = new DirectoryInfo(Path.GetFullPath(directory)); current is not null; current = current.Parent)
            if ((current.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("更新目录不能使用链接或重定向。");
        foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
        {
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("更新目录包含链接或重定向。");
            if (entry is DirectoryInfo child) RejectLinks(child.FullName);
        }
    }
    public static IReadOnlyDictionary<string, string> Verify(string directory, string? version = null, bool requireProtocol = true, bool allowExtraFiles = false)
    {
        RejectLinks(directory);
        string manifest = Path.Combine(directory, "SHA256SUMS.txt");
        if (new FileInfo(manifest).Length > 1024 * 1024) throw new InvalidDataException("更新文件清单过大。");
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in File.ReadLines(manifest, Encoding.UTF8))
        {
            if (line.Length < 67 || line.Substring(64, 2) != "  " || !IsHash(line[..64])) throw new InvalidDataException("更新文件清单无效。");
            string relative = line[66..]; string path = FilePath(directory, relative);
            if (relative.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase) || !files.TryAdd(relative, line[..64]) || files.Count > 3000 || !Hash(path).Equals(line[..64], StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("更新文件校验失败：" + relative);
        }
        if (!files.ContainsKey("Nephren.exe") || !files.ContainsKey("Nephren.dll") || !files.ContainsKey("Nephren.Core.dll") || !files.ContainsKey("build-info.json")) throw new InvalidDataException("更新包缺少程序文件。");
        if (!allowExtraFiles && Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Count() != files.Count + 1) throw new InvalidDataException("更新包包含清单外文件。");
        string infoPath = Path.Combine(directory, "build-info.json");
        if (new FileInfo(infoPath).Length > 256 * 1024) throw new InvalidDataException("更新包版本信息过大。");
        using var info = JsonDocument.Parse(File.ReadAllBytes(infoPath));
        var root = info.RootElement;
        if (root.GetProperty("source").GetProperty("dirty").GetBoolean() || root.GetProperty("build").GetProperty("runtimeIdentifier").GetString() != "win-x64" ||
            !root.GetProperty("build").GetProperty("selfContained").GetBoolean() || version is not null && root.GetProperty("version").GetString() != version ||
            requireProtocol && (!root.GetProperty("distribution").TryGetProperty("updateProtocol", out var protocol) || protocol.GetInt32() != 1)) throw new InvalidDataException("更新包来源或格式不匹配。");
        return files;
    }
    public static void Extract(string zip, string directory, string version)
    {
        if (Directory.Exists(directory) || File.Exists(directory)) throw new IOException("更新暂存目录已存在。");
        Directory.CreateDirectory(directory); RejectLinks(directory);
        using var archive = ZipFile.OpenRead(zip); long total = 0; var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            if (entry.FullName.EndsWith('/')) continue;
            total += entry.Length;
            if (names.Count >= 3000 || total > 512L * 1024 * 1024 || !names.Add(entry.FullName) || ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000) throw new InvalidDataException("更新压缩包无效或超出容量。");
            string path = FilePath(directory, entry.FullName); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var source = entry.Open(); using var target = new FileStream(path, FileMode.CreateNew);
            byte[] buffer = new byte[81920]; long copied = 0; int read;
            while ((read = source.Read(buffer)) > 0) { copied += read; if (copied > entry.Length) throw new InvalidDataException("更新文件超出容量。"); target.Write(buffer, 0, read); }
            if (copied != entry.Length) throw new InvalidDataException("更新文件不完整。");
        }
        Verify(directory, version);
    }
}
