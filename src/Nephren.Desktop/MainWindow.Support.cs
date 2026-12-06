using System.IO;
using System.Reflection;
using System.Windows;
using Nephren.Core;

namespace Nephren.Desktop;

public partial class MainWindow
{
    private SupportContext SupportContext(SettingsWindow? draft = null)
    {
        string? converter = draft is null ? ffmpegPath : draft.FfmpegPath;
        string? configured = draft is null ? configuredGamePath : draft.GamePath;
        string? game = draft is null ? gamePath ?? configuredGamePath : draft.GamePath;
        var request = new EnvironmentRequest(game,draft?.DataDirectory ?? deployment.DataDirectory,
            Path.GetDirectoryName(settingsPath)!,WorkspaceCacheRoot,VoiceImport.FindFfmpeg(converter),draft?.WorkOffline ?? workOffline,converter,configured);
        return new(typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown",
            request,settingsPath,DiagnosticLog.Sink?.DirectoryPath ?? Path.Combine(Path.GetDirectoryName(settingsPath)!,"logs"),AppContext.BaseDirectory,draft is not null);
    }
    private async void SupportClick(object sender, RoutedEventArgs e) => await ShowSupportAsync("start");
    private string CurrentShortcutPage => CastleTab.IsChecked == true ? "blueprint" : LordTab.IsChecked == true ? "behavior" : AssetsTab.IsChecked == true ? "assets" : "overview";
    internal IReadOnlyDictionary<string, string>? CurrentBlueprintShortcuts => CastlePane.EditorPreferences.Shortcuts;
    private void ShortcutsClick(object sender, RoutedEventArgs e) => Run(() => ShortcutReference.Show(this, CurrentShortcutPage));
    private void FeatureGuideClick(object sender, RoutedEventArgs e) => Run(() => FeatureGuide.Show(this, CurrentShortcutPage));
    private async void EnvironmentClick(object sender, RoutedEventArgs e) => await ShowSupportAsync("environment");
    private async Task ShowSupportAsync(string section)
    {
        if (loading || OperationWindow.IsBusy || WorkspaceMessageBox.IsShowing) return;
        try
        {
            while (true)
            {
                var dialog = new SupportWindow(SupportContext(),section);
                if (DialogOwner.IsVisible) dialog.Owner = DialogOwner;
                if (dialog.ShowDialog() != true || dialog.Command is null) return;
                if (dialog.Command.StartsWith("settings:",StringComparison.Ordinal))
                {
                    await ShowSettingsAsync(dialog.Command[9..]); section = "environment"; continue;
                }
                if (dialog.Command == "sample") await RunAsync(OpenDemoWorkspace);
                else if (dialog.Command == "recovery") await ShowRecoveryAsync();
                else if (dialog.Command == "configuration") ShowConfiguration(DialogOwner);
                else if (dialog.Command == "open") await RunAsync(OpenDialog);
                else if (dialog.Command == "new-lord") NewLordClick(this,EventArgs.Empty);
                return;
            }
        }
        catch (Exception error) { ShowError(error); }
    }
    private void SettingsSupport(Window owner)
    {
        var settings = (SettingsWindow)owner;
        var help = new SupportWindow(SupportContext(settings),"environment",allowStart:false) { Owner = owner };
        if (help.ShowDialog() == true && help.Command?.StartsWith("settings:",StringComparison.Ordinal) == true)
            settings.FocusSection(help.Command[9..]);
    }
    private Task OpenDemoWorkspace()
    {
        string directory = Path.Combine(AppContext.BaseDirectory,"samples");
        var behavior = LordDocument.Load(Path.Combine(directory,"IndustryDemo.lordjson"));
        var blueprint = CastleDocument.Load(Path.Combine(directory,"IndustryDemo.aivjson"));
        if (workspace is null && (!ConfirmDiscard(lord) || !ConfirmDiscard(castle))) return Task.CompletedTask;
        string name = "产业示例";
        var names = deployment.Installed().Select(owner=>owner.Name).Concat(workbench.Sessions.Select(project=>project.Workspace.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (int index = 2; names.Contains(name); index++) name = "产业示例 " + index;
        var session = LordWorkspaceSession.Create(deployment.DataDirectory,name,behavior,blueprint,cacheRoot:WorkspaceCacheRoot);
        AdoptWorkspace(session);
        Status.Text = "已创建示例作品 · "+name;
        return Task.CompletedTask;
    }
}
