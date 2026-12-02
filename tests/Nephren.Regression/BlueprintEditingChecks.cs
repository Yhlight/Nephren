using System.Text.Json.Nodes;
using Nephren.Core;

internal static class BlueprintEditingChecks
{
    private static void Assert(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static void Reject(Action action) { try { action(); } catch (InvalidDataException) { return; } throw new InvalidOperationException("Invalid blueprint edit was accepted."); }
    private static CastleDocument Sample() => CastleDocument.Parse("""
        {"pauseDelayAmount":100,"frames":[
        {"itemType":61,"tilePositionOfsets":[8050],"shouldPause":false},
        {"itemType":144,"tilePositionOfsets":[5030],"shouldPause":true,"extra":{"keep":"gate"}},
        {"itemType":25,"tilePositionOfsets":[5040,5041,5042],"shouldPause":false},
        {"itemType":185,"tilePositionOfsets":[4040],"shouldPause":false},
        {"itemType":184,"tilePositionOfsets":[3940],"shouldPause":false},
        {"itemType":110,"tilePositionOfsets":[4030],"shouldPause":false}],
        "miscItems":[{"itemType":6,"positionOfset":4031,"number":7,"extra":"marker"}]}
        """);
    internal static void Ordering(string root)
    {
        var document = Sample(); string original = document.ToJson();
        var map = document.MoveSteps(new HashSet<int> { 1, 4 }, 5, true);
        Assert(map[1] == 4 && map[4] == 5 && document.Steps[4].Type == 144 && document.Steps[5].Type == 184, "Batch move did not preserve relative order or target semantics.");
        Assert(document.ToJson().Contains("gate") && document.Steps[4].Pause, "Batch move lost frame metadata.");
        document.Undo(); Assert(document.ToJson() == original, "Batch move was not one undo operation."); document.Redo();
        document.MoveSteps(new HashSet<int> { 4, 5 }, 1, false); Assert(document.Steps[1].Type == 144 && document.Steps[2].Type == 184, "Moving a block backwards failed.");
        string before = document.ToJson(); document.MoveSteps(new HashSet<int> { 1, 2 }, 2, true); Assert(before == document.ToJson(), "Moving to a selected target changed the document.");
        Reject(() => document.MoveSteps(new HashSet<int> { 0 }, 4, true));
        Reject(() => document.MoveSteps(new HashSet<int> { 2 }, 0, false));
        var connected = CastleDocument.Create(100, [new(61,[8050],false),new(52,[4010],false),new(52,[4015],false),new(52,[4020],false)], []);
        Reject(() => connected.MoveSteps(new HashSet<int> { 2 }, 3, true));
        Assert(connected.Steps[2].Offsets[0] == 4015, "Connectivity failure partly changed the document.");
        var late = CastleDocument.Create(100, Enumerable.Range(0,32767).Select(index => new CastleStep(index == 0 ? 61 : 25,[5050],index == 1)), []);
        Reject(() => late.MoveSteps(new HashSet<int> { 1 },32766,true));
        Assert(late.Steps[1].Pause, "Pause boundary failure changed the sequence.");
    }
    internal static void Transforms(string root)
    {
        var document = Sample(); var selected = new HashSet<int> { 1,2,3,4,5 }; var markers = new HashSet<int> { 0 };
        var fragment = document.CopySelection(selected, markers).Normalize(); string normalized = fragment.ToJson();
        foreach (int unused in Enumerable.Range(0,4)) fragment = fragment.Transform(CastleTransform.RotateRight);
        Assert(JsonNode.DeepEquals(JsonNode.Parse(normalized),JsonNode.Parse(fragment.ToJson())), "Four rotations did not restore all coordinates and gate types.");
        foreach (var operation in new[] { CastleTransform.MirrorHorizontal, CastleTransform.MirrorVertical })
            Assert(JsonNode.DeepEquals(JsonNode.Parse(normalized),JsonNode.Parse(fragment.Transform(operation).Transform(operation).ToJson())), "Two mirrors did not restore the fragment.");
        var rotated = fragment.Transform(CastleTransform.RotateRight);
        var rotatedData = CastleDocument.Parse(rotated.ToJson());
        Assert(rotatedData.Steps[0].Type == 145 && rotatedData.Steps[2].Type == 185 && rotatedData.Steps[3].Type == 184, "Gate orientation or stair heights changed incorrectly.");
        var target = new CastleCell(15,60); string original = document.ToJson();
        Assert(document.PreviewTransform(selected, markers, rotated, target).CanPaste, "Valid selection transform was rejected.");
        document.TransformSelection(selected, markers, rotated,target);
        Assert(document.Markers[0].Number == 7 && document.Steps[1].Pause && document.ToJson().Contains("marker") && document.ToJson().Contains("gate"), "Transform lost marker identities or raw metadata.");
        document.Undo(); Assert(document.ToJson() == original,"Transform was not one undo.");
        Reject(() => document.TransformSelection(selected, markers,rotated,new(97,2))); Assert(document.ToJson() == original,"Rejected transform changed the document.");
        var reserved = CastleDocument.Create(100,[new(88,[5050],false),new(110,[4050],false)],[]);
        var guild = reserved.CopySelection(new HashSet<int> { 0 }).Normalize().Transform(CastleTransform.MirrorVertical);
        Assert(!reserved.PreviewTransform(new HashSet<int> { 0 },new HashSet<int>(),guild,new(50,47)).CanPaste,"Fixed guild rally area overlap was ignored.");
        var unknown = CastleDocument.Create(100,[new(999,[5050],false)],[]).CopySelection(new HashSet<int> {0}); Reject(() => unknown.Transform(CastleTransform.RotateRight));
        var edges = CastleDocument.Create(100,[new(25,[9801,9701,9601,9501],false)],[]).CopySelection(new HashSet<int> {0}).Normalize().Transform(CastleTransform.RotateRight);
        Assert(edges.StepCount == 1,"Near-boundary fragments cannot enter rotation preview.");
    }
    internal static void Library(string root)
    {
        var library = new CastleFragmentLibrary(Path.Combine(root,"片段 库")); var fragment = Sample().CopySelection(new HashSet<int> {1,2},new HashSet<int> {0});
        var first = library.Add("门楼组合",fragment); var same = library.Add("门楼组合",fragment);
        Assert(first.Id != same.Id && library.List().Count == 2,"Duplicate names replaced a library item.");
        string shared = Path.Combine(root,"分享" + CastleFragmentLibrary.Extension); library.Export(first,shared);
        var imported = library.Import(shared); Assert(imported.Id != first.Id && imported.Fragment.ToJson() == fragment.ToJson(),"Sharing lost raw fragment data.");
        var reopened = new CastleFragmentLibrary(library.DirectoryPath); Assert(reopened.List().Count == 3,"Restart lost saved fragments.");
        var renamed = reopened.Rename(imported,"新名称"); Assert(renamed.Id == imported.Id && reopened.List().Any(item => item.Name == "新名称"),"Rename lost identity.");
        reopened.Delete(renamed); Assert(reopened.List().Count == 2,"Delete removed the wrong item.");
        string broken = Path.Combine(root,"broken"+CastleFragmentLibrary.Extension); File.WriteAllText(broken,"{bad"); Reject(() => reopened.Import(broken));
        File.WriteAllText(Path.Combine(library.DirectoryPath,Guid.NewGuid().ToString("N")+CastleFragmentLibrary.Extension),"{bad");
        Assert(reopened.List().Count == 2 && reopened.ReadProblems.Count == 1,"One damaged library file hid healthy items.");
        Reject(() => reopened.Add(" ",fragment));
    }
}
