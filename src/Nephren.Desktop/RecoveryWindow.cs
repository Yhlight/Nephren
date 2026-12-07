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
    private readonly IReadOnlyList<LordWorkspaceSession> openSessions;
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

    internal RecoveryWindow(string dataRoot,string cacheRoot,LordWorkspaceSession? active) : this(dataRoot,cacheRoot,active,null) { }
    internal RecoveryWindow(string dataRoot,string cacheRoot,LordWorkspaceSession? active,
        IReadOnlyList<LordWorkspaceSession>? openSessions) : base("Nephren 恢复中心",820)
    {
        ShortcutReference.BindHelp(this, "recovery");
        this.dataRoot = dataRoot; this.cacheRoot = cacheRoot; this.active = active;
        this.openSessions = openSessions ?? (active is null ? [] : [active]);
        ((Border)Content).Background = (System.Windows.Media.Brush)FindResource("Background");
        AddTitle("恢复中心");
        AddNote().Text = "选择记录恢复，或多选整理备份和启动提醒。";
        var tabs = new TabControl { MinHeight = 150, MaxHeight = 420, Margin = new Thickness(0,9,0,9) };
        Panel.Children.Add(tabs);
        StackPanel Tab(string title)
        {
            var panel = new StackPanel { Margin = new Thickness(9) };
            tabs.Items.Add(new TabItem { Header = title,Content = new ScrollViewer { Content = panel,VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(0), BorderThickness = new Thickness(0), Focusable = false, FocusVisualStyle = null } });
            return panel;
        }
        var drafts = Tab("工作区与备份");
        var actions = new WrapPanel(); drafts.Children.Add(actions);
        AddButton(actions,"刷新",RefreshRecords);
        backupRecord = AddButton(actions,"备份工作区…",BackupSelected);
        restoreRecord = AddButton(actions,"恢复所选记录",RestoreSelected);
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
        AddNote(saved).Text = "整份恢复创建新作品；恢复单个文件写入当前作品，可撤销。";
        histories = List(saved,105,"已保存的历史版本");
        historyFiles = List(saved,100,"历史版本文件"); historyFiles.DisplayMemberPath = nameof(ArchivedWorkspaceFile.Path);
        var historyActions = new WrapPanel { Margin = new Thickness(0,4,0,0) }; saved.Children.Add(historyActions);
        restoreHistory = AddButton(historyActions,"恢复为新作品",RestoreHistory);
        restoreHistory.ToolTip = "使用下方名称创建新作品。";
        restoreFile = AddButton(historyActions,"恢复所选文件",RestoreFile);
        restoreFile.ToolTip = active is null ? "先打开目标作品，再选择历史文件。" : "恢复到当前作品「"+active.Name+"」。";
        ToolTipService.SetShowOnDisabled(restoreFile,true);
        AddNote(saved).Text = active is null ? "单文件恢复：尚未打开目标作品。" : "单文件恢复到："+active.Name;
        var trash = Tab("已删除的领主");
        deleted = List(trash,190,"已删除的领主"); deleted.DisplayMemberPath = nameof(ArchivedCustomLord.Name);
        restoreDeleted = AddButton(trash,"恢复为新作品",RestoreDeleted);
        AddNote(trash).Text = "输入新名称恢复领主。";
        var backups = Tab("导入备份");
        AddButton(backups,"选择备份文件…",SelectBackup);
        backupInfo = AddNote(backups); backupInfo.Text = "未选择备份文件。";
        restoreBackup = AddButton(backups,"恢复此备份",RestoreBackup);
        var transactions = Tab("未完成的写入");
        transactionInfo = AddNote(transactions);
        AddButton(transactions,"恢复未完成写入",RecoverTransactions);
        AddButton(drafts,"打开选中记录所在目录",()=> { if (records.SelectedItem is WorkspaceRecoveryEntry entry) OpenFolder(entry.Directory); });
        AddLabel("恢复副本名称");
        name = new TextBox { Text = "恢复作品",Padding = new Thickness(7),Margin = new Thickness(0,4,0,5) };
        System.Windows.Automation.AutomationProperties.SetName(name,"恢复副本名称"); Panel.Children.Add(name);
        continueOriginal = new CheckBox { Content = "继续保存到原领主",ToolTip="原作品目录与当前目录相同时可用。",Margin = new Thickness(0,3,0,6) };
        ToolTipService.SetShowOnDisabled(continueOriginal,true);
        Panel.Children.Add(continueOriginal);
        var destination=AddNote(); destination.Text = "保存目录："+dataRoot;
        destination.ToolTip="额外恢复资料位于工作区的 recovery-material 文件夹。";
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
        InitializeRecoveryMenus();
        Loaded += (_,_)=>Safe(RefreshRecords);
    }
    private Button AddButton(System.Windows.Controls.Panel panel,string text,Action action)
    {
        var button = new Button { Content = text,Margin = new Thickness(0,0,7,6),HorizontalAlignment = HorizontalAlignment.Left };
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
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.ExternalException)
        { DiagnosticLog.Error("恢复中心",error); ShowError(status,error.Message); }
    }
    private void RefreshRecords()
    {
        var selection=SelectedRecords().Select(entry=>entry.Directory).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var inventory = OperationWindow.Run(this,"检查恢复资料",progress=>Task.Run(()=>
        {
            progress.Report(new("核对工作区记录与内容"));
            var caches = LordWorkspaceSession.InspectRecoveries(cacheRoot,active,openSessions);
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
            ResetDetailsView();
            return;
        }
        var entry=selected[0];
        details.Text = $"{entry.Name}\n{entry.Status}{(entry.Ignored ? " · 已忽略启动提醒" : "")}\n恢复格式 {entry.Format} · 写入版本 {entry.Writer}\n{entry.FileCount} 个文件 · 可撤销 {entry.UndoCount} 步 · 可重做 {entry.RedoCount} 步 · 原始输入{(entry.HasDraft ? "已保留" : "无")}\n原作品目录：{entry.DataDirectory}\n恢复记录：{entry.Directory}\n\n与保存基准比较：\n"+
            string.Join("\n",entry.Changes.Take(100).Select(change=>change.Description+" · "+change.Path));
        ResetDetailsView();
        continueOriginal.IsEnabled = entry.CanContinue && string.Equals(Path.GetFullPath(entry.DataDirectory),Path.GetFullPath(dataRoot),StringComparison.OrdinalIgnoreCase);
        SuggestName(entry.Name);
    }
    private void ResetDetailsView() { details.CaretIndex = 0; details.ScrollToHome(); }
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
        var owner = openSessions.FirstOrDefault(session => string.Equals(session.CacheDirectory,entry.Directory,StringComparison.OrdinalIgnoreCase));
        if (entry.Active && owner is null) throw new IOException("活动工作区已变化，请刷新后重试。");
        owner?.RetryStaging();
        OperationWindow.Run(this,"备份完整工作区",progress=>Task.Run(()=>
        { if (owner is not null) owner.ExportBackup(path,progress); else LordWorkspaceSession.ExportRecoveryBackup(entry,path,progress); }));
        status.Text = "备份已保存到 "+path;
    }
    private void RemoveSelected()
    {
        var selected=SelectedRecords(); int count=selected.Count(entry=>entry.CanRemove && !entry.Active);
        if(count == 0) return;
        if (WorkspaceMessageBox.Show(this,$"移除所选 {count} 份记录及其草稿、撤销历史？\n{selected.Length-count} 份当前或无法移除的记录将跳过。","移除恢复记录",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No) != MessageBoxResult.Yes) return;
        RemoveSelectedRecords();
    }
    private void ShowHistory()
    {
        if (histories.SelectedItem is not WorkspaceHistoryEntry entry) { restoreHistory.IsEnabled = false; historyFiles.ItemsSource = null; return; }
        historyFiles.ItemsSource = OperationWindow.Run(this,"读取历史文件清单",_=>Task.Run(()=>WorkspaceStorageService.RevisionFiles(dataRoot,entry).Where(file => !CastleDocument.IsCompanion(file.Path) && !file.Path.Contains(".nephren-blueprint.unbound-", StringComparison.OrdinalIgnoreCase)).ToArray()));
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
        if (WorkspaceMessageBox.Show(this,$"将 {file.Path}\n从“{file.Owner}”恢复到“{active.Name}”？\n此操作将替换当前文件，可撤销。","恢复历史文件",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No) != MessageBoxResult.Yes) return;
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
