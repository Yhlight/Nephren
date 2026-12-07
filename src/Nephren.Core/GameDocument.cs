using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nephren.Core;

public enum DocumentSeverity { Warning, Error }

public sealed record DocumentIssue(DocumentSeverity Severity, string Path, string Message, IReadOnlyList<string>? RelatedPaths = null);

public abstract partial class GameDocument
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

    private sealed record RevisionState(string Data, string? Editor);
    private readonly List<RevisionState> history;
    private int revision;
    private string savedSource;
    private string savedContent;
    private string? savedEditor;

    protected GameDocument(string source, string? path)
    {
        Root = ParseObject(source);
        savedSource = source;
        savedContent = Root.ToJsonString(Compact);
        history = [new(savedContent, null)];
        FilePath = path;
        Title = path is null ? "未命名" : Path.GetFileNameWithoutExtension(path);
    }

    protected JsonObject Root { get; private set; }
    public string? FilePath { get; private set; }
    public string Title { get; set; }
    public bool IsReadOnly { get; private set; }
    public void MakeReadOnly() => IsReadOnly = true;
    /// <summary>An independent editable copy, including opaque blueprint companion data.</summary>
    public GameDocument CreateEditableCopy() => DetachedCopy();
    public GameDocument CreateSavedCopy() => SavedCopy();
    public bool IsDirty => history[revision].Data != savedContent || history[revision].Editor != savedEditor;
    public bool CanUndo => !IsReadOnly && revision > 0;
    public bool CanRedo => !IsReadOnly && revision + 1 < history.Count;
    public long ContentVersion { get; private set; }
    public long SaveVersion { get; private set; }
    public event EventHandler? Changed;

    public string ToJson() => history[revision].Data != savedContent ? Root.ToJsonString(Pretty) + "\n" : savedSource;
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

    protected bool Edit(Action<JsonObject> change, Action? editorChange = null)
    {
        EnsureEditable();
        var updated = (JsonObject)Root.DeepClone();
        object? context = BeginEdit(updated);
        change(updated);
        if (JsonNode.DeepEquals(updated, Root) && editorChange is null)
            return false;

        CheckJsonSize(EncodedSaveLength(updated), Title);
        ValidateEdit(updated, context);
        JsonObject previous = Root;
        string? previousEditor = CaptureEditorState();
        try
        {
            Root = updated;
            CommitEdit(context);
            editorChange?.Invoke();
        }
        catch
        {
            Root = previous;
            RestoreEditorState(previousEditor);
            throw;
        }
        var next = new RevisionState(updated.ToJsonString(Compact), CaptureEditorState());
        if (next == history[revision]) return false;
        history.RemoveRange(revision + 1, history.Count - revision - 1);
        history.Add(next);
        int characters = history.Sum(value => value.Data.Length + (value.Editor?.Length ?? 0));
        while (history.Count > HistoryLimit || (history.Count > 2 && characters > 32 * 1024 * 1024))
        {
            characters -= history[0].Data.Length + (history[0].Editor?.Length ?? 0);
            history.RemoveAt(0);
        }
        revision = history.Count - 1;
        if (!JsonNode.DeepEquals(previous, updated)) ContentVersion++;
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
        if (history[revision].Data != history[index].Data) ContentVersion++;
        revision = index;
        Root = ParseObject(history[index].Data, checkSize: false);
        RestoreEditorState(history[index].Editor);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    protected virtual object? BeginEdit(JsonObject updated) => null;
    protected virtual void ValidateEdit(JsonObject updated, object? context) { }
    protected virtual void CommitEdit(object? context) { }
    protected virtual void RestoreEditingState() { }
    protected virtual string? CaptureEditorState() => null;
    protected virtual void RestoreEditorState(string? state) => RestoreEditingState();
    protected void InitializeEditorHistory()
    {
        savedEditor = CaptureEditorState();
        history[revision] = history[revision] with { Editor = savedEditor };
    }
    internal virtual IReadOnlyDictionary<string, byte[]> StorageFiles(string path) => new Dictionary<string, byte[]> { [path] = EncodeForStorage() };
    protected virtual void CheckCompanionSave(string path) { }
    protected virtual void CompanionSaved(string path) { }
    protected virtual void CopyStorageContext(GameDocument copy) { }

    public void Save(string path, bool overwrite = true) => Save(path, overwrite, backupPath: null);

    public async Task SaveAsync(string path, bool overwrite = true)
    {
        EnsureEditable();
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
        copy.RestoreEditorState(CaptureEditorState());
        copy.InitializeEditorHistory();
        copy.savedEditor = savedEditor;
        CopyStorageContext(copy);
        return copy;
    }

    internal GameDocument SavedCopy()
    {
        GameDocument copy = this is LordDocument ? LordDocument.Parse(savedSource) : CastleDocument.Parse(savedSource);
        copy.RestoreEditorState(savedEditor);
        copy.InitializeEditorHistory();
        return copy;
    }

    internal void AdoptSavedCopy(GameDocument copy)
    {
        SaveVersion++;
        savedSource = copy.savedSource;
        savedContent = copy.savedContent;
        savedEditor = copy.savedEditor;
        FilePath = copy.FilePath;
        Title = copy.Title;
        if (FilePath is { } path) CompanionSaved(path);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    internal void AcceptSavedCopy()
    {
        SaveVersion++;
        savedSource = ToJson();
        savedContent = history[revision].Data;
        savedEditor = history[revision].Editor;
        if (FilePath is { } path) CompanionSaved(path);
    }

    internal void Save(string path, bool overwrite, string? backupPath)
    {
        EnsureEditable();
        string fullPath = Path.GetFullPath(path);
        DocumentFileTransaction.Recover(fullPath);
        if (string.Equals(fullPath, FilePath, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            if (!File.Exists(fullPath) || ReadFile(fullPath) != savedSource)
                throw new IOException("原文件已在外部更改。请另存为副本，或重新打开原文件。");
            if (!IsDirty)
                return;
        }
        string data = ToJson();
        CheckCompanionSave(fullPath);
        var payloads = StorageFiles(fullPath);
        if (payloads.Count > 1) DocumentFileTransaction.Write(payloads, fullPath, overwrite, backupPath);
        else AtomicFile.WriteSet(payloads, overwrite, fullPath, backupPath);
        SaveVersion++;
        savedSource = data;
        savedContent = history[revision].Data;
        savedEditor = history[revision].Editor;
        FilePath = fullPath;
        Title = Path.GetFileNameWithoutExtension(path);
        CompanionSaved(fullPath);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void EnsureEditable()
    {
        if (IsReadOnly) throw new InvalidDataException("原版资料为只读，请先复制到作品后编辑或保存。");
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
    // Prepare every file first; rollback the complete pair on any publication failure.
    internal static void WriteSet(IReadOnlyDictionary<string, byte[]> files, bool overwrite = true, string? primary = null, string? backup = null)
    {
        var before = new Dictionary<string, byte[]?>();
        var written = new List<string>();
        foreach (string path in files.Keys)
        {
            WorkspaceStorageService.CheckNoLinks(path);
            if (!overwrite && File.Exists(path)) throw new IOException("同名文件已存在。\n" + path);
            before[path] = File.Exists(path) ? File.ReadAllBytes(path) : null;
        }
        try
        {
            foreach (var (path, bytes) in files)
            {
                if (before[path] is { } original && original.AsSpan().SequenceEqual(bytes)) continue;
                WriteBytes(path, bytes, overwrite, path == primary ? backup : null);
                written.Add(path);
            }
        }
        catch
        {
            foreach (string path in written.AsEnumerable().Reverse())
                if (before[path] is { } bytes) WriteBytes(path, bytes, true); else File.Delete(path);
            throw;
        }
    }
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
