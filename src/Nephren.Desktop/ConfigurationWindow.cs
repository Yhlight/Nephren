using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Nephren.Core;

namespace Nephren.Desktop;

internal sealed partial class ConfigurationWindow:EditorDialog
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
    private readonly TextBox currentPath;
    internal bool Changed { get; private set; }

    internal ConfigurationWindow(ConfigurationStore store):base("Nephren 配置备份与恢复",740)
    {
        this.store=store;
        ((Border)Content).Background=(System.Windows.Media.Brush)FindResource("Background");
        AddTitle("配置备份与恢复");
        AddNote().Text="备份游戏与作品目录、窗口偏好、领主顺序和素材绑定。恢复后重启生效。";
        summary=AddNote();
        currentPath=new TextBox { IsReadOnly=true,TextWrapping=TextWrapping.NoWrap,Padding=new Thickness(6,4,6,4),Margin=new Thickness(0,4,0,2) };
        System.Windows.Automation.AutomationProperties.SetName(currentPath,"当前配置路径"); Panel.Children.Add(currentPath);
        var actions=new WrapPanel(); Panel.Children.Add(actions);
        AddButton(actions,"刷新",Refresh);
        export=AddButton(actions,"导出配置…",Export);
        AddButton(actions,"选择备份文件…",ChooseBackup);
        AddButton(actions,"打开配置目录",OpenDirectory);
        AddLabel("自动备份");
        backups=CreateBackupList();
        System.Windows.Automation.AutomationProperties.SetName(backups,"配置原始备份"); Panel.Children.Add(backups);
        Panel.Children.Add(emptyHint);
        AddLabel("备份详情");
        preview=new TextBox { IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            Height=152,Padding=new Thickness(7),Background=(System.Windows.Media.Brush)FindResource("Raised"),Foreground=(System.Windows.Media.Brush)FindResource("Text") };
        System.Windows.Automation.AutomationProperties.SetName(preview,"配置备份预览"); Panel.Children.Add(preview);
        status=AddNote();
        var footer=new DockPanel { LastChildFill=true,Margin=new Thickness(0,9,0,0) };
        var close=new StackPanel { HorizontalAlignment=HorizontalAlignment.Right }; DockPanel.SetDock(close,Dock.Right);
        AddButton(close,"关闭",Close); footer.Children.Add(close);
        var recoveryActions=new WrapPanel(); footer.Children.Add(recoveryActions);
        restore=AddButton(recoveryActions,"恢复选中配置…",Restore);
        reset=AddButton(recoveryActions,"重置配置…",Reset);
        Panel.Children.Add(footer); FitToWorkArea(footer);
        backups.SelectionChanged+=(_,_)=>Safe(()=>Select(backups.SelectedItem as ConfigurationBackup));
        ContextActions.AttachListMenu(backups,(menu,row)=>
        {
            if(row && backups.SelectedItem is ConfigurationBackup item)
            {
                ContextActions.FromButton(menu,restore,"restore-configuration");
                ContextActions.Add(menu,"复制备份路径",(_,_)=>Safe(()=>Clipboard.SetText(item.Path)));
                menu.Items.Add(new Separator());
            }
            ContextActions.Add(menu,"刷新",(_,_)=>Safe(Refresh));
        });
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
        catch(Exception error) when(error is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.ExternalException)
        { DiagnosticLog.Error("配置备份与恢复",error); ShowError(status,error.Message); }
    }
    private void Refresh()
    {
        var inspected=OperationWindow.Run(this,"核对配置与备份",_=>Task.Run(()=>(store.Load(),store.Backups())));
        string? previous=selected?.Path;
        state=inspected.Item1;
        summary.Text=state.Message;
        currentPath.Text=store.Path;
        currentPath.ToolTip=(state.SourcePath != store.Path ? "读取来源："+state.SourcePath+"\n" : "")+"自动备份目录："+store.BackupDirectory;
        backups.ItemsSource=inspected.Item2;
        bool hasBackups=inspected.Item2.Count > 0;
        backups.Visibility=backupHeader.Visibility=hasBackups ? Visibility.Visible : Visibility.Collapsed;
        emptyHint.Visibility=hasBackups ? Visibility.Collapsed : Visibility.Visible;
        backups.SelectedItem=inspected.Item2.FirstOrDefault(item=>item.Path == previous) ?? inspected.Item2.FirstOrDefault(item=>item.CanRestore) ?? inspected.Item2.FirstOrDefault();
        if(!hasBackups) Select(null);
        export.IsEnabled=state.CanWrite;
        reset.IsEnabled=!state.Future && state.Fingerprint is not null;
        status.Text=hasBackups ? inspected.Item2.Count+" 份自动备份" : "";
    }
    private void Select(ConfigurationBackup? backup)
    {
        selected=null; restore.IsEnabled=false; preview.Height=backup is null ? 64 : 152;
        SetPreview("选择自动备份，或点击“选择备份文件…”查看内容。");
        if(backup is null) return;
        if(!backup.CanRestore) { SetPreview(backup.Message+"\n备份："+backup.Path); return; }
        var verified=store.InspectBackup(backup.Path);
        if(verified.Fingerprint != backup.Fingerprint) throw new IOException("备份已变化，请重新选择。");
        var values=store.ReadBackupValues(verified);
        selected=verified;
        SetPreview($"{verified.UpdatedUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} · {ShortVersion(verified.Writer)}\n"+
            "游戏目录："+Value(values,"GamePath")+"\n作品目录："+Value(values,"DataDirectory")+"\n转码程序："+Value(values,"FfmpegPath")+
            "\n离线工作："+(values["WorkOffline"]?.ToString().Equals("true",StringComparison.OrdinalIgnoreCase) == true ? "开启" : "关闭")+
            " · 素材绑定 "+((values["ArtworkBindings"] as JsonObject)?.Count ?? 0)+" 项 · 领主排序 "+((values["LibraryOrders"] as JsonObject)?.Count ?? 0)+" 组\n备份："+verified.Path);
        preview.ToolTip=$"写入版本：{verified.Writer}\n格式：{verified.Version}\n{verified.Path}";
        restore.IsEnabled=!state.Future && state.Fingerprint is not null;
    }
    private static string Value(JsonObject values,string name) => values[name]?.ToString() is { Length: > 0 } value ? value : "未设置";
    private void SetPreview(string text) { preview.ToolTip=null; preview.Text=text; preview.CaretIndex=0; preview.ScrollToHome(); }
    private void Export()
    {
        var picker=new SaveFileDialog { Title="导出已保存配置",Filter="Nephren 配置备份|*.nephren-settings",FileName="Nephren-settings-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".nephren-settings" };
        if(WorkspaceMessageBox.ShowDialog(picker,this) == true) ExportTo(picker.FileName);
    }
    private void ExportTo(string path)
    { store.Export(state,path); status.Text="配置已导出到 "+path; }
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
        if(WorkspaceMessageBox.Show(this,"恢复所选配置？\n作品目录、素材绑定、领主顺序和界面偏好将在重启后应用。","恢复配置",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No) != MessageBoxResult.Yes) return;
        ApplyBackup();
    }
    private void ApplyBackup()
    {
        if(selected is null) throw new InvalidOperationException("请先选择并核对配置备份。");
        state=store.Restore(state,selected); Changed=true; DialogResult=true;
    }
    private void Reset()
    {
        if(WorkspaceMessageBox.Show(this,"重置配置？\n游戏与作品目录、素材绑定、领主顺序和界面偏好将恢复默认值。","重置配置",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No) != MessageBoxResult.Yes) return;
        state=store.Reset(state); Changed=true; DialogResult=true;
    }
    private void OpenDirectory()
    {
        string directory=Path.GetDirectoryName(store.Path)!;
        if(!Directory.Exists(directory)) throw new DirectoryNotFoundException("配置目录尚未创建。首次保存后可打开。");
        Process.Start(new ProcessStartInfo(directory) { UseShellExecute=true });
    }
}
