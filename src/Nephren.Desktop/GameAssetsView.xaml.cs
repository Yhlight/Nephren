using System.Diagnostics;
using System.IO;
using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Nephren.Core;

namespace Nephren.Desktop;

internal sealed record AssetBindingChange(int ToolId, GameAssetRef? Source, BitmapSource? Picture);

public partial class GameAssetsView : UserControl
{
    private sealed record FilterOption(GameAssetKind? Kind, string Label);
    private sealed record ArtworkTarget(int Id, string Label);

    private GameAssetCatalog? catalog;
    private IReadOnlyList<GameAsset> assets = [];
    private IReadOnlyList<string> unreadableContainers = [];
    private IReadOnlyDictionary<int, GameAssetRef> bindings = new Dictionary<int, GameAssetRef>();
    private CancellationTokenSource? indexCancellation;
    private int previewRevision;
    private readonly SemaphoreSlim previewGate = new(1, 1);
    private bool indexed;
    private bool updatingFilters;
    private SoundPlayer? packedSound;
    private MemoryStream? packedWave;

    internal event EventHandler<AssetBindingChange>? BindingChanged;

    public GameAssetsView()
    {
        InitializeComponent();
        _ = new WorkspacePane(AssetListToggle, AssetListPane, AssetListSplitter, "素材列表", AssetListWidth, AssetListDivider);
        Target.ItemsSource = new[] { new ArtworkTarget(CastleArtwork.GroundSlot, "画布地表") }
            .Concat(CastleCatalog.Tools.Where(tool => tool.Kind is CastleToolKind.Building or CastleToolKind.Marker or CastleToolKind.Tiles or CastleToolKind.Stairs)
                .Where(tool => tool.Id is not (107 or 108 or 109))
                .Select(tool => new ArtworkTarget(tool.Id, CastleCanvas.TileToolPreview(tool.Id) is not null
                    ? $"{tool.Name} · 工具图标" : $"{tool.Group} · {tool.Name}")))
            .ToArray();
        Target.SelectedIndex = 0;
        Unloaded += (_, _) => StopPlayback();
    }

    internal void SetCatalog(GameAssetCatalog? value)
    {
        indexCancellation?.Cancel();
        indexCancellation = null;
        indexed = false;
        catalog = value;
        assets = [];
        Category.ItemsSource = null;
        AssetList.ItemsSource = null;
        Summary.Text = "";
        ResetPreview();
    }

    internal void SetBindings(IReadOnlyDictionary<int, GameAssetRef> value)
    {
        bindings = value;
        UpdateBindingActions();
    }

    internal Task LoadAsync() => indexed || indexCancellation is not null ? Task.CompletedTask : RefreshAsync();

    internal void FocusSearch()
    {
        Query.Focus();
        Query.SelectAll();
    }

    internal void StopPlayback()
    {
        Player.Close();
        Player.Source = null;
        packedSound?.Stop();
        packedSound?.Dispose();
        packedSound = null;
        packedWave?.Dispose();
        packedWave = null;
    }

    private async void RefreshClick(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async Task RefreshAsync()
    {
        if (catalog is not { } active)
            return;
        indexCancellation?.Cancel();
        using var cancellation = new CancellationTokenSource();
        indexCancellation = cancellation;
        Summary.Text = "正在索引本机游戏素材…";
        try
        {
            var result = await Task.Run(() => active.Read(cancellation.Token), cancellation.Token);
            if (cancellation.IsCancellationRequested)
                return;
            assets = result.Assets;
            unreadableContainers = result.UnreadableContainers;
            updatingFilters = true;
            Category.ItemsSource = new[] { new FilterOption(null, "全部素材") }.Concat(assets.GroupBy(asset => asset.Kind)
                .Select(group => new FilterOption(group.Key, $"{group.First().Type}  ·  {group.Count():N0}"))).ToArray();
            Category.SelectedIndex = 0;
            updatingFilters = false;
            indexed = true;
            Filter();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!cancellation.IsCancellationRequested)
                Summary.Text = $"无法索引素材：{error.Message}";
        }
        finally
        {
            if (indexCancellation == cancellation)
                indexCancellation = null;
        }
    }

