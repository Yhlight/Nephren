using System.Security.Cryptography;
using System.Text.Json;

namespace Nephren.Core;

public sealed partial class LordWorkspaceSession
{
    private sealed record EditorTransition(string Before,string After);
    private sealed record EditorHistoryEdge(int Index,string Before,string After);
    private sealed record EditorHistoryRecord(int Version,string Files,EditorHistoryEdge[] Edges);
    private const string EditorHistoryPrefix="editor-history-v1/";
    private readonly Dictionary<LordWorkspaceSnapshot,EditorTransition> editorHistory=new(ReferenceEqualityComparer.Instance);
    private string? editorHistoryPath;
    public bool CanUndoEditorState=>unstagedDocuments.Count==0 && revision>0 && editorHistory.ContainsKey(Current);
    public bool CanRedoEditorState=>unstagedDocuments.Count==0 && CanRedo && editorHistory.ContainsKey(history[revision+1]);
    public string? EditorHistoryNotice { get; private set; }

    private static string EditorFilesFingerprint(IEnumerable<LordWorkspaceSnapshot> states)=>Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(states.Select(state=>state.Files.OrderBy(file=>file.Path,StringComparer.Ordinal).ToArray()).ToArray())));

    private (RecoveryExtra[] Extras,string? Path) StageEditorHistory(LordWorkspaceSnapshot? next,EditorTransition? transition)
    {
        var states=next is null ? history.ToArray() : history.Take(revision+1).Append(next).TakeLast(65).ToArray();
        var edges=states.Select((state,index)=>(index,change:ReferenceEquals(state,next) ? transition : editorHistory.GetValueOrDefault(state)))
            .Where(item=>item.index>0 && item.change is not null).Select(item=>new EditorHistoryEdge(item.index,item.change!.Before,item.change.After)).ToArray();
        var extras=recoveryExtras.Where(extra=>extra.Path!=editorHistoryPath).ToList();
        if(edges.Length==0) return (extras.ToArray(),null);
        byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(new EditorHistoryRecord(1,EditorFilesFingerprint(states),edges));
        if(bytes.Length>32*1024*1024) throw new InvalidDataException("批量操作的输入历史超过 32 MiB，尚未接纳此操作；当前输入仍保留。");
        string hash=Convert.ToHexString(SHA256.HashData(bytes)),relative=EditorHistoryPrefix+hash+".json";
        foreach(string path in new[]{WorkspaceStorageService.Child(BlobDirectory,hash),WorkspaceStorageService.Child(System.IO.Path.Combine(CacheDirectory,"recovery-material"),relative)})
        {
            WorkspaceStorageService.CheckNoLinks(path);
            if(File.Exists(path)) { if(WorkspaceStorageService.HashFile(path)!=hash) throw new InvalidDataException("批量操作输入历史已损坏，原资料已保留。"); }
            else { Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);AtomicFile.WriteBytes(path,bytes); }
        }
        if(!extras.Any(extra=>extra.Path==relative)) extras.Add(new(relative,hash));
        return (extras.ToArray(),relative);
    }
    private void AcceptEditorHistory(RecoveryExtra[] extras,string? path)
    {
        string? old=editorHistoryPath;recoveryExtras=extras;editorHistoryPath=path;
        if(old is not null && old!=path && !extras.Any(extra=>extra.Path==old))
            try { string previous=WorkspaceStorageService.Child(System.IO.Path.Combine(CacheDirectory,"recovery-material"),old);WorkspaceStorageService.CheckNoLinks(previous);File.Delete(previous); }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException) { /* Unremoved evidence remains protected by the cache inventory. */ }
    }
    private void LoadEditorHistory()
    {
        string fingerprint=EditorFilesFingerprint(history);
        foreach(var extra in recoveryExtras.Where(extra=>extra.Path.StartsWith(EditorHistoryPrefix,StringComparison.Ordinal)))
        {
            string path=WorkspaceStorageService.Child(System.IO.Path.Combine(CacheDirectory,"recovery-material"),extra.Path);
            if(new FileInfo(path).Length>32*1024*1024 || WorkspaceStorageService.HashFile(path)!=extra.Hash) throw new InvalidDataException("批量操作输入历史损坏，原记录已保留。");
            var record=JsonSerializer.Deserialize<EditorHistoryRecord>(File.ReadAllText(path)) ?? throw new InvalidDataException("批量操作输入历史无法读取。");
            if(record.Version!=1) throw new InvalidDataException("批量操作输入历史版本尚不支持，原记录已保留。");
            if(record.Files!=fingerprint) { EditorHistoryNotice="部分输入历史与文件历史不匹配，已保留原始资料；未将其用于撤销。";continue; }
            if(editorHistoryPath is not null || record.Edges is not { Length:>0 and <=64 } || record.Edges.Any(edge=>edge is null) || record.Edges.Select(edge=>edge.Index).Distinct().Count()!=record.Edges.Length ||
                record.Edges.Any(edge=>edge.Index<=0 || edge.Index>=history.Count || edge.Before is null || edge.After is null)) throw new InvalidDataException("批量操作输入历史的边界无效。");
            foreach(var edge in record.Edges) editorHistory[history[edge.Index]]=new(edge.Before,edge.After);
            editorHistoryPath=extra.Path;
        }
    }
    private void PruneEditorHistory()
    {
        var retained=history.ToHashSet(ReferenceEqualityComparer.Instance);
        foreach(var state in editorHistory.Keys.Where(state=>!retained.Contains(state)).ToArray()) editorHistory.Remove(state);
    }
}
