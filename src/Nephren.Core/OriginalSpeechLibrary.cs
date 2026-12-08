namespace Nephren.Core;

public sealed record OriginalSpeechClip(string Slot,string FileName,string? Path)
{
    public bool Available=>Path is not null;
}
public sealed record OriginalSpeechPlan(int Lord,IReadOnlyList<OriginalSpeechClip> Clips)
{
    public int Available=>Clips.Count(clip=>clip.Available);
}

/// <summary>English AI speech shipped in the user's installation. No audio is bundled with the editor.</summary>
public sealed class OriginalSpeechLibrary
{
    private static readonly string[] Prefixes=["all","rt","sn","pg","wf","sa","ca","su","ri","fr","ph","wa","em","ni","sh","ma","ab","je","se","no","ka","cn","tr","sg","li","cr","ba","bu","sr","sb"];
    private static readonly IReadOnlyDictionary<string,string> Events=new Dictionary<string,string>
    {
        ["TAUNT1"]="taunt_01",["TAUNT2"]="taunt_02",["TAUNT3"]="taunt_03",["TAUNT4"]="taunt_04",
        ["ANGRY_SIEGE_LOST"]="anger_01",["ANGRY_CASTLE_DAMAGED"]="anger_02",["DEFEAT"]="plead_01",
        ["NERV_PRE_SIEGE"]="nervous_01",["NERV_WEAK"]="nervous_02",["VICTORY_GOOD"]="vict_01",["VICTORY_HARASS"]="vict_02",
        ["KILL_PLAYER"]="vict_03",["KILL_NPC"]="vict_04",["REQUEST_GOODS"]="req_01",["THANK_GOODS"]="thanks_01",
        ["DIE_ALLY"]="ally_death_01",["CONGRATS_ON_KILL"]="congrats_01",["BOAST_OF_KILL"]="boast_01",
        ["ALLY_NEED_HELP"]="help_01",["ABOUT2SIEGE"]="siege_01",["CANT_ATTACK"]="noattack_01",["WONT_ATTACK"]="noattack_02",
        ["CANT_HELP"]="nohelp_01",["WONT_HELP"]="nohelp_02",["NOT_SENDING_GOODS"]="notsent_01",["SENT_GOODS"]="sent_01",
        ["TEAM_WINNING"]="team_winning_01",["TEAM_LOSING"]="team_losing_01",["WILL_SEND_TROOPS"]="helpsent_01",["WILL_ATTACK_ENEMY"]="willattack_01",
        ["ADD_PLAYER"]="add_player_01",["KICK_PLAYER"]="kick_player_01"
    };
    private readonly string root;
    private Lazy<IReadOnlyDictionary<string,string>> files;
    public string SourceKey { get; }
    public string Language=>"英语";
    public OriginalSpeechLibrary(string gameDirectory)
    {
        SourceKey=Path.GetFullPath(gameDirectory);
        root=Path.Combine(GameLibrary.GameDataDirectory(SourceKey),"StreamingAssets","EnglishSpeech","AI");
        files=new(Index);
    }
    public static string FileName(int lord,string slot)
    {
        if(lord<0 || lord>=Prefixes.Length || !CustomLordMedia.Audio.Contains(slot,StringComparer.Ordinal)) throw new InvalidDataException("原版语音身份或事件无效。");
        string tag=Path.GetFileNameWithoutExtension(slot),suffix=Events[tag];
        if(lord<=4 && tag is "NERV_PRE_SIEGE" or "NERV_WEAK") suffix=tag=="NERV_PRE_SIEGE" ? "plead_02" : "plead_03";
        if(lord is >=1 and <=4 && tag is "ADD_PLAYER" or "KICK_PLAYER") suffix=tag=="ADD_PLAYER" ? "add_player" : "kick_player";
        return Prefixes[lord]+"_"+suffix+".wav";
    }
    private IReadOnlyDictionary<string,string> Index()
    {
        if(!Directory.Exists(root)) throw new DirectoryNotFoundException("此游戏安装未提供可读取的英语领主语音。");
        WorkspaceStorageService.CheckNoLinks(root);
        var options=new EnumerationOptions { RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint };
        return Directory.EnumerateFiles(root,"*.wav",options).GroupBy(Path.GetFileName,StringComparer.OrdinalIgnoreCase)
            .Where(group=>group.Count()==1).ToDictionary(group=>group.Key!,group=>group.Single(),StringComparer.OrdinalIgnoreCase);
    }
    public OriginalSpeechPlan Plan(int lord)=>new(lord,CustomLordMedia.Audio.Select(slot=>
    {
        string name=FileName(lord,slot);string? path=files.Value.GetValueOrDefault(name);
        return new OriginalSpeechClip(slot,name,path is not null && File.Exists(path) ? path : null);
    }).ToArray());
    public void Refresh()=>files=new(Index);
    public byte[] Read(OriginalSpeechClip clip)
    {
        if(clip.Path is null || !files.Value.TryGetValue(clip.FileName,out string? path) || path!=clip.Path) throw new InvalidDataException("语音来源无效，请重新选择原版领主。");
        WorkspaceStorageService.CheckNoLinks(path);
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(stream.Length>CustomLordMedia.MaxAssetBytes) throw new InvalidDataException("原版语音超过大小上限。");
        byte[] bytes=new byte[checked((int)stream.Length)];stream.ReadExactly(bytes);
        CustomLordMedia.ValidateAsset(clip.Slot,bytes,requireStandardWave:true);return bytes;
    }
    public async Task<int> StageAsync(LordWorkspaceSession workspace,OriginalSpeechPlan plan,IReadOnlyList<string> slots,bool overwrite,IProgress<WorkspaceOperationProgress>? progress=null)
    {
        if(!workspace.IsCustom || slots.Count==0 || slots.Distinct(StringComparer.Ordinal).Count()!=slots.Count) throw new InvalidOperationException("请选择自定义领主的有效语音事件。");
        var before=workspace.Snapshot;
        var selected=slots.Select(slot=>plan.Clips.SingleOrDefault(clip=>clip.Slot==slot && clip.FileName==FileName(plan.Lord,slot)) ?? throw new InvalidDataException("语音计划与事件不一致。")).ToArray();
        var existing=workspace.Snapshot.Files.Select(file=>file.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var payload=await Task.Run(()=>
        {
            var result=new Dictionary<string,byte[]>();long total=0;
            foreach(var clip in selected)
            {
                if(!clip.Available) continue;
                string relative="media/"+clip.Slot;
                if(!overwrite && existing.Contains(relative)) continue;
                byte[] bytes=Read(clip);total+=bytes.Length;
                if(total>256L*1024*1024) throw new InvalidDataException("所选语音总量过大，请分批复用。");
                result.Add(relative,bytes);
            }
            return result;
        });
        if(!ReferenceEquals(before,workspace.Snapshot) || !overwrite && payload.Keys.Any(path=>workspace.Snapshot.Files.Any(file=>file.Path.Equals(path,StringComparison.OrdinalIgnoreCase))))
            throw new IOException("目标语音在读取期间发生变化，请重试。");
        if(payload.Count>0) await workspace.PutFilesAsync(payload,progress);
        return payload.Count;
    }
}
