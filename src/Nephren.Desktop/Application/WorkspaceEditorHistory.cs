using System.IO;
using System.Text.Json.Nodes;

namespace Nephren.Desktop.Workspaces;

/// <summary>Undo the input entries changed by a command, retaining unrelated edits made later.</summary>
public static class WorkspaceEditorHistory
{
    public static string Merge(string current,string from,string to)
    {
        if(from==to) return current;
        JsonObject Read(string value)=>value.Length==0 ? new JsonObject { ["Editors"]=new JsonObject() } : JsonNode.Parse(value) as JsonObject ?? throw new InvalidDataException("无法读取操作的输入历史，原始资料已保留。");
        var root=Read(current);var before=Read(from);var after=Read(to);
        JsonObject Editors(JsonObject value)=>value["Editors"] as JsonObject ?? throw new InvalidDataException("操作输入历史缺少文件归属。");
        var target=Editors(root);var source=Editors(before);var destination=Editors(after);
        foreach(string file in source.Select(pair=>pair.Key).Union(destination.Select(pair=>pair.Key)).ToArray())
        {
            string? a=source[file]?.GetValue<string>(),b=destination[file]?.GetValue<string>();
            if(a==b) continue;
            JsonObject Draft(string? value)=>string.IsNullOrEmpty(value) ? new JsonObject { ["Fields"]=new JsonArray(),["Media"]=new JsonArray() } : JsonNode.Parse(value) as JsonObject ?? throw new InvalidDataException("文件输入历史无法读取。");
            var old=Draft(a);var next=Draft(b);var active=Draft(target[file]?.GetValue<string>());
            foreach(string group in new[]{"Fields","Media"})
            {
                JsonArray Values(JsonObject value)=>value[group] as JsonArray ?? throw new InvalidDataException("输入历史缺少字段或媒体列表。");
                string Key(JsonNode? entry)=>group=="Media" ? entry?["Tag"]?.GetValue<string>() ?? throw new InvalidDataException("字幕输入历史缺少事件。")
                    : (entry?["Id"]?.GetValue<string>() ?? throw new InvalidDataException("字段输入历史缺少名称。"))+":"+entry?["Index"]?.ToJsonString();
                Dictionary<string,JsonNode?> Index(JsonArray array)
                { var result=new Dictionary<string,JsonNode?>();foreach(var entry in array) if(!result.TryAdd(Key(entry),entry)) throw new InvalidDataException("输入历史存在重复条目。");return result; }
                var previous=Index(Values(old));var desired=Index(Values(next));var values=Values(active);_=Index(values);
                foreach(string key in previous.Keys.Union(desired.Keys))
                {
                    if(JsonNode.DeepEquals(previous.GetValueOrDefault(key),desired.GetValueOrDefault(key))) continue;
                    for(int i=values.Count-1;i>=0;i--) if(Key(values[i])==key) values.RemoveAt(i);
                    if(desired.GetValueOrDefault(key) is { } replacement) values.Add(replacement.DeepClone());
                }
            }
            if(((JsonArray)active["Fields"]!).Count==0 && ((JsonArray)active["Media"]!).Count==0 && active.Count==2) target.Remove(file);
            else target[file]=active.ToJsonString();
        }
        return target.Count==0 ? "" : root.ToJsonString();
    }
}
