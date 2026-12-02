using System.Text;
using System.Text.Json.Nodes;

namespace Nephren.Core;

public sealed record CastleLibraryItem(Guid Id, string Name, CastleFragment Fragment);

public sealed class CastleFragmentLibrary(string directory)
{
    public const string Extension = ".nephren-fragment";
    public string DirectoryPath { get; } = Path.GetFullPath(directory);
    public IReadOnlyList<string> ReadProblems { get; private set; } = [];
    private string FilePath(Guid id) => Path.Combine(DirectoryPath, id.ToString("N") + Extension);
    public IReadOnlyList<CastleLibraryItem> List()
    {
        ReadProblems = [];
        if (!Directory.Exists(DirectoryPath)) return [];
        var items = new List<CastleLibraryItem>();
        var problems = new List<string>();
        foreach (string file in Directory.EnumerateFiles(DirectoryPath, "*" + Extension))
        {
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out var id)) continue;
            try { items.Add(Read(file) with { Id = id }); }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or ArgumentException) { problems.Add(Path.GetFileName(file) + "：" + error.Message); }
        }
        ReadProblems = problems;
        return items.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(item => item.Id).ToArray();
    }
    public CastleLibraryItem Add(string name, CastleFragment fragment)
    {
        var item = new CastleLibraryItem(Guid.NewGuid(), CleanName(name), fragment);
        Directory.CreateDirectory(DirectoryPath);
        AtomicFile.WriteBytes(FilePath(item.Id), Encode(item)); return item;
    }
    public CastleLibraryItem Rename(CastleLibraryItem item, string name)
    {
        var result = Read(FilePath(item.Id)) with { Id = item.Id, Name = CleanName(name) };
        AtomicFile.WriteBytes(FilePath(item.Id), Encode(result), overwrite: true); return result;
    }
    public void Delete(CastleLibraryItem item) => File.Delete(FilePath(item.Id));
    public CastleLibraryItem Import(string path) { var item = Read(path); return Add(item.Name, item.Fragment); }
    public void Export(CastleLibraryItem item, string path, bool overwrite = false) => AtomicFile.WriteBytes(path, Encode(item), overwrite);
    private static string CleanName(string name)
    {
        name = name.Trim();
        if (name.Length is 0 or > 80 || name.Any(char.IsControl)) throw new InvalidDataException("片段名称需要 1 到 80 个字符。");
        return name;
    }
    private static byte[] Encode(CastleLibraryItem item)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(new JsonObject { ["version"] = 1, ["name"] = CleanName(item.Name), ["fragment"] = item.Fragment.Read() }.ToJsonString());
        GameDocument.CheckJsonSize(bytes.Length, item.Name); return bytes;
    }
    private static CastleLibraryItem Read(string path)
    {
        GameDocument.CheckJsonSize(new FileInfo(path).Length, Path.GetFileName(path));
        JsonObject data;
        try { data = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? throw new InvalidDataException("蓝图片段文件无效。"); }
        catch (System.Text.Json.JsonException error) { throw new InvalidDataException("蓝图片段文件无法读取。", error); }
        if (CastleFragment.Int(data["version"]) != 1 || data["name"] is not JsonValue title || !title.TryGetValue<string>(out var name) || data["fragment"] is not JsonObject fragment)
            throw new InvalidDataException("不支持此蓝图片段格式。");
        return new(Guid.Empty, CleanName(name), CastleFragment.Parse(fragment.ToJsonString()));
    }
}
