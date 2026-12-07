using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using Nephren.Core;

namespace Nephren.Desktop;

internal sealed class OperationWindow : EditorDialog
{
    private sealed class UiProgress(OperationWindow window, Action<WorkspaceOperationProgress> callback) : IProgress<WorkspaceOperationProgress>
    {
        public void Report(WorkspaceOperationProgress value) => window.Dispatcher.BeginInvoke(new Action(() => callback(value)));
    }
    private bool finished;
    internal static bool IsBusy { get; private set; }
    private OperationWindow(string title) : base(title, 440) { }

    internal static void Run(Window? owner, string title, Func<IProgress<WorkspaceOperationProgress>, Task> action) =>
        Run(owner, title, async progress => { await action(progress); return true; });

    internal static T Run<T>(Window? owner, string title, Func<IProgress<WorkspaceOperationProgress>, Task<T>> action)
    {
        using var timing=WorkflowTrace.Step("operation-window");
        if (IsBusy) throw new InvalidOperationException("请等待当前操作完成。");
        foreach (var main in Application.Current.Windows.OfType<MainWindow>()) main.CheckpointBeforeOperation();
        using var log = new DiagnosticLog.Scope(title);
        log.Report("开始");
        var dialog = new OperationWindow(title);
        if (owner?.IsVisible == true) dialog.Owner = owner;
        dialog.AddTitle(title);
        var phase = dialog.AddNote();
        phase.Text = "正在准备…";
        var bar = new ProgressBar { Height = 8, IsIndeterminate = true, Margin = new Thickness(0, 12, 0, 8) };
        dialog.Panel.Children.Add(bar);
        dialog.AddNote().Text = "处理期间暂时锁定编辑，完成后自动恢复。";
        T? result = default;
        ExceptionDispatchInfo? failure = null;
        var progress = new UiProgress(dialog, state =>
        {
            if (dialog.finished) return;
            phase.Text = state.Phase + (state.Total > 0 ? $" · {state.Completed} / {state.Total}" : "");
            bar.IsIndeterminate = state.Total <= 0;
            if (state.Total > 0) { bar.Maximum = state.Total; bar.Value = Math.Clamp(state.Completed, 0, state.Total); }
            log.Report(state.Phase);
        });
        dialog.Closing += (_, e) => { if (!dialog.finished) e.Cancel = true; };
        dialog.Loaded += async (_, _) =>
        {
            await Task.Yield();
            try { result = await action(progress); }
            catch (Exception error) { failure = ExceptionDispatchInfo.Capture(error); log.Fail(error); }
            finally { dialog.finished = true; dialog.DialogResult = failure is null; }
        };
        using var peers = WorkspaceMessageBox.BlockPeers(dialog);
        IsBusy = true;
        try { dialog.ShowDialog(); }
        finally { IsBusy = false; }
        failure?.Throw();
        return result!;
    }
}
