using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Nephren.Core;

public static class CustomLordMedia
{
    public const int MaxAssetBytes = 128 * 1024 * 1024;
    internal const int MaxTextBytes = 1024 * 1024;
    private static readonly string[] SpeechTags =
    [
        "TAUNT1", "TAUNT2", "TAUNT3", "TAUNT4", "ANGRY_SIEGE_LOST", "ANGRY_CASTLE_DAMAGED", "DEFEAT", "NERV_PRE_SIEGE",
        "NERV_WEAK", "VICTORY_GOOD", "VICTORY_HARASS", "KILL_PLAYER", "KILL_NPC", "REQUEST_GOODS", "THANK_GOODS", "DIE_ALLY",
        "CONGRATS_ON_KILL", "BOAST_OF_KILL", "ALLY_NEED_HELP", "ABOUT2SIEGE", "CANT_ATTACK", "WONT_ATTACK", "CANT_HELP", "WONT_HELP",
        "NOT_SENDING_GOODS", "SENT_GOODS", "TEAM_WINNING", "TEAM_LOSING", "WILL_SEND_TROOPS", "WILL_ATTACK_ENEMY"
    ];
    public static IReadOnlyList<string> Subtitles { get; } = SpeechTags;
    public static IReadOnlyList<string> Nicknames { get; } = Enumerable.Range(1, 8).Select(index => $"NICKNAME{index}").ToArray();
    public static IReadOnlyList<string> Audio { get; } = [.. SpeechTags.Select(tag => tag + ".wav"), "ADD_PLAYER.wav", "KICK_PLAYER.wav"];
    public static IReadOnlyList<string> Video { get; } = ["angry.webm", "happy.webm", "neutral.webm", "sad.webm"];

    public static bool IsMediaFile(string name) => Audio.Contains(name, StringComparer.OrdinalIgnoreCase) ||
        Video.Contains(name, StringComparer.OrdinalIgnoreCase) || name.Equals("text.txt", StringComparison.OrdinalIgnoreCase);

    public static string GetText(string source, string tag)
    {
        string value = "";
        foreach (string line in source.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            int separator = line.IndexOf('=');
            if (separator < 0 || !line[..separator].Trim().Equals(tag, StringComparison.OrdinalIgnoreCase))
                continue;
            string entry = line[(separator + 1)..].Replace("=", "", StringComparison.Ordinal).Trim().Trim('"');
            if (entry.Length > 0)
                value = entry;
        }
        return value;
    }

    public static string SetText(string source, string tag, string value)
    {
        bool nickname = Nicknames.Contains(tag, StringComparer.Ordinal);
        if (!nickname && !Subtitles.Contains(tag, StringComparer.Ordinal))
            throw new InvalidDataException("无法识别字幕或称号键名。");
        if (value.Contains('\n') || value.Contains('\r') || value.Contains('=') || value.StartsWith('"') || value.EndsWith('"'))
            throw new InvalidDataException("请使用单行文本，避开等号和首尾双引号。");
        if (nickname && value.Length > 20)
            throw new InvalidDataException("称号最多 20 个 UTF-16 字符。");

        string newline = source.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var entries = source.Length == 0 ? new List<string>() : source.Split(newline).ToList();
        int first = -1;
        for (int index = entries.Count - 1; index >= 0; index--)
        {
            int separator = entries[index].IndexOf('=');
            if (separator < 0 || !entries[index][..separator].Trim().Equals(tag, StringComparison.OrdinalIgnoreCase))
                continue;
            first = index;
            entries.RemoveAt(index);
        }
        if (value.Length > 0)
        {
            bool append = first == -1;
            int insertion = append ? entries.Count - (entries.Count > 0 && entries[^1].Length == 0 ? 1 : 0) : first;
            entries.Insert(insertion, $"{tag} = \"{value}\"");
            if (append && entries[^1].Length != 0)
                entries.Add("");
        }
        return string.Join(newline, entries);
    }

