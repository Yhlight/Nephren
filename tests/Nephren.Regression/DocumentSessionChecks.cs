using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Nephren.Core;

internal static class DocumentSessionChecks
{
    private static void Assert(bool value,string message) { if(!value) throw new InvalidOperationException(message); }
    internal static void History(string root)
    {
        string source=Path.Combine(root,"蓝图.aivjson"); var doc=CastleDocument.New(); doc.Save(source);
        doc.InsertSteps(1,[new CastleStep(25,[2020],false)]); doc.AddStage("草稿阶段",0,1); doc.Undo();
        string current=doc.ToJson();
        string cache=Path.Combine(root,"cache");
        using(var store=new DocumentSessionStore(cache)) store.Write(doc,"raw brush input");
        using(var store=new DocumentSessionStore(cache))
        {
            var restored=store.Read(); var castle=(CastleDocument)restored.Document;
            Assert(castle.FilePath==source && castle.ToJson()==current && castle.CanUndo && castle.CanRedo && restored.Pending=="raw brush input","Document recovery lost source, history or raw input.");
            castle.Redo(); Assert(castle.Stages.Single().Name=="草稿阶段","Document recovery lost companion history."); castle.Save(source);
            Assert(CastleDocument.Load(source).Stages.Single().Name=="草稿阶段","Restored companion did not save atomically.");
            castle.Undo(); Assert(castle.Stages.Count==0 && castle.SourceChanged()==false,"Saved baseline did not survive undo.");
            File.WriteAllText(CastleDocument.CompanionPath(source),"external");
            Assert(castle.SourceChanged(),"Recovered companion baseline did not detect external changes.");
            try { castle.Save(source); throw new InvalidOperationException("Recovered document overwrote an external companion."); } catch(IOException) { }
            Assert(File.ReadAllText(CastleDocument.CompanionPath(source))=="external","External companion changed after blocked save.");
        }
    }
    internal static void Protection(string root)
    {
        string cache=Path.Combine(root,"cache");
        using(var store=new DocumentSessionStore(cache))
        {
            store.Write(LordDocument.Load(Path.Combine(AppContext.BaseDirectory,"Samples/IndustryDemo.lordjson")));
            try { using var second=new DocumentSessionStore(cache); throw new InvalidOperationException("A document cache acquired two writer leases."); } catch(IOException) { }
        }
        string path=Path.Combine(cache,"document.json"), original=File.ReadAllText(path);
        var metadata=JsonNode.Parse(original)!.AsObject(); metadata["Version"]=999; File.WriteAllText(path,metadata.ToJsonString());
        using(var store=new DocumentSessionStore(cache))
        { try { store.Read(); throw new InvalidOperationException("Future document recovery was accepted."); } catch(InvalidDataException) { } }
        Assert(JsonNode.Parse(File.ReadAllText(path))!["Version"]!.GetValue<int>()==999,"Reading changed a future recovery record.");
        File.WriteAllText(path,original); string block=Directory.GetFiles(Path.Combine(cache,"blobs")).First(); File.WriteAllText(block,"corrupt");
        using(var store=new DocumentSessionStore(cache))
        { try { store.Read(); throw new InvalidOperationException("A damaged document blob was accepted."); } catch(InvalidDataException) { } }
    }
    internal static void Bounded(string root)
    {
        var doc=LordDocument.Load(Path.Combine(AppContext.BaseDirectory,"Samples/IndustryDemo.lordjson"));
        using var store=new DocumentSessionStore(Path.Combine(root,"cache"));
        var field=LordSchema.Fields.Single(field=>field.Id=="lord_hps_percent");
        for(int index=0;index<85;index++) { doc.Set(field,100+index); store.Write(doc,"pending "+index); }
        Assert(Directory.GetFiles(Path.Combine(root,"cache","blobs")).Length<=68,"Document cache retained orphan history or raw-input blocks.");
        var restored=store.Read(); Assert(((LordDocument)restored.Document).Value(field.Id)==184 && restored.Pending=="pending 84","Bounded cache lost the current revision.");
        restored.Document.DiscardChanges(); Assert(!restored.Document.IsDirty && ((LordDocument)restored.Document).Value(field.Id)==100,"Discard did not restore the original saved baseline.");
        string statePath=Path.Combine(root,"state.json"); var stateStore=new ConfigurationStore(statePath,null,null,false); var state=stateStore.Load();
        for(int index=0;index<30;index++) state=stateStore.Save(state,new JsonObject { ["Active"]=index });
        Assert(!Directory.Exists(stateStore.BackupDirectory),"Transient workbench updates created unlimited configuration backups.");
    }
}
