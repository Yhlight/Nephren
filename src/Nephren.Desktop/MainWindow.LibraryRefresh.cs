using System.Windows.Media.Imaging;
using Nephren.Core;

namespace Nephren.Desktop;

public partial class MainWindow
{
    private List<LibraryEntry>? installedLibrary;
    private string? installedLibraryRoot;
    private CastleArtwork? installedArtwork;
    private bool installedTemplates;
    private readonly Dictionary<Guid, (string? Hash, BitmapSource? Image)> workspacePortraits = [];

    private BitmapSource? WorkspacePortrait(LordWorkspaceSession session)
    {
        string? hash = session.Snapshot.Files.FirstOrDefault(file => file.Path.Equals("lord/Avatar.png", StringComparison.OrdinalIgnoreCase))?.Hash;
        if (workspacePortraits.TryGetValue(session.Id, out var cached) && cached.Hash == hash) return cached.Image;
        using var timing = WorkflowTrace.Step("workspace-portrait-decode", session.Id);
        var image = CastleArtwork.CustomLordPortrait(session.Owner);
        workspacePortraits[session.Id] = (hash, image);
        return image;
    }
    private void RefreshLibraryView()
    {
        if (installedLibrary is null || installedLibraryRoot != deployment.DataDirectory || installedArtwork != castleArtwork || installedTemplates != TemplatesAvailable)
        { RefreshLibrary(); return; }
        using var timing = WorkflowTrace.Step("library-view-refresh");
        library = new(installedLibrary);
        foreach (var project in workbench.Sessions)
        {
            var opened = project.Workspace;
            if (opened.IsCustom)
            {
                int index = library.FindIndex(entry => entry.Local?.IsCustom == true && (string.Equals(entry.Local.Name, opened.OriginalName, StringComparison.OrdinalIgnoreCase) || SamePath(entry.Local.Directory, opened.Owner.Directory)));
                var current = new LibraryEntry(opened.Name, project.IsDirty ? "未保存" : "自定义", null, opened.Owner, WorkspacePortrait(opened));
                if (index >= 0) library[index] = current; else library.Add(current);
            }
            else library = library.Select(entry => entry.Identity?.Directory == opened.Name ? entry with { Local = opened.Owner } : entry).ToList();
        }
        foreach (var id in workspacePortraits.Keys.Where(id => !workbench.Sessions.Any(project => project.Id == id)).ToArray()) workspacePortraits.Remove(id);
        library = ArrangeLibrary(library);
        if (recoveryMode) RefreshRecoveryEntries();
        FilterLibrary(); UpdateLordProfile(); UpdateGameStatus(); UpdateState();
    }
}
