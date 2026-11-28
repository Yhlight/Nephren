using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Nephren.Core;

namespace Nephren.Desktop;

internal sealed class ConfigurationWindow:EditorDialog
{
    private readonly ConfigurationStore store;
    private ConfigurationState state=null!;
    private ConfigurationBackup? selected;
    private readonly ListBox backups;
    private readonly TextBox preview;
    private readonly TextBlock summary;
    private readonly TextBlock status;
    private readonly Button export;
    private readonly Button restore;
    private readonly Button reset;
    internal bool Changed { get; private set; }

    internal ConfigurationWindow(ConfigurationStore store):base("Nephren 配置备份与恢复",740)
    {
        this.store=store;
        ((Border)Content).Background=(System.Windows.Media.Brush)FindResource("Background");
        AddTitle("配置备份与恢复");
        AddNote().Text="配置包括游戏/作品目录、转码位置、窗口偏好、文件选择与素材绑定。导出的是已保存配置，含私有路径；不包含作品、工作区草稿或素材原文件。恢复只写入配置，重启后生效。";
        summary=AddNote();
        var actions=new WrapPanel(); Panel.Children.Add(actions);
        AddButton(actions,"重新检查",Refresh);
        export=AddButton(actions,"导出配置…",Export);
        AddButton(actions,"选择配置备份…",ChooseBackup);
        AddButton(actions,"打开配置目录",OpenDirectory);
        backups=new ListBox { Height=88,Margin=new Thickness(0,8,0,5),DisplayMemberPath=nameof(ConfigurationBackup.Message) };
        System.Windows.Automation.AutomationProperties.SetName(backups,"配置原始备份"); Panel.Children.Add(backups);
        preview=new TextBox { IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            Height=132,Padding=new Thickness(7),Background=(System.Windows.Media.Brush)FindResource("Raised"),Foreground=(System.Windows.Media.Brush)FindResource("Text") };
        System.Windows.Automation.AutomationProperties.SetName(preview,"配置备份预览"); Panel.Children.Add(preview);
        var recoveryActions=new WrapPanel(); Panel.Children.Add(recoveryActions);
        restore=AddButton(recoveryActions,"恢复选中配置…",Restore);
        reset=AddButton(recoveryActions,"保留原件并重置配置…",Reset);
        AddNote().Text="改变配置前保留按内容指纹命名的原始文件，同一内容只保留一份，不自动清理。损坏备份和较新格式会保护；较新配置请使用匹配版本或独立 --settings 路径。恢复不会搬迁作品，换电脑时请核对目录。";
        status=AddNote();
        var close=new StackPanel { HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,9,0,0) };
        AddButton(close,"关闭",Close); Panel.Children.Add(close); FitToWorkArea(close);
        backups.SelectionChanged+=(_,_)=>Safe(()=>Select(backups.SelectedItem as ConfigurationBackup));
        Loaded+=(_,_)=>Safe(Refresh);
    }
    private Button AddButton(Panel panel,string title,Action action)
    {
        var button=new Button { Content=title,HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,6,7,3) };
        button.Click+=(_,_)=>Safe(action); panel.Children.Add(button); return button;
    }
    private void Safe(Action action)
    {
        try { action(); }
        catch(Exception error) when(error is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { DiagnosticLog.Error("配置备份与恢复",error); ShowError(status,error.Message); }
    }
    private void Refresh()
    {
        var inspected=OperationWindow.Run(this,"核对配置与备份",_=>Task.Run(()=>(store.Load(),store.Backups())));
        state=inspected.Item1;
        summary.Text=state.Message+"\n当前配置："+store.Path+"\n读取来源："+state.SourcePath+"\n原始备份："+store.BackupDirectory;
        backups.ItemsSource=inspected.Item2.Select(item=>item with { Message=item.UpdatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")+" · 格式 "+item.Version+" · "+item.Writer+" · "+item.Message }).ToArray();
        backups.SelectedIndex=-1; Select(null);
        export.IsEnabled=state.CanWrite;
        reset.IsEnabled=!state.Future && state.Fingerprint is not null;
        status.Text=inspected.Item2.Count == 0 ? "尚无原始备份。首次改变已有配置前会自动保留原件，也可先导出当前已保存配置。" : "已核对 "+inspected.Item2.Count+" 份原始备份。";
    }
    private void Select(ConfigurationBackup? backup)
    {
        selected=null; restore.IsEnabled=false; preview.Clear();
        if(backup is null) return;
        if(!backup.CanRestore) { preview.Text=backup.Message+"\n"+backup.Path; return; }
        var verified=store.InspectBackup(backup.Path);
        if(verified.Fingerprint != backup.Fingerprint) throw new IOException("备份已变化，请重新选择。");
        var values=store.ReadBackupValues(verified);
        selected=verified;
        preview.Text=$"格式 {verified.Version} · 写入版本 {verified.Writer}\n备份：{verified.Path}\nSHA-256：{verified.Fingerprint}\n"+
            "游戏目录："+Value(values,"GamePath")+"\n作品目录："+Value(values,"DataDirectory")+"\n转码程序："+Value(values,"FfmpegPath")+
            "\n离线工作："+Value(values,"WorkOffline")+"\n素材绑定："+((values["ArtworkBindings"] as JsonObject)?.Count ?? 0)+"\n文件选择组："+((values["LastFiles"] as JsonObject)?.Count ?? 0)+
            "\n恢复后需重启，不会搬迁作品或读取目标游戏。";
        restore.IsEnabled=!state.Future && state.Fingerprint is not null;
    }
    private static string Value(JsonObject values,string name) => values[name]?.ToString() ?? "未设置";
    private void Export()
    {
        var picker=new SaveFileDialog { Title="导出已保存配置",Filter="Nephren 配置备份|*.nephren-settings",FileName="Nephren-settings-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".nephren-settings" };
        if(WorkspaceMessageBox.ShowDialog(picker,this) == true) ExportTo(picker.FileName);
    }
    private void ExportTo(string path)
    { store.Export(state,path); status.Text="已导出保存配置到 "+path+"。请自行保管其中的私有路径。"; }
    private void ChooseBackup()
    {
        var picker=new OpenFileDialog { Title="选择配置备份",Filter="Nephren 配置与原始备份|*.nephren-settings;*.json" };
        if(WorkspaceMessageBox.ShowDialog(picker,this) == true) LoadBackup(picker.FileName);
    }
    private void LoadBackup(string path)
    { Select(null); backups.SelectedIndex=-1; Select(store.InspectBackup(path)); }
    private void Restore()
    {
        if(selected is null || !restore.IsEnabled) return;
        if(WorkspaceMessageBox.Show(this,"恢复预览中的配置？\n当前原始文件会先备份；目录与偏好在重启后应用，当前作品不会搬迁。请先核对预览中的作品目录。","恢复配置",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No) != MessageBoxResult.Yes) return;
        ApplyBackup();
    }
    private void ApplyBackup()
    {
        if(selected is null) throw new InvalidOperationException("请先选择并核对配置备份。");
        state=store.Restore(state,selected); Changed=true; DialogResult=true;
    }
    private void Reset()
    {
        if(WorkspaceMessageBox.Show(this,"保留原始文件并重置配置？\n游戏/作品目录、素材绑定、窗口偏好和文件选择会在重启后使用默认值。作品与工作区文件保持原样。","重置配置",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No) != MessageBoxResult.Yes) return;
        state=store.Reset(state); Changed=true; DialogResult=true;
    }
    private void OpenDirectory()
    {
        string directory=Path.GetDirectoryName(store.Path)!;
        if(!Directory.Exists(directory)) throw new DirectoryNotFoundException("配置目录尚未创建。首次保存后可打开。");
        Process.Start(new ProcessStartInfo(directory) { UseShellExecute=true });
    }
}
