using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using Nephren.Core;
using Nephren.Desktop;

internal static partial class DesktopRegression
{
    private static string Rc3Evidence()
    {
        string path=Path.GetFullPath(Path.Combine("artifacts","rc3-layout",DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff")));
        Directory.CreateDirectory(path); return path;
    }
    private static void Rc3Layout(FrameworkElement content,double width=760,double height=600)
    {
        content.SetValue(TextElement.ForegroundProperty,Application.Current.FindResource("Text"));
        content.Measure(new Size(width,height)); content.Arrange(new Rect(0,0,width,height)); content.UpdateLayout();
    }
    private static void Rc3AvatarBrush(MainWindow window,LordWorkspaceSession session,string root)
    {
        var editor=new LordEditor(); editor.ShowDocument(LordDocument.Load(Path.Combine(AppContext.BaseDirectory,"Sample.lordjson")),null);
        Call(editor,"SetLordProfile",Field(Field(window,"LordPane")!,"profile")); Call(editor,"OpenProfile");
        Rc3Layout((FrameworkElement)editor.Content,1000,760);
        var brush=VisualDescendants((DependencyObject)editor.Content).OfType<Button>().Single(button=>AutomationProperties.GetName(button) == "编辑头像");
        var overview=new WorkspaceOverview(); Call(overview,"ShowWorkspace",session,false,null,null);
        var other=(Button)Field(overview,"PortraitEdit")!;
        Assert(brush.Visibility == Visibility.Visible && other.Visibility == Visibility.Visible,"A custom portrait has no brush entry.");
        Assert(ReferenceEquals(((System.Windows.Shapes.Path)brush.Content).Data,((System.Windows.Shapes.Path)other.Content).Data),"Portrait entries use different artwork.");
        bool profileCommand=false, overviewCommand=false; editor.AvatarRequested+=(_,_)=>profileCommand=true;
        overview.GetType().GetEvent("Command",Hidden)!.GetAddMethod(true)!.Invoke(overview,[new EventHandler<string>((_,command)=>overviewCommand=command == "avatar")]);
        brush.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); other.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert(profileCommand && overviewCommand,"Brush buttons do not dispatch the shared avatar action.");
        string evidence=Rc3Evidence(); SaveVisual((Visual)editor.Content,1000,760,Path.Combine(evidence,"profile-brush.png"));
        Rc3Layout((FrameworkElement)overview.Content,1000,900); SaveVisual((Visual)overview.Content,1000,900,Path.Combine(evidence,"overview-brush.png"));
        var profile=Field(editor,"profile")!;
        object extended=Activator.CreateInstance(profile.GetType(),Hidden,null,["Extended",null,null,null],null)!;
        Call(editor,"SetLordProfile",extended); Rc3Layout((FrameworkElement)editor.Content,1000,760);
        Assert(brush.Visibility == Visibility.Collapsed,"An inherited portrait offers custom portrait editing.");
        Console.WriteLine("INFO RC3 avatar layout "+evidence);
    }
    private static void Rc3ConfigurationList(MainWindow window,LordWorkspaceSession session,string root)
    {
        var store=new ConfigurationStore(Path.Combine(root,"configuration-list.json"));
        for(int index=0;index<4;index++) store.Save(store.Load(),new JsonObject { ["DataDirectory"]=session.DataDirectory,["WorkOffline"]=true,["Index"]=index });
        var dialog=(Window)Activator.CreateInstance(typeof(MainWindow).Assembly.GetType("Nephren.Desktop.ConfigurationWindow")!,Hidden,null,[store],null)!;
        Call(dialog,"Refresh"); var list=(ListBox)Field(dialog,"backups")!; var preview=(TextBox)Field(dialog,"preview")!;
        Assert(list.Items.Count == 3 && list.SelectedItem is ConfigurationBackup && preview.Text.Contains(session.DataDirectory),"Newest backup is not selected with a useful preview.");
        Assert(list.ItemTemplate is not null && ScrollViewer.GetHorizontalScrollBarVisibility(list) == ScrollBarVisibility.Disabled,"Backup rows still require horizontal scrolling.");
        list.SelectedIndex=1; string selected=((ConfigurationBackup)list.SelectedItem).Path; Call(dialog,"Refresh");
        Assert(((ConfigurationBackup)list.SelectedItem).Path == selected && preview.CaretIndex == 0,"Refreshing changed selection or retained a scrolled detail position.");
        string evidence=Rc3Evidence(); Rc3Layout((FrameworkElement)dialog.Content);
        var row=(ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
        var columns=VisualDescendants(row).OfType<TextBlock>().Where(text=>text.Text.Length > 0).ToArray();
        Assert(columns.Length == 3 && columns.Any(text=>text.Text == "可恢复") && columns.All(text=>!text.Text.Contains('+')),"Backup row is not split into concise time, version and status columns.");
        SaveVisual((Visual)dialog.Content,760,600,Path.Combine(evidence,"configuration-backups.png"));
        var close=StorageChildren(dialog).OfType<Button>().Single(button=>Equals(button.Content,"关闭"));
        Assert(close.TranslatePoint(new Point(0,close.ActualHeight),(FrameworkElement)dialog.Content).Y <= 600,"Configuration footer is clipped.");
        var restore=(Button)Field(dialog,"restore")!;
        Assert(restore.ActualHeight > 0 && restore.TranslatePoint(new Point(0,restore.ActualHeight),(FrameworkElement)dialog.Content).Y <= 600,"Configuration restore requires scrolling past the preview.");
        string invalid=Path.Combine(root,"invalid-config.json"); File.WriteAllText(invalid,"{unfinished");
        try { Call(dialog,"LoadBackup",invalid); throw new InvalidOperationException("Damaged configuration accepted."); } catch(System.Text.Json.JsonException) { }
        Assert(!((Button)Field(dialog,"restore")!).IsEnabled && Field(dialog,"selected") is null && preview.ToolTip is null,"Invalid backup retained a restore target or stale provenance."); dialog.Close();
        var emptyStore=new ConfigurationStore(Path.Combine(root,"empty-config.json"));
        var empty=(Window)Activator.CreateInstance(dialog.GetType(),Hidden,null,[emptyStore],null)!; Call(empty,"Refresh");
        Assert(((TextBlock)Field(empty,"emptyHint")!).Visibility == Visibility.Visible && ((ListBox)Field(empty,"backups")!).Visibility == Visibility.Collapsed && ((TextBox)Field(empty,"preview")!).Text.Length > 0,"Empty configuration has blank unexplained panels.");
        Rc3Layout((FrameworkElement)empty.Content); SaveVisual((Visual)empty.Content,760,600,Path.Combine(evidence,"configuration-empty.png")); empty.Close();
        Console.WriteLine("INFO RC3 configuration layout "+evidence);
    }
    private static void Rc3SettingsRecovery(MainWindow window,LordWorkspaceSession session,string root)
    {
        SeedRecoveryRecords(session,root,1);
        HpInput(window).Text="raw-before-settings-recovery";
        var settingsType=typeof(MainWindow).Assembly.GetType("Nephren.Desktop.SettingsWindow")!;
        var settings=(Window)Activator.CreateInstance(settingsType,Hidden,null,[null,session.DataDirectory,null,true,null],null)!;
        var input=StorageChildren(settings).OfType<TextBox>().First(); input.Text="unsaved-settings-path";
        settingsType.GetProperty("RecoveryRequested",Hidden)!.SetValue(settings,new Action<Window>(owner=>Call(window,"SettingsRecovery",owner)));
        bool opened=false; var timer=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(15) }; var started=DateTime.UtcNow;
        timer.Tick+=(_,_)=>
        {
            var center=Application.Current.Windows.Cast<Window>().FirstOrDefault(item=>item.GetType().Name == "RecoveryWindow" && item.IsVisible);
            if(center is null) { if(DateTime.UtcNow-started > TimeSpan.FromSeconds(15)) { timer.Stop(); settings.Close(); } return; }
            if(Application.Current.Windows.Cast<Window>().Any(item=>item.GetType().Name == "OperationWindow" && item.IsVisible)) return;
            timer.Stop();
            var records=(ListBox)Field(center,"records")!;
            records.SelectedItem=records.Items.Cast<WorkspaceRecoveryEntry>().Single(entry=>!entry.Active);
            var contextArgs=(ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),Hidden,null,[records,true,-1d,-1d],null)!;
            records.RaiseEvent(contextArgs);
            Assert(!contextArgs.Handled && records.ContextMenu.Items.Count>0,"Recovery right-click actions were blocked by their own modal window.");
            records.ContextMenu.Items.OfType<MenuItem>().Single(item=>Equals(item.Tag,"ignore")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert(records.SelectedItems.Cast<WorkspaceRecoveryEntry>().Single().Ignored,"Recovery right-click action did not execute inside its modal window.");
            opened=ReferenceEquals(center.Owner,settings) && !settings.IsEnabled; center.Close(); timer.Stop();
        };
        settings.Loaded+=(_,_)=>settings.Dispatcher.BeginInvoke(new Action(()=>
        {
            StorageChildren(settings).OfType<Button>().Single(button=>Equals(button.Content,"恢复中心…")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            settings.Close();
        }),DispatcherPriority.ApplicationIdle);
        timer.Start();
        try { settings.GetType().GetMethod("ShowDialog",Hidden)!.Invoke(settings,null); }
        finally { timer.Stop(); }
        Assert(opened && settings.IsEnabled && input.Text == "unsaved-settings-path" && HpInput(window).Text == "raw-before-settings-recovery" && ReferenceEquals(Field(window,"workspace"),session),"Settings recovery lost its owner, settings draft or workspace draft.");
        settings.Close();
    }
    private static void Rc3RecoveryAndHelp(MainWindow window,LordWorkspaceSession session,string root)
    {
        var type=typeof(MainWindow).Assembly.GetType("Nephren.Desktop.RecoveryWindow")!;
        var dialog=(Window)Activator.CreateInstance(type,Hidden,null,[session.DataDirectory,Path.Combine(root,"workspaces"),null],null)!;
        Call(dialog,"RefreshRecords"); var tabs=StorageChildren(dialog).OfType<TabControl>().Single(); tabs.SelectedIndex=1;
        Assert(Equals(((Button)Field(dialog,"restoreFile")!).Content,"恢复所选文件") && !((Button)Field(dialog,"restoreFile")!).IsEnabled && ToolTipService.GetShowOnDisabled((Button)Field(dialog,"restoreFile")!),"Single-file recovery has no concise unavailable action.");
        Assert(StorageChildren(dialog).OfType<TextBlock>().Any(text=>text.Text.Contains("尚未打开目标作品")),"Single-file recovery does not explain the missing target.");
        string evidence=Rc3Evidence(); Rc3Layout((FrameworkElement)dialog.Content); SaveVisual((Visual)dialog.Content,760,600,Path.Combine(evidence,"history-no-target.png"));
        tabs.SelectedIndex=3; Rc3Layout((FrameworkElement)dialog.Content);
        Assert(Equals(((TabItem)tabs.Items[3]).Header,"导入备份") && !StorageChildren(dialog).OfType<TextBlock>().Any(text=>text.Text.Contains("支持恢复格式")),"Backup tab retains developer format guidance.");
        SaveVisual((Visual)dialog.Content,760,600,Path.Combine(evidence,"backup-import.png")); dialog.Close();
        var help=PublicHelp(window,"help"); var helpTabs=(TabControl)Field(help,"tabs")!;
        var helpPanel=((ScrollViewer)((TabItem)helpTabs.SelectedItem).Content).Content;
        string text=string.Join("\n",StorageChildren((DependencyObject)helpPanel).OfType<TextBlock>().Select(item=>item.Text));
        bool shortcutOpened=false;
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,new Action(()=>
        {
            var reference=Application.Current.Windows.Cast<Window>().Single(item=>item.Title=="快捷键");
            string commands=string.Join("\n",StorageChildren(reference).OfType<TextBlock>().Select(item=>item.Text));
            Assert(commands.Contains("Ctrl+S") && commands.Contains("F11") && !commands.Contains("preview.") && !commands.Contains("格式 3"),"Shortcut lookup omits commands or repeats migration internals.");
            shortcutOpened=true; reference.Close();
        }));
        StorageChildren((DependencyObject)helpPanel).OfType<Button>().Single(button=>button.Content?.ToString()?.StartsWith("按页面查看快捷键",StringComparison.Ordinal)==true).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert(shortcutOpened && !text.Contains("preview.") && !text.Contains("格式 3"),"Help does not route to the shared shortcut reference.");
        ((TextBlock)Field(help,"status")!).Text="环境检查完成。"; helpTabs.SelectedIndex=1; helpTabs.SelectedIndex=2;
        Assert(((TextBlock)Field(help,"status")!).Text.Length == 0,"Environment status leaks into shortcut help.");
        Rc3Layout((FrameworkElement)help.Content); SaveVisual((Visual)help.Content,760,600,Path.Combine(evidence,"help-shortcuts.png")); help.Close();
        Console.WriteLine("INFO RC3 recovery and help layout "+evidence);
    }
}
