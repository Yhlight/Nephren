using System.IO;
using Nephren.Core;
using Nephren.Desktop.Workspaces;

namespace Nephren.Desktop;

internal sealed class InstalledTemplateSource(string gameDirectory) : IGameTemplateSource
{
    private Task<IReadOnlyList<string>>? defaults;
    private readonly SemaphoreSlim castles = new(1, 1);
    public string SourceKey { get; } = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameDirectory));
    public void Invalidate(GameResource resource) { if (resource is OriginalBehaviorResource) defaults = null; }
    public async Task<string> ReadAsync(GameResource resource)
    {
        if (resource is OriginalBehaviorResource behavior)
        {
            try
            {
                var data = await (defaults ??= App.ReadGameLords(SourceKey));
                if (data.Count != GameLibrary.Lords.Count) throw new InvalidDataException("游戏默认行为数量与领主库不符。");
                return data[behavior.Identity.Id - 1];
            }
            catch { defaults = null; throw; }
        }
        if (resource is not OriginalCastleResource castle) throw new InvalidDataException("请选择具体模板。");
        await castles.WaitAsync();
        try
        {
            return await Task.Run(() => { using var reader = new GameTemplates(SourceKey); return reader.Castle(castle.Template).ToJson(); });
        }
        finally { castles.Release(); }
    }
}
