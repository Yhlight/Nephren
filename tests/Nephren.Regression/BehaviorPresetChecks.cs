using System.Text;
using System.Text.Json.Nodes;
using Nephren.Core;

internal static class BehaviorPresetChecks
{
    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    private static void Reject(Action action) { try { action(); } catch (Exception error) when (error is IOException or InvalidDataException) { return; } throw new InvalidOperationException("Unsafe behavior operation accepted."); }
    private static LordDocument Sample() => LordDocument.Load(Path.Combine(AppContext.BaseDirectory, "Samples", "IndustryDemo.lordjson"));
    private static LordField Gold => LordSchema.Fields.Single(item => item.Id == "base_gold_reserves");
    private static LordBehaviorPreset Preset() { var doc = Sample(); doc.Set(Gold, 1234); return LordBehaviorPreset.Capture("储备", doc, [Gold.Id]); }
    internal static void Selective(string root)
    {
        var source = Sample(); source.Set(Gold, 1234);
        var raw = JsonNode.Parse(source.ToJson())!; raw["lord"]!["farm_types"]!.AsArray().Add(999); raw["lord"]!["future_field"] = 12;
        var preset = LordBehaviorPreset.Capture("经济", LordDocument.Parse(raw.ToJsonString()), [Gold.Id, "farm_types"]);
        Check(preset.Fields.Count == 2 && !preset.ToJson().Contains("future_field") && !preset.ToJson().Contains("999"), "Capture copied unselected or extension slots.");
        var targetRaw = JsonNode.Parse(Sample().ToJson())!; targetRaw["lord"]![Gold.Id] = 1; targetRaw["lord"]!["farm_types"]!.AsArray().Add(888); targetRaw["extension"] = "keep";
        var target = LordDocument.Parse(targetRaw.ToJsonString()); string before = target.ToJson(); int? hp = target.Value("lord_hps_percent");
        preset.Apply(target); Check(target.Value(Gold.Id) == 1234 && target.Value("lord_hps_percent") == hp && target.ToJson().Contains("888") && target.ToJson().Contains("keep"), "Preset changed unrelated data or extension slots.");
        target.Undo(); Check(target.ToJson() == before, "Preset was not one undo operation.");
        var library = new LordPresetLibrary(Path.Combine(root, "presets")); var item = library.Add(preset); string file = Path.Combine(root, "share.nephren-behavior"); library.Export(item, file);
        library.Import(file); Check(library.List().Count == 2 && library.Rename(item, "改名").Name == "改名", "Preset import export or rename failed.");
        var bad = JsonNode.Parse(preset.ToJson())!; bad["values"]!["future_field"] = 1; Reject(() => LordBehaviorPreset.Parse(bad.ToJsonString()));
        Reject(() => preset.Select([])); Reject(() => LordBehaviorPreset.Capture("空", source, []));
    }
    private static (string Data, string[] Paths) Setup(string root)
    {
        string data = Path.Combine(root, "data"); var deployment = new LordDeployment(data);
        foreach (string name in new[] { "Alpha", "Beta" }) deployment.CreateCustom(name, Sample(), CastleDocument.New());
        return (data, deployment.Installed().SelectMany(owner => owner.Files(".lordjson")).ToArray());
    }
    internal static void Batch(string root)
    {
        var (data, paths) = Setup(root); var original = paths.ToDictionary(path => path, File.ReadAllBytes); var service = new LordBehaviorBatch();
        var untouched = Directory.GetFiles(data, "*.aivjson", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllBytes);
        var plan = service.Preview(data, paths, Preset()); Check(plan.Files.Count == 2 && paths.All(path => File.ReadAllBytes(path).SequenceEqual(original[path])), "Batch preview mutated files.");
        Guid id = service.Apply(plan); Check(paths.All(path => LordDocument.Load(path).Value(Gold.Id) == 1234) && service.Backups(data).Single().Id == id, "Batch did not apply or record its backup.");
        service.Apply(service.PreviewUndo(data, id)); Check(paths.All(path => File.ReadAllBytes(path).SequenceEqual(original[path])) && untouched.All(pair => File.ReadAllBytes(pair.Key).SequenceEqual(pair.Value)), "Undo failed to restore original bytes or touched blueprints.");
        int backups = service.Backups(data).Count;
        service.WriteStep = step => { if (step == 1) throw new IOException("injected write failure"); };
        Reject(() => service.Apply(service.Preview(data, paths, Preset())));
        Check(paths.All(path => File.ReadAllBytes(path).SequenceEqual(original[path])) && service.Backups(data).Count == backups, "Failed batch left partial writes or a success record.");
        service.WriteStep = null; plan = service.Preview(data, paths, Preset()); File.AppendAllText(paths[1], " "); Reject(() => service.Apply(plan));
        Check(File.ReadAllBytes(paths[0]).SequenceEqual(original[paths[0]]), "Stale preview partly applied before checking all targets.");
        Reject(() => service.Preview(data, [Path.Combine(root, "outside.lordjson")], Preset()));
    }
    internal static void Recovery(string root)
    {
        var (data, paths) = Setup(root); var service = new LordBehaviorBatch(); var plan = service.Preview(data, paths, Preset()); Guid id = service.Apply(plan);
        string history = Path.Combine(data, ".nephren-behavior-history", id.ToString("N")); string pending = Path.Combine(data, ".nephren-behavior-pending"); Directory.CreateDirectory(pending);
        foreach (string path in Directory.GetFiles(history)) File.Copy(path, Path.Combine(pending, Path.GetFileName(path)));
        var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(pending, "transaction.json")))!; manifest["Committed"] = false; File.WriteAllText(Path.Combine(pending, "transaction.json"), manifest.ToJsonString());
        // A fresh writer recovers an interrupted batch before checking its own preview.
        service.Apply(plan); Check(!Directory.Exists(pending) && paths.All(path => LordDocument.Load(path).Value(Gold.Id) == 1234), "Interrupted batch was not recovered before the next publication.");
        File.AppendAllText(paths[0], " "); Reject(() => service.PreviewUndo(data, id));
        string bad = Path.Combine(data, ".nephren-behavior-history", Guid.NewGuid().ToString("N")); Directory.CreateDirectory(bad); File.WriteAllText(Path.Combine(bad, "transaction.json"), "{");
        Check(service.Backups(data).Count == 2 && service.ReadProblems.Count == 1, "Corrupt history blocked valid batch backups or disappeared without notice.");
    }
}
