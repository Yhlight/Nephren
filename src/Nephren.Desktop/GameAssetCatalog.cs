using System.IO;
using System.Windows.Media.Imaging;
using Nephren.Core;

namespace Nephren.Desktop;

internal enum GameAssetKind { Image, Avatar, Voice, Music, Video, Map, Help, Text, Sprite, Texture, Sound, Package, UnityData, Other }

internal sealed record GameAssetRef(string RelativePath, string Name, long? ObjectId = null)
{
    [System.Text.Json.Serialization.JsonExtensionData]
    public Dictionary<string,System.Text.Json.JsonElement>? AdditionalData { get; init; }
}

internal sealed record GameAsset(GameAssetRef Source, GameAssetKind Kind, string? PackedType = null)
{
    public string Name => Source.Name;
    public string Location => Source.ObjectId is long id ? $"{Source.RelativePath}  #{id}" : Source.RelativePath;
    public string Type => Kind switch
    {
        GameAssetKind.Image => "普通图片", GameAssetKind.Avatar => "头像与徽章", GameAssetKind.Voice => "语音",
        GameAssetKind.Music => "音乐", GameAssetKind.Video => "视频", GameAssetKind.Map => "地图",
        GameAssetKind.Help => "帮助与说明", GameAssetKind.Text => "文本", GameAssetKind.Sprite => "Unity 精灵",
        GameAssetKind.Texture => "Unity 贴图", GameAssetKind.Sound => "Unity 音效", GameAssetKind.Package => "资源容器",
        GameAssetKind.UnityData => "Unity 其他资源",
        _ => "其他文件"
    };

    public bool HasPicture => Kind is GameAssetKind.Image or GameAssetKind.Avatar or GameAssetKind.Sprite or GameAssetKind.Texture;
    public bool HasMedia => Kind is GameAssetKind.Voice or GameAssetKind.Music or GameAssetKind.Video or GameAssetKind.Sound;
}

internal sealed record GameAssetIndex(IReadOnlyList<GameAsset> Assets, IReadOnlyList<string> UnreadableContainers);

internal sealed class GameAssetCatalog
{
    private readonly string root;
    private readonly string data;

    public GameAssetCatalog(string gameDirectory)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameDirectory));
        data = GameLibrary.GameDataDirectory(root);
    }

    public GameAssetIndex Read(CancellationToken cancellationToken)
    {
        var results = new List<GameAsset>();
        var unreadable = new List<string>();
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (string directory in new[] { Path.Combine(root, "Assets"), Path.Combine(data, "Assets"), Path.Combine(data, "StreamingAssets") })
        {
            if (!Directory.Exists(directory))
                continue;
            foreach (string path in Directory.EnumerateFiles(directory, "*", options))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string relative = Path.GetRelativePath(root, path);
                results.Add(new(new(relative, Path.GetFileName(path)), Categorize(relative)));
            }
        }

        foreach (string path in Directory.EnumerateFiles(data, "*", SearchOption.TopDirectoryOnly)
                     .Where(path => Path.GetExtension(path).ToLowerInvariant() is ".assets" or ".ress" or ".resource"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string relative = Path.GetRelativePath(root, path);
            results.Add(new(new(relative, Path.GetFileName(path)), GameAssetKind.Package));
            if (Path.GetExtension(path).Equals(".assets", StringComparison.OrdinalIgnoreCase))
            {
                try { results.AddRange(UnityGameAssets.Index(path, relative, cancellationToken)); }
                catch (Exception error) when (error is not OperationCanceledException and not OutOfMemoryException)
                {
                    unreadable.Add(Path.GetFileName(path));
                }
            }
        }
        return new(results.OrderBy(item => item.Kind).ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToArray(), unreadable);
    }

    public BitmapSource? ReadPicture(GameAssetRef source, int maxEdge = 1400)
    {
        string path = Resolve(source);
        if (source.ObjectId is long id)
            return UnityGameAssets.Picture(path, id, source.Name, maxEdge);

        using var stream = File.OpenRead(path);
        if (stream.Length > 32 * 1024 * 1024)
            throw new InvalidDataException("图片文件超过预览大小上限。");
        var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        return Resize(frame, maxEdge);
    }

    public static BitmapSource Resize(BitmapSource picture, int maxEdge)
    {
        double scale = (double)maxEdge / Math.Max(picture.PixelWidth, picture.PixelHeight);
        if (scale >= 1)
        {
            picture.Freeze();
            return picture;
        }
        var smaller = new CachedBitmap(new TransformedBitmap(picture, new System.Windows.Media.ScaleTransform(scale, scale)),
            BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        smaller.Freeze();
        return smaller;
    }

    public string Resolve(GameAssetRef source)
    {
        string path = Path.GetFullPath(Path.Combine(root, source.RelativePath));
        string relative = Path.GetRelativePath(root, path);
        if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            throw new InvalidDataException("素材位置不在游戏安装内。");
        return path;
    }

    private static GameAssetKind Categorize(string relative)
    {
        string extension = Path.GetExtension(relative).ToLowerInvariant();
        return extension switch
        {
            ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" => InDirectory(relative, "Avatars") ? GameAssetKind.Avatar : GameAssetKind.Image,
            ".wav" or ".ogg" or ".mp3" or ".flac" => InDirectory(relative, "Music") ? GameAssetKind.Music : GameAssetKind.Voice,
            ".webm" or ".mp4" or ".wmv" => GameAssetKind.Video,
            ".map" => GameAssetKind.Map,
            ".html" or ".pdf" => GameAssetKind.Help,
            ".txt" or ".json" or ".xml" or ".csv" => GameAssetKind.Text,
            _ => GameAssetKind.Other
        };
    }

    private static bool InDirectory(string path, string directory) =>
        path.Contains($"{Path.DirectorySeparatorChar}{directory}{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase);
}
