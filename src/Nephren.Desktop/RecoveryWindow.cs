using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Nephren.Core;

namespace Nephren.Desktop;

internal sealed record RecoveryRequest(string Kind,string Name,bool ContinueOriginal = false,WorkspaceRecoveryEntry? Entry = null,
    string? BackupPath = null,WorkspaceBackupInfo? Backup = null,WorkspaceHistoryEntry? History = null,ArchivedCustomLord? Deleted = null,ArchivedWorkspaceFile? File = null);

internal sealed partial class RecoveryWindow : EditorDialog
{
    private readonly string dataRoot;
    private readonly string cacheRoot;
    private readonly LordWorkspaceSession? active;
    private readonly ListBox records;
    private readonly ListBox histories;
    private readonly ListBox historyFiles;
    private readonly ListBox deleted;
    private readonly TextBox details;
    private readonly TextBox name;
    private readonly CheckBox continueOriginal;
    private readonly Button restoreRecord;
    private readonly Button backupRecord;
    private readonly Button removeRecord;
    private readonly Button restoreHistory;
    private readonly Button restoreFile;
    private readonly Button restoreDeleted;
    private readonly Button restoreBackup;
    private readonly TextBlock backupInfo;
    private readonly TextBlock transactionInfo;
    private readonly TextBlock status;
    private string? backupPath;
    private WorkspaceBackupInfo? backup;
    internal RecoveryRequest? Request { get; private set; }

