using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Nephren.Desktop;

public partial class CastleEditor
{
    private void ExportStagesClick(object sender, RoutedEventArgs e)
    {
        if (document is null || document.Stages.Count == 0 || exportingPreview || OperationWindow.IsBusy) return;
        StopPlayback(); var owner = Window.GetWindow(this);
        try
        {
            var options = new BlueprintImageExportWindow(true) { Owner = owner };
            if (options.ShowDialog() != true) return;
            var picker = new OpenFolderDialog { Title = "选择阶段预览图的保存目录" };
            if (WorkspaceMessageBox.ShowDialog(picker, owner) != true) return;
            string name = SafeImageName(document.Title) + "-施工阶段";
            string destination = Path.Combine(picker.FolderName, name);
            for (int number = 2; Directory.Exists(destination) || File.Exists(destination); number++) destination = Path.Combine(picker.FolderName, name + "-" + number);
            exportingPreview = true;
            var progress = new StageExportProgressWindow { Owner = owner };
            progress.Work = () => ExportStageImagesAsync(destination, options.LongEdge, progress.SetProgress, () => progress.Cancelled);
            progress.ShowDialog();
            if (progress.Failure is { } failure) throw failure;
            if (progress.Cancelled) Message?.Invoke(this, "已取消阶段预览图导出。");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException or System.Runtime.InteropServices.COMException)
        { DiagnosticLog.Error("导出阶段预览图", error); Message?.Invoke(this, error.Message); }
        finally { exportingPreview = false; }
    }
    internal async Task ExportStageImagesAsync(string destination, int longEdge, Action<string, int, int> report, Func<bool> cancelled)
    {
        var source = document ?? throw new InvalidOperationException("请先打开蓝图。");
        if (source.Stages.Count == 0) throw new InvalidOperationException("请先创建施工阶段。");
        if (Directory.Exists(destination) || File.Exists(destination)) throw new IOException("输出目录已存在，请选择新目录。");
        string temporary = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(destination))!, ".nephren-stage-images-" + Guid.NewGuid().ToString("N"));
        var stages = source.Stages.ToArray(); long revision = source.ContentVersion; int count = steps.Count;
        Directory.CreateDirectory(temporary);
        try
        {
            for (int index = 0; index < stages.Length; index++)
            {
                if (cancelled()) throw new OperationCanceledException();
                var stage = stages[index]; report(stage.Name, index, stages.Length);
                await Dispatcher.Yield(DispatcherPriority.Background);
                if (cancelled()) throw new OperationCanceledException();
                if (!ReferenceEquals(source, document) || revision != source.ContentVersion) throw new IOException("导出期间蓝图内容发生变化，请重试。");
                var image = Map.CreateStagePreviewImage(stage.Last, longEdge, $"{stage.Name} · 第 {stage.Last + 1} 步 / {count}");
                await Task.Run(() => BlueprintPreviewPng.Save(image, Path.Combine(temporary, $"{index + 1:00}-{SafeImageName(stage.Name)}.png")));
            }
            if (cancelled()) throw new OperationCanceledException();
            Directory.Move(temporary, destination);
            Message?.Invoke(this, "已导出阶段预览图 · " + destination);
        }
        finally
        {
            if (Directory.Exists(temporary))
            {
                foreach (string file in Directory.EnumerateFiles(temporary)) File.Delete(file);
                Directory.Delete(temporary);
            }
        }
    }
    private static string SafeImageName(string value)
    {
        foreach (char invalid in Path.GetInvalidFileNameChars()) value = value.Replace(invalid, '_');
        value = value.Trim().TrimEnd('.');
        return value.Length == 0 ? "蓝图" : value[..Math.Min(value.Length, 80)];
    }
}

internal sealed class StageExportProgressWindow : EditorDialog
{
    private readonly TextBlock status;
    private bool finished;
    internal Func<Task>? Work { get; set; }
    internal Exception? Failure { get; private set; }
    internal bool Cancelled { get; private set; }
    internal StageExportProgressWindow() : base("导出阶段预览图", 430)
    {
        AddTitle("导出阶段预览图"); status = AddNote();
        var cancel = new Button { Content = "取消", HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        cancel.Click += (_, _) => { Cancelled = true; cancel.IsEnabled = false; status.Text = "正在结束当前图片…"; }; Panel.Children.Add(cancel);
        Closing += (_, e) => { if (!finished) { Cancelled = true; e.Cancel = true; } };
        Loaded += async (_, _) =>
        {
            try { if (Work is not null) await Work(); }
            catch (OperationCanceledException) { Cancelled = true; }
            catch (Exception error) { Failure = error; }
            finally { finished = true; DialogResult = Failure is null && !Cancelled; }
        };
    }
    internal void SetProgress(string stage, int index, int count) => status.Text = $"{index + 1} / {count} · {stage}";
}
