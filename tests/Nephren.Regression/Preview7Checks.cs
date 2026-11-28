using System.Buffers.Binary;
using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Nephren.Core;

internal static class Preview7Checks
{
    private static LordDocument Sample() => LordDocument.Load(Path.Combine(AppContext.BaseDirectory, "Samples/IndustryDemo.lordjson"));
    private static LordWorkspaceSession New(string root) => LordWorkspaceSession.Create(Path.Combine(root, "data"), "Preview7", Sample(), CastleDocument.New(), cacheRoot: Path.Combine(root, "cache"));
    private static LordDocument Lord(LordWorkspaceSession session) => (LordDocument)session.OpenDocument(session.Resolve(session.Snapshot.Files.First(file => file.Path.EndsWith(".lordjson")).Path));
    private static LordField Health => LordSchema.Fields.Single(item => item.Id == "lord_hps_percent");
    private static void Assert(bool condition, string detail) { if (!condition) throw new InvalidOperationException(detail); }
    private static void Reject<T>(Action action) where T : Exception
    { try { action(); } catch (T) { return; } throw new InvalidOperationException("Expected " + typeof(T).Name); }

    internal static void Incremental(string root)
    {
        using var session = New(root);
        session.PutFile("media/TAUNT1.wav", Wave(8 * 1024 * 1024));
        new WorkspaceCommitService().Commit(session);
        string media = session.Resolve("media/TAUNT1.wav");
        string hash = session.Snapshot.Files.Single(file => file.Path.EndsWith(".wav")).Hash;
        using (File.Open(media, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Lord(session).Set(Health, 150);
            session.Undo();
            session.Redo();
            var behavior = session.Snapshot.Files.Single(file => file.Path.EndsWith(".lordjson"));
            string renamed = session.RenameFile(session.Resolve(behavior.Path), "renamed");
            session.RemoveFile(renamed);
            session.RestoreFile(behavior.Id);
            Assert(session.Snapshot.Files.Single(file => file.Path.EndsWith(".wav")).Hash == hash, "Unrelated media changed during incremental edits.");
        }
        File.WriteAllText(session.Resolve("lord/notes.txt"), "external working attachment");
        Lord(session).Set(Health, 170);
        Reject<IOException>(() => new WorkspaceCommitService().CommitAsync(session).GetAwaiter().GetResult());
        Assert(session.IsDirty, "Working-copy conflict cleared staged edits.");
        session.Capture("explicit rescan");
        new WorkspaceCommitService().CommitAsync(session).GetAwaiter().GetResult();
        Assert(File.ReadAllText(Path.Combine(session.TargetDirectory, "notes.txt")) == "external working attachment", "Explicit reconciliation lost an unknown attachment.");
    }

    internal static void AsyncRollback(string root)
    {
        for (int step = 1; step <= 4; step++)
        {
            using var session = New(Path.Combine(root, step.ToString()));
            new WorkspaceCommitService().Commit(session);
            int original = Lord(session).Value(Health.Id)!.Value;
            Lord(session).Set(Health, original + 10);
            var service = new WorkspaceCommitService { CommitStep = current => { if (current == step) throw new IOException("async fault"); } };
            Reject<IOException>(() => service.CommitAsync(session).GetAwaiter().GetResult());
            Assert(session.IsDirty && LordDocument.Load(Path.Combine(session.TargetDirectory, "行为配置.lordjson")).Value(Health.Id) == original, "Async rollback lost source or draft.");
            new WorkspaceCommitService().CommitAsync(session).GetAwaiter().GetResult();
            Assert(!session.IsDirty, "Async retry did not accept its save point.");
        }
        using var cleanup = New(Path.Combine(root, "cleanup"));
        new WorkspaceCommitService().Commit(cleanup);
        Lord(cleanup).Set(Health, 174);
        string obstruction = Path.Combine(cleanup.DataDirectory, ".nephren-revisions");
        var serviceWithCleanupFault = new WorkspaceCommitService { CommitStep = step => { if (step == 4) File.WriteAllText(obstruction, "occupied"); } };
        Reject<IOException>(() => serviceWithCleanupFault.CommitAsync(cleanup).GetAwaiter().GetResult());
        Assert(!cleanup.IsDirty && LordDocument.Load(Path.Combine(cleanup.TargetDirectory, "行为配置.lordjson")).Value(Health.Id) == 174, "Post-commit cleanup failure incorrectly reported the data unsaved.");
        File.Delete(obstruction);
        WorkspaceCommitService.Recover(cleanup.DataDirectory);
        Assert(!Directory.Exists(Path.Combine(cleanup.DataDirectory, ".nephren-workspace-pending")), "Committed cleanup could not be retried.");
    }

    internal static void Batch(string root)
    {
        using var session = New(root);
        session.PutFile("media/TAUNT1.wav", Wave());
        new WorkspaceCommitService().Commit(session);
        string before = session.Snapshot.Files.Single(file => file.Path.EndsWith("TAUNT1.wav")).Hash;
        string obstruction = session.Resolve("media/TAUNT2.wav");
        Directory.CreateDirectory(obstruction);
        var files = new Dictionary<string, byte[]> { ["media/TAUNT1.wav"] = Wave(128), ["media/TAUNT2.wav"] = Wave(256) };
        Reject<UnauthorizedAccessException>(() => session.PutFilesAsync(files).GetAwaiter().GetResult());
        Assert(!session.IsDirty && File.ReadAllBytes(session.Resolve("media/TAUNT1.wav")).SequenceEqual(Wave()), "Batch failure left a changed first slot.");
        Directory.Delete(obstruction);
        session.PutFilesAsync(files).GetAwaiter().GetResult();
        Assert(session.IsDirty && File.Exists(obstruction), "Batch retry did not stage all slots.");
        using (File.Open(obstruction, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Reject<IOException>(session.Undo);
            Assert(File.ReadAllBytes(session.Resolve("media/TAUNT1.wav")).SequenceEqual(files["media/TAUNT1.wav"]), "Failed undo partially changed another slot.");
        }
        session.Undo();
        Assert(!session.IsDirty && !File.Exists(obstruction) && session.Snapshot.Files.Single(file => file.Path.EndsWith("TAUNT1.wav")).Hash == before, "Batch was not one undo step.");
    }

    internal static void Audio(string root)
    {
        byte[] standard = Wave();
        Assert(WaveInspection.Inspect(standard).Status == WaveStatus.Standard, "Standard PCM rejected.");
        foreach (int offset in new[] { 4, 16, 28, 32, 40 })
        {
            byte[] bad = standard.ToArray(); bad[offset] ^= 0x7F;
            Assert(WaveInspection.Inspect(bad).Status == WaveStatus.Invalid, "Malformed WAV field was accepted at " + offset);
        }
        Assert(WaveInspection.Inspect(standard[..^1]).Status == WaveStatus.Invalid, "Truncated WAV accepted.");
        byte[] extra = new byte[standard.Length + 10];
        standard.AsSpan(0, 12).CopyTo(extra);
        "JUNK"u8.CopyTo(extra.AsSpan(12)); BinaryPrimitives.WriteUInt32LittleEndian(extra.AsSpan(16), 1);
        extra[20] = 3; standard.AsSpan(12).CopyTo(extra.AsSpan(22));
        BinaryPrimitives.WriteUInt32LittleEndian(extra.AsSpan(4), (uint)extra.Length - 8);
        Assert(WaveInspection.Inspect(extra).Status == WaveStatus.Standard, "Valid metadata/padding rejected.");
        byte[] extensible = new byte[70];
        standard.AsSpan(0, 36).CopyTo(extensible);
        BinaryPrimitives.WriteUInt32LittleEndian(extensible.AsSpan(4), 62);
        BinaryPrimitives.WriteUInt32LittleEndian(extensible.AsSpan(16), 40);
        BinaryPrimitives.WriteUInt16LittleEndian(extensible.AsSpan(20), 0xFFFE);
        BinaryPrimitives.WriteUInt16LittleEndian(extensible.AsSpan(36), 22);
        BinaryPrimitives.WriteUInt16LittleEndian(extensible.AsSpan(38), 16);
        new Guid("00000001-0000-0010-8000-00aa00389b71").TryWriteBytes(extensible.AsSpan(44));
        standard.AsSpan(36).CopyTo(extensible.AsSpan(60));
        Assert(WaveInspection.Inspect(extensible).Status == WaveStatus.Unverified, "Valid extensible PCM was rejected.");
        new Guid("00000006-0000-0010-8000-00aa00389b71").TryWriteBytes(extensible.AsSpan(44));
        BinaryPrimitives.WriteUInt16LittleEndian(extensible.AsSpan(38), 0);
        Assert(WaveInspection.Inspect(extensible).Status == WaveStatus.Unverified, "Compressed extensible reserved/sample-block union was treated as PCM precision.");
        byte[] unknown = standard.ToArray(); BinaryPrimitives.WriteUInt16LittleEndian(unknown.AsSpan(20), 65535);
        Assert(WaveInspection.Inspect(unknown).Status == WaveStatus.Unverified, "Unknown encoding marked playable.");
        Reject<InvalidDataException>(() => CustomLordMedia.ValidateAsset("TAUNT1.wav", unknown, true));
        byte[] legacy = Wave(rate: 48000);
        using var session = New(root);
        session.PutFile("media/TAUNT1.wav", legacy);
        session.PutFile("media/attachment.wav", [1, 2, 3]);
        Assert(WorkspaceCommitService.InspectAudio(session.Snapshot).Count == 1, "Unknown attachments were treated as game voice slots.");
        new WorkspaceCommitService().CommitAsync(session).GetAwaiter().GetResult();
        Assert(File.ReadAllBytes(Path.Combine(new LordDeployment(session.DataDirectory).MediaDirectory(session.Name), "TAUNT1.wav")).SequenceEqual(legacy), "Saving normalized legacy media without permission.");
        string zip = Path.Combine(root, "keep.zip"); File.WriteAllText(zip, "previous export");
        var service = new WorkspaceCommitService();
        Reject<InvalidDataException>(() => service.ExportZip(session.CaptureSnapshot(), zip));
        Reject<InvalidDataException>(() => service.Deploy(session.CaptureSnapshot(), Path.Combine(root, "output"), "Other"));
        Assert(File.ReadAllText(zip) == "previous export", "Failed export replaced the previous ZIP.");
        string input = Path.Combine(root, "unknown.wav"); File.WriteAllBytes(input, unknown);
        Reject<InvalidDataException>(() => session.WorkingDeployment.AssignMedia(session.Name, "TAUNT2.wav", input));
        session.PutFilesAsync(new Dictionary<string, byte[]> { ["media/TAUNT1.wav"] = standard }).GetAwaiter().GetResult();
        service.ExportZipAsync(session.CaptureSnapshot(), zip).GetAwaiter().GetResult();
        using var imported = LordWorkspaceSession.Import(Path.Combine(root, "import-data"), zip, Path.Combine(root, "import-cache"));
        Assert(imported.Snapshot.Files.Any(file => file.Path == "media/TAUNT1.wav"), "Standard media ZIP round-trip failed.");
    }

    internal static void Logs(string root)
    {
        var log = new OperationLog(Path.Combine(root, "logs"), "preview7+test", 1600, 5);
        for (int i = 0; i < 60; i++) Assert(log.Write("fixture-id", "save-" + i, i, i % 7 == 0 ? new IOException("fixture fault") : null), "Logger rejected a valid entry.");
        var files = Directory.GetFiles(log.DirectoryPath, "*.jsonl");
        Assert(files.Length <= 5 && files.All(path => new FileInfo(path).Length <= 1600), "Log rotation exceeded its budget.");
        foreach (string line in files.SelectMany(File.ReadAllLines))
        {
            using var parsed = JsonDocument.Parse(line);
            Assert(parsed.RootElement.GetProperty("operationId").GetString() == "fixture-id", "Log lost operation identity.");
        }
        string obstruction = Path.Combine(root, "file"); File.WriteAllText(obstruction, "occupied");
        Assert(!new OperationLog(Path.Combine(obstruction, "logs"), "test").Write("id", "failure"), "Logger failure was not isolated.");
    }

    internal static void Documents(string root)
    {
        string path = Path.Combine(root, "draft.lordjson");
        var doc = Sample(); doc.Save(path);
        doc.Set(Health, 160);
        new LordDeployment(root).SaveDocumentAsync(doc, path).GetAwaiter().GetResult();
        Assert(!doc.IsDirty && LordDocument.Load(path).Value(Health.Id) == 160, "Async document save point is wrong.");
        doc.Undo(); Assert(doc.IsDirty, "Undo after async save lost the save point.");
        File.WriteAllText(path, Sample().ToJson());
        Reject<IOException>(() => new LordDeployment(root).SaveDocumentAsync(doc, path).GetAwaiter().GetResult());
    }

    internal static byte[] Wave(int length = 46, int rate = 44100)
    {
        byte[] data = new byte[length]; "RIFF"u8.CopyTo(data);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), (uint)length - 8);
        "WAVEfmt "u8.CopyTo(data.AsSpan(8)); BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(20), 1); BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(22), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(24), (uint)rate); BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(28), (uint)rate * 2);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(32), 2); BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(34), 16);
        "data"u8.CopyTo(data.AsSpan(36)); BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(40), (uint)length - 44);
        return data;
    }

    internal static void Benchmark(string root) => BenchmarkAssembly(root, typeof(LordDocument).Assembly.Location);
    internal static void BenchmarkAssembly(string root, string assemblyPath)
    {
        var context = new AssemblyLoadContext("workspace-benchmark-" + Guid.NewGuid(), isCollectible: true);
        try
        {
            var assembly = context.LoadFromAssemblyPath(Path.GetFullPath(assemblyPath));
            Type sessionType = assembly.GetType("Nephren.Core.LordWorkspaceSession")!, lordType = assembly.GetType("Nephren.Core.LordDocument")!;
            var fields = (IEnumerable)assembly.GetType("Nephren.Core.LordSchema")!.GetProperty("Fields")!.GetValue(null)!;
            object field = fields.Cast<object>().Single(value => (string)value.GetType().GetProperty("Id")!.GetValue(value)! == "lord_hps_percent");
            string sample = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Samples/IndustryDemo.lordjson"));
            foreach (int mib in new[] { 0, 32, 128 })
            {
                string scenario = Path.Combine(root, mib.ToString());
                object lord = lordType.GetMethod("Parse")!.Invoke(null, [sample])!;
                object castle = assembly.GetType("Nephren.Core.CastleDocument")!.GetMethod("New")!.Invoke(null, null)!;
                using var session = (IDisposable)sessionType.GetMethod("Create")!.Invoke(null, [Path.Combine(scenario, "data"), "Benchmark", lord, castle, null, Path.Combine(scenario, "cache")])!;
                string Resolve(string relative) => (string)sessionType.GetMethod("Resolve")!.Invoke(session, [relative])!;
                if (mib > 0)
                {
                    byte[] wave = Wave(mib / 4 * 1024 * 1024);
                    Directory.CreateDirectory(Path.GetDirectoryName(Resolve("media/TAUNT1.wav"))!);
                    for (int i = 1; i <= 4; i++) File.WriteAllBytes(Resolve($"media/TAUNT{i}.wav"), wave);
                    sessionType.GetMethod("Capture")!.Invoke(session, ["benchmark seed"]);
                }
                object doc = sessionType.GetMethod("OpenDocument")!.Invoke(session, [Resolve("lord/行为配置.lordjson")])!;
                MethodInfo set = lordType.GetMethod("Set")!;
                set.Invoke(doc, [field, 180, null]);
                var times = new List<double>();
                for (int i = 0; i < 8; i++) { var timer = Stopwatch.StartNew(); set.Invoke(doc, [field, 181 + i, null]); times.Add(timer.Elapsed.TotalMilliseconds); }
                times.Sort();
                Console.WriteLine("PERF " + JsonSerializer.Serialize(new { version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
                    mediaMiB = mib, medianMs = Math.Round((times[3] + times[4]) / 2, 2), maxMs = Math.Round(times.Max(), 2) }));
            }
        }
        finally { context.Unload(); }
    }
}
