using System.Text;
using Nephren.Core;

internal static class OriginalMediaChecks
{
    private static void Assert(bool value,string message) { if(!value) throw new InvalidOperationException(message); }
    private static OriginalLordMediaLibrary Fixture(string root)
    {
        string audio=OriginalSpeechChecks.Folder(root);Directory.CreateDirectory(audio);
        File.WriteAllBytes(Path.Combine(audio,OriginalSpeechLibrary.FileName(26,"TAUNT1.wav")),Preview7Checks.Wave());
        string videos=Path.Combine(GameLibrary.GameDataDirectory(root),"Assets/GUI/Video/Lords");Directory.CreateDirectory(videos);
        foreach(string slot in CustomLordMedia.Video) File.WriteAllBytes(Path.Combine(videos,OriginalLordMediaLibrary.VideoName(26,slot)!),Video());
        string text=Path.Combine(root,"Assets/Text/crusader.txt");Directory.CreateDirectory(Path.GetDirectoryName(text)!);
        var lines=new List<string>{"zhCN",">>TEXTSTART"};
        for(int section=1;section<=222;section++)
        { lines.Add(">>"+section+"-----");lines.AddRange(section==222 ? Enumerable.Range(0,1020).Select(index=>"字幕 "+index) : ["text"]); }
        File.WriteAllLines(text,lines);return new(new(root));
    }
    internal static byte[] Video()=>[0x1A,0x45,0xDF,0xA3,..new byte[28]];
    internal static void Apply(string root)
    {
        var library=Fixture(Path.Combine(root,"game"));var plan=library.Plan(26);
        Assert(plan.Videos==4 && plan.Subtitles["TAUNT1"]=="字幕 851" && plan.Subtitles["ABOUT2SIEGE"]=="字幕 873" && library.Plan(1).Videos==0,
            "Original media lost subtitle holes, internal identities or explicit unavailable expressions.");
        Assert(OriginalLordMediaLibrary.VideoName(16,"happy.webm")=="abbot_confident.webm" && OriginalLordMediaLibrary.VideoName(5,"happy.webm")=="saladin_taunting.webm","Classic expression aliases were guessed incorrectly.");
        using var work=LordWorkspaceSession.Create(Path.Combine(root,"data"),"Media",LordDocument.Load(Path.Combine(AppContext.BaseDirectory,"Samples/IndustryDemo.lordjson")),CastleDocument.New(),cacheRoot:Path.Combine(root,"cache"));
        work.PutFile("media/TAUNT2.wav",Preview7Checks.Wave(128));work.PutFile("media/angry.webm",Video());
        string text="NICKNAME1 = \"Keep title\"\nUNKNOWN = keep\nTAUNT1 = \"old\"\n";work.PutFile("media/text.txt",Encoding.UTF8.GetBytes(text));
        work.SetPendingState("old pending");library.ApplyAsync(work,plan,transformPending:old=>old+" transformed").GetAwaiter().GetResult();
        Assert(!File.Exists(work.Resolve("media/TAUNT2.wav")) && File.Exists(work.Resolve("media/TAUNT1.wav")) &&
            CustomLordMedia.Video.All(slot=>File.Exists(work.Resolve("media/"+slot))) && CustomLordMedia.GetText(File.ReadAllText(work.Resolve("media/text.txt")),"TAUNT1")=="字幕 851" &&
            File.ReadAllText(work.Resolve("media/text.txt")).Contains("UNKNOWN = keep") && work.PendingState=="old pending transformed" && !Directory.Exists(work.TargetDirectory),"Apply mixed old media, installed implicitly or lost unrelated text.");
        work.Undo();Assert(File.Exists(work.Resolve("media/TAUNT2.wav")) && !File.Exists(work.Resolve("media/TAUNT1.wav")) && File.ReadAllText(work.Resolve("media/text.txt"))==text,"Apply was not one media undo.");
        work.Redo();string savedText=File.ReadAllText(work.Resolve("media/text.txt"));
        OriginalLordMediaLibrary.ClearSpeechAsync(work).GetAwaiter().GetResult();
        Assert(!File.Exists(work.Resolve("media/TAUNT1.wav")) && File.Exists(work.Resolve("media/angry.webm")) && File.ReadAllText(work.Resolve("media/text.txt"))==savedText,"Clear speech removed subtitles or expressions.");
        work.Undo();Assert(File.Exists(work.Resolve("media/TAUNT1.wav")),"Clear speech was not one undo.");
    }
    internal static void Failure(string root)
    {
        string game=Path.Combine(root,"game");var library=Fixture(game);var plan=library.Plan(26);
        using var work=LordWorkspaceSession.Create(Path.Combine(root,"data"),"Failure",LordDocument.Load(Path.Combine(AppContext.BaseDirectory,"Samples/IndustryDemo.lordjson")),CastleDocument.New(),cacheRoot:Path.Combine(root,"cache"));
        work.SetPendingState("retain raw");
        File.WriteAllBytes(plan.Expressions[^1].Path!,[1,2,3]);
        try { library.ApplyAsync(work,plan,transformPending:_=>"discard").GetAwaiter().GetResult();throw new InvalidOperationException("Bad video accepted."); } catch(InvalidDataException) { }
        Assert(work.PendingState=="retain raw" && work.Snapshot.Files.All(file=>!file.Path.StartsWith("media/")),"Failed media validation changed drafts or staged a partial batch.");
        File.WriteAllBytes(plan.Expressions[^1].Path!,Video());
        try { library.ApplyAsync(work,plan,transformPending:_=>throw new IOException("pending failure")).GetAwaiter().GetResult();throw new InvalidOperationException("Bad pending transform accepted."); } catch(IOException) { }
        Assert(work.PendingState=="retain raw" && work.Snapshot.Files.All(file=>!file.Path.StartsWith("media/")),"Pending transform failure changed files.");
        using(var locked=new FileStream(Path.Combine(work.CacheDirectory,"workspace.json"),FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            try { library.ApplyAsync(work,plan,transformPending:_=>"discard").GetAwaiter().GetResult();throw new InvalidOperationException("Locked checkpoint accepted."); } catch(Exception error) when(error is IOException or UnauthorizedAccessException) { }
        }
        Assert(work.PendingState=="retain raw" && work.Snapshot.Files.All(file=>!file.Path.StartsWith("media/")) && !File.Exists(work.Resolve("media/TAUNT1.wav")),"Checkpoint failure lost old pending state or left partial files.");
        File.WriteAllText(Path.Combine(game,"Assets/Text/crusader.txt"),"en\n>>TEXTSTART\n>>1\nbad");
        try { library.Plan(26);throw new InvalidOperationException("Unknown text layout accepted."); } catch(InvalidDataException) { }
    }
    internal static void Checkpoint(string root)
    {
        using var store=new DocumentSessionStore(Path.Combine(root,"cache"));
        var document=LordDocument.Load(Path.Combine(AppContext.BaseDirectory,"Samples/IndustryDemo.lordjson"));
        store.Write(document,"raw");string path=Path.Combine(store.DirectoryPath,"document.json");
        DateTime marker=DateTime.UtcNow.AddHours(-1);File.SetLastWriteTimeUtc(path,marker);
        using(var trace=WorkflowTrace.Capture())
        {
            store.Write(document,"raw");Assert(File.GetLastWriteTimeUtc(path)==marker && trace.Records.Any(step=>step.Phase=="document-checkpoint-unchanged"),"Unchanged durable checkpoint rewrote metadata.");
        }
        store.Write(document,"new raw");Assert(store.Read().Pending=="new raw" && File.GetLastWriteTimeUtc(path)!=marker,"Changed raw input was skipped.");
        File.WriteAllText(path,"external");store.Write(document,"new raw");Assert(store.Read().Pending=="new raw","Changed external checkpoint was incorrectly skipped.");
        using var checkpoint=System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
        string retainedHash=checkpoint.RootElement.GetProperty("History")[0].GetProperty("Data").GetString()!;
        string blob=Path.Combine(store.DirectoryPath,"blobs",retainedHash);File.WriteAllBytes(blob,[1]);
        try { store.Write(document,"new raw");throw new InvalidOperationException("Corrupt unchanged content skipped validation."); } catch(InvalidDataException) { }
        byte[] metadata=File.ReadAllBytes(path);
        try { store.Write(document,"different raw");throw new InvalidOperationException("Changed pending input skipped corrupt live-block validation."); } catch(InvalidDataException) { }
        Assert(File.ReadAllBytes(path).SequenceEqual(metadata),"A changed checkpoint accepted corrupt retained content.");
        using var retained=new DocumentSessionStore(Path.Combine(root,"reference-cache"));
        var references=Enumerable.Range(0,48).Select(_=>WriteEqualPending(retained,document)).ToArray();
        GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
        Assert(references.Count(reference=>reference.IsAlive)<=1,"Unchanged checkpoints retained separately allocated copies of the same raw text.");
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference WriteEqualPending(DocumentSessionStore store,GameDocument document)
    {
        string raw=new("same pending text".ToCharArray());store.Write(document,raw);return new(raw);
    }
}
