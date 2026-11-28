using System.IO;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using AssetsTools.NET.Texture;
using Fmod5Sharp;
using NVorbis;

namespace Nephren.Desktop;

internal static class UnityGameAssets
{
    private const int MaxWaveBytes = 48 * 1024 * 1024;
    private const int MaxTextureEdge = 8192;
    private const string TypePackage = "Nephren.Desktop.Data.unity-types.tpk";

    public static IReadOnlyDictionary<string, BitmapSource> ReadAtlasPictures(string path, string atlasName, IReadOnlySet<string> keys)
    {
        var manager = new AssetsManager();
        var pictures = new Dictionary<string, BitmapSource>(StringComparer.Ordinal);
        try
        {
            var instance = manager.LoadAssetsFile(path, false);
            var file = instance.file;
            var textureInfo = file.GetAssetsOfType(AssetClassID.Texture2D).FirstOrDefault(info => ReadName(file, info) == atlasName);
            if (textureInfo is null)
                return pictures;
            var locations = ReadAtlasLocations(file, atlasName, keys);
            if (locations.Count == 0)
                return pictures;

            PrepareClassDatabase(manager, file);
            var texture = TextureFile.ReadTextureFile(manager.GetBaseField(instance, textureInfo));
            foreach (var (key, sourceRect) in locations)
            {
                int bottom = texture.m_Height - sourceRect.Y - sourceRect.Height;
                if (bottom < 0)
                    continue;
                var crop = new Int32Rect(sourceRect.X, bottom, sourceRect.Width, sourceRect.Height);
                if (DecodeTexture(path, texture, crop, 512) is { } bitmap)
                    pictures.Add(key, bitmap);
            }
            return pictures;
        }
        finally { manager.UnloadAll(); }
    }

    public static IReadOnlyDictionary<string, BitmapSource> ReadSpritePictures(string path, IReadOnlySet<string> names)
    {
        var manager = new AssetsManager();
        var pictures = new Dictionary<string, BitmapSource>(StringComparer.Ordinal);
        try
        {
            var instance = manager.LoadAssetsFile(path, false);
            var file = instance.file;
            var textures = new Dictionary<long, TextureFile>();
            PrepareClassDatabase(manager, file);
            foreach (var info in file.GetAssetsOfType(AssetClassID.Sprite))
            {
                if (ReadName(file, info) is not { } name || !names.Contains(name) || pictures.ContainsKey(name))
                    continue;
                var field = manager.GetBaseField(instance, info);
                if (DecodeSprite(path, manager, instance, field, 512, textures) is { } image)
                    pictures.Add(name, image);
                if (pictures.Count == names.Count)
                    break;
            }
            return pictures;
        }
        finally { manager.UnloadAll(); }
    }

