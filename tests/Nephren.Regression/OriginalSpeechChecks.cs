using Nephren.Core;

internal static class OriginalSpeechChecks
{
    private static void Assert(bool value,string message) { if(!value) throw new InvalidOperationException(message); }
    internal static string Folder(string root)=>Path.Combine(GameLibrary.GameDataDirectory(root),"StreamingAssets","EnglishSpeech","AI");
    private static void Clip(string root,int lord,string slot,byte[]? bytes=null)
    {
        Directory.CreateDirectory(Folder(root));File.WriteAllBytes(Path.Combine(Folder(root),OriginalSpeechLibrary.FileName(lord,slot)),bytes ?? Preview7Checks.Wave());
    }
    internal static void Mapping(string root)
    {
        Assert(OriginalSpeechLibrary.FileName(1,"ADD_PLAYER.wav")=="rt_add_player.wav" && OriginalSpeechLibrary.FileName(26,"ADD_PLAYER.wav")=="ba_add_player_01.wav" &&
            OriginalSpeechLibrary.FileName(25,"TAUNT1.wav")=="cr_taunt_01.wav" && OriginalSpeechLibrary.FileName(21,"TAUNT1.wav")=="cn_taunt_01.wav","Original speech identities followed display order or lost classic filenames.");
        Clip(root,1,"TAUNT1.wav");Clip(root,1,"NERV_PRE_SIEGE.wav");
        var library=new OriginalSpeechLibrary(root);var plan=library.Plan(1);
        Assert(plan.Clips.Count==32 && plan.Available==2 && plan.Clips.Single(clip=>clip.Slot=="REQUEST_GOODS.wav").Path is null,"Missing classic events were guessed or filled with unrelated audio.");
        Clip(root,1,"TAUNT2.wav");library.Refresh();Assert(library.Plan(1).Available==3,"Retry did not discover newly available clips.");
        try { OriginalSpeechLibrary.FileName(99,"TAUNT1.wav");throw new InvalidOperationException("Unknown identity accepted."); } catch(InvalidDataException) { }
        try { OriginalSpeechLibrary.FileName(1,"../outside.wav");throw new InvalidOperationException("Foreign slot accepted."); } catch(InvalidDataException) { }
    }
    internal static void Staging(string root)
    {
        string game=Path.Combine(root,"game");Clip(game,26,"TAUNT1.wav");Clip(game,26,"TAUNT2.wav",Preview7Checks.Wave(128));
        var library=new OriginalSpeechLibrary(game);var lord=LordDocument.Load(Path.Combine(AppContext.BaseDirectory,"Samples/IndustryDemo.lordjson"));
        using var work=LordWorkspaceSession.Create(Path.Combine(root,"data"),"Speech draft",lord,CastleDocument.New(),cacheRoot:Path.Combine(root,"workspaces"));
        byte[] original=Preview7Checks.Wave(256);work.PutFile("media/TAUNT1.wav",original);
        string text="TAUNT1 = \"keep subtitle\"\n";work.PutFile("media/text.txt",System.Text.Encoding.UTF8.GetBytes(text));
        int count=library.StageAsync(work,library.Plan(26),CustomLordMedia.Audio,false).GetAwaiter().GetResult();
        Assert(count==1 && File.ReadAllBytes(work.Resolve("media/TAUNT1.wav")).SequenceEqual(original) && File.Exists(work.Resolve("media/TAUNT2.wav")) &&
            File.ReadAllText(work.Resolve("media/text.txt"))==text && !Directory.Exists(work.TargetDirectory),"Reuse overwrote custom media/subtitles or installed before saving.");
        work.Undo();Assert(!File.Exists(work.Resolve("media/TAUNT2.wav")) && File.ReadAllBytes(work.Resolve("media/TAUNT1.wav")).SequenceEqual(original),"Batch reuse was not one undo operation.");
        library.StageAsync(work,library.Plan(26),["TAUNT1.wav"],true).GetAwaiter().GetResult();
        Assert(File.ReadAllBytes(work.Resolve("media/TAUNT1.wav")).SequenceEqual(Preview7Checks.Wave()),"Explicit single-event replacement did not use the selected original.");
    }
    internal static void Failure(string root)
    {
        string game=Path.Combine(root,"game");Clip(game,1,"TAUNT1.wav");Clip(game,1,"TAUNT2.wav",[1,2,3]);
        var library=new OriginalSpeechLibrary(game);using var work=LordWorkspaceSession.Create(Path.Combine(root,"data"),"Atomic speech",LordDocument.Load(Path.Combine(AppContext.BaseDirectory,"Samples/IndustryDemo.lordjson")),CastleDocument.New(),cacheRoot:Path.Combine(root,"workspaces"));
        var snapshot=work.Snapshot;string json=System.Text.Json.JsonSerializer.Serialize(snapshot.Files);
        try { library.StageAsync(work,library.Plan(1),CustomLordMedia.Audio,false).GetAwaiter().GetResult();throw new InvalidOperationException("Corrupt original audio was staged."); } catch(InvalidDataException) { }
        Assert(System.Text.Json.JsonSerializer.Serialize(work.Snapshot.Files)==json && !File.Exists(work.Resolve("media/TAUNT1.wav")),"Failed decoding partially modified the work.");
        var forged=new OriginalSpeechPlan(1,[new("TAUNT1.wav","rt_taunt_01.wav",Path.Combine(root,"outside.wav"))]);
        try { library.StageAsync(work,forged,["TAUNT1.wav"],true).GetAwaiter().GetResult();throw new InvalidOperationException("Forged original path was read."); } catch(InvalidDataException) { }
    }
    internal static void Tracing(string root)
    {
        _=root;using var trace=WorkflowTrace.Capture();Guid owner=Guid.NewGuid();
        Task.Run(()=>{using var step=WorkflowTrace.Step("async-write",owner);}).GetAwaiter().GetResult();
        using(var nested=WorkflowTrace.Capture()) { using(var step=WorkflowTrace.Step("inner")) { }Assert(nested.Records.Single().Phase=="inner","Nested trace lost its own events."); }
        try { using var step=WorkflowTrace.Step("failed",owner);throw new IOException("fixture"); } catch(IOException) { }
        Assert(trace.Records.Count==2 && trace.Records.All(timing=>timing.Target==owner && timing.Milliseconds>=0),"Tracing mixed nested owners or lost async/failure disposal.");
    }
}
