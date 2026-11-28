using System.Text.Json;
using System.Text.Json.Nodes;
using Nephren.Core;

internal static class Preview9Checks
{
    private static void Assert(bool condition, string detail) { if (!condition) throw new InvalidOperationException(detail); }
    private static void Reject(Action action)
    { try { action(); } catch (InvalidDataException) { return; } throw new InvalidOperationException("Invalid paste was accepted."); }
    private static CastleDocument Selection() => CastleDocument.Parse("""
        {"pauseDelayAmount":80,"rootExtra":{"source":true},"frames":[
          {"itemType":25,"tilePositionOfsets":[2020,2021,2022],"shouldPause":true,"future":{"value":[1,2,3]}},
          {"itemType":185,"tilePositionOfsets":[2220],"shouldPause":false,"stairMeta":"keep"},
          {"itemType":51,"tilePositionOfsets":[2525],"custom":42}],
         "miscItems":[{"itemType":6,"positionOfset":2021,"number":7,"orders":{"unknown":"keep"}},
           {"itemType":9022,"positionOfset":2322,"number":2}]}
        """);
    private static CastleFragment Wall(bool pause = false) => CastleDocument.Create(80, [new(25, [2020,2021], pause)], []).CopySelection(new HashSet<int> { 0 });
    private static void AssertRejected(CastleDocument target, CastleFragment fragment, int insert, CastleCell point, string expected)
    {
        string original = target.ToJson();
        var preview = target.PreviewPaste(fragment, insert, point);
        Assert(!preview.CanPaste && preview.Problem!.Contains(expected), "Wrong paste diagnostic: " + preview.Problem);
        Reject(() => target.Paste(fragment, insert, point));
        Assert(target.ToJson() == original && !target.CanUndo, "A failed paste changed data or undo history.");
    }
    internal static void RoundTrip(string root)
    {
        var source = Selection(); source.Title = "Source";
        string before = source.ToJson();
        var fragment = source.CopySelection(new HashSet<int> { 2,0,1 }, new HashSet<int> { 1,0 });
        var parsed = CastleFragment.Parse(fragment.ToJson());
        Assert(parsed.StepCount == 3 && parsed.MarkerCount == 2 && parsed.Origin == new CastleCell(20,25), "Fragment lost selection order or anchor.");
        source.DeleteSteps(new HashSet<int> { 0 });
        Assert(CastleFragment.Parse(fragment.ToJson()).StepCount == 3, "Fragment retained mutable references to its source.");
        var target = CastleDocument.Parse("""{"pauseDelayAmount":100,"targetExtra":["keep"],"frames":[{"itemType":61,"tilePositionOfsets":[5544],"keepExtra":true}],"miscItems":[]}""");
        string targetBefore = target.ToJson();
        int changes = 0; target.Changed += (_, _) => changes++;
        var preview = target.PreviewPaste(parsed, 1, new(20,70));
        Assert(preview.CanPaste && preview.UsesTargetPauseDelay && target.ToJson() == targetBefore && changes == 0, "Preview changed data or ignored target pause semantics: " + preview.Problem);
        var result = target.Paste(parsed, 1, new(20,70));
        Assert(changes == 1 && result.StepCount == 3 && result.MarkerCount == 2 && target.Steps[1].Offsets.SequenceEqual(new[] {6520,6521,6522}), "Paste was not one complete chronological edit.");
        var json = JsonNode.Parse(target.ToJson())!;
        Assert(json["frames"]![1]!["future"]!["value"]![2]!.GetValue<int>() == 3 && json["frames"]![2]!["stairMeta"]!.GetValue<string>() == "keep" &&
            json["miscItems"]![0]!["orders"]!["unknown"]!.GetValue<string>() == "keep" && json["targetExtra"]![0]!.GetValue<string>() == "keep", "Paste dropped unknown metadata.");
        Assert(target.PauseDelay == 100 && target.Steps[1].Pause && target.Markers[0].Number == 0, "Pause flags or free marker allocation changed.");
        string pasted = target.ToJson();
        target.Undo(); Assert(target.ToJson() == targetBefore, "One undo did not restore the full target.");
        target.Redo(); Assert(target.ToJson() == pasted, "One redo did not restore all pasted data.");
        string path = Path.Combine(root, "pasted.aivjson"); target.Save(path);
        var reopened = CastleDocument.Load(path);
        Assert(reopened.ToGameData().SequenceEqual(target.ToGameData()) && reopened.ToJson() == target.ToJson(), "Saved fragment changed when reopened or game-encoded.");
        source.Undo(); Assert(source.ToJson() == before, "Copying changed the original blueprint.");
    }
    internal static void Collisions(string root)
    {
        AssertRejected(CastleDocument.New(), Wall(), 1, new(44,55), "重叠");
        AssertRejected(CastleDocument.New(), Wall(), 1, new(51,53), "预留");
        AssertRejected(CastleDocument.New(), Wall(), 1, new(98,20), "越界");
        AssertRejected(CastleDocument.New(), Wall(), 1, new(-1,20), "可编辑");
        var tree = CastleDocument.Create(100, [new(51, [2020], false)], []).CopySelection(new HashSet<int> { 0 });
        AssertRejected(CastleDocument.New(), tree, 1, new(97,2), "越界");
        var keep = CastleDocument.New().CopySelection(new HashSet<int> { 0 });
        AssertRejected(CastleDocument.New(), keep, 1, new(20,80), "最多");
        AssertRejected(CastleDocument.New(), Wall(), 0, new(20,20), "主堡");
        var overlapping = CastleDocument.Create(100, [new(25, [2020], false), new(26, [2020], false)], []).CopySelection(new HashSet<int> { 0,1 });
        AssertRejected(CastleDocument.New(), overlapping, 1, new(20,20), "复制内容");
        var later = CastleDocument.Create(100, [new(61,[5544],false),new(25,[2020],false)], []);
        AssertRejected(later, Wall(), 1, new(20,20), "现有第 2 步");
        var target = CastleDocument.New();
        var plan = target.PreviewPaste(Wall(), 1, new(20,20)); Assert(plan.CanPaste, "Fresh target was blocked.");
        target.InsertSteps(1, [new(25,[2020],false)]);
        string before = target.ToJson(); Reject(() => target.Paste(Wall(),1,new(20,20)));
        Assert(target.ToJson() == before, "Paste trusted an obsolete preview.");
        var unknown = CastleDocument.Create(100, [new(30000,[2020],false)], []).CopySelection(new HashSet<int> { 0 });
        AssertRejected(CastleDocument.New(), unknown, 1, new(20,20), "未识别");
        var empty = CastleDocument.Create(100, [], []);
        Assert(empty.PreviewPaste(keep,0,new(20,80)).CanPaste, "An empty blueprint could not receive its first keep.");
    }
    internal static void Markers(string root)
    {
        var fragment = Selection().CopySelection(new HashSet<int>(), new HashSet<int> { 0,1 });
        var target = CastleDocument.Create(100, [new(61,[5544],false)], [new(6,3030,0),new(6,3031,2),new(9022,3032,0)]);
        var plan = target.PreviewPaste(fragment, 1, new(44,55));
        Assert(plan.CanPaste && plan.Markers[0].Number == 1 && plan.Markers[1].Number == 1, "Marker allocation did not fill each type's free slots.");
        target.Paste(fragment,1,new(44,55));
        Assert(target.Markers.Count == 5 && target.Markers.Take(3).Select(marker => marker.Number).SequenceEqual(new[] {0,2,0}), "Existing marker numbers changed.");
        Assert(target.Validate().All(issue => !issue.Message.Contains("重复使用")), "Pasted markers created duplicate numbers.");
        var one = CastleDocument.Create(100, [], [new(2,2020,3)]).CopySelection(new HashSet<int>(),new HashSet<int> { 0 });
        var full = CastleDocument.Create(100, [new(61,[5544],false)], Enumerable.Range(0,5).Select(index => new CastleMarker(2,2020+index,index)));
        AssertRejected(full,one,1,new(40,40),"编号已满");
        var same = CastleDocument.Create(100,[new(61,[5544],false)],[new(2,4040,0)]);
        AssertRejected(same,one,1,new(40,40),"同类标记");
        var off = CastleDocument.Create(100,[],[new(6,2020,0),new(6,2022,1)]).CopySelection(new HashSet<int>(),new HashSet<int>{0,1});
        AssertRejected(CastleDocument.New(),off,1,new(98,20),"标记超出");
    }
    internal static void LimitsAndConnectivity(string root)
    {
        var paused = CastleDocument.Create(100, Enumerable.Range(0,49).Select(index => new CastleStep(25,[1010+index],true)),[]);
        AssertRejected(paused,Wall(true),49,new(20,80),"49");
        var limitSteps = Enumerable.Range(0,CastleDocument.LastPausableStep).Select(index => new CastleStep(25,[2020],index == CastleDocument.LastPausableStep-1)).ToArray();
        var boundary = CastleDocument.Create(100,limitSteps,[]);
        AssertRejected(boundary,Wall(),0,new(20,80),"32767");
        var count = CastleDocument.Create(100, Enumerable.Range(0,short.MaxValue).Select(_ => new CastleStep(25,[2020],false)),[]);
        AssertRejected(count,Wall(),1,new(20,80),"32767");
        var warehouse = CastleDocument.Create(100,[new(52,[2020],false)],[]).CopySelection(new HashSet<int>{0});
        var existing = CastleDocument.Create(100,[new(61,[5544],false),new(52,[2020],false)],[]);
        AssertRejected(existing,warehouse,2,new(70,70),"共边");
        Assert(existing.PreviewPaste(warehouse,2,new(25,20)).CanPaste,"Adjoining warehouse was rejected.");
        AssertRejected(existing,warehouse,1,new(70,70),"共边");
        var pair = CastleDocument.Create(100,[new(52,[2020],false),new(52,[2025],false)],[]).CopySelection(new HashSet<int>{0,1});
        Assert(CastleDocument.New().PreviewPaste(pair,1,new(20,80)).CanPaste,"Connected copied warehouses were rejected.");
        var reversed = CastleDocument.Create(100,[new(52,[2020],false),new(52,[5050],false)],[]).CopySelection(new HashSet<int>{0,1});
        AssertRejected(CastleDocument.New(),reversed,1,new(20,80),"共边");
    }
    internal static void ClipboardValidation(string root)
    {
        Reject(() => CastleFragment.Parse("not json"));
        Reject(() => CastleFragment.Parse("[]"));
        var json = JsonNode.Parse(Wall().ToJson())!.AsObject();
        json["version"] = 99; Reject(() => CastleFragment.Parse(json.ToJsonString()));
        json["version"] = 1; json["frames"]![0]!["tilePositionOfsets"]![0] = 10000;
        Reject(() => CastleFragment.Parse(json.ToJsonString()));
        json["frames"]![0]!["tilePositionOfsets"]![0] = "2020";
        Reject(() => CastleFragment.Parse(json.ToJsonString()));
        var source = Selection();
        Reject(() => source.CopySelection(new HashSet<int>{3}));
        Reject(() => source.CopySelection(new HashSet<int>()));
        var empty = """{"version":1,"source":"x","pauseDelay":100,"frames":[],"miscItems":[]}""";
        Reject(() => CastleFragment.Parse(empty));
        Reject(() => CastleFragment.Parse(new string(' ',32*1024*1024+1)));
        var largeTargetJson = JsonNode.Parse(CastleDocument.New().ToJson())!;
        largeTargetJson["retainedMetadata"] = new string('x',24*1024*1024);
        var largeFragmentJson = JsonNode.Parse(Wall().ToJson())!;
        largeFragmentJson["frames"]![0]!["retainedMetadata"] = new string('y',9*1024*1024);
        var largeTarget = CastleDocument.Parse(largeTargetJson.ToJsonString());
        var largeFragment = CastleFragment.Parse(largeFragmentJson.ToJsonString());
        AssertRejected(largeTarget,largeFragment,1,new(20,20),"JSON 超过 32 MiB");
    }
    internal static void Workspace(string root)
    {
        var lord = LordDocument.Load(Path.Combine(AppContext.BaseDirectory,"Samples/IndustryDemo.lordjson"));
        using var session = LordWorkspaceSession.Create(Path.Combine(root,"data"),"CopyPaste",lord,CastleDocument.New(),cacheRoot:Path.Combine(root,"cache"));
        var service = new WorkspaceCommitService(); service.Commit(session);
        var castle = (CastleDocument)session.OpenDocument(session.Resolve("lord/城堡蓝图.aivjson"));
        var fragment = Selection().CopySelection(new HashSet<int>{0,1,2},new HashSet<int>{0,1});
        castle.Paste(fragment,1,new(20,70));
        Assert(session.IsDirty && session.Snapshot.Files.Count(file => file.Path.EndsWith(".aivjson")) == 1,"Paste did not stage in the owning workspace.");
        session.Undo();
        Assert(CastleDocument.Load(session.Resolve("lord/城堡蓝图.aivjson")).Steps.Count == 1,"Workspace undo did not remove the entire paste.");
        session.Redo(); service.Commit(session);
        Assert(!session.IsDirty && CastleDocument.Load(Path.Combine(session.TargetDirectory,"城堡蓝图.aivjson")).Steps.Count == 4,"Saved paste missed objects.");
        string zip = Path.Combine(root,"copy.zip"); service.ExportZip(session.CaptureSnapshot(),zip);
        using var imported = LordWorkspaceSession.Import(Path.Combine(root,"import"),zip,Path.Combine(root,"imports"));
        var roundTrip = CastleDocument.Parse(imported.CaptureSnapshot().ReadText(imported.Snapshot.Files.Single(file => file.Path.EndsWith(".aivjson"))));
        Assert(roundTrip.Steps.Count == 4 && roundTrip.Markers.Count == 2 && roundTrip.ToGameData().Length > 0,"ZIP round-trip lost pasted steps or markers.");
        string checkpoint = Path.Combine(session.CacheDirectory,"workspace.json");
        Assert(JsonNode.Parse(File.ReadAllText(checkpoint))!["Version"]!.GetValue<int>() == LordWorkspaceSession.RecoveryFormatVersion,"New editor drafts were not marked with their recovery version.");
        string cache = session.CacheDirectory;
        session.Dispose();
        var legacy = JsonNode.Parse(File.ReadAllText(checkpoint))!;
        legacy["Version"] = 1;
        File.WriteAllText(checkpoint,legacy.ToJsonString());
        using (var recovered = LordWorkspaceSession.Recover(cache))
        {
            Assert(CastleDocument.Load(recovered.Resolve("lord/城堡蓝图.aivjson")).Steps.Count == 4,"Previous recovery format is no longer readable.");
            recovered.SetPendingState("legacy draft edited in preview9");
        }
        Assert(JsonNode.Parse(File.ReadAllText(checkpoint))!["Version"]!.GetValue<int>() == LordWorkspaceSession.RecoveryFormatVersion,"A legacy recovery checkpoint was not upgraded when edited.");
    }
    internal static void PreviewPerformance(string root)
    {
        var target = CastleDocument.Create(100,new[] { new CastleStep(61,[5544],false) }.Concat(
            Enumerable.Range(0,1000).Select(index => new CastleStep(25,[new CastleCell(1+index%98,1+index/98).Offset],false))),[]);
        var source = CastleDocument.Create(100,Enumerable.Range(0,200).Select(index => new CastleStep(25,[new CastleCell(10+index%50,80-index/50).Offset],false)),[]);
        var fragment = source.CopySelection(Enumerable.Range(0,200).ToHashSet());
        _ = target.PreviewPaste(fragment,1001,new(10,80));
        var elapsed = new List<double>();
        for (int index = 0; index < 8; index++)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var preview = target.PreviewPaste(fragment,1001,new(10,80));
            timer.Stop();
            Assert(preview.CanPaste && preview.Steps.Count == 200 && !target.IsDirty,"Repeated paste previews changed the target or lost steps.");
            elapsed.Add(timer.Elapsed.TotalMilliseconds);
        }
        elapsed.Sort();
        Console.WriteLine("INFO " + JsonSerializer.Serialize(new { blueprintPaste = new { targetSteps = 1001, copiedSteps = 200,
            medianMs = Math.Round(elapsed[elapsed.Count/2],2), maxMs = Math.Round(elapsed.Max(),2) } }));
    }
    internal static void PreviousRecoveryFormat(string root, string baseline)
    {
        var context = new System.Runtime.Loader.AssemblyLoadContext("previous-recovery-reader",isCollectible:true);
        try
        {
            var assembly = context.LoadFromAssemblyPath(Path.GetFullPath(baseline));
            string? version = assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute),false)
                .Cast<System.Reflection.AssemblyInformationalVersionAttribute>().SingleOrDefault()?.InformationalVersion;
            if (version?.StartsWith("0.2.0-preview.8+",StringComparison.Ordinal) != true) return;
            string fixture = Path.Combine(root,"recovery-compatibility");
            var lord = LordDocument.Load(Path.Combine(AppContext.BaseDirectory,"Samples/IndustryDemo.lordjson"));
            string cache;
            using (var session = LordWorkspaceSession.Create(Path.Combine(fixture,"data"),"Compatibility",lord,CastleDocument.New(),cacheRoot:Path.Combine(fixture,"cache")))
            { cache = session.CacheDirectory; session.SetPendingState("pending preview9 placement"); }
            var type = assembly.GetType("Nephren.Core.LordWorkspaceSession")!;
            int Offered() => ((System.Collections.IEnumerable)type.GetMethod("Recoverable")!.Invoke(null,[Path.Combine(fixture,"cache")])!).Cast<object>().Count();
            Assert(Offered() == 0,"Preview.8 offered an unsupported preview.9 draft for recovery.");
            try { type.GetMethod("Recover")!.Invoke(null,[cache]); throw new InvalidOperationException("Preview.8 accepted a preview.9 draft."); }
            catch (System.Reflection.TargetInvocationException error) when (error.InnerException is InvalidDataException) { }
            string path = Path.Combine(cache,"workspace.json");
            var checkpoint = JsonNode.Parse(File.ReadAllText(path))!; checkpoint["Version"] = 1;
            File.WriteAllText(path,checkpoint.ToJsonString());
            Assert(Offered() == 1,"Compatibility fixture did not exercise preview.8's real recovery reader.");
            Console.WriteLine("INFO Actual preview.8 reader rejected newer drafts and still offered the v1 compatibility fixture.");
        }
        finally { context.Unload(); }
    }
}
