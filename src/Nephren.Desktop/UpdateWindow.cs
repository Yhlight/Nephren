using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using Nephren.Core;

namespace Nephren.Desktop;

internal sealed class UpdateWindow : EditorDialog
{
    private readonly GitHubUpdates service;
    private readonly string currentVersion;
    private readonly bool includePrerelease;
    private readonly TextBlock status;
    private readonly TextBox notes;
    private readonly Button download;
    private readonly Button check;
    private readonly Button close;
    private readonly ProgressBar progress;
    private CancellationTokenSource? operation;
    private UpdateRelease? release;
    private readonly string downloadRoot;
    internal string? StagedDirectory { get; private set; }
    internal string? TargetVersion => release?.Version;
    internal UpdateWindow(GitHubUpdates service, string version, bool includePrerelease, UpdateRelease? known = null, string? downloadRoot = null) : base("Nephren 软件更新", 650)
    {
        this.service = service; currentVersion = version; this.includePrerelease = includePrerelease;
        this.downloadRoot = downloadRoot ?? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Nephren", "updates");
        AddTitle("软件更新"); AddNote().Text = "当前版本 " + ReleaseVersion.Parse(version) + (includePrerelease ? " · 包含候选版" : " · 正式版");
        status = AddNote();
        notes = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, Height = 225, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 9, 0, 9) };
        Panel.Children.Add(notes);
        progress = new ProgressBar { Minimum = 0, Maximum = 100, Height = 5, Visibility = Visibility.Collapsed }; Panel.Children.Add(progress);
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        Button Button(string title, Action action) { var button = new Button { Content = title, Margin = new Thickness(0, 0, 7, 0) }; button.Click += (_, _) => action(); actions.Children.Add(button); return button; }
        Button("下载页面", () =>
        {
            try { Process.Start(new ProcessStartInfo(release?.Page.AbsoluteUri ?? GitHubUpdates.ReleasesPage) { UseShellExecute = true }); }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException) { status.Text = "无法打开下载页面：" + error.Message; }
        });
        check = Button("检查更新", async () => await Check()); download = Button("下载并更新", async () => await Download()); download.IsEnabled = false;
        close = Button("关闭", Close); Panel.Children.Add(actions); FitToWorkArea(actions);
        Closing += (_, args) => { if (operation is not null) { operation.Cancel(); args.Cancel = true; } };
        Closed += (_, _) => operation?.Cancel();
        if (known is not null) ShowRelease(known);
        else Loaded += async (_, _) => await Check();
    }
    private void ShowRelease(UpdateRelease? value)
    {
        release = value; download.IsEnabled = value is not null;
        status.Text = value is null ? "当前已是所选渠道的最新版本。" : $"可更新到 {value.Version} · {value.Bytes / (1024d * 1024):F1} MiB";
        notes.Text = value?.Notes ?? ""; notes.ScrollToHome();
    }
    private async Task Check()
    {
        if (operation is not null) return;
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30)); operation = cancellation;
        check.IsEnabled = download.IsEnabled = false; close.Content = "取消检查"; status.Text = "正在检查 GitHub Releases…";
        try { ShowRelease(await service.CheckAsync(currentVersion, includePrerelease, cancellation.Token)); }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException or System.Text.Json.JsonException or OperationCanceledException or InvalidOperationException)
        { release = null; download.IsEnabled = false; status.Text = error is OperationCanceledException ? "检查已取消或超时，可重试。" : "检查失败：" + error.Message; }
        finally { operation = null; check.IsEnabled = true; close.Content = "关闭"; }
    }
    private async Task Download()
    {
        if (release is null || operation is not null) return;
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(30)); operation = cancellation;
        check.IsEnabled = download.IsEnabled = false; close.Content = "取消下载"; progress.Visibility = Visibility.Visible; status.Text = "正在下载更新…";
        string root = System.IO.Path.Combine(downloadRoot, Guid.NewGuid().ToString("N"));
        try
        {
            System.IO.Directory.CreateDirectory(root);
            string zip = System.IO.Path.Combine(root, "update.zip");
            await service.DownloadAsync(release, zip, new Progress<int>(value => progress.Value = value), cancellation.Token);
            status.Text = "正在校验更新文件…";
            string staging = System.IO.Path.Combine(root, "application");
            await Task.Run(() => UpdatePackage.Extract(zip, staging, release.Version), cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested(); StagedDirectory = staging; operation = null; DialogResult = true;
        }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException or System.Text.Json.JsonException or OperationCanceledException or UnauthorizedAccessException or InvalidOperationException or KeyNotFoundException or ArgumentException)
        { status.Text = error is OperationCanceledException ? "下载已取消，可重新下载。" : "更新准备失败：" + error.Message; }
        finally { operation = null; check.IsEnabled = true; download.IsEnabled = release is not null; close.Content = "关闭"; progress.Visibility = Visibility.Collapsed; }
    }
}
