using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Nephren.Core;
using Nephren.Desktop.Workspaces;
using System.Windows.Media.Imaging;

namespace Nephren.Desktop;

internal sealed record OverviewFile(string Name, string Kind, string Status, string Path, string Destination);
internal sealed record WorkspaceFileAction(string Command, string Path);

public partial class WorkspaceOverview : UserControl
{
    internal event EventHandler<string>? Command;
    internal event EventHandler<WorkspaceFileAction>? FileCommand;
    public WorkspaceOverview()
    {
        InitializeComponent();
        Files.ContextMenu = new ContextMenu();
        Files.PreviewMouseRightButtonDown += (_, e) => ContextActions.SelectRow(Files, e);
        Files.ContextMenuOpening += (_, e) => { if (!ContextActions.HasRowContext(Files, e) || !BuildFileContextMenu()) { Files.ContextMenu.Items.Clear(); e.Handled = true; } };
    }

    internal bool BuildFileContextMenu()
    {
        Files.ContextMenu.Items.Clear();
        if (Files.SelectedItem is not OverviewFile file) return false;
        ContextActions.FileMenu(Files.ContextMenu, command => FileCommand?.Invoke(this, new(command, file.Path)),
            file.Path.EndsWith(".aivjson", StringComparison.OrdinalIgnoreCase), Directory.Exists(Path.GetDirectoryName(file.Destination)));
        return true;
    }

    internal void ShowWorkspace(LordWorkspaceSession? session, bool hasStandalone, LordViewContext? context = null, BitmapSource? portrait = null)
    {
        Empty.Visibility = session is null ? Visibility.Visible : Visibility.Collapsed;
        ContentPane.Visibility = session is not null ? Visibility.Visible : Visibility.Collapsed;
        if (session is null) return;
        NameLabel.Text = context?.Name ?? session.Name;
        ViewDefaultBehavior.Visibility = context?.Identity is not null ? Visibility.Visible : Visibility.Collapsed;
        ViewDefaultBehavior.IsEnabled = context?.DefaultBehavior != TemplateLoadState.Unavailable;
        ViewDefaultBehavior.ToolTip = context?.SourceDescription;
        PortraitEdit.Visibility = session.IsCustom ? Visibility.Visible : Visibility.Collapsed;
        foreach (var control in new[] { MediaEdit, AvatarEdit, AvatarRemove, AvatarRestore, RenameLord, ExportLord })
        {
            control.IsEnabled = session.IsCustom;
            control.ToolTip = session.IsCustom ? null : "扩展领主沿用原版名称和媒体；克隆为自定义领主可编辑这些内容。";
            ToolTipService.SetShowOnDisabled(control, true);
        }
        AvatarRemove.IsEnabled = session.IsCustom && File.Exists(Path.Combine(session.Owner.Directory, "Avatar.png"));
        var snapshot = session.Snapshot;
        int behaviors = snapshot.Files.Count(file => file.Path.EndsWith(".lordjson", StringComparison.OrdinalIgnoreCase));
        int castles = snapshot.Files.Count(file => file.Path.EndsWith(".aivjson", StringComparison.OrdinalIgnoreCase));
        int voices = snapshot.Files.Count(file => file.Path.StartsWith("media/", StringComparison.Ordinal) && file.Path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase));
        int videos = snapshot.Files.Count(file => file.Path.StartsWith("media/", StringComparison.Ordinal) && file.Path.EndsWith(".webm", StringComparison.OrdinalIgnoreCase));
        Summary.Text = $"{behaviors} 份行为 · {castles} 份蓝图 · 语音 {voices}/32 · 表情视频 {videos}/4";
        if (context?.Identity is not null) Summary.Text = $"{behaviors} 份本地行为 · {castles} 份扩展蓝图 · 原版身份与媒体";
        Completeness.Text = behaviors == 0 && castles == 0 ? "尚无行为配置和蓝图" : behaviors == 0 ? "缺少行为配置" : castles == 0 ? "缺少城堡蓝图" : session.IsDirty ? "有未保存的修改" : "";
        if (context?.Identity is not null)
        {
            Completeness.Text = context.SourceDescription + (session.IsDirty ? " · 有未保存的扩展修改" : "");
            Completeness.SetResourceReference(TextBlock.ForegroundProperty, context.DefaultBehavior == TemplateLoadState.Failed ? "Warning" : "Muted");
        }
        else Completeness.SetResourceReference(TextBlock.ForegroundProperty, "Warning");
        Completeness.Visibility=Completeness.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        Destination.Text = "保存位置 · " + session.TargetDirectory;
        Portrait.Source = portrait ?? (session.IsCustom ? CastleArtwork.CustomLordPortrait(session.Owner) : null);
        string? selected = (Files.SelectedItem as OverviewFile)?.Path;
        var changes = session.Changes().ToLookup(change => change.Path, StringComparer.OrdinalIgnoreCase);
        var files = snapshot.Files.Where(file => file.Path.StartsWith("lord/", StringComparison.Ordinal) &&
            (file.Path.EndsWith(".lordjson", StringComparison.OrdinalIgnoreCase) || file.Path.EndsWith(".aivjson", StringComparison.OrdinalIgnoreCase)))
            .OrderBy(file=>file.Path.EndsWith(".lordjson",StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(file=>Path.GetFileName(file.Path),StringComparer.CurrentCultureIgnoreCase)
            .Select(file => new OverviewFile(Path.GetFileNameWithoutExtension(file.Path), file.Path.EndsWith(".lordjson", StringComparison.OrdinalIgnoreCase) ? "行为" : "蓝图",
                string.Join(" · ", changes[file.Path].Select(change => change.Description)) is { Length: > 0 } text ? text : "已保存",
                session.Resolve(file.Path), session.DisplayPath(session.Resolve(file.Path)))).ToArray();
        Files.ItemsSource = files;
        Files.SelectedItem = files.FirstOrDefault(file => file.Path == selected) ?? files.FirstOrDefault();
        FileSelected(this, null!);
    }

    private void Action(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string command }) return;
        if (command.EndsWith("-selected", StringComparison.Ordinal))
        {
            if (Files.SelectedItem is OverviewFile file) FileCommand?.Invoke(this, new(command[..^9], file.Path));
        }
        else Command?.Invoke(this, command);
    }

    private void FileAction(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: OverviewFile file }) FileCommand?.Invoke(this, new("open", file.Path));
    }
    private void FileDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (Files.SelectedItem is OverviewFile file) FileCommand?.Invoke(this, new("open", file.Path));
    }
    private void FileKeyDown(object sender, KeyEventArgs e)
    {
        string? command = e.Key switch { Key.Enter => "open", Key.F2 => "rename", Key.Delete => "delete", _ => null };
        if (command is not null && Files.SelectedItem is OverviewFile file) { e.Handled = true; FileCommand?.Invoke(this, new(command, file.Path)); }
    }
    private void FileSelected(object sender, SelectionChangedEventArgs e) =>
        OpenFile.IsEnabled = CopyFile.IsEnabled = RenameFile.IsEnabled = DeleteFile.IsEnabled = SaveFileCopy.IsEnabled = Files.SelectedItem is OverviewFile;
}