    internal static void ValidateAsset(string name, ReadOnlySpan<byte> bytes)
    {
        if (name.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) && !HasWaveAudio(bytes))
            throw new InvalidDataException($"{name} 缺少有效的 WAV 格式或音频数据。可用原版示例的 44.1 kHz、16 位单声道 PCM WAV 格式重新导出。");
        if (name.EndsWith(".webm", StringComparison.OrdinalIgnoreCase) && (bytes.Length < 32 ||
            !bytes[..4].SequenceEqual(new byte[] { 0x1A, 0x45, 0xDF, 0xA3 })))
            throw new InvalidDataException($"无法识别 {name} 的 WebM 文件头。");
        if (name.Equals("text.txt", StringComparison.OrdinalIgnoreCase) && bytes.Length > MaxTextBytes)
            throw new InvalidDataException("字幕和称号文件超过 1 MB。");
    }

    private static bool HasWaveAudio(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 44 || !bytes[..4].SequenceEqual("RIFF"u8) || !bytes.Slice(8, 4).SequenceEqual("WAVE"u8))
            return false;

        uint riffSize = BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]);
        if (riffSize < 36 || riffSize > bytes.Length - 8)
            return false;
        var riff = bytes[..((int)riffSize + 8)];
        bool format = false, samples = false;
        int offset = 12;
        while (offset <= riff.Length - 8)
        {
            var chunk = riff[offset..];
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]);
            if (size > chunk.Length - 8)
                return false;
            if (chunk[..4].SequenceEqual("fmt "u8))
                format = size >= 16 && BinaryPrimitives.ReadUInt16LittleEndian(chunk[10..]) > 0 &&
                    BinaryPrimitives.ReadUInt32LittleEndian(chunk[12..]) > 0;
            else if (chunk[..4].SequenceEqual("data"u8))
                samples = size > 0;
            offset += 8 + (int)size;
            if ((size & 1) != 0 && offset < riff.Length)
                offset++;
        }
        return format && samples;
    }
}

public sealed partial class LordDeployment
{
    private const int MaxBundleLength = 128 * 1024 * 1024;
    private const int MaxBundleEntries = 512;

    public string MediaDirectory(string name)
    {
        ValidateName(name);
        return Path.Combine(DataDirectory, "CustomMedia", name);
    }

    public string Clone(string source, string name)
    {
        string sourceDirectory = Destination(source, custom: true);
        string lordDirectory = Destination(name, custom: true);
        using var publicationLock = BeginPublication();
        var (lordFiles, mediaFiles) = ReadCustomLord(sourceDirectory, MediaDirectory(source));
        return InstallBundle(lordDirectory, MediaDirectory(name), lordFiles, mediaFiles);
    }

    public string CreateCustom(string name, LordDocument lord, CastleDocument castle, string? avatar = null)
    {
        string directory = Destination(name, custom: true);
        var files = NewFileMap();
        files.Add("行为配置.lordjson", Encoding.UTF8.GetBytes(lord.ToJson()));
        files.Add("城堡蓝图.aivjson", Encoding.UTF8.GetBytes(castle.ToJson()));
        if (avatar is not null)
            files.Add("Avatar.png", ReadAvatar(avatar));
        var mediaFiles = NewFileMap();
        ValidateBundle(files, mediaFiles);
        using var publicationLock = BeginPublication();
        return InstallBundle(directory, MediaDirectory(name), files, mediaFiles);
    }

    public void ExportZip(string name, string archivePath)
    {
        string lordDirectory = Destination(name, custom: true);
        var (lordFiles, mediaFiles) = ReadCustomLord(lordDirectory, MediaDirectory(name));
        using var data = new MemoryStream();
        using (var zip = new ZipArchive(data, ZipArchiveMode.Create, leaveOpen: true))
        {
            AddFiles($"CustomLords/{name}", lordFiles);
            AddFiles($"CustomMedia/{name}", mediaFiles);

            void AddFiles(string prefix, Dictionary<string, byte[]> files)
            {
                foreach (var (fileName, bytes) in files)
                    using (Stream target = zip.CreateEntry($"{prefix}/{fileName}", CompressionLevel.Optimal).Open())
                        target.Write(bytes);
            }
        }
        AtomicFile.WriteBytes(archivePath, data.GetBuffer().AsSpan(0, (int)data.Length), overwrite: true);
    }

    public string ImportZip(string archivePath)
    {
        using var source = File.OpenRead(archivePath);
        if (source.Length > MaxBundleLength + 1024 * 1024)
            throw new InvalidDataException("领主 ZIP 超出 128 MB。");
        using var zip = new ZipArchive(source, ZipArchiveMode.Read);
        if (zip.Entries.Count > MaxBundleEntries)
            throw new InvalidDataException("领主 ZIP 中的文件过多。");
        string? name = null;
        long total = 0;
        var lordFiles = NewFileMap();
        var mediaFiles = NewFileMap();
        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            if (entry.Name.Length == 0)
                continue;
            string[] parts = entry.FullName.Split('/');
            if (parts.Length != 3 || parts[0] is not ("CustomLords" or "CustomMedia"))
                throw new InvalidDataException($"无法识别压缩包中的路径 {entry.FullName}。");
            ValidateName(parts[1]);
            ValidateName(parts[2]);
            name ??= parts[1];
            if (!name.Equals(parts[1], StringComparison.Ordinal))
                throw new InvalidDataException("每个 ZIP 应包含一个自定义领主。");
            var files = parts[0] == "CustomLords" ? lordFiles : mediaFiles;
            if (!(parts[0] == "CustomLords" ? IsLordFile(parts[2]) : CustomLordMedia.IsMediaFile(parts[2])))
                continue;
            long length = entry.Length;
            if (length < 0 || length > MaxBundleLength - total)
                throw new InvalidDataException("领主 ZIP 解压后超过 128 MB。");
            total += length;
            using Stream input = entry.Open();
            byte[] bytes = ReadEntry(input, (int)length);
            if (!files.TryAdd(parts[2], bytes))
                throw new InvalidDataException($"压缩包中有重复的文件 {parts[2]}。");
        }

