using System.Text.Json.Nodes;
using Nephren.Core;

internal static class BlueprintCreationChecks
{
    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    private static void Reject(Action action) { try { action(); } catch (InvalidDataException) { return; } throw new InvalidOperationException("Invalid creation data was accepted."); }
    private static CastleDocument Sample() => CastleDocument.Create(100, [new(61, [8050], false), new(54, [2030], false), new(25, [4040,4041,4042,4043], false), new(54,[2050],false)], [new(6,3030,0)]);
    internal static void Groups(string root)
    {
        var doc=Sample(); string original=doc.ToJson();
        var group=doc.AddObjectGroup("东门",new HashSet<int>{1,2},new HashSet<int>{0});
        doc.AddGuide(CastleGuideAxis.Vertical,50,true);
        Check(doc.IsDirty && doc.ToJson()==original,"Creation metadata changed game JSON or did not become dirty.");
        var restored=CastleDocument.Parse(doc.ToJson()); restored.AttachCompanion(doc.ExportCompanion()!);
        Check(restored.AnnotationProblem is null && restored.ObjectGroups.Single().Id==group && restored.Guides.Count==1,"Groups/guides did not round-trip through companion format 2.");
        doc.EditSelection(doc.CaptureSelection(new HashSet<int>(),new Dictionary<int,IReadOnlySet<int>>{[2]=new HashSet<int>{4041,4042}},new HashSet<int>()),CastleSelectionEdit.Split);
        Check(doc.ObjectGroups[0].Steps.Length==3,"Split wall lost group membership.");
        doc.Undo(); Check(doc.ObjectGroups[0].Steps.Length==2,"Undo did not restore group membership.");
        var fragment=doc.CopySelection(new HashSet<int>{1,2},new HashSet<int>{0});
        var pasted=doc.Paste(fragment,doc.Steps.Count,new(60,40));
        Check(doc.ObjectGroups.Count==2 && doc.ObjectGroups[1].Steps.All(id=>doc.FindStep(id)>=pasted.FirstStep),"Copy/paste did not create an independent named group.");
        doc.Undo(); Check(doc.ObjectGroups.Count==1,"Pasted group was not undone atomically.");
        var path=Path.Combine(root,"creation.aivjson"); doc.Save(path); var loaded=CastleDocument.Load(path);
        Check(loaded.ObjectGroups.Count==1 && loaded.Guides.Count==1,"Standalone save lost creation metadata.");
    }
    internal static void Arrays(string root)
    {
        var doc=CastleDocument.Create(100,[new(61,[8050],false),new(54,[2030],false)],[]); var fragment=doc.CopySelection(new HashSet<int>{1});
        var copies=fragment.Repeat(3,2,10,10); string before=doc.ToJson();
        var preview=doc.PreviewPaste(copies,doc.Steps.Count,copies.Origin);
        Check(preview.CanPaste && copies.StepCount==5 && doc.ToJson()==before,"Array preview mutated source or produced the wrong number of copies.");
        doc.Paste(copies,doc.Steps.Count,copies.Origin); Check(doc.Steps.Count==7,"Array did not paste all copies.");
        doc.Undo(); Check(doc.ToJson()==before,"Array undo was not atomic.");
        var overlap=fragment.Repeat(2,1,0,0); Check(!doc.PreviewPaste(overlap,doc.Steps.Count,overlap.Origin).CanPaste,"Overlapping array was accepted.");
    }
    internal static void Snapping(string root)
    {
        var snap=BlueprintSnapping.Snap(new(10,10,12,12),8,9,[new(Guid.NewGuid(),CastleGuideAxis.Vertical,20)],[],2);
        Check(snap.Dx==7 && snap.GuideX==20 && snap.Dy==9,"Reference snapping did not choose the closest integer-grid edge.");
    }
    internal static void Validation(string root)
    {
        var doc = Sample(); var group = doc.AddObjectGroup("完整建筑", new HashSet<int> { 1 }, new HashSet<int>());
        var mixed = doc.CaptureSelection(new HashSet<int> { 1 }, new Dictionary<int, IReadOnlySet<int>> { [2] = new HashSet<int> { 4041 } }, new HashSet<int>());
        Check(doc.CopySelection(mixed).Groups.Single().Name == "完整建筑", "Mixed partial copy omitted a fully selected object group.");
        string original = doc.ToJson(); var raw = JsonNode.Parse(original)!; raw["frames"]![1]!["extension"] = new JsonObject { ["value"] = 42 }; doc = CastleDocument.Parse(raw.ToJsonString());
        doc.AddObjectGroup("保留扩展", new HashSet<int> { 1 }, new HashSet<int>()); doc.AddGuide(CastleGuideAxis.Horizontal, 40, true);
        var repeated = doc.CopySelection(new HashSet<int> { 1 }).Repeat(2, 1, 12, 0);
        Check(repeated.ToJson().Contains("extension") && repeated.Groups.Count == 1, "Array stripped object extensions or group data.");
        var bad = JsonNode.Parse(repeated.ToJson())!; bad["groups"]![0]!["Steps"] = new JsonArray(999);
        Reject(() => CastleFragment.Parse(bad.ToJsonString()));
        bad = JsonNode.Parse(doc.ExportCompanion()!)!; bad["Groups"]![0]!["Steps"] = new JsonArray(Guid.NewGuid().ToString()); string opaque = bad.ToJsonString();
        var unbound = CastleDocument.Parse(doc.ToJson()); unbound.AttachCompanion(opaque);
        Check(unbound.AnnotationProblem is not null && unbound.ExportCompanion() == opaque && unbound.ObjectGroups.Count == 0, "Invalid memberships were silently rebound or discarded.");
        Reject(() => unbound.AddGuide(CastleGuideAxis.Vertical, 30));
        string before = doc.ToJson(); Reject(() => doc.Paste(repeated, doc.Steps.Count, new(97, 97)));
        Check(doc.ToJson() == before && doc.ObjectGroups.Count == 1, "Rejected array partially changed source or groups.");
        Reject(() => doc.AddGuide((CastleGuideAxis)99, 30)); Reject(() => doc.AddGuide(CastleGuideAxis.Vertical, 0));
        Reject(() => doc.AddObjectGroup("保留扩展", new HashSet<int> { 2 }, new HashSet<int>()));
        var prune = Sample(); prune.AddObjectGroup("只含建筑", new HashSet<int> { 1 }, new HashSet<int>());
        prune.EditSelection(prune.CaptureSelection(new HashSet<int> { 1 }, new Dictionary<int, IReadOnlySet<int>>(), new HashSet<int>()), CastleSelectionEdit.Delete);
        Check(prune.ObjectGroups.Count == 0, "Deleting the final member left a broken group."); prune.Undo(); Check(prune.ObjectGroups.Single().Steps.Length == 1, "Undo lost the pruned group.");

    }
}
