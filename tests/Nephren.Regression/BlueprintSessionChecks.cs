using Nephren.Core;

internal static class BlueprintSessionChecks
{
    private static void Assert(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    private static CastleDocument Sample() => CastleDocument.Create(100,
        [new(61,[8050],false), new(110,[4040],false), new(25,[5050,5051],false), new(25,[5052],false)], [new(6,4040,0)]);
    private static void Reject(CastleDocument document, Action edit)
    {
        string before=document.ToJson(); bool undo=document.CanUndo;
        try { edit(); } catch (InvalidDataException error)
        {
            Assert(error.Message.Contains("锁定"), "The edit failed for a reason other than the layout lock.");
            Assert(document.ToJson()==before && document.CanUndo==undo,"A rejected locked edit changed content or history."); return;
        }
        throw new InvalidOperationException("A protected layout edit was accepted.");
    }
    internal static void Guards(string root)
    {
        var doc=Sample(); string initial=doc.ToJson();
        doc.SetLayoutLocks(new HashSet<int>{1,2},new HashSet<int>{0},true);
        Assert(!doc.IsDirty && !doc.CanUndo && doc.ToJson()==initial,"Locking changed game data or undo history.");
        Reject(doc,()=>doc.Translate(1,0,new HashSet<int>{1}));
        Reject(doc,()=>doc.Translate(1,0,markerIndexes:new HashSet<int>{0}));
        Reject(doc,()=>doc.Translate(1,0));
        Reject(doc,()=>doc.DeleteSelection(new HashSet<int>{1,3},new HashSet<int>{0}));
        Reject(doc,()=>doc.DeleteMarker(0));
        Reject(doc,()=>doc.DeleteSteps(new HashSet<int>{2},new HashSet<int>{5050}));
        Reject(doc,()=>doc.InsertSteps(4,[new(25,[5050],false)],new HashSet<int>{5050}));
        Reject(doc,()=>doc.MergeTiles(new(25,2,3)));
        var fragment=doc.CopySelection(new HashSet<int>{1},new HashSet<int>{0}).Normalize().Transform(CastleTransform.RotateRight);
        Reject(doc,()=>doc.TransformSelection(new HashSet<int>{1},new HashSet<int>{0},fragment,new(60,60)));
        doc.SetPauses(new HashSet<int>{1,2},true);
        Assert(doc.LockedSteps.SetEquals([1,2]) && doc.Steps[1].Pause,"Layout locks blocked pause edits.");
        doc.MoveSteps(new HashSet<int>{1},3,true);
        Assert(doc.LockedSteps.SetEquals([1,3]),"Reordering did not carry locks with objects.");
        doc.Undo(); doc.Undo(); Assert(doc.ToJson()==initial && doc.LockedSteps.SetEquals([1,2]),"Undo lost lock identities.");
    }
    internal static void Identities(string root)
    {
        var session=new CastleEditingSession(); var doc=Sample(); doc.UseEditingSession(session);
        string original=doc.ToJson(); doc.SetLayoutLocks(new HashSet<int>{1},new HashSet<int>{0},true);
        doc.InsertSteps(1,[new(110,[6060],false)]); string inserted=doc.ToJson();
        Assert(doc.LockedSteps.SetEquals([2]),"Insertion transferred a lock to the wrong step.");
        var rebound=CastleDocument.Parse(inserted); rebound.UseEditingSession(session);
        Assert(rebound.LockedSteps.SetEquals([2]) && rebound.LockedMarkers.SetEquals([0]),"Rebinding a cached file lost locks.");
        rebound=CastleDocument.Parse(original); rebound.UseEditingSession(session);
        Assert(rebound.LockedSteps.SetEquals([1]),"Workspace undo did not restore the original object identity.");
        var copy=rebound.CopySelection(new HashSet<int>{1},new HashSet<int>{0});
        rebound.Paste(copy,4,new(70,70));
        Assert(rebound.LockedSteps.SetEquals([1]) && rebound.LockedMarkers.SetEquals([0]),"Copies inherited layout locks.");
        rebound.ClearLayoutLocks(); rebound.Translate(1,0,new HashSet<int>{1});
        rebound.Undo(); Assert(rebound.LockedSteps.Count==0,"Undo resurrected a user-cleared lock.");
        rebound.Redo(); Assert(rebound.LockedSteps.Count==0,"Redo resurrected a user-cleared lock.");
    }
    internal static void Pauses(string root)
    {
        var doc=CastleDocument.Create(100,Enumerable.Range(0,51).Select(index=>new CastleStep(25,[2020+index],index<48)),[]);
        string original=doc.ToJson(); var chosen=new HashSet<int>{48,49};
        Assert(!doc.PreviewSetPauses(chosen,true).CanApply,"Batch preflight accepted pause overflow.");
        try { doc.SetPauses(chosen,true); throw new InvalidOperationException("Batch overflow accepted."); } catch(InvalidDataException) { }
        Assert(doc.ToJson()==original && !doc.CanUndo,"A rejected batch partially committed.");
        doc.SetPauses(new HashSet<int>{48},true); Assert(doc.Steps.Count(step=>step.Pause)==49,"Exact pause limit failed.");
        doc.SetPauses(new HashSet<int>{48},true); doc.Undo(); Assert(doc.ToJson()==original && !doc.CanUndo,"A no-op pause batch added an undo entry.");
        doc.SetPauses(new HashSet<int>{0,1,48},false); Assert(!doc.Steps[0].Pause && !doc.Steps[1].Pause,"Mixed batch clear failed.");
        doc.Undo(); Assert(doc.ToJson()==original,"Batch pause clear was not one undo.");
        var late=CastleDocument.Create(100,Enumerable.Repeat(new CastleStep(25,[2020],false),CastleDocument.LastPausableStep+1),[]);
        Assert(late.PreviewSetPauses(new HashSet<int>{CastleDocument.LastPausableStep-1},true).CanApply &&
            !late.PreviewSetPauses(new HashSet<int>{1,CastleDocument.LastPausableStep},true).CanApply,"Late pause boundary is off by one.");
        var damaged=CastleDocument.Create(100,Enumerable.Repeat(new CastleStep(25,[2020],true),50),[]);
        damaged.SetPauses(new HashSet<int>{0,1},false); Assert(damaged.Steps.Count(step=>step.Pause)==48,"Batch clear could not repair legacy overflow.");
    }
    internal static void Serialization(string root)
    {
        var doc=Sample(); string original=doc.ToJson(); short[] game=doc.ToGameData();
        doc.SetLayoutLocks(new HashSet<int>{0,1},new HashSet<int>{0},true);
        Assert(doc.ToJson()==original && game.SequenceEqual(doc.ToGameData()),"Locks leaked into a game format.");
        Assert(CastleDocument.Parse(doc.ToJson()).LockedSteps.Count==0 && CastleDocument.Parse(doc.CopySelection(new HashSet<int>{1}).ToJson()).LockedSteps.Count==0,
            "Opening saved game data or a fragment restored transient locks.");
        string path=Path.Combine(root,"locked.aivjson"); doc.Save(path);
        Assert(doc.LockedSteps.SetEquals([0,1]) && CastleDocument.Load(path).LockedSteps.Count==0,"Saving dropped active locks or serialized them.");
        var malformed=CastleDocument.Parse("{\"frames\":[null],\"miscItems\":[]}");
        try { malformed.SetLayoutLocks(new HashSet<int>{0},new HashSet<int>(),true); throw new InvalidOperationException("A malformed object was reported as protected."); } catch(InvalidDataException) { }
    }
}
