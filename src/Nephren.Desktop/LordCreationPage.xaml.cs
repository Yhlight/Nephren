using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Nephren.Core;

namespace Nephren.Desktop;

internal sealed record CreationBehavior(string Name, LordIdentity? Identity = null, LocalLord? Local = null, string? Path = null);
internal sealed record CreationCastle(string Name, CastleTemplate? Template = null, string? Path = null, bool FromFile = false);
internal sealed record LordCreationRequest(string Name, string DataDirectory, LordDocument Behavior, CastleDocument Castle, byte[]? Avatar);

public partial class LordCreationPage : UserControl
{
    internal event Func<LordCreationRequest, Task>? CreateRequested;
    internal event EventHandler? CancelRequested;
    internal event EventHandler<string>? ImportRequested;
    internal event EventHandler? PreviewReturnRequested;
    private CastlePreviewWindow? previewWindow;
    private CastleArtwork? artwork;
    private LordDeployment? deployment;
    private Func<CreationBehavior, Task<LordDocument>> readBehavior = null!;
    private Func<CreationCastle, Task<CastleDocument>> readCastle = null!;
    private Func<CreationBehavior, BitmapSource?> portrait = null!;
    private Func<string, bool> occupied = _ => false;
    private string? gameDirectory;
    private readonly ObservableCollection<CreationBehavior> sources = [];
    private LordDocument? readyBehavior;
    private CastleDocument? readyCastle;
    private byte[]? avatarBytes;
    private long behaviorRevision, castleRevision, avatarRevision;
    private bool closed = true, configuring, manualAvatar, creating, avatarLoading;
    private string? behaviorError, castleError, avatarError, submitError;
    private Task pendingBehavior = Task.CompletedTask, pendingCastle = Task.CompletedTask, pendingAvatar = Task.CompletedTask;
    internal Task Pending => Task.WhenAll(pendingBehavior, pendingCastle, pendingAvatar);
    internal bool IsCreating => creating;
    public LordCreationPage()
    {
        InitializeComponent(); Map.MinimumZoom = 0.5; Map.SetDisplayOptions(new(1,1,false));
        SizeChanged += (_, e) =>
        {
            bool compact = e.NewSize.Width < 850;
            FormWidth.Width = compact ? new GridLength(1,GridUnitType.Star) : new(330);
            PreviewWidth.Width = compact ? new(0) : new(1,GridUnitType.Star);
            Grid.SetColumn(Previews, compact ? 0 : 1); Grid.SetRow(Previews, compact ? 1 : 0);
            Previews.Margin = new Thickness(compact ? 0 : 20,0,0,12);
            Map.Height = e.NewSize.Height < 600 ? 240 : 310;
        };
    }
    internal void Configure(LordDeployment target, bool gameAvailable, LordIdentity? selected, LocalLord? local, string? game,
        Func<CreationBehavior, Task<LordDocument>> behaviorReader, Func<CreationCastle, Task<CastleDocument>> castleReader,
        Func<CreationBehavior, BitmapSource?> portraitReader, Func<string,bool> targetOccupied, CastleArtwork? artwork)
    {
        Close(); closed = false; configuring = true;
        deployment = target; gameDirectory = game; readBehavior = behaviorReader; readCastle = castleReader; portrait = portraitReader; occupied = targetOccupied;
        manualAvatar = false; creating = false; avatarLoading = false; avatarBytes = null;
        behaviorError = castleError = avatarError = submitError = null; LordName.Clear(); AvatarPath.Clear(); AvatarPreview.Source = null; AvatarEmpty.Visibility = Visibility.Visible;
        sources.Clear();
        foreach (var owner in target.Installed().Where(owner => owner.IsCustom))
            foreach (string path in owner.Files(".lordjson")) sources.Add(new($"{owner.Name} / {Path.GetFileNameWithoutExtension(path)}", Local:owner,Path:path));
        if (gameAvailable) foreach (var identity in GameLibrary.LordsInSelectionOrder) sources.Add(new(identity.Name,identity));
        Behavior.ItemsSource = sources;
        Behavior.SelectedItem = sources.FirstOrDefault(source => local?.IsCustom == true && source.Local?.Directory == local.Directory)
            ?? sources.FirstOrDefault(source => source.Identity == selected) ?? sources.FirstOrDefault();
        this.artwork=artwork; Map.SetArtwork(artwork); configuring = false;
        pendingBehavior = UpdateBehavior(); UpdateAvailability();
    }
    internal void Close()
    {
        closed = true; behaviorRevision++; castleRevision++; avatarRevision++;
        ClosePreview(); artwork=null;
        readyBehavior = null; readyCastle = null; avatarBytes = null;
        ReferencePortrait.Source = AvatarPreview.Source = null; Map.Show([],[],-1,false,false,new HashSet<int>(),null); Map.SetArtwork(null);
    }
    private async void BehaviorChanged(object sender, SelectionChangedEventArgs e) { if (!closed && !configuring) await (pendingBehavior = UpdateBehavior()); }
    private async Task UpdateBehavior()
    {
        long revision = ++behaviorRevision; readyBehavior = null; behaviorError = null; ReferencePortrait.Source = null; ReferenceEmpty.Visibility = Visibility.Visible;
        var source = Behavior.SelectedItem as CreationBehavior;
        var prior = Castle.SelectedItem as CreationCastle;
        var choices = source?.Identity is { } identity ? GameLibrary.Templates(identity).Select(item => new CreationCastle(item.Name,item)).ToList()
            : source?.Local is { } owner ? owner.Files(".aivjson").Select(path => new CreationCastle(Path.GetFileNameWithoutExtension(path),Path:path)).ToList() : [];
        choices.Add(new("空白城堡（仅主堡）"));
        if (prior is { FromFile:true }) choices.Add(prior);
        configuring = true; Castle.ItemsSource = choices;
        Castle.SelectedItem = choices.FirstOrDefault(item => item == prior)
            ?? choices.FirstOrDefault(item => item.Template is { } next && prior?.Template is { } old && next.Slot == old.Slot && next.Community == old.Community && next.Historical == old.Historical)
            ?? choices[0]; configuring = false;
        pendingCastle = UpdateCastle();
        if (!manualAvatar) pendingAvatar = SetAvatarPath(source?.Local is { } local && File.Exists(Path.Combine(local.Directory,"Avatar.png")) ? Path.Combine(local.Directory,"Avatar.png") : null, false);
        BehaviorStatus.Text = source is null ? "请选择行为模板或从文件选择。" : "正在读取行为模板…";
        UpdateAvailability();
        if (source is null) return;
        try
        {
            var image = portrait(source); ReferencePortrait.Source = image; ReferenceEmpty.Visibility = image is null ? Visibility.Visible : Visibility.Collapsed;
            var document = await readBehavior(source);
            if (closed || revision != behaviorRevision) return;
            document.MakeReadOnly(); readyBehavior = document;
            BehaviorStatus.Text = "来源 · " + (source.Path ?? source.Name);
            if (readyCastle is not null) DrawCastle();
        }
        catch (Exception error) when (PreviewError(error))
        { if (!closed && revision == behaviorRevision) { behaviorError = error.Message; BehaviorStatus.Text = "行为读取失败"; } }
        finally { if (!closed && revision == behaviorRevision) UpdateAvailability(); }
    }
    private async void CastleChanged(object sender, SelectionChangedEventArgs e) { if (!closed && !configuring) await (pendingCastle = UpdateCastle()); }
    private async Task UpdateCastle()
    {
        long revision = ++castleRevision; readyCastle = null; castleError = null; DrawCastle();
        var source = Castle.SelectedItem as CreationCastle;
        CastleStatus.Text = "正在读取城堡…"; UpdateAvailability();
        if (source is null) return;
        try
        {
            var document = await readCastle(source);
            if (closed || revision != castleRevision) return;
            document.MakeReadOnly(); readyCastle = document;
            CastleStatus.Text = $"{source.Name} · {document.Steps.Count} 个施工步骤"; DrawCastle();
            _ = Dispatcher.BeginInvoke(() => { if (!closed && revision == castleRevision) Map.Fit(); },DispatcherPriority.ContextIdle);
        }
        catch (Exception error) when (PreviewError(error))
        { if (!closed && revision == castleRevision) { castleError = error.Message; CastleStatus.Text = "城堡读取失败"; SyncPreviewWindow(); } }
        finally { if (!closed && revision == castleRevision) UpdateAvailability(); }
    }
    private void DrawCastle()
    {
        var steps = readyCastle?.Steps ?? [];
        Map.SetLayers(true,true,true,false, readyBehavior?.Value("lord_gfx_type") is 1 or 2 or 6 or 7);
        Map.Show(steps, readyCastle?.Markers ?? [],steps.Count-1,true,false,new HashSet<int>(),null);
        SyncPreviewWindow();
    }
    private void SyncPreviewWindow() => previewWindow?.ShowPreview((Castle.SelectedItem as CreationCastle)?.Name ?? "起始城堡",
        readyCastle,readyBehavior?.Value("lord_gfx_type"),artwork,castleError is null ? "正在读取城堡…" : "读取失败："+castleError);
    internal void OpenPreview(bool fullscreen=false)
    {
        if(closed || creating || readyCastle is null || OperationWindow.IsBusy || WorkspaceMessageBox.IsShowing) return;
        if(previewWindow is null)
        {
            var window=new CastlePreviewWindow(); previewWindow=window;
            if(Window.GetWindow(this) is { IsVisible:true } owner) window.Owner=owner;
            window.ReturnRequested+=(_,_)=>{ PreviewReturnRequested?.Invoke(this,EventArgs.Empty); window.Close(); };
            window.Closing+=(_,e)=>{ if(WorkspaceMessageBox.IsShowing || OperationWindow.IsBusy) e.Cancel=true; };
            window.Closed+=(_,_)=>{ if(ReferenceEquals(previewWindow,window)) previewWindow=null; };
            SyncPreviewWindow();
        }
        if(previewWindow.WindowState==WindowState.Minimized) previewWindow.WindowState=WindowState.Normal;
        if(!previewWindow.IsVisible) previewWindow.Show();
        if(fullscreen) previewWindow.SetFullscreen(true);
        previewWindow.Activate();
    }
    internal void ClosePreview() => previewWindow?.Close();
    private void PreviewWindowClick(object sender,RoutedEventArgs e) => OpenPreview();
    private void PreviewFullscreenClick(object sender,RoutedEventArgs e) => OpenPreview(fullscreen:true);
    private async Task SetAvatarPath(string? path, bool manual)
    {
        if (manual) manualAvatar = true;
        long revision = ++avatarRevision; avatarBytes = null; avatarError = null; AvatarPreview.Source = null; AvatarEmpty.Visibility = Visibility.Visible;
        AvatarPath.Text = path ?? ""; avatarLoading = !string.IsNullOrEmpty(path); UpdateAvailability();
        if (!avatarLoading) return;
        try
        {
            byte[] bytes = await Task.Run(() => LordDeployment.ReadAvatar(path!));
            if (closed || revision != avatarRevision) return;
            avatarBytes = bytes; AvatarPreview.Source = Decode(bytes); AvatarEmpty.Visibility = Visibility.Collapsed;
        }
        catch (Exception error) when (PreviewError(error)) { if (!closed && revision == avatarRevision) avatarError = error.Message; }
        finally { if (!closed && revision == avatarRevision) { avatarLoading = false; UpdateAvailability(); } }
    }
    private static BitmapSource Decode(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        var image = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0]; image.Freeze(); return image;
    }
    private void NameChanged(object sender, TextChangedEventArgs e) { submitError = null; if (deployment is not null) UpdateAvailability(); }
    private void UpdateAvailability()
    {
        if (deployment is null || closed) return;
        string? problem = behaviorError ?? castleError ?? avatarError ?? submitError;
        bool validName = false;
        try
        {
            string name = LordName.Text.Trim();
            if (name.Length == 0) Destination.Text = Path.Combine(deployment.DataDirectory,"CustomLords");
            else
            {
                string path = deployment.Destination(name,true); Destination.Text = path;
                if (Directory.Exists(path) || File.Exists(path) || Directory.Exists(deployment.MediaDirectory(name)) || occupied(path)) problem ??= "此名称已经存在或已在工作区打开。";
                else validName = true;
            }
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException) { problem ??= error.Message; }
        Error.Text = problem ?? "";
        Retry.Visibility = behaviorError is not null || castleError is not null || avatarError is not null || submitError is not null ? Visibility.Visible : Visibility.Collapsed;
        Create.IsEnabled = !creating && validName && readyBehavior is not null && readyCastle is not null && !avatarLoading && problem is null;
        Cancel.IsEnabled = !creating; Form.IsEnabled = !creating;
        PreviewWindowButton.IsEnabled=PreviewFullscreenButton.IsEnabled=!creating && readyCastle is not null;
    }
    private static bool PreviewError(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException or System.Text.Json.JsonException;
    private async void CreateClick(object sender, RoutedEventArgs e) => await Submit();
    internal async Task Submit()
    {
        submitError = null; UpdateAvailability(); if (!Create.IsEnabled || readyBehavior is null || readyCastle is null || deployment is null) return;
        creating = true; UpdateAvailability();
        try
        {
            var request = new LordCreationRequest(LordName.Text.Trim(),deployment.DataDirectory,(LordDocument)readyBehavior.CreateEditableCopy(),(CastleDocument)readyCastle.CreateEditableCopy(),avatarBytes?.ToArray());
            if (CreateRequested is { } handler) await handler(request);
        }
        catch (Exception error) when (PreviewError(error)) { submitError = error.Message; Error.Text = error.Message; }
        finally { creating = false; if (!closed) UpdateAvailability(); }
    }
    private void CancelClick(object sender, RoutedEventArgs e) => CancelRequested?.Invoke(this,EventArgs.Empty);
    private void FitClick(object sender, RoutedEventArgs e) => Map.Fit();
    private string? Pick(string title, string filter)
    { var picker = new OpenFileDialog { Title=title,Filter=filter }; return WorkspaceMessageBox.ShowDialog(picker,Window.GetWindow(this)) == true ? picker.FileName : null; }
    private void BrowseBehavior(object sender, RoutedEventArgs e)
    {
        if (Pick("选择行为配置","领主行为|*.lordjson") is not { } path) return;
        var source = sources.FirstOrDefault(item => string.Equals(item.Path,path,StringComparison.OrdinalIgnoreCase));
        if (source is null) { source = new(Path.GetFileName(path),Path:path); sources.Add(source); }
        Behavior.SelectedItem = source;
    }
    private void BrowseCastle(object sender, RoutedEventArgs e)
    {
        if (Pick("选择城堡蓝图","城堡蓝图|*.aivjson") is not { } path) return;
        var choices = Castle.Items.OfType<CreationCastle>().ToList(); var source = new CreationCastle(Path.GetFileName(path),Path:path,FromFile:true);
        choices.Add(source); Castle.ItemsSource = choices; Castle.SelectedItem = source;
    }
    private async void BrowseAvatar(object sender, RoutedEventArgs e) { if (Pick("选择头像","PNG 图像|*.png") is { } path) await (pendingAvatar = SetAvatarPath(path,true)); }
    private async void ClearAvatar(object sender, RoutedEventArgs e) => await (pendingAvatar = SetAvatarPath(null,true));
    private void MakeAvatar(object sender, RoutedEventArgs e)
    {
        try
        {
            if (AvatarMakerWindow.Pick(Window.GetWindow(this),gameDirectory,File.Exists(AvatarPath.Text) ? AvatarPath.Text : null) is not { } bytes) return;
            avatarRevision++; manualAvatar = true; avatarLoading = false; avatarError = null; avatarBytes = bytes;
            AvatarPath.Text = "制作的头像"; AvatarPreview.Source = Decode(bytes); AvatarEmpty.Visibility = Visibility.Collapsed; UpdateAvailability();
        }
        catch (Exception error) when (PreviewError(error)) { Error.Text = error.Message; }
    }
    private async void RetryClick(object sender, RoutedEventArgs e)
    {
        submitError = null;
        await (pendingBehavior = UpdateBehavior());
        if (AvatarPath.Text.Length > 0 && avatarBytes is null) await (pendingAvatar = SetAvatarPath(AvatarPath.Text,manualAvatar));
    }
    private void ImportClick(object sender, RoutedEventArgs e) { if (Pick("导入领主 ZIP","领主 ZIP|*.zip") is { } path) ImportRequested?.Invoke(this,path); }
}
