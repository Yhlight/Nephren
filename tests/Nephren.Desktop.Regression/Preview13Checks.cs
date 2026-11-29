using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Nephren.Core;
using Nephren.Desktop;

internal static partial class DesktopRegression
{
    private static void SeedRecoveryRecords(LordWorkspaceSession source,string root,int count,bool future=false)
    {
        for(int index=0;index<count;index++)
        {
            string directory;
            using(var session=LordWorkspaceSession.Create(source.DataDirectory,"Duplicate draft",LordDocument.Load(Path.Combine(AppContext.BaseDirectory,"Sample.lordjson")),CastleDocument.New(),cacheRoot:Path.Combine(root,"workspaces")))
            { directory=session.CacheDirectory; session.SetPendingState("raw recovery "+index); }
            if(future && index == count-1)
            {
                string path=Path.Combine(directory,"workspace.json"); var value=JsonNode.Parse(File.ReadAllText(path))!.AsObject(); value["Version"]=99; File.WriteAllText(path,value.ToJsonString());
            }
        }
    }
    private static void RecoveryMultiSelect(MainWindow window,LordWorkspaceSession session,string root)
    {
        SeedRecoveryRecords(session,root,3,true); HpInput(window).Text="raw multi-select input";
        var dialog=RecoveryCenter(session,root); Call(dialog,"RefreshRecords"); var records=(ListBox)Field(dialog,"records")!;
        records.UnselectAll(); foreach(var entry in records.Items.Cast<WorkspaceRecoveryEntry>().Where(entry=>!entry.Active)) records.SelectedItems.Add(entry);
        Assert(records.SelectionMode == SelectionMode.Extended && !((Button)Field(dialog,"restoreRecord")!).IsEnabled && ((Button)Field(dialog,"ignoreRecord")!).IsEnabled,"Recovery selection did not enable batch actions and disable ambiguous restoration.");
        Call(dialog,"ApplySelectedReminders",true);
        Assert(LordWorkspaceSession.PendingRecoveryReminders(Path.Combine(root,"workspaces")).Count == 0 && records.SelectedItems.Count == 3 && records.SelectedItems.Cast<WorkspaceRecoveryEntry>().All(entry=>entry.Ignored),"Batch ignore lost selection or failed to suppress startup reminders.");
        ((Task)Call(window,"TryRecoverWorkspace")!).GetAwaiter().GetResult();
        Assert(HpInput(window).Text == "raw multi-select input" && ReferenceEquals(Field(window,"workspace"),session),"Startup suppression changed the active draft.");
        Call(dialog,"ApplySelectedReminders",false);
        Assert(LordWorkspaceSession.PendingRecoveryReminders(Path.Combine(root,"workspaces")).Count == 2 && ((Button)Field(dialog,"ignoreRecord")!).IsEnabled,"Restoring batch reminders failed.");
        var panel=(FrameworkElement)dialog.Content; panel.Measure(new Size(760,650)); panel.Arrange(new Rect(0,0,760,650)); panel.UpdateLayout();
        var picture=new RenderTargetBitmap(760,650,96,96,PixelFormats.Pbgra32); picture.Render(panel); var encoder=new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(picture));
        using(var output=File.Create(Path.Combine(AppContext.BaseDirectory,"preview13-recovery.png"))) encoder.Save(output);
        records.UnselectAll(); Assert(!((Button)Field(dialog,"removeRecord")!).IsEnabled && !((Button)Field(dialog,"backupRecord")!).IsEnabled,"Clearing selection retained stale batch actions."); dialog.Close();
    }
    private static void RecoveryBatchActions(MainWindow window,LordWorkspaceSession session,string root)
    {
        SeedRecoveryRecords(session,root,4,true); HpInput(window).Text="raw batch input";
        var dialog=RecoveryCenter(session,root); Call(dialog,"RefreshRecords"); var records=(ListBox)Field(dialog,"records")!; records.SelectAll();
        string output=Path.Combine(root,"batch backups"); Call(dialog,"BackupSelectedBatchTo",output);
        var archives=Directory.GetFiles(output,"*.nephren-backup",SearchOption.AllDirectories);
        Assert(archives.Length == 4 && archives.All(path=>LordWorkspaceSession.InspectBackup(path).HasDraft),"UI batch backup omitted active/duplicate drafts or included unsupported records.");
        Call(dialog,"RemoveSelectedRecords");
        Assert(records.Items.Count == 2 && records.Items.Cast<WorkspaceRecoveryEntry>().Any(entry=>entry.Active) && records.Items.Cast<WorkspaceRecoveryEntry>().Any(entry=>entry.Format == 99),"Batch removal did not retain active and protected records.");
        Assert(HpInput(window).Text == "raw batch input" && session.PendingState.Contains("raw batch input") && Directory.Exists(session.TargetDirectory),"Batch processing changed active input or the saved project.");
        dialog.Close();
    }
    private static void RecoveryIgnoreOnStartup(MainWindow window,LordWorkspaceSession session,string root)
    {
        SeedRecoveryRecords(session,root,2); string cache=Path.Combine(root,"workspaces");
        var originals=LordWorkspaceSession.InspectRecoveries(cache,session).Where(entry=>!entry.Active).ToArray();
        bool dismissed=false; var timer=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(15) };
        timer.Tick+=(_,_)=>
        {
            var dialog=Application.Current.Windows.Cast<Window>().FirstOrDefault(item=>item.GetType().Name == "RecoveryWindow" && item.IsVisible);
            if(dialog is null || ((ListBox)Field(dialog,"records")!).Items.Count == 0 || Application.Current.Windows.Cast<Window>().Any(item=>item.GetType().Name == "OperationWindow" && item.IsVisible)) return;
            timer.Stop(); Call(dialog,"IgnoreAllAndClose"); dismissed=true;
        };
        timer.Start(); try { ((Task)Call(window,"TryRecoverWorkspace")!).GetAwaiter().GetResult(); } finally { timer.Stop(); }
        Assert(dismissed && LordWorkspaceSession.PendingRecoveryReminders(cache).Count == 0 && originals.All(entry=>Directory.Exists(entry.Directory)),"Ignore-and-close removed drafts or failed to stop repeated startup prompts.");
        ((Task)Call(window,"TryRecoverWorkspace")!).GetAwaiter().GetResult();
        Assert(window.IsEnabled && ReferenceEquals(Field(window,"workspace"),session),"Repeated startup check reopened recovery or blocked the editor.");
    }
    private static void CompactBehaviorHeader(MainWindow window,LordWorkspaceSession session,string root)
    {
        var editor=Field(window,"LordPane")!;
        Assert(editor.GetType().GetField("SaveLocation",Hidden) is null && editor.GetType().GetField("BaselineName",Hidden) is null,"Redundant header captions remain in the behavior page.");
        Assert(((Button)Field(editor,"SaveConfigButton")!).ToolTip!.ToString()!.Contains(session.TargetDirectory) && ((Button)Field(editor,"CompareFileButton")!).ToolTip!.ToString()!.Contains("上次保存"),"Compact header removed access to the save target or comparison source.");
        HpInput(window).Text="raw compact header";
        var compare=LordDocument.Load(Path.Combine(AppContext.BaseDirectory,"Sample.lordjson"));
        editor.GetType().GetField("comparison",Hidden)!.SetValue(editor,compare); editor.GetType().GetField("comparisonLabel",Hidden)!.SetValue(editor,"自选对照");
        Call(editor,"RefreshFields",null,false,true);
        Assert(HpInput(window).Text == "raw compact header" && ((Button)Field(editor,"CompareFileButton")!).ToolTip!.ToString()!.Contains("自选对照"),"Header refresh lost raw input or retained a stale comparison tooltip.");
        ((RadioButton)Field(window,"LordTab")!).IsChecked=true;
        var content=(FrameworkElement)((UserControl)editor).Content; content.Measure(new Size(900,650)); content.Arrange(new Rect(0,0,900,650)); content.UpdateLayout();
        var picture=new RenderTargetBitmap(900,650,96,96,PixelFormats.Pbgra32); picture.Render(content); var encoder=new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(picture));
        using var output=File.Create(Path.Combine(AppContext.BaseDirectory,"preview13-behavior.png")); encoder.Save(output);
    }
}
