using System.IO;
using Nephren.Core;

namespace Nephren.Desktop.Workspaces;

public abstract record LibraryResource;
public sealed record LocalDocumentResource(string Path) : LibraryResource;
public abstract record GameResource(LordIdentity Identity) : LibraryResource;
public sealed record OriginalLordResource(LordIdentity Lord) : GameResource(Lord);
public sealed record OriginalBehaviorResource(LordIdentity Lord) : GameResource(Lord);
public sealed record OriginalCastleResource(CastleTemplate Template) : GameResource(GameLibrary.Lords[Template.Lord - 1]);
public enum TemplateLoadState { NotLoaded, Loading, Ready, Failed, Unavailable }
public sealed record TemplateSnapshot(GameResource Resource, TemplateLoadState State, string? Json = null, string? Error = null);

public interface IGameTemplateSource
{
    string SourceKey { get; }
    Task<string> ReadAsync(GameResource resource);
    void Invalidate(GameResource resource) { }
}

/// <summary>Shared immutable source text. Neither browsing nor retrying creates an editing document.</summary>
public sealed class TemplateCatalog(IGameTemplateSource source)
{
    private readonly Dictionary<GameResource, Task<TemplateSnapshot>> cache = [];
    public string SourceKey => source.SourceKey;
    public TemplateSnapshot Peek(GameResource resource) => cache.TryGetValue(resource, out var pending)
        ? pending.IsCompletedSuccessfully ? pending.Result : pending.IsFaulted ? new(resource, TemplateLoadState.Failed, Error: pending.Exception?.GetBaseException().Message) : new(resource, TemplateLoadState.Loading)
        : new(resource, TemplateLoadState.NotLoaded);
    public Task<TemplateSnapshot> ReadAsync(GameResource resource, bool retry = false)
    {
        if (retry) { cache.Remove(resource); source.Invalidate(resource); }
        if (cache.TryGetValue(resource, out var existing)) return existing;
        var result = Read(resource);
        cache[resource] = result;
        // Keep source caches bounded; open preview sessions retain their own immutable snapshots.
        foreach (var oldest in cache.Keys.ToArray())
        {
            if (cache.Count <= 64) break;
            if (oldest != resource && cache.TryGetValue(oldest, out var entry) && entry.IsCompleted) cache.Remove(oldest);
        }
        return result;
    }
    private async Task<TemplateSnapshot> Read(GameResource resource)
    {
        try
        {
            string text = await source.ReadAsync(resource);
            if (resource is OriginalBehaviorResource) _ = LordDocument.Parse(text);
            else if (resource is OriginalCastleResource) _ = CastleDocument.Parse(text);
            else throw new InvalidDataException("请选择行为或城堡模板。");
            return new(resource, TemplateLoadState.Ready, text);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception or NotSupportedException)
        { return new(resource, TemplateLoadState.Failed, Error: error.Message); }
    }
}

public sealed class TemplatePreviewSession(GameResource resource, TemplateCatalog catalog)
{
    public Guid Id { get; } = Guid.NewGuid();
    public GameResource Resource { get; } = resource;
    public TemplateCatalog Catalog { get; } = catalog;
    public LordIdentity Identity => Resource.Identity;
    public WorkspacePage Page { get; set; } = resource is OriginalBehaviorResource ? WorkspacePage.Behavior
        : resource is OriginalCastleResource ? WorkspacePage.Castle : WorkspacePage.Overview;
    public CastleTemplate SelectedCastle { get; set; } = resource is OriginalCastleResource castle ? castle.Template : GameLibrary.Templates(resource.Identity).First();
    public TemplateSnapshot? Behavior { get; set; }
    public TemplateSnapshot? Castle { get; set; }
    public Guid? CopyTarget { get; set; }
    public LordViewState? LordView { get; set; }
    public Dictionary<CastleTemplate, CastleViewState> CastleViews { get; } = [];
    public long Revision { get; set; }
    public bool Closed { get; set; }
    public string Label => Identity.Name + (Resource is OriginalBehaviorResource ? " · 默认行为" : Resource is OriginalCastleResource initial ? " · " + initial.Template.Name : " · 原版资料");
}

public sealed record LordViewContext(string Name, LordIdentity? Identity, bool IsCustom, bool HasLocalBehavior,
    TemplateLoadState DefaultBehavior, string SourceDescription);

public static class LordContextResolver
{
    public static LordViewContext Resolve(LocalLord owner, bool hasLocalBehavior, bool gameAvailable, TemplateLoadState state = TemplateLoadState.NotLoaded)
    {
        var identity = owner.IsCustom ? null : GameLibrary.Lords.FirstOrDefault(lord => lord.Directory.Equals(owner.Name, StringComparison.OrdinalIgnoreCase));
        var availability = gameAvailable ? state : TemplateLoadState.Unavailable;
        string description = owner.IsCustom ? "自定义作品" : hasLocalBehavior ? "本地扩展行为；身份和媒体沿用原版"
            : availability switch
            {
                TemplateLoadState.Unavailable => "未连接游戏，原版默认行为尚未读取；本地未覆盖行为",
                TemplateLoadState.Failed => "原版默认行为读取失败；本地未覆盖行为，可重新读取或检查游戏连接",
                TemplateLoadState.Loading => "正在读取原版默认行为；本地未覆盖行为",
                TemplateLoadState.Ready => "使用原版默认行为；本地未覆盖行为",
                _ => "使用原版默认行为（尚未载入）；本地未覆盖行为"
            };
        return new(identity?.Name ?? owner.Name, identity, owner.IsCustom, hasLocalBehavior, availability, description);
    }
}