    private void FilterChanged(object sender, RoutedEventArgs e)
    {
        if (indexed && !updatingFilters)
            Filter();
    }

    private void Filter()
    {
        var kind = (Category.SelectedItem as FilterOption)?.Kind;
        string search = Query.Text.Trim();
        var matches = assets.Where(asset => (kind is null || kind == asset.Kind) &&
            (search.Length == 0 || asset.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                asset.Source.RelativePath.Contains(search, StringComparison.OrdinalIgnoreCase))).ToArray();
        AssetList.ItemsSource = matches;
        Summary.Text = $"显示 {matches.Length:N0} 项 · 已索引 {assets.Count:N0} 项";
        if (unreadableContainers.Count > 0)
            Summary.Text += $" · {unreadableContainers.Count} 个容器未能解析";
        Summary.ToolTip = unreadableContainers.Count > 0 ? string.Join(Environment.NewLine, unreadableContainers) : null;
    }

    private async void SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ResetPreview();
        if (catalog is not { } active || AssetList.SelectedItem is not GameAsset asset)
            return;

        int revision = previewRevision;
        AssetName.Text = asset.Name;
        AssetSource.Text = $"{asset.PackedType ?? asset.Type} · {asset.Location}";
        LocateButton.IsEnabled = true;
        PlayButton.IsEnabled = StopButton.IsEnabled = asset.HasMedia;
        OpenButton.IsEnabled = asset.HasMedia && asset.Source.ObjectId is null;
        if (asset.HasMedia)
        {
            ShowNote("点击「播放」预览此素材。");
            return;
        }
        if (!asset.HasPicture && asset.Kind != GameAssetKind.Text)
        {
            ShowNote("可查看该素材在游戏安装中的文件位置。");
            return;
        }

