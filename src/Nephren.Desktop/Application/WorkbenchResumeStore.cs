using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nephren.Core;

namespace Nephren.Desktop.Workspaces;

public sealed record WorkbenchResumeItem(Guid Id,string Kind,string? Cache=null,string? Source=null,string? Data=null,
    string? Name=null,bool Custom=true,WorkspacePage Page=WorkspacePage.Overview,int Castle=0);
public sealed record WorkbenchResume(IReadOnlyList<WorkbenchResumeItem> Items,Guid? Active);

/// <summary>Small independent UI state; game/config/recovery formats are not migrated.</summary>
public sealed class WorkbenchResumeStore
{
    private readonly ConfigurationStore store;
    private ConfigurationState state;
    private string? signature;
    public string? Error { get; private set; }
    public WorkbenchResumeStore(string path)
    {
        store=new(path,null,Validate,keepBackups:false); state=store.Load();
        if(!state.CanWrite) Error=state.Message;
    }
    private static void Validate(JsonObject values)
    {
        if(values["WorkbenchFormat"] is { } version && (version is not JsonValue number || !number.TryGetValue<int>(out int format) || format!=1)) throw new InvalidDataException("工作区标签记录需要兼容版本，原记录已保护。");
        if(values["Items"] is JsonArray items && items.Count>512) throw new InvalidDataException("工作区标签数量超过恢复上限。");
    }
    public WorkbenchResume Read()
    {
        if(state.Values is null) return new([],null);
        try
        {
            var items=state.Values["Items"]?.Deserialize<WorkbenchResumeItem[]>() ?? [];
            if(items.Any(item=>item is null || item.Id==Guid.Empty || !Enum.IsDefined(item.Page)) || items.Select(item=>item.Id).Distinct().Count()!=items.Length)
                throw new InvalidDataException("工作区标签身份无效。");
            return new(items,state.Values["Active"]?.Deserialize<Guid?>());
        }
        catch(Exception error) when(error is JsonException or InvalidDataException or InvalidOperationException)
        { Error=error.Message; return new([],null); }
    }
    public void Save(WorkbenchResume resume)
    {
        if(Error is not null) throw new IOException(Error);
        string next=JsonSerializer.Serialize(resume);
        if(next==signature) return;
        try
        {
            state=store.Save(state,new JsonObject { ["WorkbenchFormat"]=1,["Items"]=JsonSerializer.SerializeToNode(resume.Items),["Active"]=JsonSerializer.SerializeToNode(resume.Active) });
            signature=next;
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or InvalidDataException)
        { Error=error.Message; throw; }
    }
}