    internal RecoveryWindow(string dataRoot,string cacheRoot,LordWorkspaceSession? active) : base("Nephren 恢复中心",820)
    {
        this.dataRoot = dataRoot; this.cacheRoot = cacheRoot; this.active = active;
        ((Border)Content).Background = (System.Windows.Media.Brush)FindResource("Background");
        AddTitle("恢复中心");
        AddNote().Text = "恢复到工作副本，保存后生效。可多选备份、移除或忽略启动提醒；忽略会保留记录，内容变化后重新提醒。";
        var tabs = new TabControl { Height = 380, Margin = new Thickness(0,9,0,7) };
        Panel.Children.Add(tabs);
        StackPanel Tab(string title)
        {
            var panel = new StackPanel { Margin = new Thickness(9) };
            tabs.Items.Add(new TabItem { Header = title,Content = new ScrollViewer { Content = panel,VerticalScrollBarVisibility = ScrollBarVisibility.Auto } });
            return panel;
        }
        var drafts = Tab("工作区与备份");
        var actions = new WrapPanel(); drafts.Children.Add(actions);
        AddButton(actions,"刷新",RefreshRecords);
        backupRecord = AddButton(actions,"备份工作区…",BackupSelected);
        restoreRecord = AddButton(actions,"恢复 / 迁移",RestoreSelected);
        removeRecord = AddButton(actions,"移除记录…",RemoveSelected);
        var selectionTools=new WrapPanel(); drafts.Children.Add(selectionTools);
        records = List(drafts,140,"工作区恢复记录");
        records.SelectionMode=SelectionMode.Extended;
        AddButton(selectionTools,"全选",()=>records.SelectAll());
        AddButton(selectionTools,"取消选择",()=>records.UnselectAll());
        ignoreRecord=AddButton(selectionTools,"忽略启动提醒",()=>ApplySelectedReminders(true));
        unignoreRecord=AddButton(selectionTools,"恢复启动提醒",()=>ApplySelectedReminders(false));
        details = TextArea(drafts,105,"恢复记录与变更对比");
        var saved = Tab("已保存的历史");
        AddNote(saved).Text = "每份记录保留完整旧版本，包括未变化媒体。可恢复整份为新作品，或将所选文件恢复到当前作品。";
        histories = List(saved,105,"已保存的历史版本");
        historyFiles = List(saved,100,"历史版本文件"); historyFiles.DisplayMemberPath = nameof(ArchivedWorkspaceFile.Path);
        restoreHistory = AddButton(saved,"整份历史恢复为新作品",RestoreHistory);
        restoreFile = AddButton(saved,active is null ? "先打开作品，才能恢复单个文件" : "所选文件恢复到当前作品「"+active.Name+"」",RestoreFile);
        var trash = Tab("已删除的领主");
        deleted = List(trash,190,"已删除的领主"); deleted.DisplayMemberPath = nameof(ArchivedCustomLord.Name);
        restoreDeleted = AddButton(trash,"恢复为新作品",RestoreDeleted);
        AddNote(trash).Text = "删除归档继续保留；配置、蓝图、媒体和附件复制到新的工作区。";
        var backups = Tab("还原备份与版本");
        AddButton(backups,"选择工作区备份…",SelectBackup);
        backupInfo = AddNote(backups); backupInfo.Text = "支持 .nephren-backup。先校验内容，再选择名称和目标。备份含完整作品与草稿，适合自行保管。";
        restoreBackup = AddButton(backups,"还原已校验的备份",RestoreBackup);
        AddNote(backups).Text = "当前恢复格式：3（preview.11）。可读取格式 1、2 并迁移到新副本，源记录不改写；旧格式无法重建从未保存的撤销历史。较新格式或损坏记录会保留并显示原因，请使用支持该格式的版本处理。工作区备份不包含整个领主库、全局历史池或程序设置。";
        var transactions = Tab("中断事务");
        transactionInfo = AddNote(transactions);
        AddButton(transactions,"尝试恢复中断写入",RecoverTransactions);
        AddNote(transactions).Text = "按原事务记录回滚或完成清理；外部修改、冲突或未知格式会阻止操作并保留副本。不会借此提交当前作品的草稿。";
        AddButton(drafts,"打开选中记录所在目录",()=> { if (records.SelectedItem is WorkspaceRecoveryEntry entry) OpenFolder(entry.Directory); });
        AddLabel("恢复副本名称");
        name = new TextBox { Text = "恢复作品",Padding = new Thickness(7),Margin = new Thickness(0,4,0,5) };
        System.Windows.Automation.AutomationProperties.SetName(name,"恢复副本名称"); Panel.Children.Add(name);
        continueOriginal = new CheckBox { Content = "继续原保存目标（仅适用于可核对的工作区或备份，且作品目录相同）",Margin = new Thickness(0,3,0,6) };
        Panel.Children.Add(continueOriginal);
        AddNote().Text = "副本保存目录："+dataRoot+"\n额外或未记录的原始资料会保留在新工作区的 recovery-material 中，供核对后手动导入。";
        status = AddNote();
        var close = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right,Margin = new Thickness(0,9,0,0) };
        AddButton(close,"忽略这些记录并关闭",IgnoreAllAndClose);
        AddButton(close,"关闭",Close); Panel.Children.Add(close); FitToWorkArea(close);
        records.SelectionChanged += (_,_)=>ShowRecord();
        histories.SelectionChanged += (_,_)=>Safe(ShowHistory);
        historyFiles.SelectionChanged += (_,_)=>restoreFile.IsEnabled = active is not null && historyFiles.SelectedItem is ArchivedWorkspaceFile;
        deleted.SelectionChanged += (_,_)=> { restoreDeleted.IsEnabled = deleted.SelectedItem is ArchivedCustomLord; if (deleted.SelectedItem is ArchivedCustomLord item) SuggestName(item.Name); };
        continueOriginal.Checked += (_,_)=>name.IsEnabled = false;
        continueOriginal.Unchecked += (_,_)=>name.IsEnabled = true;
        tabs.SelectionChanged += (_,e)=>
        {
            if (!ReferenceEquals(e.OriginalSource,tabs)) return;
            continueOriginal.IsChecked = false;
            if (tabs.SelectedIndex == 0) ShowRecord();
            else if (tabs.SelectedIndex == 3 && backup is { } current)
            {
                continueOriginal.IsEnabled = string.Equals(Path.GetFullPath(current.DataDirectory),Path.GetFullPath(dataRoot),StringComparison.OrdinalIgnoreCase);
                SuggestName(current.Name);
            }
            else continueOriginal.IsEnabled = false;
        };
        restoreRecord.IsEnabled = backupRecord.IsEnabled = removeRecord.IsEnabled = restoreHistory.IsEnabled = restoreFile.IsEnabled = restoreDeleted.IsEnabled = restoreBackup.IsEnabled = false;
        Loaded += (_,_)=>Safe(RefreshRecords);
    }
    private Button AddButton(System.Windows.Controls.Panel panel,string text,Action action)
    {
        var button = new Button { Content = text,Margin = new Thickness(0,5,7,3),HorizontalAlignment = HorizontalAlignment.Left };
        button.Click += (_,_)=>Safe(action); panel.Children.Add(button); return button;
    }
    private static ListBox List(StackPanel panel,double height,string label)
    {
        var list = new ListBox { Height = height,Margin = new Thickness(0,6,0,4) };
        System.Windows.Automation.AutomationProperties.SetName(list,label); panel.Children.Add(list); return list;
    }
    private TextBox TextArea(StackPanel panel,double height,string label)
    {
        var text = new TextBox { Height = height,IsReadOnly = true,AcceptsReturn = true,TextWrapping = TextWrapping.Wrap,VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = (System.Windows.Media.Brush)FindResource("Raised"),Foreground = (System.Windows.Media.Brush)FindResource("Text"),Padding = new Thickness(6) };
        System.Windows.Automation.AutomationProperties.SetName(text,label); panel.Children.Add(text); return text;
    }
    private void Safe(Action action)
    {
        try { action(); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { DiagnosticLog.Error("恢复中心",error); ShowError(status,error.Message); }
    }
    private void RefreshRecords()
    {
        var selection=SelectedRecords().Select(entry=>entry.Directory).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var inventory = OperationWindow.Run(this,"检查恢复资料",progress=>Task.Run(()=>
        {
            progress.Report(new("核对工作区记录与内容"));
            var caches = LordWorkspaceSession.InspectRecoveries(cacheRoot,active);
            progress.Report(new("核对历史和删除归档"));
            var versions = WorkspaceStorageService.InspectHistory(dataRoot);
            var trash = new LordDeployment(dataRoot).ArchivedCustomLords();
            return (caches,versions,trash);
        }));
        records.ItemsSource = inventory.caches;
        foreach(var entry in inventory.caches.Where(entry=>selection.Contains(entry.Directory))) records.SelectedItems.Add(entry);
        if(records.SelectedItems.Count == 0 && inventory.caches.Count > 0) records.SelectedIndex=0;
        ShowRecord();
        histories.ItemsSource = inventory.versions.Entries; historyFiles.ItemsSource = null; restoreHistory.IsEnabled = restoreFile.IsEnabled = false;
        deleted.ItemsSource = inventory.trash; restoreDeleted.IsEnabled = false;
        transactionInfo.Text = string.Join("\n",new[]{".nephren-pending",".nephren-workspace-pending"}.Select(folder=>folder+"："+(Directory.Exists(Path.Combine(dataRoot,folder)) ? "发现记录，可尝试恢复" : "无待处理事务")));
        status.Text = inventory.versions.Protected.Count == 0 ? "恢复资料已刷新。" : "部分历史已保护："+string.Join("；",inventory.versions.Protected.Take(3));
    }
    private void ShowRecord()
    {
        continueOriginal.IsChecked = false;
        var selected=SelectedRecords();
        backupRecord.IsEnabled=selected.Any(entry=>entry.CanBackup);
        removeRecord.IsEnabled=selected.Any(entry=>entry.CanRemove && !entry.Active);
        ignoreRecord.IsEnabled=selected.Any(entry=>CanSetReminder(entry) && !entry.Ignored);
        unignoreRecord.IsEnabled=selected.Any(entry=>CanSetReminder(entry) && entry.Ignored);
        backupRecord.Content=selected.Length > 1 ? "批量备份…" : "备份工作区…";
        removeRecord.Content=selected.Length > 1 ? "批量移除…" : "移除记录…";
        restoreRecord.IsEnabled=selected.Length == 1 && selected[0].CanRestore;
        continueOriginal.IsEnabled=false;
        if(selected.Length != 1)
        {
            details.Text=selected.Length == 0 ? "可使用 Ctrl / Shift 多选记录。" : $"已选择 {selected.Length} 份记录。恢复作品时请选择一份；备份、移除和提醒设置可批量处理。\n"+
                string.Join("\n",selected.Take(30).Select(entry=>entry.Name+" · "+(entry.Ignored ? "已忽略提醒 · " : "")+entry.Status));
            return;
        }
        var entry=selected[0];
        details.Text = $"{entry.Name}\n{entry.Status}{(entry.Ignored ? " · 已忽略启动提醒" : "")}\n恢复格式 {entry.Format} · 写入版本 {entry.Writer}\n{entry.FileCount} 个文件 · 可撤销 {entry.UndoCount} 步 · 可重做 {entry.RedoCount} 步 · 原始输入{(entry.HasDraft ? "已保留" : "无")}\n原作品目录：{entry.DataDirectory}\n恢复记录：{entry.Directory}\n\n与保存基准比较：\n"+
            string.Join("\n",entry.Changes.Take(100).Select(change=>change.Description+" · "+change.Path));
        continueOriginal.IsEnabled = entry.CanContinue && string.Equals(Path.GetFullPath(entry.DataDirectory),Path.GetFullPath(dataRoot),StringComparison.OrdinalIgnoreCase);
        SuggestName(entry.Name);
    }
    private void SuggestName(string source)
    {
        string candidate = source+" 恢复";
        var deployment = new LordDeployment(dataRoot);
        for (int index = 2; NameExists(deployment,candidate); index++) candidate = source+" 恢复 "+index;
        name.Text = candidate;
    }
    private string SelectedName()
    {
        string value = name.Text.Trim();
        if (NameExists(new LordDeployment(dataRoot),value)) throw new IOException("恢复名称或同名媒体目录已存在，请选择其他名称。");
        return value;
    }
    private static bool NameExists(LordDeployment deployment,string value) =>
        Directory.Exists(deployment.Destination(value,true)) || File.Exists(deployment.Destination(value,true)) ||
        Directory.Exists(deployment.MediaDirectory(value)) || File.Exists(deployment.MediaDirectory(value));
    private void RestoreSelected()
    {
        var selected=SelectedRecords();
        if (selected.Length != 1 || selected[0] is not { CanRestore: true } entry) return;
        bool original = continueOriginal.IsChecked == true && continueOriginal.IsEnabled;
        Request = new("record",original ? entry.Name : SelectedName(),original,Entry:entry); DialogResult = true;
    }
    private void BackupSelected()
    {
        var selected=SelectedRecords();
        if(!selected.Any(entry=>entry.CanBackup)) return;
        if(selected.Length > 1)
        {
            var folder=new OpenFolderDialog { Title="选择批量备份保存目录" };
            if(folder.ShowDialog(this) == true) BackupSelectedBatchTo(folder.FolderName);
            return;
        }
        var picker = new SaveFileDialog { Title = "保存完整工作区备份",Filter = "Nephren 工作区备份|*.nephren-backup",FileName = "Nephren-workspace-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".nephren-backup" };
        if (WorkspaceMessageBox.ShowDialog(picker,this) == true) BackupSelectedTo(picker.FileName);
    }
    private void BackupSelectedTo(string path)
    {
        var selected=SelectedRecords();
        if (selected.Length != 1 || selected[0] is not { CanBackup: true } entry) throw new InvalidOperationException("请选择一份可备份的工作区；多选时请使用批量备份。");
        OperationWindow.Run(this,"备份完整工作区",progress=>Task.Run(()=>
        { if (entry.Active && active is not null) active.ExportBackup(path,progress); else LordWorkspaceSession.ExportRecoveryBackup(entry,path,progress); }));
        status.Text = "备份已保存到 "+path+"。当前作品和原记录保持原样。";
    }
    private void RemoveSelected()
    {
        var selected=SelectedRecords(); int count=selected.Count(entry=>entry.CanRemove && !entry.Active);
        if(count == 0) return;
        if (WorkspaceMessageBox.Show(this,$"移除选中的 {count} 份有效工作区记录？\n草稿和这些记录的撤销历史将被移除，已保存作品不变。需要保留时请先备份。\n当前或受保护的 {selected.Length-count} 份记录将跳过。","移除恢复记录",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No) != MessageBoxResult.Yes) return;
        RemoveSelectedRecords();
    }
    private void ShowHistory()
    {
        if (histories.SelectedItem is not WorkspaceHistoryEntry entry) { restoreHistory.IsEnabled = false; historyFiles.ItemsSource = null; return; }
        historyFiles.ItemsSource = OperationWindow.Run(this,"读取历史文件清单",_=>Task.Run(()=>WorkspaceStorageService.RevisionFiles(dataRoot,entry)));
        restoreHistory.IsEnabled = true; SuggestName(entry.Name);
    }
    private void RestoreHistory()
    {
        if (histories.SelectedItem is not WorkspaceHistoryEntry entry) return;
        Request = new("history",SelectedName(),History:entry); DialogResult = true;
    }
    private void RestoreFile()
    {
        if (active is null || historyFiles.SelectedItem is not ArchivedWorkspaceFile file) return;
        if (WorkspaceMessageBox.Show(this,$"从“{file.Owner}”恢复 {file.Path} 到当前作品“{active.Name}”？\n当前文件内容可通过撤销恢复，其他原始输入会保留。保存全部后生效。","恢复历史文件",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No) != MessageBoxResult.Yes) return;
        Request = new("file",active.Name,File:file); DialogResult = true;
    }
    private void RestoreDeleted()
    {
        if (deleted.SelectedItem is not ArchivedCustomLord entry) return;
        Request = new("deleted",SelectedName(),Deleted:entry); DialogResult = true;
    }
    private void SelectBackup()
    {
        var picker = new OpenFileDialog { Title = "选择工作区备份",Filter = "工作区备份|*.nephren-backup|ZIP 文件|*.zip",CheckFileExists = true };
        if (WorkspaceMessageBox.ShowDialog(picker,this) == true) LoadBackup(picker.FileName);
    }
    private void LoadBackup(string path)
    {
        backup = null; backupPath = null; restoreBackup.IsEnabled = false;
        var inspected = OperationWindow.Run(this,"校验工作区备份",progress=>Task.Run(()=>LordWorkspaceSession.InspectBackup(path,progress)));
        backup = inspected; backupPath = path;
        backupInfo.Text = $"{inspected.Name} · {inspected.CreatedUtc.ToLocalTime():g}\n来源格式 {inspected.SourceFormat} · {inspected.Writer}\n{inspected.FileCount} 个文件 · 可撤销 {inspected.UndoCount} 步 · 可重做 {inspected.RedoCount} 步\n原始输入{(inspected.HasDraft ? "已保留" : "无")} · {inspected.ExtraCount} 份额外恢复资料 · {inspected.ContentBytes/(1024d*1024):F2} MiB 内容\n原作品目录：{inspected.DataDirectory}\n备份：{path}";
        restoreBackup.IsEnabled = true; continueOriginal.IsChecked = false;
        continueOriginal.IsEnabled = string.Equals(Path.GetFullPath(inspected.DataDirectory),Path.GetFullPath(dataRoot),StringComparison.OrdinalIgnoreCase);
        SuggestName(inspected.Name);
    }
    private void RestoreBackup()
    {
        if (backup is null || backupPath is null) return;
        bool original = continueOriginal.IsChecked == true && continueOriginal.IsEnabled;
        Request = new("backup",original ? backup.Name : SelectedName(),original,BackupPath:backupPath,Backup:backup); DialogResult = true;
    }
    private void RecoverTransactions()
    {
        OperationWindow.Run(this,"恢复中断写入",_=>Task.Run(()=>WorkspaceCommitService.Recover(dataRoot))); RefreshRecords();
    }
    private static void OpenFolder(string directory)
    {
        if (!Directory.Exists(directory)) throw new DirectoryNotFoundException("恢复目录已不存在，请刷新列表。");
        Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true });
    }
}
