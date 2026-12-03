using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nephren.Core;

[SupportedOSPlatform("windows")]
internal static class EnvironmentAcceptance
{
    private sealed record Result(string Name, string Status, string Detail, long ElapsedMs);
    internal static void Run(string output, string? baseline, string? package = null)
    {
        output = Path.GetFullPath(output); Directory.CreateDirectory(output);
        string root = Directory.CreateDirectory(Path.Combine(output, "fixtures-" + Guid.NewGuid().ToString("N"))).FullName;
        var results = new List<Result>();
        void Check(string name, Action<string> action)
        {
            string directory = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;
            var timer = Stopwatch.StartNew();
            try { action(directory); results.Add(new(name, "通过", "隔离夹具验证通过。", timer.ElapsedMilliseconds)); Console.WriteLine("PASS Acceptance " + name); }
            catch (Exception error) { results.Add(new(name, "失败", error.ToString(), timer.ElapsedMilliseconds)); Console.WriteLine("FAIL Acceptance " + name + ": " + error.Message); }
        }
        try
        {
            if (package is not null) Check("发布包版本、来源与逐文件哈希", _ => VerifyPackage(package));
            Check("中文空格目录、保存重开与完整备份还原", RoundTrip);
            Check("只读目标保护与解除后重试", ReadOnly);
            Check("真实 ACL 拒绝写入与权限恢复", Acl);
            Check("旧配置复制迁移并保留未知字段", Configuration);
            if (baseline is not null && File.Exists(baseline)) Check("旧版配置及工作区往返：" + FileVersionInfo.GetVersionInfo(baseline).ProductVersion, path => PreviousWriter(path, baseline));
            else results.Add(new("旧版配置及工作区往返", "未执行", "未提供兼容对照的 Nephren.Core.dll。", 0));
            foreach (string name in new[] { "独立干净 Windows 无 .NET/游戏/FFmpeg", "真实普通账号完整流程", "100%/150%/200% 及跨显示器移动" })
                results.Add(new(name, "未执行", "请按验收包操作表实测；本机夹具不代替此场景。", 0));
        }
        finally
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            var report = new { schemaVersion = 1, createdUtc = DateTime.UtcNow, source = typeof(LordDocument).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
                environment = new { windows = Environment.OSVersion.VersionString, runtime = Environment.Version.ToString(), elevated = principal.IsInRole(WindowsBuiltInRole.Administrator), processArchitecture = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString() }, results };
            File.WriteAllText(Path.Combine(output, "environment-results.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            // Only this invocation's fully resolved, newly created fixture is removed.
            if (Path.GetDirectoryName(root) == output && Path.GetFileName(root).StartsWith("fixtures-", StringComparison.Ordinal)) Directory.Delete(root, true);
        }
        if (results.Any(result => result.Status == "失败")) throw new InvalidOperationException("环境验收失败，详情见 environment-results.json。");
    }
    private static LordDocument Sample() => LordDocument.Load(Path.Combine(AppContext.BaseDirectory, "Samples/IndustryDemo.lordjson"));
    private static void VerifyPackage(string directory)
    {
        string root = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar);
        using var metadata = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "build-info.json")));
        var info = metadata.RootElement; string version = info.GetProperty("version").GetString()!, commit = info.GetProperty("source").GetProperty("commit").GetString()!;
        Assert(!info.GetProperty("source").GetProperty("dirty").GetBoolean() && info.GetProperty("validation").GetProperty("packageStartup").GetString()!.StartsWith("passed:", StringComparison.Ordinal), "发布包来源或启动验证未完成。");
        Assert(FileVersionInfo.GetVersionInfo(Path.Combine(root, "Nephren.dll")).ProductVersion == version + "+" + commit, "程序集版本与来源记录不同。");
        var listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in File.ReadLines(Path.Combine(root, "SHA256SUMS.txt")))
        {
            Assert(line.Length > 66 && line[64..66] == "  " && line[..64].All(char.IsAsciiHexDigit), "校验清单格式无效。");
            string path = Path.GetFullPath(Path.Combine(root, line[66..]));
            Assert(path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && listed.Add(path), "校验清单含越界或重复路径。");
            using var input = File.OpenRead(path);
            Assert(Convert.ToHexString(SHA256.HashData(input)).Equals(line[..64], StringComparison.OrdinalIgnoreCase), "发布文件指纹不匹配：" + line[66..]);
        }
        Assert(Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length == listed.Count + 1, "发布包含清单外文件。");
    }
    private static LordField Hp => LordSchema.Fields.Single(item => item.Id == "lord_hps_percent");
    private static void Assert(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    private static void Rejected(Action action)
    {
        try { action(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return; }
        throw new InvalidOperationException("受限目录意外允许写入。");
    }
    private static void RoundTrip(string root)
    {
        string data = Path.Combine(root, "中文 作品目录"), cache = Path.Combine(root, "缓存 空格");
        string backup = Path.Combine(root, "完整 备份.nephren-backup");
        using (var session = LordWorkspaceSession.Create(data, "验收 领主", Sample(), CastleDocument.New(), cacheRoot: cache))
        {
            new WorkspaceCommitService().Commit(session);
            var file = session.Snapshot.Files.Single(file => file.Path.EndsWith(".lordjson"));
            ((LordDocument)session.OpenDocument(session.Resolve(file.Path))).Set(Hp, 143);
            session.PutFile("lord/unknown attachment.bin", "keep attachment"u8);
            new WorkspaceCommitService().Commit(session);
            session.SetPendingState("raw acceptance draft");
            session.ExportBackup(backup);
        }
        var deployment = new LordDeployment(data);
        using (var reopened = LordWorkspaceSession.Open(data, deployment.Installed().Single(), cache))
            Assert(!reopened.IsDirty && reopened.Snapshot.Files.Any(file => file.Path.EndsWith("unknown attachment.bin")), "重开遗漏文件或报告错误状态。");
        var info = LordWorkspaceSession.InspectBackup(backup);
        using var restored = LordWorkspaceSession.RestoreBackup(backup, info.Fingerprint, data, "还原 副本", cacheRoot: cache);
        Assert(restored.IsNew && restored.PendingState == "raw acceptance draft" && !Directory.Exists(restored.TargetDirectory), "备份还原修改了已安装作品或丢失输入。");
        restored.SetPendingState(""); new WorkspaceCommitService().Commit(restored);
        Assert(restored.Snapshot.Files.Any(file => file.Path.EndsWith("unknown attachment.bin")), "还原丢失未知附件。");
    }
    private static void ReadOnly(string root)
    {
        string path = Path.Combine(root, "readonly.lordjson"); var document = Sample(); document.Save(path);
        byte[] original = File.ReadAllBytes(path); document.Set(Hp, 144);
        File.SetAttributes(path, FileAttributes.ReadOnly);
        try { Rejected(() => document.Save(path)); Assert(File.ReadAllBytes(path).SequenceEqual(original) && document.IsDirty, "只读失败改变文件或保存基准。"); }
        finally { File.SetAttributes(path, FileAttributes.Normal); }
        document.Save(path); Assert(LordDocument.Load(path).Value(Hp.Id) == 144, "解除只读后无法继续保存。");
    }
    private static void Acl(string root)
    {
        string path = Path.Combine(root, "acl.lordjson"); var document = Sample(); document.Save(path);
        byte[] original = File.ReadAllBytes(path); document.Set(Hp, 145);
        var directory = new DirectoryInfo(root); var security = directory.GetAccessControl(AccessControlSections.Access); byte[] saved = security.GetSecurityDescriptorBinaryForm();
        using var identity = WindowsIdentity.GetCurrent();
        security.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.CreateFiles | FileSystemRights.DeleteSubdirectoriesAndFiles, AccessControlType.Deny));
        try
        {
            directory.SetAccessControl(security);
            Rejected(() => document.Save(path)); Assert(File.ReadAllBytes(path).SequenceEqual(original) && document.IsDirty, "ACL 失败改变原文件或保存基准。");
        }
        finally { var restore = new DirectorySecurity(); restore.SetSecurityDescriptorBinaryForm(saved, AccessControlSections.Access); directory.SetAccessControl(restore); }
        document.Save(path); Assert(LordDocument.Load(path).Value(Hp.Id) == 145, "恢复 ACL 后无法保存。");
    }
    private static void Configuration(string root)
    {
        string legacy = Path.Combine(root, "settings.json"), current = Path.Combine(root, "settings-v1.json");
        byte[] raw = System.Text.Encoding.UTF8.GetBytes("{\"DataDirectory\":\"C:/中文 路径\",\"future\":{\"retain\":123}}"); File.WriteAllBytes(legacy, raw);
        var store = new ConfigurationStore(current, legacy); var state = store.Load();
        state = store.Save(state, new JsonObject { ["Width"] = 1200 });
        Assert(File.ReadAllBytes(legacy).SequenceEqual(raw) && state.Values!["future"]!["retain"]!.GetValue<int>() == 123, "迁移覆盖旧配置或遗漏未知字段。");
        string exported = Path.Combine(root, "config-backup.json"); store.Export(state, exported);
        state = store.Save(state, new JsonObject { ["Width"] = 1300 });
        state = store.Restore(state, store.InspectBackup(exported));
        Assert(state.Values!["Width"]!.GetValue<int>() == 1200 && File.ReadAllBytes(legacy).SequenceEqual(raw), "配置备份还原不一致。");
    }
    private static void PreviousWriter(string root, string assemblyPath)
    {
        string data = Path.Combine(root, "data"), cache = Path.Combine(root, "cache"), workspace;
        using (var session = LordWorkspaceSession.Create(data, "Compatibility", Sample(), CastleDocument.New(), cacheRoot: cache))
        {
            new WorkspaceCommitService().Commit(session);
            var file = session.Snapshot.Files.Single(file => file.Path.EndsWith(".lordjson"));
            ((LordDocument)session.OpenDocument(session.Resolve(file.Path))).Set(Hp, 146); workspace = session.CacheDirectory;
        }
        string config = Path.Combine(root, "settings-v1.json"); var store = new ConfigurationStore(config);
        var state = store.Save(store.Load(), new JsonObject { ["future"] = new JsonObject { ["retain"] = 789 } });
        var context = new AssemblyLoadContext("acceptance-previous-writer", isCollectible: true);
        try
        {
            var assembly = context.LoadFromAssemblyPath(Path.GetFullPath(assemblyPath));
            string version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
            Assert(version.StartsWith("0.2.0-preview.14+", StringComparison.Ordinal) || version.StartsWith("0.2.0-preview.15+", StringComparison.Ordinal) || version.StartsWith("0.2.0-rc.1+", StringComparison.Ordinal) || version.StartsWith("0.2.0-rc.2+", StringComparison.Ordinal) || version.StartsWith("0.2.0-rc.3+", StringComparison.Ordinal) || version.StartsWith("0.3.0-preview.1+", StringComparison.Ordinal) || version.StartsWith("0.3.0-preview.2+", StringComparison.Ordinal) || version.StartsWith("0.3.0-preview.3+", StringComparison.Ordinal) || version.StartsWith("0.3.0-preview.4+", StringComparison.Ordinal) || version.StartsWith("0.3.0-preview.5+", StringComparison.Ordinal) || version.StartsWith("0.3.0-preview.6+", StringComparison.Ordinal) || version.StartsWith("0.3.0-preview.7+", StringComparison.Ordinal) || version.StartsWith("0.3.0-preview.8+", StringComparison.Ordinal), "兼容对照必须是 preview.14、preview.15、rc.1～rc.3 或 0.3.0-preview.1～8。");
            Type type = assembly.GetType("Nephren.Core.LordWorkspaceSession")!;
            using (var previous = (IDisposable)type.GetMethod("Recover")!.Invoke(null, [workspace])!)
                type.GetMethod("SetPendingState")!.Invoke(previous, ["older writer draft"]);
            Type configType = assembly.GetType("Nephren.Core.ConfigurationStore")!;
            object previousStore = Activator.CreateInstance(configType, [config, null, null])!;
            object previousState = configType.GetMethod("Load")!.Invoke(previousStore, null)!;
            configType.GetMethod("Save")!.Invoke(previousStore, [previousState, new JsonObject { ["Width"] = 1100 }]);
        }
        finally { context.Unload(); }
        using var recovered = LordWorkspaceSession.Recover(workspace);
        var recoveredFile = recovered.Snapshot.Files.Single(file => file.Path.EndsWith(".lordjson"));
        Assert(((LordDocument)recovered.OpenDocument(recovered.Resolve(recoveredFile.Path))).Value(Hp.Id) == 146 && recovered.PendingState == "older writer draft", "旧版写回后工作区内容或草稿丢失。");
        state = store.Load(); Assert(state.Values!["future"]!["retain"]!.GetValue<int>() == 789 && state.Values!["Width"]!.GetValue<int>() == 1100, "旧版配置写回遗漏未知字段。");
    }
}
