using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Nephren.Core;

namespace Nephren.Desktop;

internal sealed class LordPresetBatchWindow : EditorDialog
{
    private sealed class TargetRow : INotifyPropertyChanged
    {
        private bool use;
        public bool Use { get => use; set { use = value; PropertyChanged?.Invoke(this, new(nameof(Use))); } }
        public required string Owner { get; init; }
        public required string Name { get; init; }
        public required string Path { get; init; }
        public event PropertyChangedEventHandler? PropertyChanged;
    }
    private readonly LordBehaviorBatch service = new();
    private readonly DataGrid targets = new() { AutoGenerateColumns = false, CanUserAddRows = false, MaxHeight = 160, MinHeight = 80, EnableRowVirtualization = true };
    private readonly DataGrid changes = new() { AutoGenerateColumns = false, CanUserAddRows = false, IsReadOnly = true, MaxHeight = 240, MinHeight = 90, EnableRowVirtualization = true };
    private readonly ComboBox backups = new() { DisplayMemberPath = "Label" };
    private readonly TextBlock status;
    private readonly Button apply;
    private readonly string root;
    private readonly string? excludedDirectory, excludedFile;
    private readonly LordBehaviorPreset? preset;
    private LordBatchPlan? plan;
    private bool busy;
    private sealed record BackupRow(LordBatchBackup Backup) { public string Label => $"{Backup.SavedUtc.ToLocalTime():yyyy-MM-dd HH:mm} · {Backup.Name} · {Backup.Files} 份行为"; }
    private sealed record ChangeRow(string File, string Parameter, string Before, string After);
    internal LordPresetBatchWindow(string root, LordBehaviorPreset? preset, string? excludedDirectory, string? excludedFile) : base("批量应用行为预设", 900)
    {
        this.root = root; this.preset = preset; this.excludedDirectory = excludedDirectory; this.excludedFile = excludedFile;
        ((Border)Content).Background = (System.Windows.Media.Brush)FindResource("Background"); backups.Background = (System.Windows.Media.Brush)FindResource("Raised"); backups.Foreground = (System.Windows.Media.Brush)FindResource("Text"); backups.BorderBrush = (System.Windows.Media.Brush)FindResource("Border");
        AddTitle(preset is null ? "批量应用记录" : "批量应用 · " + preset.Name);
        AddNote().Text = "选择行为文件后预览逐项差异，确认后写入并保存批量备份。当前正在编辑的领主可在行为页直接应用。";
        targets.Columns.Add(PresetGrid.SelectColumn());
        targets.Columns.Add(new DataGridTextColumn { Header = "领主", Binding = new Binding("Owner"), IsReadOnly = true, Width = 160 });
        targets.Columns.Add(new DataGridTextColumn { Header = "行为文件", Binding = new Binding("Name"), IsReadOnly = true, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        var rows = new LordDeployment(root).Installed().SelectMany(owner => owner.Files(".lordjson").Where(path => !Excluded(path)).Select(path => new TargetRow { Owner = owner.Name, Name = System.IO.Path.GetFileName(path), Path = path })).ToArray(); targets.ItemsSource = rows;
        Panel.Children.Add(targets); targets.Visibility = preset is null ? Visibility.Collapsed : Visibility.Visible;
        var tools = new WrapPanel(); Panel.Children.Add(tools);
        Add("全选文件", () => { foreach (var row in rows) row.Use = true; }, preset is not null); Add("取消选择", () => { foreach (var row in rows) row.Use = false; }, preset is not null);
        Add("预览所选文件", async () => await Preview(false), preset is not null);
        Panel.Children.Add(backups); Add("预览撤销所选批量记录", async () => await Preview(true), true);
        foreach (var (header, path, width) in new[] { ("文件", "File", 200d), ("参数", "Parameter", 180d), ("当前值", "Before", 180d), ("应用值", "After", 180d) }) changes.Columns.Add(new DataGridTextColumn { Header = header, Binding = new Binding(path), Width = width });
        PresetGrid.Style(targets); PresetGrid.Style(changes);
        Panel.Children.Add(changes); status = AddNote(); status.TextWrapping = TextWrapping.Wrap;
        apply = AddActions("应用所示更改", async () => await Apply(), "关闭"); apply.IsEnabled = false;
        FeatureGuide.AttachHelp(this, apply, "behavior-batch", "behavior");
        foreach (var row in rows) row.PropertyChanged += (_, _) => { plan = null; apply.IsEnabled = false; changes.ItemsSource = null; };
        backups.SelectionChanged += (_, _) => { plan = null; apply.IsEnabled = false; changes.ItemsSource = null; };
        Closing += (_, e) => { if (busy) e.Cancel = true; };
        ReloadBackups(); FitToWorkArea();
        void Add(string label, Action action, bool enabled) { var button = new Button { Content = label, IsEnabled = enabled, Margin = new(0, 5, 7, 5) }; button.Click += (_, _) => action(); tools.Children.Add(button); }
    }
    private bool Excluded(string path) => excludedFile is not null && path.Equals(excludedFile, StringComparison.OrdinalIgnoreCase) || excludedDirectory is not null && path.StartsWith(excludedDirectory.TrimEnd('\\', '/') + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    private void ReloadBackups()
    {
        try { backups.ItemsSource = service.Backups(root).Select(item => new BackupRow(item)).ToArray(); backups.SelectedIndex = 0; if (service.ReadProblems.Count > 0) status.Text = string.Join("\n", service.ReadProblems); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException) { status.Text = error.Message; }
    }
    private async Task Preview(bool undo)
    {
        if (busy) return;
        targets.CommitEdit(); var paths = targets.Items.Cast<TargetRow>().Where(row => row.Use).Select(row => row.Path).ToArray(); var backup = backups.SelectedItem as BackupRow;
        await Work(async () =>
        {
            plan = await Task.Run(() => undo ? backup is null ? throw new InvalidDataException("请选择批量记录。") : service.PreviewUndo(root, backup.Backup.Id) : service.Preview(root, paths, preset!));
            if (plan.Files.Any(file => Excluded(System.IO.Path.Combine(root, file.Path)))) { plan = null; throw new InvalidDataException("记录包含当前正在编辑的领主，请先关闭该作品后撤销批量应用。"); }
            changes.ItemsSource = plan.Files.SelectMany(file => file.Changes.Select(change => new ChangeRow(file.Path, change.Label, change.Before, change.After))).ToArray();
            status.Text = plan.Files.Count == 0 ? "所选行为已经使用这些参数。" : $"将修改 {plan.Files.Count} 份行为、{plan.Files.Sum(file => file.Changes.Count)} 项参数。";
        });
    }
    private async Task Apply()
    {
        if (busy || plan is null) return; var accepted = plan;
        await Work(async () => { await Task.Run(() => service.Apply(accepted)); plan = null; changes.ItemsSource = null; ReloadBackups(); status.Text = $"已完成 {accepted.Files.Count} 份行为文件，可在批量记录中预览撤销。"; });
    }
    private async Task Work(Func<Task> action)
    {
        busy = true; IsEnabled = false;
        try { await action(); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException) { plan = null; ShowError(status, error.Message); }
        finally { busy = false; IsEnabled = true; apply.IsEnabled = plan?.Files.Count > 0; }
    }
}
