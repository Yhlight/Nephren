using System.IO;
using System.Text.Json;
using Nephren.Core;

namespace Nephren.Desktop.Workspaces;

public sealed class DocumentMaintenance(string root,Func<DocumentCacheProtection> protection)
{
    public DocumentCacheUsage Inspect()=>DocumentCacheStorage.Inspect(root,protection(),HasDraft);
    public StorageCleanupResult Clean(DocumentCacheUsage plan,IProgress<WorkspaceOperationProgress>? progress=null)
    {
        if(!ProjectEditSession.SameDirectory(plan.Root,root)) throw new IOException("文档缓存预览来源变化，请重新统计。");
        return DocumentCacheStorage.Clean(plan,protection(),HasDraft,progress);
    }
    private static bool HasDraft(string pending)
    {
        if(pending.Length==0) return false;
        try
        {
            using var json=JsonDocument.Parse(pending);
            if(json.RootElement.ValueKind!=JsonValueKind.Object || json.RootElement.EnumerateObject().Any(property=>property.Name is not ("Raw" or "Page" or "LordView" or "CastleView"))) return true;
            if(json.RootElement.EnumerateObject().Select(property=>property.Name).Distinct().Count()!=json.RootElement.EnumerateObject().Count()) return true;
            var draft=JsonSerializer.Deserialize<DocumentDraft>(pending);
            return draft?.Raw is not "" || !Enum.IsDefined(draft.Page);
        }
        catch(Exception error) when(error is JsonException or InvalidOperationException) { return true; }
    }
    public static DocumentCacheProtection Protection(string resumePath,IReadOnlyList<string> active,IReadOnlyList<string>? deferred=null)
    {
        var store=new WorkbenchResumeStore(resumePath);var state=store.Read();
        return new(active,state.Items.Where(item=>item.Cache is not null).Select(item=>item.Cache!).Concat(deferred ?? []).ToArray(),store.Error is not null);
    }
}
