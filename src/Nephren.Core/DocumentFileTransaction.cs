using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Nephren.Core;

/// <summary>Recoverable publication of a standalone document and its companion files.</summary>
internal static class DocumentFileTransaction
{
    private const string Owner = "Nephren document transaction 1";
    private sealed record Entry(string Name, string? Before, string After);
    private sealed record Journal(int Version, string Primary, bool Committed, Entry[] Files, bool Finalized = false, string Kind = Owner);
    internal static Action<int>? WriteStep { get; set; }
    private static string Token(string primary) => ".nephren-document-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFileName(primary).ToUpperInvariant())))[..20];
    private static string Pending(string primary) => Path.Combine(Path.GetDirectoryName(primary)!, Token(primary) + ".pending");
    private static FileStream Lock(string primary)
    {
        string path = Path.Combine(Path.GetDirectoryName(primary)!, Token(primary) + ".lock");
        WorkspaceStorageService.CheckNoLinks(path);
        return new(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.DeleteOnClose);
    }
    private static string? Hash(string path)
    {
        WorkspaceStorageService.CheckNoLinks(path);
        return File.Exists(path) ? WorkspaceStorageService.HashFile(path) : null;
    }
    private static string Child(string parent, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name != Path.GetFileName(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidDataException("文档事务含无效文件名，请保留事务目录。");
        string path = Path.Combine(parent, name);
        WorkspaceStorageService.CheckNoLinks(path);
        return path;
    }
    internal static void Recover(string path)
    {
        string primary = Path.GetFullPath(path);
        if (!Directory.Exists(Pending(primary))) return;
        using var lease = Lock(primary);
        RecoverLocked(primary);
    }
    internal static void Write(IReadOnlyDictionary<string, byte[]> files, string primary, bool overwrite, string? backup)
    {
        primary = Path.GetFullPath(primary);
        using var lease = Lock(primary);
        RecoverLocked(primary);
        string parent = Path.GetDirectoryName(primary)!, stage = Pending(primary);
        var payloads = files.ToArray();
        if (payloads.Length is < 2 or > 128 || payloads.Any(pair => !string.Equals(Path.GetDirectoryName(Path.GetFullPath(pair.Key)), parent, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("文档资料必须与蓝图位于同一目录。");
        var entries = payloads.Select(pair => new Entry(Path.GetFileName(pair.Key), Hash(pair.Key), Convert.ToHexString(SHA256.HashData(pair.Value)))).ToArray();
        if (!overwrite && entries.Any(entry => entry.Before is not null)) throw new IOException("同名文件已存在。");
        if (entries.All(entry => entry.Before == entry.After)) return;
        try
        {
            Directory.CreateDirectory(stage);
            AtomicFile.WriteText(Path.Combine(stage, "owner"), Owner);
            for (int index = 0; index < entries.Length; index++)
            {
                if (entries[index].Before is not null) AtomicFile.WriteBytes(Path.Combine(stage, index + ".before"), File.ReadAllBytes(Child(parent, entries[index].Name)));
                AtomicFile.WriteBytes(Path.Combine(stage, index + ".after"), payloads[index].Value);
            }
            var journal = new Journal(1, Path.GetFileName(primary), false, entries);
            WriteJournal(stage, journal);
            for (int index = 0; index < entries.Length; index++)
            {
                var entry = entries[index]; string destination = Child(parent, entry.Name);
                if (Hash(destination) != entry.Before) throw new IOException("文件在保存准备后已变化，请保留当前编辑。");
                if (entry.Before != entry.After) AtomicFile.WriteBytes(destination, payloads[index].Value, overwrite, destination == primary && entry.Before is not null ? backup : null);
                WriteStep?.Invoke(index + 1);
            }
            WriteJournal(stage, journal with { Committed = true });
            WriteStep?.Invoke(entries.Length + 1);
        }
        catch (Exception original)
        {
            try { RecoverLocked(primary); }
            catch (Exception recovery) { throw new IOException("文档保存中断，恢复资料仍保留：" + stage, new AggregateException(original, recovery)); }
            throw;
        }
        RecoverLocked(primary);
    }
    private static void WriteJournal(string stage, Journal journal) => AtomicFile.WriteText(Path.Combine(stage, "transaction.json"), JsonSerializer.Serialize(journal), overwrite: true);
    private static void RecoverLocked(string primary)
    {
        string stage = Pending(primary), parent = Path.GetDirectoryName(primary)!;
        if (!Directory.Exists(stage)) return;
        WorkspaceStorageService.CheckNoLinks(stage);
        string marker = Child(stage, "owner"), manifest = Child(stage, "transaction.json");
        bool ownedMarker = File.Exists(marker) && new FileInfo(marker).Length <= 128 && File.ReadAllText(marker) == Owner;
        if (File.Exists(manifest))
        {
            if (new FileInfo(manifest).Length > 256 * 1024) throw new InvalidDataException("文档事务记录过大。");
            var journal = JsonSerializer.Deserialize<Journal>(File.ReadAllBytes(manifest)) ?? throw new InvalidDataException("文档事务记录无效。");
            if (journal.Kind != Owner || !ownedMarker && !journal.Finalized || journal.Version != 1 || journal.Primary != Path.GetFileName(primary) || journal.Files is null || journal.Files.Length is < 2 or > 128 ||
                journal.Files.Any(entry => entry is null || !ValidHash(entry.After) || entry.Before is not null && !ValidHash(entry.Before)) ||
                journal.Files.Select(entry => entry.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != journal.Files.Length ||
                !journal.Files.Any(entry => entry.Name == journal.Primary) || journal.Files.Any(entry => !Owns(journal.Primary, entry.Name)))
                throw new InvalidDataException("文档事务版本或文件列表无效，请保留恢复资料。");
            for (int index = 0; index < journal.Files.Length; index++)
            {
                var entry = journal.Files[index]; string destination = Child(parent, entry.Name);
                if (!journal.Finalized && (Hash(Child(stage, index + ".after")) != entry.After || entry.Before is not null && Hash(Child(stage, index + ".before")) != entry.Before))
                    throw new InvalidDataException("文档恢复内容损坏，请保留事务目录。");
                string? actual = Hash(destination);
                if (journal.Finalized ? actual != (journal.Committed ? entry.After : entry.Before) : journal.Committed ? actual != entry.After : actual != entry.Before && actual != entry.After)
                    throw new IOException("文档在中断保存后已被外部更改，未自动覆盖：" + destination);
            }
            if (!journal.Committed && !journal.Finalized)
                for (int index = 0; index < journal.Files.Length; index++)
                {
                    var entry = journal.Files[index]; string destination = Child(parent, entry.Name);
                    if (Hash(destination) == entry.Before) continue;
                    if (entry.Before is null) File.Delete(destination);
                    else AtomicFile.WriteBytes(destination, File.ReadAllBytes(Child(stage, index + ".before")), overwrite: true);
                }
            if (!journal.Finalized) WriteJournal(stage, journal with { Finalized = true });
            WriteStep?.Invoke(journal.Files.Length + 2);
        }
        else if (!ownedMarker && Directory.EnumerateFileSystemEntries(stage).Any()) throw new IOException("文档事务来源不明，请保留目录：" + stage);
        // Delete only flat files owned by this transaction; unknown entries remain protected.
        var owned = Directory.EnumerateFileSystemEntries(stage).ToArray();
        foreach (string path in owned)
        {
            WorkspaceStorageService.CheckNoLinks(path);
            string name = Path.GetFileName(path);
            if (Directory.Exists(path) || name is not ("owner" or "transaction.json") &&
                !System.Text.RegularExpressions.Regex.IsMatch(name, @"^(\d+\.(before|after)|\.nephren-[0-9a-f]{32}\.tmp)$"))
                throw new IOException("文档事务包含额外资料，已保留：" + stage);
        }
        foreach (string path in owned.OrderBy(path => Path.GetFileName(path) is "transaction.json" ? 2 : Path.GetFileName(path) is "owner" ? 1 : 0))
        {
            File.Delete(path);
            if (Path.GetFileName(path) is not ("transaction.json" or "owner")) WriteStep?.Invoke(owned.Length);
        }
        Directory.Delete(stage);
    }
    private static bool ValidHash(string hash) => hash is { Length: 64 } && hash.All(char.IsAsciiHexDigit);
    private static bool Owns(string primary, string name) => name is not null && (name == primary || name == primary + CastleDocument.CompanionExtension ||
        name.StartsWith(primary + CastleDocument.CompanionExtension + ".unbound-", StringComparison.Ordinal) &&
        System.Text.RegularExpressions.Regex.IsMatch(name[(primary.Length + CastleDocument.CompanionExtension.Length)..], @"^\.unbound-[A-Fa-f0-9]{12}\.bak$"));
}
