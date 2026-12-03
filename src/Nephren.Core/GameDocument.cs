using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nephren.Core;

public enum DocumentSeverity { Warning, Error }

public sealed record DocumentIssue(DocumentSeverity Severity, string Path, string Message, IReadOnlyList<string>? RelatedPaths = null);

public abstract class GameDocument
{
    private const int HistoryLimit = 64;
    public const int MaxJsonBytes = 32 * 1024 * 1024;
    private static readonly JsonSerializerOptions Pretty = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    private static readonly JsonSerializerOptions Compact = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly List<string> history;
    private int revision;
    private string savedSource;
    private string savedContent;

    protected GameDocument(string source, string? path)
    {
        Root = ParseObject(source);
        savedSource = source;
        savedContent = Root.ToJsonString(Compact);
        history = [savedContent];
        FilePath = path;
        Title = path is null ? "未命名" : Path.GetFileNameWithoutExtension(path);
    }

    protected JsonObject Root { get; private set; }
    public string? FilePath { get; private set; }
    public string Title { get; set; }
    public bool IsDirty => history[revision] != savedContent;
    public bool CanUndo => revision > 0;
    public bool CanRedo => revision + 1 < history.Count;
    public event EventHandler? Changed;

    public string ToJson() => IsDirty ? Root.ToJsonString(Pretty) + "\n" : savedSource;
    protected static long EncodedSaveLength(JsonObject value) => Encoding.UTF8.GetByteCount(value.ToJsonString(Pretty)) + 1L;
    internal static void CheckJsonSize(long length, string? name = null)
    {
        if (length > MaxJsonBytes)
            throw new InvalidDataException($"{name ?? "JSON 文件"}编码后为 {length:N0} 字节，超过 32 MiB 上限（{MaxJsonBytes:N0} 字节）。请减少内容；原文件和当前输入仍保留。");
    }
    internal byte[] EncodeForStorage()
    {
        string source = ToJson();
        CheckJsonSize(Encoding.UTF8.GetByteCount(source), Title);
        return Encoding.UTF8.GetBytes(source);
    }
    public abstract IReadOnlyList<DocumentIssue> Validate();

    internal void EnsurePublishable(string? fileName = null)
    {
        if (Validate().FirstOrDefault(issue => issue.Severity == DocumentSeverity.Error) is { } issue)
            throw new InvalidDataException($"{(fileName is null ? "" : fileName + " · ")}{issue.Path} · {issue.Message}");
    }

    protected bool Edit(Action<JsonObject> change)
    {
        var updated = (JsonObject)Root.DeepClone();
        object? context = BeginEdit(updated);
        change(updated);
        if (JsonNode.DeepEquals(updated, Root))
            return false;

        CheckJsonSize(EncodedSaveLength(updated), Title);
        ValidateEdit(updated, context);
        history.RemoveRange(revision + 1, history.Count - revision - 1);
        history.Add(updated.ToJsonString(Compact));
        int characters = history.Sum(value => value.Length);
        while (history.Count > HistoryLimit || (history.Count > 2 && characters > 32 * 1024 * 1024))
        {
            characters -= history[0].Length;
            history.RemoveAt(0);
        }
        revision = history.Count - 1;
        Root = updated;
        CommitEdit(context);
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void Undo()
    {
        if (CanUndo)
            RestoreRevision(revision - 1);
    }

    public void Redo()
    {
        if (CanRedo)
            RestoreRevision(revision + 1);
    }

    private void RestoreRevision(int index)
    {
        revision = index;
        Root = ParseObject(history[index], checkSize: false);
        RestoreEditingState();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    protected virtual object? BeginEdit(JsonObject updated) => null;
    protected virtual void ValidateEdit(JsonObject updated, object? context) { }
    protected virtual void CommitEdit(object? context) { }
    protected virtual void RestoreEditingState() { }

    public void Save(string path, bool overwrite = true) => Save(path, overwrite, backupPath: null);

    public async Task SaveAsync(string path, bool overwrite = true)
    {
        var copy = DetachedCopy();
        await Task.Run(() => copy.Save(path, overwrite));
        AdoptSavedCopy(copy);
    }

    internal GameDocument DetachedCopy()
    {
        GameDocument copy = this is LordDocument ? LordDocument.Parse(ToJson()) : CastleDocument.Parse(ToJson());
        copy.savedSource = savedSource;
        copy.savedContent = savedContent;
        copy.FilePath = FilePath;
        copy.Title = Title;
        return copy;
    }

    internal void AdoptSavedCopy(GameDocument copy)
    {
        savedSource = copy.savedSource;
        savedContent = copy.savedContent;
        FilePath = copy.FilePath;
        Title = copy.Title;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    internal void AcceptSavedCopy()
    {
        savedSource = ToJson();
        savedContent = history[revision];
    }

    internal void Save(string path, bool overwrite, string? backupPath)
    {
        string fullPath = Path.GetFullPath(path);
        if (string.Equals(fullPath, FilePath, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            if (!File.Exists(fullPath) || ReadFile(fullPath) != savedSource)
                throw new IOException("原文件已在外部更改。请另存为副本，或重新打开原文件。");
            if (!IsDirty)
                return;
        }
        string data = ToJson();
        byte[] bytes = EncodeForStorage();
        AtomicFile.WriteBytes(fullPath, bytes, overwrite, backupPath);
        savedSource = data;
        savedContent = history[revision];
        FilePath = fullPath;
        Title = Path.GetFileNameWithoutExtension(path);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    protected static string ReadFile(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        CheckJsonSize(stream.Length, Path.GetFileName(path));
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    internal static int? Integer(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<int>(out int number) ? number : null;

    protected static bool? Boolean(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<bool>(out bool flag) ? flag : null;

    private static JsonObject ParseObject(string source, bool checkSize = true)
    {
        // Internal history may encode a valid original with longer escape sequences.
        // External input and every accepted edit still enforce their storage limit.
        if (checkSize) CheckJsonSize(Encoding.UTF8.GetByteCount(source));
        using var document = JsonDocument.Parse(source);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("文件根节点应为 JSON 对象。");
        CheckDuplicateKeys(document.RootElement, "$");
        return (JsonObject)JsonNode.Parse(source)!;
    }

    private static void CheckDuplicateKeys(JsonElement element, string path)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in element.EnumerateObject())
            {
                string propertyPath = $"{path}.{property.Name}";
                if (!keys.Add(property.Name))
                    throw new InvalidDataException($"{propertyPath} 出现重复键。");
                CheckDuplicateKeys(property.Value, propertyPath);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            int index = 0;
            foreach (JsonElement item in element.EnumerateArray())
                CheckDuplicateKeys(item, $"{path}[{index++}]");
        }
    }
}

internal static class AtomicFile
{
    public static void WriteText(string destination, string value, bool overwrite = false, string? backupPath = null) =>
        WriteBytes(destination, Encoding.UTF8.GetBytes(value), overwrite, backupPath);

    public static void WriteBytes(string destination, ReadOnlySpan<byte> value, bool overwrite = false, string? backupPath = null)
    {
        string directory = Path.GetDirectoryName(Path.GetFullPath(destination))!;
        string temporary = Path.Combine(directory, $".nephren-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(value);
                stream.Flush(flushToDisk: true);
            }
            if (overwrite && backupPath is not null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(backupPath)!);
                File.Replace(temporary, destination, backupPath);
            }
            else
                File.Move(temporary, destination, overwrite);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
