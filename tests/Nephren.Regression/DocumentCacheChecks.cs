using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Nephren.Core;

internal static class DocumentCacheChecks
{
    private static void Assert(bool value,string message) { if(!value) throw new InvalidOperationException(message); }
    private static string Cache(string root,GameDocument doc,string pending="")
    {
        string path=Path.Combine(root,"documents",Guid.NewGuid().ToString("N"));
        using(var store=new DocumentSessionStore(path)) store.Write(doc,pending);
        File.SetLastWriteTimeUtc(Path.Combine(path,"document.json"),DateTime.UtcNow.AddDays(-10));return path;
    }
    private static string Orphan(string path,string content)
    {
        byte[] bytes=Encoding.UTF8.GetBytes(content);string file=Path.Combine(path,"blobs",Convert.ToHexString(SHA256.HashData(bytes)));File.WriteAllBytes(file,bytes);return file;
    }
    private static LordDocument Source(string root)
    {
        string path=Path.Combine(root,"Source.lordjson");File.Copy(Path.Combine(AppContext.BaseDirectory,"Samples/IndustryDemo.lordjson"),path,true);return LordDocument.Load(path);
    }
    internal static void Retention(string root)
    {
        var doc=Source(root);string clean=Cache(root,doc),resume=Cache(root,doc),draft=Cache(root,doc,"raw incomplete field"),unsaved=Cache(root,CastleDocument.New());
        doc.Set(LordSchema.Fields.Single(field=>field.Id=="lord_hps_percent"),190);doc.Undo();string history=Cache(root,doc);
        string orphan=Orphan(draft,"unreachable content");string source=File.ReadAllText(doc.FilePath!);
        var protect=new DocumentCacheProtection([],[resume]);string cacheRoot=Path.Combine(root,"documents");
        var plan=DocumentCacheStorage.Inspect(cacheRoot,protect);
        Assert(plan.Entries.Single(entry=>entry.Directory==clean).CanDelete && !plan.Entries.Single(entry=>entry.Directory==resume).CanDelete && !plan.Entries.Single(entry=>entry.Directory==history).CanDelete,"Clean, referenced or undo history caches had the wrong retention status.");
        Assert(plan.Entries.Single(entry=>entry.Directory==draft).ReclaimableBytes==new FileInfo(orphan).Length,"Orphan estimate included live raw/history data.");
        Assert(!plan.Entries.Single(entry=>entry.Directory==unsaved).CanDelete,"A never-saved new document was offered for deletion.");
        var result=DocumentCacheStorage.Clean(plan,protect);
        Assert(result.ReclaimedBytes==plan.ReclaimableBytes && !Directory.Exists(clean) && Directory.Exists(resume) && !File.Exists(orphan) && File.ReadAllText(doc.FilePath!)==source,"Collection did not match its plan or changed source files.");
        using(var store=new DocumentSessionStore(draft)) Assert(store.Read().Pending=="raw incomplete field","Collecting orphan blocks lost the raw draft.");
        using(var store=new DocumentSessionStore(history)) { var saved=store.Read().Document;Assert(saved.CanRedo,"Collection removed redo history.");saved.Redo();Assert(((LordDocument)saved).Value("lord_hps_percent")==190,"Redo content was not retained."); }
    }
    internal static void Protection(string root)
    {
        var doc=Source(root);string future=Cache(root,doc),damaged=Cache(root,doc),unknown=Cache(root,doc),unrecognized=Path.Combine(root,"documents","foreign");
        Directory.CreateDirectory(unrecognized);File.WriteAllText(Path.Combine(unrecognized,"input"),"keep");
        string metadata=Path.Combine(future,"document.json");var values=JsonNode.Parse(File.ReadAllText(metadata))!;values["Version"]=999;File.WriteAllText(metadata,values.ToJsonString());
        string blob=Directory.GetFiles(Path.Combine(damaged,"blobs")).First();File.WriteAllText(blob,"corrupt");
        File.WriteAllText(Path.Combine(unknown,"notes.txt"),"user material");
        string before=string.Join("|",Directory.GetFiles(Path.Combine(root,"documents"),"*",SearchOption.AllDirectories).Order().Select(path=>path+":"+Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))));
        var plan=DocumentCacheStorage.Inspect(Path.Combine(root,"documents"),new([],[]));
        Assert(plan.ReclaimableBytes==0 && plan.Entries.All(entry=>!entry.CanDelete && entry.Status.Contains("保护")),"Future, damaged or unknown caches were offered for deletion.");
        DocumentCacheStorage.Clean(plan,new([],[]));
        string after=string.Join("|",Directory.GetFiles(Path.Combine(root,"documents"),"*",SearchOption.AllDirectories).Order().Select(path=>path+":"+Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))));
        Assert(before==after,"Inspection or collection rewrote protected evidence.");
        string normal=Cache(root,doc);var all=DocumentCacheStorage.Inspect(Path.Combine(root,"documents"),new([],[],true));
        Assert(all.ReclaimableBytes==0 && Directory.Exists(normal),"Unreadable resume record did not protect independent caches.");
    }
    internal static void Revalidation(string root)
    {
        var doc=Source(root);string directory=Cache(root,doc),cacheRoot=Path.Combine(root,"documents");var protection=new DocumentCacheProtection([],[]);
        var plan=DocumentCacheStorage.Inspect(cacheRoot,protection);
        using(var lease=new DocumentSessionStore(directory))
        {
            var result=DocumentCacheStorage.Clean(plan,protection);
            Assert(result.ReclaimedBytes==0 && result.Protected.Count==1 && Directory.Exists(directory),"A lease acquired after preview did not block collection.");
        }
        var referenced=DocumentCacheStorage.Clean(plan,new([],[directory+Path.DirectorySeparatorChar]));
        Assert(referenced.ReclaimedBytes==0 && Directory.Exists(directory),"New resume reference did not block whole-cache deletion.");
        Orphan(directory,"written after preview");
        var stale=DocumentCacheStorage.Clean(plan,protection);Assert(stale.ReclaimedBytes==0 && stale.Protected.Any(message=>message.Contains("变化")),"Stale inventory was deleted.");
        var refreshed=DocumentCacheStorage.Inspect(cacheRoot,protection);var active=DocumentCacheStorage.Clean(refreshed,new([directory],[]));
        Assert(active.ReclaimedBytes==0 && Directory.Exists(directory),"Active memory references were not protected.");
        DocumentCacheStorage.Clean(refreshed,protection);Assert(!Directory.Exists(directory),"Refreshed verified unreferenced cache could not be collected.");
    }
}
