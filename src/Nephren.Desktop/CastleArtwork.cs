using System.Globalization;
using System.Buffers.Binary;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using Nephren.Core;

namespace Nephren.Desktop;

internal sealed class CastleArtwork(string gameDirectory)
{
    public const int GroundSlot = -1;
    private sealed record BuildingImage(string File, bool IsSketch = false);

    private static readonly IReadOnlyDictionary<int, string> BuiltInIcons = new Dictionary<int, string>
    {
        [54] = "UI-Buildings F001", [95] = "UI-Buildings F003", [96] = "UI-Buildings F005", [97] = "UI-Buildings F007",
        [93] = "UI-Buildings F009", [330] = "UI-Buildings F011", [342] = "UI-Buildings F013",
        [175] = "UI-Buildings H001", [324] = "UI-Buildings H003", [160] = "UI-Buildings H005",
        [169] = "UI-Buildings H009", [166] = "UI-Buildings H007", [313] = "UI-Buildings H011a", [318] = "UI-Buildings H013",
        [122] = "UI-Buildings H021", [123] = "UI-Buildings H019", [121] = "UI-Buildings H023", [120] = "UI-Buildings H025",
        [176] = "UI-Buildings G001", [301] = "UI-Buildings G003", [177] = "UI-Buildings G005", [305] = "UI-Buildings G009",
        [307] = "UI-Buildings G011", [308] = "UI-Buildings G013", [306] = "UI-Buildings G015", [310] = "UI-Buildings G017", [311] = "UI-Buildings G019",
        [2] = "UI-Buildings M003", [3] = "UI-Buildings M005"
    };

    private static readonly IReadOnlyDictionary<int, string> MosqueIcons = new Dictionary<int, string>
    {
        [95] = "UI-Buildings F003a", [96] = "UI-Buildings F005a", [97] = "UI-Buildings F007a"
    };

    private static readonly IReadOnlyDictionary<int, string> WorldSprites = new Dictionary<int, string>
    {
        [1] = "body_siege_engineer-630",
        [98] = "killing_pits 009"
    };

    private static readonly Dictionary<int, BuildingImage> Buildings = new()
    {
        [61] = new("ST40_Keep_One.png"),
        [110] = new("ST74_Tower1.png"), [111] = new("ST74_Tower2.png"), [112] = new("ST74_Tower3.png"),
        [113] = new("ST74_Tower4.png"), [114] = new("ST74_Tower5.png"),
        [180] = new("ST28_Oil_Smelter.png"), [312] = new("st99_dog_cage.png"),
        [144] = new("ST45_Gate_Main.png"), [145] = new("ST45_Gate_Main.png"),
        [146] = new("ST45_Gate_Main.png"), [147] = new("ST45_Gate_Main.png"), [105] = new("ST49_Drawbridge.png"),
        [50] = new("ST12_Fletchers_Workshop.png"), [82] = new("ST14_Poleturners_Workshop.png"),
        [83] = new("ST13_Blacksmiths_Workshop.png"), [84] = new("ST15_Armourers_Workshop.png"), [85] = new("ST16_Tanners_Workshop.png"),
        [81] = new("ST11_Armoury.png"), [88] = new("ST24_Engineers_Guild.png"), [89] = new("ST25_Tunnellers_Guild.png"),
        [65] = new("ST35_Stables.png"), [87] = new("ST08_Barracks.png"), [86] = new("ST08_Mercenary_Post.png"),
        [79] = new("ST08_Bedouin_Stockade.png"), [52] = new("ST10_Goods_Yard.png"), [51] = new("ST03_Woodcutters_Hut.png"),
        [77] = new("ST26_Tradepost.png"), [80] = new("ST19_Granary.png"), [78] = new("ST07_Hunters_Hut.png"),
        [74] = new("ST34_Mill.png"), [75] = new("ST17_Bakers_Workshop.png"), [76] = new("ST18_Brewers_Workshop.png"), [92] = new("ST22_Inn.png"),
        [54] = new("ST02_House.png"), [95] = new("church_sketch.png", true), [96] = new("ST36_Church.png"),
        [93] = new("ST23_Healer.png"), [330] = new("ST27_well.png"), [342] = new("st70_Water_Pot.png"),
        [175] = new("ST65_Maypole.png"), [324] = new("st105_bear_cave.png"), [313] = new("statue_sketch.png", true),
        [169] = new("gardens_sketch.png", true), [166] = new("gardens_sketch.png", true), [160] = new("gardens_sketch.png", true),
        [176] = new("ST62_Gallows.png"), [301] = new("cess_pit_sketch.png", true), [177] = new("stocks_sketch.png", true),
        [305] = new("stake_sketch.png", true), [307] = new("dungeon_sketch.png", true), [308] = new("stretching_rack_sketch.png", true),
        [306] = new("gibbet_sketch.png", true), [310] = new("chopping_block_sketch.png", true), [311] = new("ducking_stool_sketch.png", true),
        [55] = new("ST04_Oxen_Base.png"), [56] = new("ST20_Quarry.png"), [90] = new("ST05_Iron_Mine.png"), [91] = new("ST06_Pitch_Digger.png"),
        [70] = new("ST30_Wheatfarm.png"), [71] = new("ST31_Hopsfarm.png"), [72] = new("ST32_Applefarm.png"), [73] = new("ST33_Cattlefarm.png"),
        [325] = new("ponds_sketch.png", true), [327] = new("ponds_sketch.png", true)
    };

