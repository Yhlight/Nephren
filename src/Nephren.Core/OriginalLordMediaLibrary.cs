using System.Text;

namespace Nephren.Core;

public sealed record OriginalLordMediaPlan(OriginalSpeechPlan Speech,IReadOnlyList<OriginalSpeechClip> Expressions,
    IReadOnlyDictionary<string,string> Subtitles,string Locale)
{
    public int Videos=>Expressions.Count(clip=>clip.Available);
}

/// <summary>Maps the installation's original media into the custom lord's supported slots.</summary>
public sealed class OriginalLordMediaLibrary(OriginalSpeechLibrary speech)
{
    // Internal lord IDs, not skirmish display order. The first four have no loose WebM expressions.
    private static readonly string[] VideoNames=["bad_soldier","","","","","saladin","bad_arab","sultan","richard","fred","philip","vizir","emir","nazir","sheriff","ma","abbot","jewel","sentinel","nomad","kahin","canary","trader","sergeant","lioness","crocodile","baldwin","bullseye","surgeon","baibars"];
    public OriginalSpeechLibrary Speech=>speech;
    public static string? VideoName(int lord,string slot)
    {
        if(lord is <0 or >29 || !CustomLordMedia.Video.Contains(slot,StringComparer.Ordinal)) throw new InvalidDataException("原版表情身份或槽位无效。");
        if(lord is >=1 and <=4) return null;
        string mood=Path.GetFileNameWithoutExtension(slot);
        if(lord==0) return "bad_soldier_"+(mood=="sad" ? "nevous" : "taunt")+".webm";
        if(lord is >=5 and <=16)
            mood=mood switch { "neutral"=>"natural","sad"=>"nervous","happy"=>lord==16 ? "confident" : lord is 5 or 8 ? "taunting" : "taunt",
                _=>lord is 6 or 7 or 8 or 9 or 10 or 14 ? "anger" : "angry" };
        return VideoNames[lord]+"_"+mood+".webm";
    }
    public OriginalLordMediaPlan Plan(int lord)
    {
        var audio=speech.Plan(lord);
        string videoRoot=Path.Combine(GameLibrary.GameDataDirectory(speech.SourceKey),"Assets","GUI","Video","Lords");
        var videos=CustomLordMedia.Video.Select(slot=>
        {
            string? name=VideoName(lord,slot);string? path=name is null ? null : Path.Combine(videoRoot,name);
            return new OriginalSpeechClip(slot,name ?? "",path is not null && File.Exists(path) ? path : null);
        }).ToArray();
        string textPath=Path.Combine(speech.SourceKey,"Assets","Text","crusader.txt");
        WorkspaceStorageService.CheckNoLinks(textPath);
        using var stream=new FileStream(textPath,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(stream.Length>16*1024*1024) throw new InvalidDataException("原版字幕库超出大小上限。");
        using var reader=new StreamReader(stream,new UTF8Encoding(false,true),detectEncodingFromByteOrderMarks:true);
        string text=reader.ReadToEnd();var lines=text.Replace("\r\n","\n",StringComparison.Ordinal).Split('\n');
        bool started=false;int section=0;var entries=new List<string>();
        foreach(string line in lines)
        {
            if(line.Equals(">>TEXTSTART",StringComparison.OrdinalIgnoreCase)) { started=true;continue; }
            if(!started || line.Length==0) continue;
            if(line.StartsWith(">>",StringComparison.Ordinal)) { section++;continue; }
            if(section==222) entries.Add(line);
        }
        if(entries.Count!=30*34) throw new InvalidDataException("此游戏版本的原版字幕表无法识别，尚未替换任何媒体。");
        int block=lord==0 ? 29 : lord-1;
        var subtitles=CustomLordMedia.Subtitles.Select((tag,index)=>(tag,index))
            .ToDictionary(item=>item.tag,item=>entries[block*34+item.index+1+(item.index>=19 ? 3 : 0)].Replace("\\n"," ",StringComparison.Ordinal));
        foreach(var pair in subtitles) _=CustomLordMedia.SetText("",pair.Key,pair.Value);
        return new(audio,videos,subtitles,lines[0].Trim('\uFEFF'));
    }
    private byte[] ReadVideo(int lord,OriginalSpeechClip clip)
    {
        string? name=VideoName(lord,clip.Slot);
        string expected=Path.Combine(GameLibrary.GameDataDirectory(speech.SourceKey),"Assets","GUI","Video","Lords",name ?? "");
        if(name is null || clip.FileName!=name || clip.Path!=expected) throw new InvalidDataException("原版表情来源不一致，请重新读取。");
        WorkspaceStorageService.CheckNoLinks(expected);
        using var stream=new FileStream(expected,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(stream.Length>CustomLordMedia.MaxAssetBytes) throw new InvalidDataException("原版表情超过大小上限。");
        byte[] bytes=new byte[checked((int)stream.Length)];stream.ReadExactly(bytes);CustomLordMedia.ValidateAsset(clip.Slot,bytes);return bytes;
    }
    public async Task ApplyAsync(LordWorkspaceSession workspace,OriginalLordMediaPlan plan,IProgress<WorkspaceOperationProgress>? progress=null,Func<string,string>? transformPending=null)
    {
        if(!workspace.IsCustom) throw new InvalidOperationException("请选择自定义领主作品。");
        // Read every planned file before staging; disappearance/corruption must not leave a partial application.
        var payload=await Task.Run(()=>
        {
            var files=new Dictionary<string,byte[]?>(StringComparer.OrdinalIgnoreCase);long total=0;
            foreach(var slot in CustomLordMedia.Audio)
            {
                var clip=plan.Speech.Clips.Single(clip=>clip.Slot==slot);
                Add(slot,clip.Available ? speech.Read(clip) : null);
            }
            foreach(var slot in CustomLordMedia.Video)
            {
                var clip=plan.Expressions.Single(clip=>clip.Slot==slot);
                Add(slot,clip.Available ? ReadVideo(plan.Speech.Lord,clip) : null);
            }
            string text=workspace.WorkingDeployment.ReadMediaText(workspace.Name);
            foreach(string tag in CustomLordMedia.Subtitles) text=CustomLordMedia.SetText(text,tag,plan.Subtitles[tag]);
            byte[] textBytes=Encoding.UTF8.GetBytes(text);CustomLordMedia.ValidateAsset("text.txt",textBytes);
            Add("text.txt",textBytes);return files;
            void Add(string slot,byte[]? bytes)
            { total+=bytes?.Length ?? 0;if(total>256L*1024*1024) throw new InvalidDataException("原版领主媒体合计超过 256 MiB，尚未应用。");files.Add("media/"+slot,bytes); }
        });
        await workspace.PutFileSetAsync(payload,progress,transformPending);
    }
    public static Task ClearSpeechAsync(LordWorkspaceSession workspace,IProgress<WorkspaceOperationProgress>? progress=null)
    {
        if(!workspace.IsCustom) throw new InvalidOperationException("请选择自定义领主作品。");
        var files=workspace.Snapshot.Files.Where(file=>file.Path.StartsWith("media/",StringComparison.OrdinalIgnoreCase) && CustomLordMedia.Audio.Contains(file.Path[6..],StringComparer.OrdinalIgnoreCase))
            .ToDictionary(file=>file.Path,_=>(byte[]?)null,StringComparer.OrdinalIgnoreCase);
        return workspace.PutFileSetAsync(files,progress);
    }
}