    private static Dictionary<string, Int32Rect> ReadAtlasLocations(AssetsFile file, string atlasName, IReadOnlySet<string> keys)
    {
        var locations = new Dictionary<string, Int32Rect>(StringComparer.Ordinal);
        byte[] assetPath = System.Text.Encoding.UTF8.GetBytes($"Assets/GUI/Sprites/{atlasName}.xaml");
        ReadOnlySpan<byte> endTag = "</ResourceDictionary>"u8;
        var reader = file.Reader;
        foreach (var entry in file.GetAssetsOfType(AssetClassID.MonoBehaviour))
        {
            long offset = entry.GetAbsoluteByteOffset(file);
            if (entry.ByteSize is < 64 or > 1024 * 1024 || offset < 0 || offset > reader.BaseStream.Length - entry.ByteSize)
                continue;
            reader.Position = offset;
            if (reader.ReadBytes((int)Math.Min(512, entry.ByteSize)).AsSpan().IndexOf(assetPath) < 0)
                continue;

            reader.Position = offset;
            byte[] data = reader.ReadBytes((int)entry.ByteSize);
            int start = data.AsSpan().IndexOf("<ResourceDictionary"u8);
            if (start < 0)
                continue;
            int end = data.AsSpan(start).IndexOf(endTag);
            if (end < 0)
                continue;

            using var stream = new MemoryStream(data, start, end + endTag.Length, writable: false);
            using var xml = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 1024 * 1024 });
            while (xml.Read())
            {
                if (xml.NodeType != XmlNodeType.Element || xml.LocalName != "CroppedBitmap")
                    continue;
                string? key = xml.GetAttribute("Key", "http://schemas.microsoft.com/winfx/2006/xaml");
                if (key is null || !keys.Contains(key) || xml.GetAttribute("Source") != $"{{StaticResource {atlasName}}}")
                    continue;
                string[]? parts = xml.GetAttribute("SourceRect")?.Split(',');
                if (parts is { Length: 4 } &&
                    int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int x) &&
                    int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int y) &&
                    int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out int width) &&
                    int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out int height) &&
                    x <= MaxTextureEdge && y <= MaxTextureEdge && width is > 0 and <= MaxTextureEdge && height is > 0 and <= MaxTextureEdge)
                    locations.TryAdd(key, new Int32Rect(x, y, width, height));
            }
            break;
        }
        return locations;
    }

    public static IReadOnlyList<GameAsset> Index(string path, string relative, CancellationToken cancellationToken)
    {
        var manager = new AssetsManager();
        try
        {
            var file = manager.LoadAssetsFile(path, false).file;
            var results = new List<GameAsset>();
            Add(AssetClassID.Sprite, GameAssetKind.Sprite);
            Add(AssetClassID.Texture2D, GameAssetKind.Texture);
            Add(AssetClassID.AudioClip, GameAssetKind.Sound);
            Add(AssetClassID.TextAsset, GameAssetKind.Text);
            Add(AssetClassID.Mesh, GameAssetKind.UnityData);
            Add(AssetClassID.Material, GameAssetKind.UnityData);
            Add(AssetClassID.Shader, GameAssetKind.UnityData);
            Add(AssetClassID.Font, GameAssetKind.UnityData);
            Add(AssetClassID.AnimationClip, GameAssetKind.UnityData);
            Add(AssetClassID.SpriteAtlas, GameAssetKind.UnityData);
            Add(AssetClassID.VideoClip, GameAssetKind.UnityData);
            return results;

            void Add(AssetClassID type, GameAssetKind kind)
            {
                foreach (var info in file.GetAssetsOfType(type))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string? name = ReadName(file, info);
                    if (!string.IsNullOrWhiteSpace(name))
                        results.Add(new(new(relative, name, info.PathId), kind, type.ToString()));
                }
            }
        }
        finally { manager.UnloadAll(); }
    }

    public static BitmapSource? Picture(string path, long id, string expectedName, int maxEdge) =>
        ReadObject(path, id, expectedName, (manager, file, info) =>
        {
            var field = manager.GetBaseField(file, info);
            if (info.GetTypeId(file.file) == (int)AssetClassID.Texture2D)
            {
                var texture = TextureFile.ReadTextureFile(field);
                return DecodeTexture(path, texture, null, maxEdge);
            }
            return info.GetTypeId(file.file) == (int)AssetClassID.Sprite ? DecodeSprite(path, manager, file, field, maxEdge) : null;
        });

    private static BitmapSource? DecodeSprite(string path, AssetsManager manager, AssetsFileInstance file,
        AssetTypeValueField field, int maxEdge, Dictionary<long, TextureFile>? textures = null)
    {
        var render = field["m_RD"];
        var pointer = render["texture"];
        long textureId = pointer["m_PathID"].AsLong;
        if (pointer["m_FileID"].AsInt != 0 || file.file.GetAssetInfo(textureId) is not { } target ||
            target.GetTypeId(file.file) != (int)AssetClassID.Texture2D)
            return null;
        var rectangle = render["textureRect"];
        int x = (int)rectangle["x"].AsFloat, y = (int)rectangle["y"].AsFloat;
        int width = (int)rectangle["width"].AsFloat, height = (int)rectangle["height"].AsFloat;
        if (x < 0 || y < 0 || width <= 0 || height <= 0)
            return null;

        var texture = textures?.GetValueOrDefault(textureId);
        if (texture is null)
        {
            texture = TextureFile.ReadTextureFile(manager.GetBaseField(file, target));
            textures?.Add(textureId, texture);
        }
        var bitmap = DecodeTexture(path, texture, new Int32Rect(x, y, width, height), maxEdge);
        uint settings = render["settingsRaw"].AsUInt;
        if (bitmap is null || (settings & 1) == 0)
            return bitmap;
        Transform? rotation = ((settings >> 2) & 15) switch
        {
            1 => new ScaleTransform(-1, 1),
            2 => new ScaleTransform(1, -1),
            3 => new RotateTransform(180),
            4 => new RotateTransform(-90),
            _ => null
        };
        if (rotation is null)
            return bitmap;
        var transformed = new TransformedBitmap(bitmap, rotation);
        transformed.Freeze();
        return transformed;
    }

    public static string? Text(string path, long id, string expectedName) => ReadObject(path, id, expectedName, (manager, file, info) =>
    {
        if (info.GetTypeId(file.file) != (int)AssetClassID.TextAsset || info.ByteSize > 8 * 1024 * 1024)
            return null;
        string text = manager.GetBaseField(file, info)["m_Script"].AsString;
        return text.Length > 16_384 ? text[..16_384] + "\n…" : text;
    });

    public static byte[]? Wave(string path, long id, string expectedName) => ReadObject(path, id, expectedName, (manager, file, info) =>
    {
        if (info.GetTypeId(file.file) != (int)AssetClassID.AudioClip)
            return null;
        var resource = manager.GetBaseField(file, info)["m_Resource"];
        ulong length = resource["m_Size"].AsULong;
        if (length is < 4 or > MaxWaveBytes)
            return null;
        using var stream = OpenPayload(path, resource["m_Source"].AsString, resource["m_Offset"].AsULong, length);
        byte[] bytes = new byte[(int)length];
        stream.ReadExactly(bytes);
        var bank = FsbLoader.LoadFsbFromByteArray(bytes);
        if (bank.Samples.FirstOrDefault() is not { } sample || !sample.RebuildAsStandardFileFormat(out var audio, out var extension))
            return null;
        return extension.TrimStart('.').ToLowerInvariant() switch
        {
            "wav" when audio.Length <= MaxWaveBytes => audio,
            "ogg" => VorbisToWave(audio),
            _ => null
        };
    });

    private static T? ReadObject<T>(string path, long id, string expectedName,
        Func<AssetsManager, AssetsFileInstance, AssetFileInfo, T?> read) where T : class
    {
        var manager = new AssetsManager();
        try
        {
            var instance = manager.LoadAssetsFile(path, false);
            var file = instance.file;
            var info = file.GetAssetInfo(id);
            if (info is null || ReadName(file, info) != expectedName)
                throw new InvalidDataException("此素材编号已变化，请重新索引游戏素材。");
            PrepareClassDatabase(manager, file);
            return read(manager, instance, info);
        }
        finally { manager.UnloadAll(); }
    }

    private static void PrepareClassDatabase(AssetsManager manager, AssetsFile file)
    {
        if (file.Metadata.TypeTreeEnabled)
            return;
        using Stream schema = typeof(UnityGameAssets).Assembly.GetManifestResourceStream(TypePackage)
            ?? throw new InvalidDataException("无法读取 Unity 类型数据库。");
        manager.LoadClassPackage(schema);
        manager.LoadClassDatabaseFromPackage(file.Metadata.UnityVersion);
    }

    private static string? ReadName(AssetsFile file, AssetFileInfo info)
    {
        if (info.ByteSize < 4)
            return null;
        long offset = info.GetAbsoluteByteOffset(file);
        var reader = file.Reader;
        if (offset < 0 || offset > reader.BaseStream.Length - info.ByteSize)
            return null;
        reader.Position = offset;
        int size = reader.ReadInt32();
        return size is > 0 and <= 4096 && size <= info.ByteSize - 4 ? reader.ReadStringLength(size) : null;
    }

    private static BitmapSource? DecodeTexture(string path, TextureFile texture, Int32Rect? crop, int maxEdge)
    {
        int width = texture.m_Width, height = texture.m_Height;
        if (width is < 1 or > MaxTextureEdge || height is < 1 or > MaxTextureEdge)
            return null;
        var rect = crop ?? new Int32Rect(0, 0, width, height);
        if (rect.X > width - rect.Width || rect.Y > height - rect.Height)
            return null;

        byte[]? raw;
        int blockSize = texture.m_TextureFormat switch { 10 => 8, 12 or 25 => 16, _ => 0 };
        byte[]? inline = texture.pictureData;
        bool streamed = texture.m_StreamData.size > 0;
        if (crop is not null && blockSize > 0 && (streamed || inline is { Length: > 0 }))
        {
            int left = rect.X / 4, bottom = rect.Y / 4;
            int columns = (rect.X + rect.Width + 3) / 4 - left, rows = (rect.Y + rect.Height + 3) / 4 - bottom;
            int pitch = (width + 3) / 4 * blockSize;
            int chunkWidth = columns * blockSize;
            byte[] blocks = new byte[chunkWidth * rows];
            using var stream = streamed ? OpenPayload(path, texture.m_StreamData.path, texture.m_StreamData.offset, texture.m_StreamData.size) : null;
            long payloadSize = streamed ? texture.m_StreamData.size : inline!.Length;
            for (int row = 0; row < rows; row++)
            {
                long offset = (bottom + row) * (long)pitch + left * blockSize;
                if (offset > payloadSize - chunkWidth)
                    return null;
                Span<byte> target = blocks.AsSpan(row * chunkWidth, chunkWidth);
                if (stream is null)
                    inline!.AsSpan((int)offset, chunkWidth).CopyTo(target);
                else
                {
                    stream.Position = (long)texture.m_StreamData.offset + offset;
                    stream.ReadExactly(target);
                }
            }
            width = columns * 4;
            height = rows * 4;
            rect = new Int32Rect(rect.X - left * 4, rect.Y - bottom * 4, rect.Width, rect.Height);
            int originalWidth = texture.m_Width, originalHeight = texture.m_Height;
            texture.m_Width = width;
            texture.m_Height = height;
            try { raw = texture.DecodeTextureRaw(blocks); }
            finally
            {
                texture.m_Width = originalWidth;
                texture.m_Height = originalHeight;
            }
        }
        else
        {
            byte[]? encoded = texture.pictureData;
            if (texture.m_StreamData.size > 0)
            {
                if (texture.m_StreamData.size > 256 * 1024 * 1024)
                    return null;
                using var stream = OpenPayload(path, texture.m_StreamData.path, texture.m_StreamData.offset, texture.m_StreamData.size);
                encoded = new byte[texture.m_StreamData.size];
                stream.ReadExactly(encoded);
            }
            raw = encoded is { Length: > 0 } ? texture.DecodeTextureRaw(encoded) : null;
        }
        if (raw is null || raw.Length < width * height * 4)
            return null;

        double scale = Math.Min(1, maxEdge / (double)Math.Max(rect.Width, rect.Height));
        int outputWidth = Math.Max(1, (int)Math.Round(rect.Width * scale));
        int outputHeight = Math.Max(1, (int)Math.Round(rect.Height * scale));
        int stride = outputWidth * 4;
        byte[] pixels = new byte[stride * outputHeight];
        for (int y = 0; y < outputHeight; y++)
        {
            int row = rect.Y + rect.Height - 1 - y * rect.Height / outputHeight;
            if (outputWidth == rect.Width)
                raw.AsSpan((row * width + rect.X) * 4, stride).CopyTo(pixels.AsSpan(y * stride));
            else
                for (int x = 0; x < outputWidth; x++)
                    raw.AsSpan((row * width + rect.X + x * rect.Width / outputWidth) * 4, 4).CopyTo(pixels.AsSpan(y * stride + x * 4));
        }
        var bitmap = BitmapSource.Create(outputWidth, outputHeight, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        bitmap.Freeze();
        return bitmap;
    }

    private static FileStream OpenPayload(string container, string source, ulong offset, ulong size)
    {
        string name = Path.GetFileName(source);
        string extension = Path.GetExtension(name).ToLowerInvariant();
        if (extension is not (".ress" or ".resource"))
            throw new InvalidDataException("资源指向了未知的旁路文件。");
        var stream = File.OpenRead(Path.Combine(Path.GetDirectoryName(container)!, name));
        if (offset > (ulong)stream.Length || size > (ulong)stream.Length - offset)
        {
            stream.Dispose();
            throw new InvalidDataException("资源读取范围超出文件。");
        }
        stream.Position = (long)offset;
        return stream;
    }

    private static byte[] VorbisToWave(byte[] ogg)
    {
        using var input = new MemoryStream(ogg);
        using var reader = new VorbisReader(input, closeOnDispose: false);
        if (reader.Channels is < 1 or > 2 || reader.SampleRate is < 8000 or > 192000)
            throw new InvalidDataException("此音效的声道数或采样率暂不支持。");
        using var output = new MemoryStream();
        using var wave = new BinaryWriter(output);
        wave.Write("RIFF"u8); wave.Write(0); wave.Write("WAVEfmt "u8); wave.Write(16); wave.Write((short)1);
        wave.Write((short)reader.Channels); wave.Write(reader.SampleRate); wave.Write(reader.SampleRate * reader.Channels * 2);
        wave.Write((short)(reader.Channels * 2)); wave.Write((short)16); wave.Write("data"u8); wave.Write(0);
        float[] samples = new float[4096];
        int count;
        while ((count = reader.ReadSamples(samples, 0, samples.Length)) > 0)
        {
            if (output.Length + count * 2 > MaxWaveBytes)
                throw new InvalidDataException("音效超出预览大小上限。");
            for (int i = 0; i < count; i++)
                wave.Write((short)Math.Clamp(Math.Round(samples[i] * 32767), short.MinValue, short.MaxValue));
        }
        int size = (int)output.Length;
        output.Position = 4;
        wave.Write(size - 8);
        output.Position = 40;
        wave.Write(size - 44);
        return output.ToArray();
    }
}