        ShowNote("正在读取预览…");
        await previewGate.WaitAsync();
        try
        {
            if (revision != previewRevision)
                return;
            if (asset.HasPicture)
            {
                var bitmap = await Task.Run(() => active.ReadPicture(asset.Source));
                if (revision != previewRevision)
                    return;
                if (bitmap is null)
                    ShowNote("当前无法预览该图像。");
                else
                {
                    Picture.Source = bitmap;
                    Picture.Visibility = Visibility.Visible;
                    PreviewNote.Visibility = Visibility.Collapsed;
                    UpdateBindingActions();
                }
            }
            else
            {
                string text = await Task.Run(() =>
                {
                    string path = active.Resolve(asset.Source);
                    if (asset.Source.ObjectId is long id)
                        return UnityGameAssets.Text(path, id, asset.Name) ?? "当前无法预览这份文本资源。";
                    using var reader = File.OpenText(path);
                    char[] buffer = new char[16_384];
                    int count = reader.ReadBlock(buffer, 0, buffer.Length);
                    return new string(buffer, 0, count) + (reader.EndOfStream ? "" : "\n…");
                });
                if (revision != previewRevision)
                    return;
                TextPreview.Text = text;
                TextPreview.Visibility = Visibility.Visible;
                PreviewNote.Visibility = Visibility.Collapsed;
            }
        }
        catch (Exception error)
        {
            if (revision == previewRevision)
                ShowNote($"无法读取预览：{error.Message}");
        }
        finally { previewGate.Release(); }
    }

    private void ResetPreview()
    {
        previewRevision++;
        StopPlayback();
        AssetName.Text = "选择素材";
        AssetSource.Text = "";
        Picture.Source = null;
        Picture.Visibility = Player.Visibility = TextPreview.Visibility = Visibility.Collapsed;
        TextPreview.Clear();
        PlayButton.IsEnabled = StopButton.IsEnabled = OpenButton.IsEnabled = LocateButton.IsEnabled = false;
        ShowNote("选中左侧条目查看预览。");
        UpdateBindingActions();
    }

    private async void PlayClick(object sender, RoutedEventArgs e)
    {
        if (catalog is not { } active || AssetList.SelectedItem is not GameAsset { HasMedia: true } asset)
            return;
        StopPlayback();
        int revision = ++previewRevision;
        try
        {
            string path = active.Resolve(asset.Source);
            if (asset.Source.ObjectId is long id)
            {
                ShowNote("正在解码音效…");
                byte[]? wave = await Task.Run(() => UnityGameAssets.Wave(path, id, asset.Name));
                if (revision != previewRevision || !IsVisible)
                    return;
                if (wave is null)
                {
                    ShowNote("当前无法播放该音效的编码。");
                    return;
                }
                packedWave = new MemoryStream(wave);
                packedSound = new SoundPlayer(packedWave);
                packedSound.Play();
                ShowNote("正在播放原版音效。");
            }
            else
            {
                Player.Source = new Uri(path);
                Player.Visibility = asset.Kind == GameAssetKind.Video ? Visibility.Visible : Visibility.Collapsed;
                if (asset.Kind == GameAssetKind.Video)
                    PreviewNote.Visibility = Visibility.Collapsed;
                else
                    ShowNote("正在播放原版音频。");
                Player.Play();
            }
        }
        catch (Exception error)
        {
            if (revision == previewRevision)
                ShowNote($"无法播放：{error.Message}");
        }
    }

    private void StopClick(object sender, RoutedEventArgs e)
    {
        previewRevision++;
        StopPlayback();
        Player.Visibility = Visibility.Collapsed;
        ShowNote("播放已停止。");
    }

    private void PlaybackFailed(object? sender, ExceptionRoutedEventArgs e)
    {
        Player.Visibility = Visibility.Collapsed;
        ShowNote("系统缺少此媒体的播放支持。可以尝试用系统播放器打开。");
    }

    private void OpenClick(object sender, RoutedEventArgs e)
    {
        if (catalog is { } active && AssetList.SelectedItem is GameAsset { HasMedia: true, Source.ObjectId: null } asset)
            OpenPath(() => active.Resolve(asset.Source));
    }

    private void LocateClick(object sender, RoutedEventArgs e)
    {
        if (catalog is { } active && AssetList.SelectedItem is GameAsset asset)
            OpenPath(() => Path.GetDirectoryName(active.Resolve(asset.Source))!);
    }

    private void OpenPath(Func<string> path)
    {
        try { Process.Start(new ProcessStartInfo(path()) { UseShellExecute = true }); }
        catch (Exception error) { ShowNote($"无法打开：{error.Message}"); }
    }

    private void TargetChanged(object sender, SelectionChangedEventArgs e) => UpdateBindingActions();

    private void UpdateBindingActions()
    {
        var target = Target.SelectedItem as ArtworkTarget;
        bool iconOnly = target is not null && CastleCanvas.TileToolPreview(target.Id) is not null;
        ApplyBinding.Content = iconOnly ? "应用到工具图标" : "应用到画布";
        ApplyBinding.IsEnabled = Picture.Source is BitmapSource && target is not null;
        GameAssetRef? bound = target is not null ? bindings.GetValueOrDefault(target.Id) : null;
        ResetBinding.IsEnabled = bound is not null;
        BindingNote.Text = bound is not null ? $"当前素材 · {bound.Name}" : iconOnly ? "画布上的连片设施由 Nephren 绘制" : "使用默认画布素材";
    }

    private void ApplyBindingClick(object sender, RoutedEventArgs e)
    {
        if (AssetList.SelectedItem is GameAsset asset && Picture.Source is BitmapSource bitmap && Target.SelectedItem is ArtworkTarget target)
            BindingChanged?.Invoke(this, new AssetBindingChange(target.Id, asset.Source, GameAssetCatalog.Resize(bitmap, 512)));
    }

    private void ResetBindingClick(object sender, RoutedEventArgs e)
    {
        if (Target.SelectedItem is ArtworkTarget target)
            BindingChanged?.Invoke(this, new AssetBindingChange(target.Id, null, null));
    }

    private void ShowNote(string text)
    {
        PreviewNote.Text = text;
        PreviewNote.Visibility = Visibility.Visible;
    }
}