        if (name is null)
            throw new InvalidDataException("压缩包没有自定义领主文件。");
        ValidateBundle(lordFiles, mediaFiles);
        using var publicationLock = BeginPublication();
        return InstallBundle(Destination(name, custom: true), MediaDirectory(name), lordFiles, mediaFiles);
    }

    public string AssignMedia(string name, string slot, string file, bool overwrite = true)
    {
        if (!CustomLordMedia.IsMediaFile(slot) || slot.Equals("text.txt", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择音频或表情视频槽位。");
        if (!Path.GetExtension(slot).Equals(Path.GetExtension(file), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"请选择 {Path.GetExtension(slot)} 格式的媒体文件。");
        if (!Directory.Exists(Destination(name, custom: true)))
            throw new DirectoryNotFoundException("请先创建自定义领主，再设置媒体。");
        byte[] bytes = ReadMediaAsset(slot, file, CustomLordMedia.MaxAssetBytes);
        string directory = MediaDirectory(name);
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, slot);
        AtomicFile.WriteBytes(path, bytes, overwrite);
        return path;
    }

    public (int Added, int Existing) ImportSpeechFolder(string name, string folder)
    {
        string lord = Destination(name, custom: true);
        using var publicationLock = BeginPublication();
        if (!Directory.Exists(lord))
            throw new DirectoryNotFoundException("请先创建自定义领主，再导入语音。");
        string target = MediaDirectory(name);
        var slots = CustomLordMedia.Audio.ToDictionary(file => file, StringComparer.OrdinalIgnoreCase);
        var existing = Directory.Exists(target) ? Directory.EnumerateFileSystemEntries(target).Select(Path.GetFileName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase) : [];
        var additions = NewFileMap();
        int found = 0, remaining = MaxBundleLength;
        foreach (string source in Directory.EnumerateFiles(folder))
        {
            if (!slots.TryGetValue(Path.GetFileName(source), out string? slot))
                continue;
            found++;
            if (existing.Contains(slot))
                continue;
            byte[] bytes = ReadMediaAsset(slot, source, remaining);
            if (!additions.TryAdd(slot, bytes))
                throw new InvalidDataException($"所选目录中有多个同名语音文件 {slot}。");
            remaining -= bytes.Length;
        }
        if (found == 0)
            throw new InvalidDataException("所选目录中没有按游戏事件命名的 WAV，例如 TAUNT1.wav 或 ADD_PLAYER.wav。");
        if (additions.Count > 0)
            WritePublication([new(target, additions)]);
        return (additions.Count, found - additions.Count);
    }

    private static byte[] ReadMediaAsset(string slot, string file, int remaining)
    {
        using var source = File.OpenRead(file);
        if (source.Length > remaining)
            throw new InvalidDataException("所选媒体文件超出 128 MB。");
        byte[] bytes = ReadEntry(source, (int)source.Length);
        CustomLordMedia.ValidateAsset(slot, bytes);
        return bytes;
    }

    public string ReadMediaText(string name)
    {
        string path = Path.Combine(MediaDirectory(name), "text.txt");
        if (!File.Exists(path))
            return "";
        using var input = File.OpenRead(path);
        if (input.Length > CustomLordMedia.MaxTextBytes)
            throw new InvalidDataException("字幕和称号文件超过 1 MB。");
        using var reader = new StreamReader(input, new UTF8Encoding(false, true));
        return reader.ReadToEnd();
    }

    public void SaveMediaText(string name, string content, string? expectedContent = null)
    {
        if (Encoding.UTF8.GetByteCount(content) > CustomLordMedia.MaxTextBytes)
            throw new InvalidDataException("字幕和称号文件超过 1 MB。");
        string directory = MediaDirectory(name);
        string path = Path.Combine(directory, "text.txt");
        using var publicationLock = BeginPublication();
        if (expectedContent is not null && ReadMediaText(name) != expectedContent)
            throw new IOException("字幕和称号文件已在外部更改，请重试。\n" + path);
        string? backup = File.Exists(path) ? Path.Combine(DataDirectory, ".nephren-backups", "CustomMedia", name, "text.txt") : null;
        Directory.CreateDirectory(directory);
        AtomicFile.WriteText(path, content, overwrite: backup is not null, backupPath: backup);
    }

    private (Dictionary<string, byte[]> Lord, Dictionary<string, byte[]> Media) ReadCustomLord(string sourceDirectory, string mediaDirectory)
    {
        if (!Directory.Exists(sourceDirectory))
            throw new DirectoryNotFoundException("没有找到所选的自定义领主。");
        long total = 0;
        var lordFiles = ReadFiles(sourceDirectory, IsLordFile);
        var mediaFiles = ReadFiles(mediaDirectory, CustomLordMedia.IsMediaFile);
        if (lordFiles.Count + mediaFiles.Count > MaxBundleEntries)
            throw new InvalidDataException("领主包含的文件过多。");
        ValidateBundle(lordFiles, mediaFiles);
        return (lordFiles, mediaFiles);

        Dictionary<string, byte[]> ReadFiles(string path, Func<string, bool> filter)
        {
            var files = NewFileMap();
            if (!Directory.Exists(path))
                return files;
            foreach (string file in Directory.EnumerateFiles(path))
            {
                string name = Path.GetFileName(file);
                if (!filter(name))
                    continue;
                using var content = File.OpenRead(file);
                if (content.Length > MaxBundleLength - total)
                    throw new InvalidDataException("领主文件超出 128 MB。");
                total += content.Length;
                files.Add(name, ReadEntry(content, (int)content.Length));
            }
            return files;
        }
    }

    private string InstallBundle(string lordDirectory, string mediaDirectory, Dictionary<string, byte[]> lordFiles, Dictionary<string, byte[]> mediaFiles)
    {
        var lord = new PublicationTarget(lordDirectory, lordFiles, RequireNew: true);
        if (mediaFiles.Count == 0 && Directory.Exists(mediaDirectory))
            throw new IOException("目标领主名称已经存在。");
        WritePublication(mediaFiles.Count == 0 ? [lord] : [new(mediaDirectory, mediaFiles, RequireNew: true), lord]);
        return lordDirectory;
    }

    private static bool IsLordFile(string name) => Path.GetExtension(name).Equals(".lordjson", StringComparison.OrdinalIgnoreCase) ||
        Path.GetExtension(name).Equals(".aivjson", StringComparison.OrdinalIgnoreCase) || name.Equals("Avatar.png", StringComparison.OrdinalIgnoreCase);

    private static Dictionary<string, byte[]> NewFileMap() => new(StringComparer.OrdinalIgnoreCase);

    private static void ValidateBundle(Dictionary<string, byte[]> lordFiles, Dictionary<string, byte[]> mediaFiles)
    {
        if (lordFiles.Count + mediaFiles.Count > MaxBundleEntries ||
            lordFiles.Values.Concat(mediaFiles.Values).Sum(bytes => (long)bytes.Length) > MaxBundleLength)
            throw new InvalidDataException("领主文件超出 ZIP 分享包的容量。");
        int lordCount = 0, castleCount = 0;
        foreach (var (name, bytes) in lordFiles)
        {
            if (name.Equals("Avatar.png", StringComparison.OrdinalIgnoreCase))
            {
                ValidateAvatar(bytes);
                continue;
            }
            if (bytes.Length > 32 * 1024 * 1024)
                throw new InvalidDataException($"{name} 超过 32 MB。");
            using var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false, true));
            string text = reader.ReadToEnd();
            GameDocument doc;
            if (name.EndsWith(".lordjson", StringComparison.OrdinalIgnoreCase))
            {
                doc = LordDocument.Parse(text);
                lordCount++;
            }
            else
            {
                doc = CastleDocument.Parse(text);
                castleCount++;
            }
            doc.EnsurePublishable(name);
        }
        if (lordCount == 0 || castleCount == 0)
            throw new InvalidDataException("领主至少需要一份行为配置和一座城堡。");
        foreach (var (name, bytes) in mediaFiles)
            CustomLordMedia.ValidateAsset(name, bytes);
    }

    private static byte[] ReadEntry(Stream stream, int length)
    {
        var content = new byte[length];
        stream.ReadExactly(content);
        if (stream.ReadByte() != -1)
            throw new InvalidDataException("文件长度与目录记录不一致。");
        return content;
    }
}