    private static readonly Dictionary<int, string> Markers = new()
    {
        [2] = "chimp41_mangonel.png", [3] = "chimp61_ballista.png", [4] = "chimp40_trebuchet.png", [5] = "chimp77_Fire_Ballista.png",
        [6] = "chimp22_archer.png", [7] = "chimp23_xbowman.png", [8] = "chimp24_spearman.png", [9] = "chimp25_pikeman.png",
        [10] = "chimp26_maceman.png", [11] = "chimp27_swordsman.png", [12] = "chimp28_knight.png",
        [13] = "chimp71_Slave.png", [14] = "chimp72_Slinger.png", [15] = "chimp73_Assassin.png", [16] = "chimp70_Arabian_Bow.png",
        [17] = "chimp74_Horse_Archer.png", [18] = "chimp75_Arabian_Swordsman.png", [19] = "chimp76_Fire_Thrower.png", [20] = "brazier.png",
        [9022] = "chimp84_Camel_Lancer.png", [9023] = "chimp82_Healer.png", [9024] = "chimp79_Eunuch.png", [9025] = "chimp85_Ambusher.png",
        [9026] = "chimp78_Skirmisher.png", [9027] = "chimp83_Heavy_Camel.png", [9028] = "chimp80_Sapper.png", [9029] = "chimp81_Demolisher.png"
    };

    private readonly string helpImages = Path.Combine(GameLibrary.GameDataDirectory(gameDirectory), "StreamingAssets", "Help", "Images");
    private readonly string guiImages = Path.Combine(gameDirectory, "Assets", "GUI", "Images");
    private readonly string avatarImages = Path.Combine(gameDirectory, "Assets", "GUI", "Avatars");
    private readonly string workshopImages = Path.Combine(GameLibrary.GameDataDirectory(gameDirectory), "StreamingAssets", "WorkshopImages");
    private readonly Lazy<IReadOnlyDictionary<string, BitmapSource>> interfacePictures = new(() => LoadInterfacePictures(gameDirectory));
    private readonly Lazy<IReadOnlyDictionary<string, BitmapSource>> worldPictures = new(() => LoadWorldPictures(gameDirectory));
    private readonly Dictionary<string, BitmapSource?> cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, BitmapSource> overrides = new();

    public string GameDirectory { get; } = gameDirectory;
    public bool IsAvailable => Directory.Exists(helpImages) || Directory.Exists(guiImages);
    public BitmapSource? Ground => overrides.GetValueOrDefault(GroundSlot);

    public BitmapSource? LordPortraitBackground => interfacePictures.Value.GetValueOrDefault("Face Background Generic");

    public BitmapSource? LordPortrait(LordIdentity lord)
    {
        string face = FaceKey(lord.Id);
        string suffix = lord.Directory.ToUpperInvariant();
        return interfacePictures.Value.GetValueOrDefault(face) ?? Load(workshopImages, $"{face} Lord.png") ??
            Load(avatarImages, $"Emblem_Outline_{suffix}.png") ?? Load(avatarImages, $"UI_MASK_{suffix}.png");
    }

