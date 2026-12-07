using System.IO;
using System.Windows;
using System.Windows.Controls;
using Nephren.Core;
using Nephren.Desktop.Workspaces;

namespace Nephren.Desktop;

internal sealed class StorageWindow : EditorDialog
{
    private readonly string dataRoot;
    private readonly string cacheRoot;
    private readonly LordWorkspaceSession? workspace;
    private readonly IReadOnlyList<LordWorkspaceSession> openSessions;
    private readonly WorkspaceStorageService storage = new();
    private readonly TextBlock summary;
    private readonly TextBlock status;
    private readonly TextBox protectedItems;
    private readonly ListBox histories;
    private readonly Button delete;
    private readonly Button optimize;
    private WorkspaceHistoryUsage? historyUsage;
    private readonly DocumentMaintenance? documents;
    private DocumentCacheUsage? documentUsage;

    internal StorageWindow(string dataRoot, string cacheRoot, LordWorkspaceSession? workspace) : this(dataRoot,cacheRoot,workspace,null) { }
    internal StorageWindow(string dataRoot, string cacheRoot, LordWorkspaceSession? workspace,
        IReadOnlyList<LordWorkspaceSession>? openSessions) : this(dataRoot,cacheRoot,workspace,openSessions,null) { }
    internal StorageWindow(string dataRoot,string cacheRoot,LordWorkspaceSession? workspace,IReadOnlyList<LordWorkspaceSession>? openSessions,DocumentMaintenance? documents) : base("存储空间",740)
    {
        this.dataRoot = dataRoot;
        this.cacheRoot = cacheRoot;
        this.workspace = workspace;
        this.openSessions = openSessions ?? (workspace is null ? [] : [workspace]);
        this.documents=documents;
        AddTitle("存储空间");
        AddNote().Text = "先查看预计可释放空间与保留原因，再清理缓存。活动文件、续接资料、草稿和撤销历史会保留；预览后变化的文档跳过清理。";
        summary = AddNote();
        AddNote().Text = "数据目录：" + dataRoot + "\n工作区目录：" + cacheRoot;
        var actions = new WrapPanel { Margin = new Thickness(0, 12, 0, 8) };
        Panel.Children.Add(actions);
        AddButton(actions, "刷新", RefreshStorage);
        AddButton(actions, "清理无用缓存", CleanStorage);
        optimize = AddButton(actions, "优化旧历史", OptimizeStorage);
        AddLabel("已保存的历史版本（按 Ctrl 或 Shift 多选）");
        histories = new ListBox { Height = 190, SelectionMode = SelectionMode.Extended, Margin = new Thickness(0, 5, 0, 5) };
        System.Windows.Automation.AutomationProperties.SetName(histories, "已保存的历史版本");
        Panel.Children.Add(histories);
        delete = AddButton(Panel, "删除选中历史…", DeleteSelected);
        delete.IsEnabled = false;
        histories.SelectionChanged += (_, _) => delete.IsEnabled = histories.SelectedItems.Count > 0;
        ContextActions.AttachListMenu(histories, (menu, row) =>
        {
            if (row)
            {
                ContextActions.FromButton(menu, delete, "delete-history");
                ContextActions.Add(menu, "复制历史信息", (_, _) => Execute(() => Clipboard.SetText(string.Join("\n", histories.SelectedItems.Cast<WorkspaceHistoryEntry>()))));
                menu.Items.Add(new Separator());
            }
            ContextActions.Add(menu, "刷新", (_, _) => Execute(RefreshStorage));
            ContextActions.Add(menu, "全选", (_, _) => histories.SelectAll(), histories.Items.Count > 0);
            ContextActions.Add(menu, "取消选择", (_, _) => histories.UnselectAll(), histories.SelectedItems.Count > 0);
        });
        AddNote().Text = "按 Ctrl / Shift 多选历史版本。删除前会列出所选记录。";
        AddLabel("清理详情");
        protectedItems = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Height = 100, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(0, 4, 0, 0) };
        Panel.Children.Add(protectedItems);
        status = AddNote();
        AddActions("关闭", Close, "返回");
        FitToWorkArea();
        Loaded += (_, _) => RefreshStorage();
    }
    private Button AddButton(System.Windows.Controls.Panel panel, string label, Action action)
    {
        var button = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 8, 4) };
        button.Click += (_, _) => Execute(action);
        panel.Children.Add(button);
        return button;
    }
    private void Execute(Action action)
    {
        try { action(); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException or System.Runtime.InteropServices.ExternalException)
        { DiagnosticLog.Error("存储空间", error); ShowError(status, error.Message); }
    }
    private static string Size(long bytes) => bytes < 1024 ? $"{bytes} B" : bytes < 1024 * 1024 ? $"{bytes / 1024d:F1} KiB" : $"{bytes / (1024d * 1024):F2} MiB";
    private void RefreshStorage() => Execute(() =>
    {
        var usage = OperationWindow.Run(this, "统计存储空间", progress => Task.Run(() =>
        {
            progress.Report(new("核对缓存与历史引用"));
            var caches = LordWorkspaceSession.InspectCaches(cacheRoot, workspace, openSessions);
            var history = WorkspaceStorageService.InspectHistory(dataRoot);
            var documentCaches=documents?.Inspect();
            var retained = new List<string>();
            foreach (string name in new[] { ".nephren-trash", ".nephren-backups", ".nephren-pending", ".nephren-workspace-pending" })
            {
                string path = Path.Combine(dataRoot, name);
                if (!Directory.Exists(path)) continue;
                try
                {
                    WorkspaceStorageServiceBytes(path, out long bytes);
                    retained.Add($"{name}：{Size(bytes)}，保留恢复数据");
                }
                catch (IOException error) { retained.Add(name + "：已保护，" + error.Message); }
            }
            return (caches, history, retained,documentCaches);
        }));
        historyUsage = usage.history;
        documentUsage=usage.documentCaches;
        summary.Text = $"工作区缓存：{Size(usage.caches.StoredBytes)}\n独立文件缓存：{Size(documentUsage?.StoredBytes ?? 0)}\n历史占用：{Size(usage.history.StoredBytes)} · 完整文件内容：{Size(usage.history.LogicalBytes)}\n预计可释放：{Size(usage.caches.ReclaimableBytes + usage.history.ReclaimableBytes+(documentUsage?.ReclaimableBytes ?? 0))}（不包含选中历史）";
        histories.ItemsSource = usage.history.Entries;
        delete.IsEnabled = false;
        optimize.IsEnabled = usage.history.Entries.Any(entry => !entry.Shared) || usage.history.Entries.Any(entry => Directory.Exists(Path.Combine(dataRoot, ".nephren-revisions", entry.Key, "before")));
        protectedItems.Text = string.Join("\n", usage.caches.Entries.Select(entry => entry.Name + "：" + entry.Status)
            .Concat(documentUsage?.Entries.Select(entry=>"独立文件 · "+entry.Name+" · "+Size(entry.StoredBytes)+" · "+entry.Status) ?? []).Concat(usage.history.Protected).Concat(usage.retained));
        if (protectedItems.Text.Length == 0) protectedItems.Text = "没有额外的恢复数据。";
    });
    // Measure without traversing links. The core storage operations perform the same checks before deletion.
    private static void WorkspaceStorageServiceBytes(string path, out long bytes)
    {
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("目录是外部链接");
        long result = 0;
        foreach (string file in Directory.EnumerateFiles(path))
        {
            if (File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("文件是外部链接");
            result += new FileInfo(file).Length;
        }
        foreach (string child in Directory.EnumerateDirectories(path)) { WorkspaceStorageServiceBytes(child, out long childBytes); result += childBytes; }
        bytes = result;
    }
    private void CleanStorage()
    {
        if(documents is not null && documentUsage is null) { RefreshStorage();status.Text="已更新清理预览，核对上方预计释放空间后再次点击清理。";return; }
        var result = OperationWindow.Run(this, "清理无用缓存", progress => Task.Run(() =>
        {
            var cache = LordWorkspaceSession.CleanCaches(cacheRoot, workspace, progress, openSessions: openSessions);
            var history = storage.CleanHistoryBlocks(dataRoot);
            var document=documents is not null && documentUsage is not null ? documents.Clean(documentUsage,progress) : new StorageCleanupResult(0,0,[]);
            return new StorageCleanupResult(cache.ReclaimedBytes + history.ReclaimedBytes+document.ReclaimedBytes, cache.RemovedFiles + history.RemovedFiles+document.RemovedFiles, cache.Protected.Concat(history.Protected).Concat(document.Protected).ToArray());
        }));
        RefreshStorage();
        status.Text = $"已释放 {Size(result.ReclaimedBytes)}。" + (result.Protected.Count == 0 ? "" : $" {result.Protected.Count} 项因正在使用、未知内容或损坏而保留。\n" + string.Join("\n", result.Protected.Take(3)));
    }
    private void OptimizeStorage()
    {
        var result = OperationWindow.Run(this, "优化旧历史", progress => Task.Run(() => storage.OptimizeHistory(dataRoot, progress)));
        RefreshStorage();
        status.Text = $"已释放 {Size(result.ReclaimedBytes)}。";
    }
    private void DeleteSelected()
    {
        var selected = histories.SelectedItems.Cast<WorkspaceHistoryEntry>().ToArray();
        if (selected.Length == 0 || historyUsage is null) return;
        long estimate = OperationWindow.Run(this, "预览历史清理", _ => Task.Run(() => WorkspaceStorageService.EstimateHistoryDeletion(dataRoot, selected)));
        string names = string.Join("\n", selected.Take(8).Select(entry => entry.ToString()));
        if (selected.Length > 8) names += $"\n以及其他 {selected.Length - 8} 份记录";
        if (WorkspaceMessageBox.Show(this, $"删除这 {selected.Length} 份历史？预计释放 {Size(estimate)}。\n\n{names}\n\n删除后无法从这些记录恢复文件。", "删除历史版本", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        var result = OperationWindow.Run(this, "删除历史版本", progress => Task.Run(() => storage.DeleteHistory(dataRoot, selected, progress)));
        RefreshStorage();
        status.Text = $"已删除 {selected.Length} 份历史，释放 {Size(result.ReclaimedBytes)}。";
    }
}
