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
    internal event EventHandler<GameResource>? OriginalResourceRequested;
    private readonly Dictionary<string, GameResource> originalResources = [];
    internal GameResource? SelectedOriginalResource => Files.SelectedItem is OverviewFile file ? originalResources.GetValueOrDefault(file.Path) : null;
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
        if (originalResources.ContainsKey(file.Path))
        { ContextActions.Add(Files.ContextMenu, "只读查看", (_, _) => OpenOriginal(file)); return true; }
        ContextActions.FileMenu(Files.ContextMenu, command => FileCommand?.Invoke(this, new(command, file.Path)),
            file.Path.EndsWith(".aivjson", StringComparison.OrdinalIgnoreCase), Directory.Exists(Path.GetDirectoryName(file.Destination)));
        return true;
    }

    internal void ShowWorkspace(LordWorkspaceSession? session, bool hasStandalone, LordViewContext? context = null, BitmapSource? portrait = null)
    {
        EmptyTitle.Text="开始制作你的领主";
        EmptyDescription.Text="从模板创建、打开已有文件，或导入领主 ZIP。在同一工作区管理属性、蓝图和媒体。";
        originalResources.Clear(); ReadOnlyInteraction.SetIsReadOnly(this, false);
        Empty.Visibility = session is null ? Visibility.Visible : Visibility.Collapsed;
        ContentPane.Visibility = session is not null ? Visibility.Visible : Visibility.Collapsed;
        if (session is null) { Portrait.Source = null; return; }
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
        if(session.EditorHistoryNotice is { } notice)
        {
            Completeness.Text+=(Completeness.Text.Length>0 ? " · " : "")+notice;
            Completeness.SetResourceReference(TextBlock.ForegroundProperty,"Warning");
        }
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

    internal void ShowStandalone(GameDocument document)
    {
        ShowWorkspace(null,true);
        EmptyTitle.Text=document.Title;
        EmptyDescription.Text=(document is LordDocument ? "领主行为文件" : "城堡蓝图文件")+" · "+(document.FilePath ?? "尚未保存")+
            "\n通过上方标签切换文件。关联行为、蓝图和媒体可在领主作品中管理。";
    }

    internal void ShowOriginal(TemplatePreviewSession preview, BitmapSource? portrait)
    {
        ReadOnlyInteraction.SetIsReadOnly(this, true);
        Empty.Visibility = Visibility.Collapsed; ContentPane.Visibility = Visibility.Visible;
        NameLabel.Text = preview.Identity.Name; Portrait.Source = portrait; PortraitEdit.Visibility = Visibility.Collapsed;
        ViewDefaultBehavior.Visibility = Visibility.Visible;
        var templates = GameLibrary.Templates(preview.Identity).ToArray();
        Summary.Text = $"原版默认行为 · {templates.Length} 份原版城堡 · 只读";
        Completeness.Text = LordContextResolver.Resolve(new(preview.Identity.Directory, false, preview.Catalog.SourceKey), false, true,
            preview.Behavior?.State ?? TemplateLoadState.NotLoaded).SourceDescription;
        Completeness.Visibility = Visibility.Visible; Completeness.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        Destination.Text = "原版资料来源 · " + preview.Catalog.SourceKey;
        originalResources.Clear();
        originalResources["original:behavior"] = new OriginalBehaviorResource(preview.Identity);
        foreach (var template in templates) originalResources["original:castle:" + originalResources.Count] = new OriginalCastleResource(template);
        string? selected = (Files.SelectedItem as OverviewFile)?.Path;
        var files = originalResources.Select(pair => new OverviewFile(pair.Value is OriginalCastleResource castle ? castle.Template.Name : "游戏默认行为",
            pair.Value is OriginalCastleResource ? "蓝图" : "行为", "原版 · 只读", pair.Key, preview.Catalog.SourceKey)).ToArray();
        Files.ItemsSource = files; Files.SelectedItem = files.FirstOrDefault(file => file.Path == selected) ?? files[0];
        FileSelected(this, null!);
    }
    private bool OpenOriginal(OverviewFile file)
    {
        if (!originalResources.TryGetValue(file.Path, out var resource)) return false;
        OriginalResourceRequested?.Invoke(this, resource); return true;
    }
    private void Action(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string command }) return;
        if (originalResources.Count > 0)
        {
            if (command == "open-selected" && Files.SelectedItem is OverviewFile original) OpenOriginal(original);
            else if (command is "profile" or "view-default-behavior") Command?.Invoke(this, command);
            return;
        }
        if (command.EndsWith("-selected", StringComparison.Ordinal))
        {
            if (Files.SelectedItem is OverviewFile file) FileCommand?.Invoke(this, new(command[..^9], file.Path));
        }
        else Command?.Invoke(this, command);
    }

    private void FileAction(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: OverviewFile file } && !OpenOriginal(file)) FileCommand?.Invoke(this, new("open", file.Path));
    }
    private void FileDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (Files.SelectedItem is OverviewFile file && !OpenOriginal(file)) FileCommand?.Invoke(this, new("open", file.Path));
    }
    private void FileKeyDown(object sender, KeyEventArgs e)
    {
        string? command = e.Key switch { Key.Enter => "open", Key.F2 => "rename", Key.Delete => "delete", _ => null };
        if (command is not null && originalResources.Count > 0)
        { e.Handled = true; if (command == "open" && Files.SelectedItem is OverviewFile original) OpenOriginal(original); return; }
        if (command is not null && Files.SelectedItem is OverviewFile file) { e.Handled = true; FileCommand?.Invoke(this, new(command, file.Path)); }
    }
    private void FileSelected(object sender, SelectionChangedEventArgs e)
    {
        OpenFile.IsEnabled = Files.SelectedItem is OverviewFile;
        CopyFile.IsEnabled = RenameFile.IsEnabled = DeleteFile.IsEnabled = SaveFileCopy.IsEnabled = originalResources.Count == 0 && Files.SelectedItem is OverviewFile;
    }
}