    public static BitmapSource? CustomLordPortrait(LocalLord lord) => ReadPicture(Path.Combine(lord.Directory, "Avatar.png"));

    private static string FaceKey(int id) => "Face " + id.ToString("00", CultureInfo.InvariantCulture);

    private static IReadOnlyDictionary<string, BitmapSource> LoadInterfacePictures(string gameDirectory)
    {
        string container = Path.Combine(GameLibrary.GameDataDirectory(gameDirectory), "globalgamemanagers.assets");
        var names = GameLibrary.Lords.Select(lord => FaceKey(lord.Id)).Append("Face Background Generic")
            .Concat(BuiltInIcons.Values).Concat(MosqueIcons.Values).ToHashSet(StringComparer.Ordinal);
        try { return UnityGameAssets.ReadAtlasPictures(container, "UI-MasterAtlas", names); }
        catch (Exception error) when (error is not OutOfMemoryException) { return new Dictionary<string, BitmapSource>(); }
    }

    private static IReadOnlyDictionary<string, BitmapSource> LoadWorldPictures(string gameDirectory)
    {
        string container = Path.Combine(GameLibrary.GameDataDirectory(gameDirectory), "resources.assets");
        var names = WorldSprites.Values.ToHashSet(StringComparer.Ordinal);
        try { return UnityGameAssets.ReadSpritePictures(container, names); }
        catch (Exception error) when (error is not OutOfMemoryException) { return new Dictionary<string, BitmapSource>(); }
    }

    public void SetOverride(int id, BitmapSource? image)
    {
        if (image is null)
            overrides.Remove(id);
        else
            overrides[id] = image;
    }

    public BitmapSource? Get(CastleToolKind kind, int id, bool mosques = false)
    {
        int slot = ArtworkSlot(id);
        if (overrides.TryGetValue(slot, out var picture))
            return picture;
        if (mosques && MosqueIcons.TryGetValue(slot, out string? mosque) && interfacePictures.Value.GetValueOrDefault(mosque) is { } mosqueIcon)
            return mosqueIcon;
        if (BuiltInIcons.TryGetValue(slot, out string? icon) && interfacePictures.Value.GetValueOrDefault(icon) is { } buildingIcon)
            return buildingIcon;
        if (WorldSprites.TryGetValue(slot, out string? sprite))
            return worldPictures.Value.GetValueOrDefault(sprite);
        if (kind == CastleToolKind.Building && Buildings.TryGetValue(id, out var building))
            return Load(building.IsSketch ? guiImages : helpImages, building.File);
        if (kind == CastleToolKind.Marker && Markers.TryGetValue(id, out string? marker))
            return Load(helpImages, marker);
        return null;
    }

    private static int ArtworkSlot(int id) => id switch { >= 181 and <= 186 => 36, >= 106 and <= 109 => 106, _ => id };

    private BitmapSource? Load(string directory, string file)
    {
        string path = Path.Combine(directory, file);
        if (cache.TryGetValue(path, out var cached))
            return cached;
        return cache[path] = ReadPicture(path);
    }

    private static BitmapSource? ReadPicture(string path)
    {
        try
        {
            using var input = File.OpenRead(path);
            if (input.Length is >= 24 and <= 4 * 1024 * 1024)
            {
                Span<byte> header = stackalloc byte[24];
                input.ReadExactly(header);
                int width = BinaryPrimitives.ReadInt32BigEndian(header[16..20]);
                int height = BinaryPrimitives.ReadInt32BigEndian(header[20..24]);
                if (BinaryPrimitives.ReadUInt64BigEndian(header) == 0x89504e470d0a1a0aUL && header[12..16].SequenceEqual("IHDR"u8) &&
                    width is >= 1 and <= 1024 && height is >= 1 and <= 1024)
                {
                    input.Position = 0;
                    var frame = new PngBitmapDecoder(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
                    frame.Freeze();
                    return frame;
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or
            FormatException or NotSupportedException or InvalidOperationException)
        {
            // A missing or unreadable illustration falls back to the blueprint symbol.
        }
        return null;
    }
}

