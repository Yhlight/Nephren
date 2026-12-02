using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Nephren.Core;
using Nephren.Desktop;

internal static partial class DesktopRegression
{
    private static void UpdateUiDownload(MainWindow window, LordWorkspaceSession session, string root)
    {
        HpInput(window).Text = "update-keeps-raw-input";
        var type = typeof(MainWindow).Assembly.GetType("Nephren.Desktop.UpdateWindow")!;
        string package = Directory.CreateDirectory(Path.Combine(root, "new-package")).FullName;
        foreach (string name in new[] { "Nephren.exe", "Nephren.dll", "Nephren.Core.dll" }) File.WriteAllText(Path.Combine(package, name), "inert test fixture");
        File.WriteAllText(Path.Combine(package, "build-info.json"), JsonSerializer.Serialize(new { version = "0.3.0-preview.2", source = new { dirty = false }, build = new { runtimeIdentifier = "win-x64", selfContained = true }, distribution = new { updateProtocol = 1 } }));
        File.WriteAllLines(Path.Combine(package, "SHA256SUMS.txt"), Directory.GetFiles(package).Select(path => UpdatePackage.Hash(path) + "  " + Path.GetFileName(path)));
        string zip = Path.Combine(root, "ui-update.zip"); ZipFile.CreateFromDirectory(package, zip); byte[] bytes = File.ReadAllBytes(zip);
        foreach (bool corrupt in new[] { true, false })
        {
            using var client = new HttpClient(new UpdateUiHandler(bytes));
            var release = new UpdateRelease("0.3.0-preview.2", "界面更新测试", new Uri(GitHubUpdates.ReleasesPage), new Uri(GitHubUpdates.ReleasesPage + "/download/v0.3.0-preview.2/Nephren-0.3.0-preview.2-win-x64.zip"), corrupt ? new string('0', 64) : Convert.ToHexString(SHA256.HashData(bytes)), bytes.Length);
            var dialog = (Window)Activator.CreateInstance(type, Hidden, null, [new GitHubUpdates(client), "0.3.0-preview.1", true, release, Path.Combine(root, "downloads")], null)!;
            bool started = false, rejected = false, timedOut = false;
            var start = DateTime.UtcNow; var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
            timer.Tick += (_, _) =>
            {
                if (!started) { started = true; ((Button)Field(dialog, "download")!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
                if (corrupt && ((TextBlock)Field(dialog, "status")!).Text.Contains("校验失败")) { rejected = true; timer.Stop(); dialog.Close(); }
                if (DateTime.UtcNow - start > TimeSpan.FromSeconds(15)) { timedOut = true; dialog.Close(); }
            };
            timer.Start(); bool? result; try { result = dialog.ShowDialog(); } finally { timer.Stop(); }
            Assert(!timedOut && (corrupt ? rejected && result != true : result == true), "Update download failed to reject corruption or stage valid files.");
            string? staging = (string?)type.GetProperty("StagedDirectory", Hidden)!.GetValue(dialog);
            if (corrupt) Assert(staging is null, "Failed download retained an installable target.");
            else { Assert(staging is not null && UpdatePackage.IsInside(root, staging), "Update test escaped its isolated root."); UpdatePackage.Verify(staging!, release.Version); }
        }
        Assert(HpInput(window).Text == "update-keeps-raw-input" && ReferenceEquals(Field(window, "workspace"), session) && window.IsEnabled, "Update browsing changed active editor input or ownership.");
    }
    private static void UpdateUiChannels(MainWindow window, LordWorkspaceSession session, string root)
    {
        var settingsType = typeof(MainWindow).Assembly.GetType("Nephren.Desktop.SettingsWindow")!;
        var settings = (Window)Activator.CreateInstance(settingsType, Hidden, null, [null, session.DataDirectory, null, true, null], null)!;
        Call(settings, "SetUpdatePreferences", false, false); bool routed = false;
        settingsType.GetProperty("UpdatesRequested", Hidden)!.SetValue(settings, new Action<Window>(owner => routed = ReferenceEquals(owner, settings)));
        StorageChildren(settings).OfType<Button>().Single(button => Equals(button.Content, "检查更新…")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert(routed && !(bool)settingsType.GetProperty("CheckForUpdates")!.GetValue(settings)! && !(bool)settingsType.GetProperty("IncludePrereleaseUpdates")!.GetValue(settings)!, "Settings lost update preferences or routing.");
        Rc3Layout((FrameworkElement)settings.Content); string evidence = DisplayEvidence(); SaveVisual((System.Windows.Media.Visual)settings.Content, 760, 600, Path.Combine(evidence, "update-settings.png")); settings.Close();
        using var client = new HttpClient(new UpdateUiHandler("[]"u8.ToArray()));
        var type = typeof(MainWindow).Assembly.GetType("Nephren.Desktop.UpdateWindow")!;
        var dialog = (Window)Activator.CreateInstance(type, Hidden, null, [new GitHubUpdates(client), "0.3.0-preview.1", false, null, Path.Combine(root, "updates")], null)!;
        ((Task)Call(dialog, "Check")!).GetAwaiter().GetResult();
        Assert(!((Button)Field(dialog, "download")!).IsEnabled && ((TextBlock)Field(dialog, "status")!).Text.Contains("最新版本"), "No-update result enabled installation.");
        Rc3Layout((FrameworkElement)dialog.Content); SaveVisual((System.Windows.Media.Visual)dialog.Content, 760, 600, Path.Combine(evidence, "update-empty.png")); dialog.Close();
    }
    private sealed class UpdateUiHandler(byte[] bytes) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        { cancellationToken.ThrowIfCancellationRequested(); return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }); }
    }
}
