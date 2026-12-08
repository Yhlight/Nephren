using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nephren.Core;

public sealed record ConfigurationState(string Path,string SourcePath,string? Fingerprint,string? SourceFingerprint,
    JsonObject? Values,JsonObject? Envelope,int Version,string Writer,bool CanWrite,bool Future,string Message);
public sealed record ConfigurationBackup(string Path,DateTime UpdatedUtc,int Version,string Writer,string Fingerprint,bool CanRestore,string Message);

/// <summary>Versioned settings with immutable raw backups and optimistic write protection.</summary>
public sealed class ConfigurationStore
{
    public const int FormatVersion = 1;
    public const int MaxBytes = 4*1024*1024;
    public static string WriterVersion => typeof(ConfigurationStore).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
    public string Path { get; }
    public string? LegacyPath { get; }
    public string BackupDirectory => Path+".backups";
    private readonly Action<JsonObject>? validate;
    private readonly bool keepBackups;
    private sealed class FutureFormatException(string message):IOException(message);
    private static bool ReadError(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException;

    public ConfigurationStore(string path,string? legacyPath = null,Action<JsonObject>? validate = null) : this(path,legacyPath,validate,true) { }
    public ConfigurationStore(string path,string? legacyPath,Action<JsonObject>? validate,bool keepBackups)
    {
        Path=System.IO.Path.GetFullPath(path);
        LegacyPath=legacyPath is null ? null : System.IO.Path.GetFullPath(legacyPath);
        if(string.Equals(Path,LegacyPath,StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("新旧配置需要不同位置。");
        this.validate=validate;
        this.keepBackups=keepBackups;
    }
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static byte[] Read(string path)
    {
        WorkspaceStorageService.CheckNoLinks(path);
        using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(input.Length > MaxBytes) throw new InvalidDataException("配置超过 4 MiB，请保留原文件并手动核对。");
        byte[] bytes=new byte[input.Length]; input.ReadExactly(bytes);
        return bytes;
    }
    private static string? Fingerprint(string path)
    {
        WorkspaceStorageService.CheckNoLinks(path);
        return File.Exists(path) ? Hash(Read(path)) : Directory.Exists(path) ? throw new IOException("配置位置被目录占用。") : "";
    }
    private static JsonObject ParseObject(byte[] bytes)
    {
        ReadOnlyMemory<byte> content=bytes;
        if(bytes.AsSpan().StartsWith(new byte[]{0xEF,0xBB,0xBF})) content=content[3..];
        using var parsed=JsonDocument.Parse(content,new JsonDocumentOptions { MaxDepth=48 });
        void Unique(JsonElement element)
        {
            if(element.ValueKind == JsonValueKind.Object)
            {
                var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach(var property in element.EnumerateObject())
                { if(!names.Add(property.Name)) throw new InvalidDataException("配置包含重复字段，已保护原文件。"); Unique(property.Value); }
            }
            else if(element.ValueKind == JsonValueKind.Array) foreach(var item in element.EnumerateArray()) Unique(item);
        }
        Unique(parsed.RootElement);
        return JsonNode.Parse(parsed.RootElement.GetRawText()) as JsonObject ?? throw new InvalidDataException("配置根节点必须是对象。");
    }
    private (JsonObject Values,JsonObject? Envelope,int Version,string Writer) Parse(byte[] bytes)
    {
        var document=ParseObject(bytes);
        if(!document.ContainsKey("Kind") && !document.ContainsKey("Version"))
        { validate?.Invoke(document); return (document,null,0,"旧版（未记录版本）"); }
        if(document["Kind"] is not JsonValue kind || !kind.TryGetValue<string>(out string? type) || type != "NephrenConfiguration" ||
            document["Version"] is not JsonValue number || !number.TryGetValue<int>(out int version)) throw new InvalidDataException("配置类型或版本无效。");
        if(version > FormatVersion) throw new FutureFormatException($"配置格式 {version} 需要较新程序。原文件已保护，当前不保存配置。");
        if(document["MinimumReaderVersion"] is { } minimum)
        {
            if(minimum is not JsonValue minimumValue || !minimumValue.TryGetValue<int>(out int reader) || reader < 1) throw new InvalidDataException("配置最低读取版本无效。");
            if(reader > FormatVersion) throw new FutureFormatException("配置声明需要较新读取器，原文件已保护。");
        }
        if(version != FormatVersion || document["Values"] is not JsonObject values || document["Writer"] is not JsonValue writer || !writer.TryGetValue<string>(out string? author))
            throw new InvalidDataException("配置清单不完整。");
        validate?.Invoke(values);
        return (values,document,version,author ?? "未知");
    }
    public ConfigurationState Load()
    {
        string source=Path;
        string? current=null, fingerprint=null;
        try
        {
            current=Fingerprint(Path);
            if(current == "" && LegacyPath is not null && File.Exists(LegacyPath)) source=LegacyPath;
            if(current == "" && source == Path) return new(Path,Path,"","",new(),null,FormatVersion,WriterVersion,true,false,"首次使用；保存后创建版本化配置。");
            byte[] bytes=Read(source); fingerprint=Hash(bytes);
            var parsed=Parse(bytes);
            return new(Path,source,current,fingerprint,parsed.Values,parsed.Envelope,parsed.Version,parsed.Writer,true,false,
                source != Path ? "已读取旧配置；首次保存会复制迁移，原 settings.json 保留。" : parsed.Version == 0 ? "旧配置待迁移；写入前保留原始备份。" : "配置已读取。");
        }
        catch(Exception error) when(ReadError(error))
        {
            return new(Path,source,current,fingerprint,null,null,0,"未知",false,error is FutureFormatException,
                "配置已保护："+error.Message+" 可在配置备份与恢复中核对；当前临时使用默认配置。");
        }
    }
    private void ValidateState(ConfigurationState state)
    {
        if(!string.Equals(state.Path,Path,StringComparison.OrdinalIgnoreCase) || state.Fingerprint is null) throw new IOException("当前配置无法安全核对，请保留原文件并重新检查。");
        if(Fingerprint(Path) != state.Fingerprint) throw new IOException("配置已由其他窗口或程序修改，请重新检查。原文件保持不变。");
        if(state.SourcePath != Path && (state.SourceFingerprint is null || Fingerprint(state.SourcePath) != state.SourceFingerprint))
            throw new IOException("迁移来源已变化，请重新检查旧配置。");
    }
    private FileStream Acquire()
    {
        WorkspaceStorageService.CheckNoLinks(Path);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        WorkspaceStorageService.CheckNoLinks(Path+".lock");
        return new(Path+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
    }
    private void Preserve(byte[] bytes)
    {
        WorkspaceStorageService.CheckNoLinks(BackupDirectory);
        Directory.CreateDirectory(BackupDirectory);
        string output=WorkspaceStorageService.Child(BackupDirectory,Hash(bytes)+".json");
        if(File.Exists(output))
        { if(!Read(output).SequenceEqual(bytes)) throw new IOException("配置备份已损坏；为保护原配置，停止写入。"); }
        else AtomicFile.WriteBytes(output,bytes);
    }
    private void PreserveSources(ConfigurationState state)
    {
        if(state.Fingerprint != "") Preserve(Read(Path));
        if(state.SourcePath != Path) Preserve(Read(state.SourcePath));
    }
    private static byte[] Serialize(JsonObject values,JsonObject? envelope = null)
    {
        var document=envelope?.DeepClone().AsObject() ?? new JsonObject();
        document["Kind"]="NephrenConfiguration"; document["Version"]=FormatVersion; document["MinimumReaderVersion"]=FormatVersion; document["Writer"]=WriterVersion; document["Values"]=values.DeepClone();
        byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(document,new JsonSerializerOptions { WriteIndented=true });
        if(bytes.Length > MaxBytes) throw new InvalidDataException("配置超过 4 MiB，未写入。");
        return bytes;
    }
    public ConfigurationState Save(ConfigurationState state,JsonObject updates)
    {
        using var timing=WorkflowTrace.Step("configuration-save");
        if(!state.CanWrite || state.Values is null) throw new IOException("配置处于保护状态，请先从配置备份与恢复中处理。" );
        var values=state.Values.DeepClone().AsObject();
        foreach(var (key,value) in updates) values[key]=value?.DeepClone();
        validate?.Invoke(values);
        byte[] bytes=Serialize(values,state.Envelope);
        using var handle=Acquire(); ValidateState(state);
        if(state.SourcePath == Path && state.Fingerprint == Hash(bytes))
        { using var skipped=WorkflowTrace.Step("configuration-unchanged"); return state; }
        _=Parse(bytes);
        if(keepBackups) PreserveSources(state); ValidateState(state);
        AtomicFile.WriteBytes(Path,bytes,overwrite:true);
        return Load();
    }
    public ConfigurationBackup InspectBackup(string path)
    {
        byte[] bytes=Read(path);
        var parsed=Parse(bytes);
        return new(System.IO.Path.GetFullPath(path),File.GetLastWriteTimeUtc(path),parsed.Version,parsed.Writer,Hash(bytes),true,"可恢复；应用后需重启。");
    }
    public IReadOnlyList<ConfigurationBackup> Backups()
    {
        if(!Directory.Exists(BackupDirectory)) return [];
        WorkspaceStorageService.CheckNoLinks(BackupDirectory);
        var result=new List<ConfigurationBackup>();
        foreach(string path in Directory.EnumerateFiles(BackupDirectory,"*.json"))
        {
            try
            {
                var item=InspectBackup(path);
                if(System.IO.Path.GetFileNameWithoutExtension(path) != item.Fingerprint) throw new InvalidDataException("原始备份指纹不匹配。");
                result.Add(item);
            }
            catch(Exception error) when(ReadError(error))
            { result.Add(new(path,File.GetLastWriteTimeUtc(path),0,"未知","",false,"已保护："+error.Message)); }
        }
        return result.OrderByDescending(item=>item.UpdatedUtc).ToArray();
    }
    public JsonObject ReadBackupValues(ConfigurationBackup backup)
    {
        byte[] bytes=Read(backup.Path);
        if(Hash(bytes) != backup.Fingerprint) throw new IOException("备份在预览后已变化，请重新选择。");
        return Parse(bytes).Values;
    }
    public void Export(ConfigurationState state,string path)
    {
        if(!state.CanWrite || state.Values is null) throw new IOException("当前配置无法读取，请先恢复有效配置。");
        string full=System.IO.Path.GetFullPath(path);
        if(string.Equals(full,Path,StringComparison.OrdinalIgnoreCase) || string.Equals(full,LegacyPath,StringComparison.OrdinalIgnoreCase) ||
            full.StartsWith(BackupDirectory+System.IO.Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)) throw new IOException("请选择配置与原始备份目录之外的导出位置。");
        ValidateState(state); WorkspaceStorageService.CheckNoLinks(full);
        AtomicFile.WriteBytes(full,Serialize(state.Values,state.Envelope),overwrite:true);
    }
    public ConfigurationState Restore(ConfigurationState state,ConfigurationBackup backup)
    {
        if(state.Future) throw new IOException("当前配置来自较新版本，请使用支持该格式的程序，或通过 --settings 选择独立配置位置。");
        if(!backup.CanRestore) throw new InvalidDataException("该备份受保护，不能恢复。");
        byte[] original=Read(backup.Path);
        if(Hash(original) != backup.Fingerprint) throw new IOException("备份在预览后已变化，请重新选择。");
        var parsed=Parse(original);
        byte[] bytes=Serialize(parsed.Values,parsed.Envelope);
        using var handle=Acquire(); ValidateState(state); PreserveSources(state); ValidateState(state);
        AtomicFile.WriteBytes(Path,bytes,overwrite:true); return Load();
    }
    public ConfigurationState Reset(ConfigurationState state)
    {
        if(state.Future) throw new IOException("较新格式已保护，请使用支持该格式的程序，或选择独立配置位置。");
        var values=new JsonObject(); validate?.Invoke(values);
        byte[] bytes=Serialize(values);
        using var handle=Acquire(); ValidateState(state); PreserveSources(state); ValidateState(state);
        AtomicFile.WriteBytes(Path,bytes,overwrite:true); return Load();
    }
}
