using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using Nephren.Core;

namespace Nephren.Desktop;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is ["--apply-update", string plan])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Shutdown(await UpdateRunner.Run(plan)); return;
        }
        if (e.Args is ["--read-game-lords", string gamePath, string output])
        {
            try
            {
                GameTemplates.ExportNativeLords(gamePath, output);
                Shutdown(0);
            }
            catch (Exception error)
            {
                File.WriteAllText(output + ".error", error.Message);
                Shutdown(1);
            }
            return;
        }

        string? settings = null;
        var files = new List<string>();
        for (int index = 0; index < e.Args.Length; index++)
        {
            if (e.Args[index] == "--settings" && index + 1 < e.Args.Length) settings = Path.GetFullPath(e.Args[++index]);
            else files.Add(e.Args[index]);
        }
        DiagnosticLog.Initialize(settings ?? Nephren.Desktop.MainWindow.DefaultConfigurationPath);
        DispatcherUnhandledException += (_, error) => DiagnosticLog.Error("未处理的界面异常", error.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, error) =>
        { if (error.ExceptionObject is Exception exception) DiagnosticLog.Error("未处理的进程异常", exception); };
        TaskScheduler.UnobservedTaskException += (_, error) => DiagnosticLog.Error("未观察的任务异常", error.Exception);
        var window = settings is null ? new MainWindow(files.FirstOrDefault()) : new MainWindow(files.FirstOrDefault(), settings);
        MainWindow = window;
        window.Show();
    }

    internal static async Task<IReadOnlyList<string>> ReadGameLords(string path)
    {
        string temporary = Path.Combine(Path.GetTempPath(), $"nephren-lords-{Guid.NewGuid():N}.json");
        string appHost = Path.ChangeExtension(typeof(App).Assembly.Location, ".exe");
        var startInfo = new ProcessStartInfo(File.Exists(appHost) ? appHost : "dotnet") { UseShellExecute = false, CreateNoWindow = true };
        if (!File.Exists(appHost))
            startInfo.ArgumentList.Add(typeof(App).Assembly.Location);
        startInfo.ArgumentList.Add("--read-game-lords");
        startInfo.ArgumentList.Add(path);
        startInfo.ArgumentList.Add(temporary);
        try
        {
            using Process process = Process.Start(startInfo) ?? throw new IOException("无法启动游戏模板读取进程。");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited)
                    process.Kill();
                await process.WaitForExitAsync();
                throw new IOException("读取游戏默认配置超时。");
            }
            if (process.ExitCode != 0)
                throw new InvalidDataException(File.Exists(temporary + ".error") ? await File.ReadAllTextAsync(temporary + ".error") : "无法从游戏读取默认行为。");
            var array = JsonNode.Parse(await File.ReadAllTextAsync(temporary))?.AsArray();
            return array?.Select(item => item!.ToJsonString()).ToArray() ?? throw new InvalidDataException("领主模板数据为空。");
        }
        finally
        {
            File.Delete(temporary);
            File.Delete(temporary + ".error");
        }
    }
}
