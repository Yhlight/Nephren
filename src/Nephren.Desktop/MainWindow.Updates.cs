using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using Nephren.Core;

namespace Nephren.Desktop;

public partial class MainWindow
{
    private bool checkForUpdates = true;
    private bool includePrereleaseUpdates = true;
    private UpdateRelease? availableUpdate;
    private (string Directory, string Version)? preparedUpdate;
    private readonly CancellationTokenSource updateLifetime = new();
    private static readonly HttpClient updateHttp = new() { Timeout = TimeSpan.FromMinutes(30) };
    private GitHubUpdates? updateService;
    private GitHubUpdates UpdateService => updateService ??= new(updateHttp, Path.Combine(Path.GetDirectoryName(settingsPath)!, "updates"));
    private static string ApplicationVersion => typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;

    private async Task CheckStartupUpdate()
    {
        if (!checkForUpdates || workOffline) return;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(updateLifetime.Token); timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            var result = await UpdateService.CheckDetailedAsync(ApplicationVersion, includePrereleaseUpdates, cancellation: timeout.Token);
            if (result.Problem is not null) DiagnosticLog.Error("后台检查更新", new IOException(result.Problem));
            availableUpdate = result.Release;
            if (availableUpdate is not null && !updateLifetime.IsCancellationRequested)
            { UpdateButton.Content = "新版 " + availableUpdate.Version; UpdateButton.ToolTip = "查看更新内容并下载"; }
        }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or OperationCanceledException or InvalidOperationException)
        { if (!updateLifetime.IsCancellationRequested) DiagnosticLog.Error("后台检查更新", error); }
    }
    private void UpdateClick(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (preparedUpdate is not null) InstallPreparedUpdate(); else ShowUpdates();
    });
    private void SettingsUpdates(Window owner) => Run(() => ShowUpdates(owner));
    private void ShowUpdates(Window? owner = null)
    {
        if (loading || OperationWindow.IsBusy) return;
        var dialog = new UpdateWindow(UpdateService, ApplicationVersion, includePrereleaseUpdates);
        if ((owner ?? DialogOwner).IsVisible) dialog.Owner = owner ?? DialogOwner;
        if (dialog.ShowDialog() != true || dialog.StagedDirectory is not { } directory || dialog.TargetVersion is not { } version) return;
        preparedUpdate = (directory, version); UpdateButton.Content = "安装更新"; UpdateButton.ToolTip = "保存作品并重启，安装已下载的 " + version;
        if (owner is null) InstallPreparedUpdate();
        else WorkspaceMessageBox.Show(owner, "更新已下载。保存或关闭设置后，点击底栏“安装更新”。", "更新已准备好", MessageBoxButton.OK, MessageBoxImage.Information);
    }
    private void InstallPreparedUpdate()
    {
        if (workbench.Sessions.Any(project => project.IsBusy)) return;
        if (preparedUpdate is not { } update || loading || OperationWindow.IsBusy) return;
        string install = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        if (!File.Exists(Path.Combine(install, "SHA256SUMS.txt")) || !string.Equals(Environment.ProcessPath, Path.Combine(install, "Nephren.exe"), StringComparison.OrdinalIgnoreCase)) throw new IOException("当前运行方式不支持替换程序。请在下载页获取完整 ZIP 手动更新。");
        foreach (string path in new[] { settingsPath, deployment.DataDirectory, WorkspaceCacheRoot })
            if (UpdatePackage.IsInside(install, path)) throw new IOException("配置或作品位于程序目录内，请使用完整 ZIP 解压到新目录更新。");
        if (WorkspaceMessageBox.Show(DialogOwner, $"保存当前作品并重启，更新到 {update.Version}？", "安装更新", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (workbench.Sessions.Count > 0) { if (!SaveAllProjects()) return; }
        else
        {
            if (!CastlePane.ResolveBrushDraft()) return;
            foreach (var document in new GameDocument?[] { lord, castle }) if (document is not null && !Save(document)) return;
        }
        SaveSettings(configuredGamePath, deployment.DataDirectory, artworkBindings, ffmpegPath, workOffline);
        using var current = Process.GetCurrentProcess();
        var plan = UpdateInstaller.CreatePlan(install, update.Directory, update.Version, current.Id, current.StartTime.ToUniversalTime().Ticks, settingsPath);
        OperationWindow.Run(DialogOwner, "校验更新与当前程序", _ => Task.Run(() =>
        {
            UpdateInstaller.ValidatePlan(plan); UpdatePackage.Verify(install, requireProtocol: false, allowExtraFiles: true); UpdatePackage.Verify(update.Directory, update.Version);
        }));
        string planPath = Path.Combine(Path.GetDirectoryName(update.Directory)!, "install-plan.json");
        File.WriteAllText(planPath, JsonSerializer.Serialize(plan));
        var start = new ProcessStartInfo(Path.Combine(update.Directory, "Nephren.exe")) { WorkingDirectory = update.Directory, UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
        start.ArgumentList.Add("--apply-update"); start.ArgumentList.Add(planPath);
        using var helper = Process.Start(start) ?? throw new IOException("无法启动更新程序。");
        Close();
        if (!closingMainWindow && !helper.HasExited) { helper.Kill(); Status.Text = "已取消安装，下载的更新仍保留。"; }
    }
}
