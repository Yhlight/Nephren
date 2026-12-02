using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Nephren.Core;

namespace Nephren.Desktop;

internal static class UpdateRunner
{
    internal static async Task<int> Run(string path)
    {
        UpdateInstallPlan? plan = null; bool installed = false, parentExited = false;
        bool running = true;
        var status = new TextBlock { Text = "等待编辑器退出…", Margin = new Thickness(0, 0, 0, 14), TextWrapping = TextWrapping.Wrap };
        var panel = new StackPanel { Margin = new Thickness(24) }; panel.Children.Add(status);
        panel.Children.Add(new ProgressBar { Height = 7, IsIndeterminate = true });
        var window = new Window { Title = "Nephren 正在更新", Width = 440, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterScreen, Content = panel };
        window.Closing += (_, args) => args.Cancel = running;
        try
        {
            if (new FileInfo(path).Length > 32 * 1024) throw new InvalidDataException("更新计划过大。");
            plan = JsonSerializer.Deserialize<UpdateInstallPlan>(await File.ReadAllTextAsync(path)) ?? throw new InvalidDataException("更新计划为空。");
            UpdateInstaller.ValidatePlan(plan);
            if (!Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory).Equals(Path.TrimEndingDirectorySeparator(plan.StagingDirectory), StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("更新程序位置不匹配。");
            window.Show();
            Process? parent = null;
            try { parent = Process.GetProcessById(plan.ParentProcessId); } catch (ArgumentException) { parentExited = true; }
            if (parent is not null)
            {
                using (parent)
                {
                    if (parent.StartTime.ToUniversalTime().Ticks != plan.ParentStartUtcTicks || !string.Equals(parent.MainModule?.FileName, Path.Combine(plan.InstallDirectory, "Nephren.exe"), StringComparison.OrdinalIgnoreCase)) throw new IOException("待关闭的程序已变化。");
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                    await parent.WaitForExitAsync(timeout.Token); parentExited = true;
                }
            }
            foreach (var peer in Process.GetProcessesByName("Nephren"))
                using (peer) if (peer.Id != Environment.ProcessId && string.Equals(peer.MainModule?.FileName, Path.Combine(plan.InstallDirectory, "Nephren.exe"), StringComparison.OrdinalIgnoreCase)) throw new IOException("另一个 Nephren 仍在使用当前程序，请关闭后重试。");
            var progress = new Progress<string>(message =>
            {
                status.Text = message;
                try { File.AppendAllText(path + ".progress.log", DateTime.UtcNow.ToString("O") + " " + message + "\n"); } catch (IOException) { }
            });
            await Task.Run(() => UpdateInstaller.Apply(plan, progress: progress)); installed = true;
            status.Text = "正在打开新版本…";
            Restart(plan);
            try { await File.WriteAllTextAsync(path + ".result.json", JsonSerializer.Serialize(new { success = true, plan.BackupDirectory })); } catch (IOException) { }
            return 0;
        }
        catch (Exception error)
        {
            string message = error.Message;
            if (installed && plan is not null)
                try { UpdateInstaller.RollBack(plan); } catch (Exception rollback) { message += "\n回退失败：" + rollback.Message; }
            if (plan is not null && parentExited)
                try { Restart(plan); } catch (Exception restart) { message += "\n重新打开失败：" + restart.Message; }
            try { await File.WriteAllTextAsync(path + ".result.json", JsonSerializer.Serialize(new { success = false, message })); } catch (IOException) { }
            MessageBox.Show("更新未完成，原程序与下载资料已保留。\n" + message, "Nephren 软件更新", MessageBoxButton.OK, MessageBoxImage.Warning);
            return 1;
        }
        finally { running = false; window.Close(); }
    }
    private static void Restart(UpdateInstallPlan plan)
    {
        var start = new ProcessStartInfo(Path.Combine(plan.InstallDirectory, "Nephren.exe")) { WorkingDirectory = plan.InstallDirectory, UseShellExecute = false };
        start.ArgumentList.Add("--settings"); start.ArgumentList.Add(plan.SettingsPath);
        using var child = Process.Start(start) ?? throw new IOException("无法重新打开编辑器。");
    }
}
