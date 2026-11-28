namespace Nephren.Core;

public sealed record ArchivedCustomLord(string Key, string Name, DateTime DeletedAtUtc);

public sealed partial class LordDeployment
{
    private string ArchiveRoot => Path.Combine(DataDirectory, ".nephren-trash");

    public IReadOnlyList<ArchivedCustomLord> ArchivedCustomLords()
    {
        if (!Directory.Exists(ArchiveRoot))
            return [];
        return Directory.EnumerateDirectories(ArchiveRoot)
            .Where(path => Guid.TryParseExact(Path.GetFileName(path), "N", out _))
            .SelectMany(path =>
            {
                string lords = Path.Combine(path, "CustomLords");
                return Directory.Exists(lords)
                    ? Directory.EnumerateDirectories(lords).Select(lord =>
                        new ArchivedCustomLord(Path.GetFileName(path), Path.GetFileName(lord), Directory.GetCreationTimeUtc(path)))
                    : [];
            })
            .OrderByDescending(lord => lord.DeletedAtUtc)
            .ThenBy(lord => lord.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    public void ArchiveCustomLord(string name)
    {
        string lord = Destination(name, custom: true);
        string media = MediaDirectory(name);
        using var publicationLock = BeginPublication();
        if (!Directory.Exists(lord))
            throw new DirectoryNotFoundException($"找不到“{name}”的领主目录。");
        if (File.Exists(media))
            throw new IOException($"“{name}”的媒体目录被同名文件占用。\n{media}");

        string archive = Path.Combine(ArchiveRoot, Guid.NewGuid().ToString("N"));
        string archivedLord = Path.Combine(archive, "CustomLords", name);
        string archivedMedia = Path.Combine(archive, "CustomMedia", name);
        bool hasMedia = Directory.Exists(media);
        if (hasMedia)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(archivedMedia)!);
            File.WriteAllText(Path.Combine(archive, "has-media"), "");
        }
        // Once the lord moves, a restart can find it in the recovery list.
        MoveLordDirectories((lord, archivedLord), hasMedia ? (media, archivedMedia) : null);
    }

    public string RestoreCustomLord(ArchivedCustomLord entry)
    {
        if (!Guid.TryParseExact(entry.Key, "N", out _))
            throw new InvalidDataException("领主恢复记录无效。");
        string lord = Destination(entry.Name, custom: true);
        string media = MediaDirectory(entry.Name);
        string archive = Path.Combine(ArchiveRoot, entry.Key);
        string archivedLord = Path.Combine(archive, "CustomLords", entry.Name);
        string archivedMedia = Path.Combine(archive, "CustomMedia", entry.Name);
        using var publicationLock = BeginPublication();
        if (!Directory.Exists(archivedLord))
            throw new DirectoryNotFoundException($"找不到“{entry.Name}”的恢复记录。");
        bool moveMedia = Directory.Exists(archivedMedia);
        bool hasMedia = File.Exists(Path.Combine(archive, "has-media"));
        if (File.Exists(lord) || Directory.Exists(lord) || File.Exists(media) ||
            Directory.Exists(media) && (moveMedia || !hasMedia))
            throw new IOException($"“{entry.Name}”的领主或媒体目录已存在。请先备份并移走同名目录，再恢复。");
        if (hasMedia && !moveMedia && !Directory.Exists(media))
            throw new IOException($"找不到“{entry.Name}”的媒体目录。\n{archive}");

        // Move the lord last so a restart can retry restoration after moving media.
        if (moveMedia)
            MoveLordDirectories((archivedMedia, media), (archivedLord, lord));
        else
            MoveLordDirectories((archivedLord, lord), null);
        return lord;
    }

    private static void MoveLordDirectories((string Source, string Target) first, (string Source, string Target)? next)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(first.Target)!);
        if (next is { } second)
            Directory.CreateDirectory(Path.GetDirectoryName(second.Target)!);
        Directory.Move(first.Source, first.Target);
        if (next is not { } remaining)
            return;
        try { Directory.Move(remaining.Source, remaining.Target); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            try { Directory.Move(first.Target, first.Source); }
            catch (Exception rollback) when (rollback is IOException or UnauthorizedAccessException)
            {
                throw new IOException($"操作中断。已移动的文件仍在以下目录，可在领主库尝试恢复。\n{first.Target}",
                    new AggregateException(error, rollback));
            }
            throw;
        }
    }
}
