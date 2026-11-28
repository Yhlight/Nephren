using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Nephren.Core;
using Nephren.Desktop;

internal static partial class DesktopRegression
{
    private static Window RecoveryCenter(LordWorkspaceSession session,string root) => (Window)Activator.CreateInstance(
        typeof(MainWindow).Assembly.GetType("Nephren.Desktop.RecoveryWindow")!,Hidden,null,[session.DataDirectory,Path.Combine(root,"workspaces"),session],null)!;

    private static void RecoveryBackupDrafts(MainWindow window,LordWorkspaceSession session,string root)
    {
        HpInput(window).Text="raw recovery field";
        Call(Field(window,"CastlePane")!,"RestoreDraft","""{"Brush":{"Type":25,"Steps":[{"Type":25,"Offsets":[2020,2021],"Pause":false}]},"Index":0,"Delay":null}""");
        var dialog=RecoveryCenter(session,root);
        Call(dialog,"RefreshRecords");
        string pending=session.PendingState;
        var records=(ListBox)Field(dialog,"records")!;
        var active=records.Items.Cast<WorkspaceRecoveryEntry>().Single();
        Assert(active.Active && active.HasDraft && !((Button)Field(dialog,"restoreRecord")!).IsEnabled && ((Button)Field(dialog,"backupRecord")!).IsEnabled,"Recovery center offered an active cache for replacement or omitted raw drafts.");
        Assert(((TextBox)Field(dialog,"details")!).Text.Contains("恢复格式 3"),"Recovery details omit format and migration information.");
        string backup=Path.Combine(root,"ui.nephren-backup"); Call(dialog,"BackupSelectedTo",backup);
        var info=LordWorkspaceSession.InspectBackup(backup);
        using var restored=LordWorkspaceSession.RestoreBackup(backup,info.Fingerprint,session.DataDirectory,"UI copy",cacheRoot:Path.Combine(root,"imported"));
        Assert(restored.PendingState == pending && pending.Contains("raw recovery field") && pending.Contains("2020"),"UI backup omitted the pending field or brush buffer.");
        Assert(HpInput(window).Text == "raw recovery field" && session.PendingState == pending && window.IsEnabled,"Browsing/backing up recovery changed the active editor or left it disabled.");
        dialog.Close();
    }

    private static void RecoveryBackupPreview(MainWindow window,LordWorkspaceSession session,string root)
    {
        session.PutFile("lord/notes.txt","one"u8); session.PutFile("lord/notes.txt","two"u8); session.Undo();
        string path=Path.Combine(root,"preview.nephren-backup"); session.ExportBackup(path);
        var dialog=RecoveryCenter(session,root); Call(dialog,"LoadBackup",path);
        Assert(((Button)Field(dialog,"restoreBackup")!).IsEnabled && ((TextBlock)Field(dialog,"backupInfo")!).Text.Contains("可重做 1 步"),"Backup preview did not verify and expose redo history.");
        string invalid=Path.Combine(root,"invalid.zip"); File.WriteAllText(invalid,"invalid");
        try { Call(dialog,"LoadBackup",invalid); throw new InvalidOperationException("Invalid backup accepted"); } catch (InvalidDataException) { }
        Assert(!((Button)Field(dialog,"restoreBackup")!).IsEnabled && Field(dialog,"backup") is null,"A failed verification retained a stale restore target.");
        Call(dialog,"LoadBackup",path);
        var tabs=StorageChildren(dialog).OfType<TabControl>().Single(); tabs.SelectedIndex=3;
        bool requested=false;
        dialog.Loaded+=(_,_)=>dialog.Dispatcher.BeginInvoke(new Action(()=>
        {
            ((TextBox)Field(dialog,"name")!).Text="Requested copy";
            Call(dialog,"RestoreBackup"); requested=true;
        }),DispatcherPriority.ApplicationIdle);
        Assert(dialog.ShowDialog() == true && requested,"Verified backup did not produce a restore request.");
        var request=dialog.GetType().GetProperty("Request",Hidden)!.GetValue(dialog)!;
        Assert((string)request.GetType().GetProperty("Name")!.GetValue(request)! == "Requested copy" && !Directory.Exists(Path.Combine(session.DataDirectory,"CustomLords","Requested copy")) && ReferenceEquals(Field(window,"workspace"),session),"Preview installed a project before the editor's leave decision.");
    }

    private static void RecoveryHistoricalDocument(MainWindow window,LordWorkspaceSession session,string root)
    {
        string original=session.Resolve("lord/行为配置.lordjson");
        ((LordDocument)session.OpenDocument(original)).Set(LordSchema.Fields.Single(field=>field.Id == "lord_hps_percent"),120);
        new WorkspaceCommitService().Commit(session);
        string second=session.AddDocument(LordDocument.Load(Path.Combine(AppContext.BaseDirectory,"Sample.lordjson")),"Second behavior");
        Call(window,"OpenWorkspaceFile",second); HpInput(window).Text="unrelated invalid field";
        var revision=WorkspaceStorageService.InspectHistory(session.DataDirectory).Entries.Single();
        var file=WorkspaceStorageService.RevisionFiles(session.DataDirectory,revision).Single(item=>item.Path == "lord/行为配置.lordjson");
        ((Task)Call(window,"RestoreHistoricalFile",file)!).GetAwaiter().GetResult();
        Assert(HpInput(window).Text == "unrelated invalid field","Restoring one historical file discarded an unrelated raw input.");
        Call(window,"OpenWorkspaceFile",original);
        Assert(HpInput(window).Text == "100" && ((LordDocument)session.OpenDocument(original)).Value("lord_hps_percent") == 100,"Historical replacement retained a stale cached document.");
        session.Undo();
        Assert(((LordDocument)session.OpenDocument(original)).Value("lord_hps_percent") == 120,"Historical file replacement cannot be undone.");
        var dialog=RecoveryCenter(session,root); Call(dialog,"RefreshRecords");
        ((ListBox)Field(dialog,"histories")!).SelectedIndex=0;
        Assert(((ListBox)Field(dialog,"historyFiles")!).Items.Count == session.Baseline.Count && ((Button)Field(dialog,"restoreHistory")!).IsEnabled,"History browsing did not expose the complete revision.");
        dialog.Close();
    }

    private static void RecoveryImportedDrafts(MainWindow window,LordWorkspaceSession session,string root)
    {
        session.PutFile("lord/notes.txt","one"u8); session.PutFile("lord/notes.txt","two"u8); session.Undo();
        HpInput(window).Text="restored-invalid-input";
        Call(window,"StoreEditorDrafts");
        var canRead=typeof(MainWindow).GetMethod("CanReadRecoveredDraft",BindingFlags.Static|BindingFlags.NonPublic)!;
        Assert((bool)canRead.Invoke(null,[session.PendingState])! && !(bool)canRead.Invoke(null,["{\"Editors\":{\"lord:owner\":\"{}\"}} "])! &&
            !(bool)canRead.Invoke(null,["{\"Editors\":{\"castle:unknown\":\"{\\\"Paste\\\":{\\\"Fragment\\\":\\\"invalid\\\"}}\"}} "])!,"Recovery accepted unreadable nested editor data or rejected a normal raw field.");
        string backup=Path.Combine(root,"raw.nephren-backup"); session.ExportBackup(backup);
        var info=LordWorkspaceSession.InspectBackup(backup);
        var restored=LordWorkspaceSession.RestoreBackup(backup,info.Fingerprint,session.DataDirectory,"Restored raw",cacheRoot:Path.Combine(root,"restored"));
        Call(window,"AdoptWorkspace",restored,true);
        Assert(HpInput(window).Text == "restored-invalid-input" && restored.CanRedo && !Directory.Exists(restored.TargetDirectory),"Imported drafts did not bind to stable file identifiers or were installed immediately.");
        using var opaque=LordWorkspaceSession.RestoreBackup(backup,info.Fingerprint,session.DataDirectory,"Opaque",cacheRoot:Path.Combine(root,"opaque"));
        opaque.SetPendingState("unsupported raw future editor buffer"); string preserved=opaque.PreservePendingInput(); opaque.CollectUnusedBlobs();
        Assert(File.ReadAllText(preserved) == "unsupported raw future editor buffer" && opaque.PendingState.Length == 0,"Unreadable input was cleared without preserving the exact raw material.");
        restored.Discard();
    }

    private static void RecoveryRoutingLayout(MainWindow window,LordWorkspaceSession session,string root)
    {
        Assert(((Button)Field(window,"RecoveryCenterButton")!).Content!.ToString() == "恢复中心","Main recovery entry is missing.");
        var help=PublicHelp(window,"help"); Assert(StorageChildren(help).OfType<Button>().Any(button=>Equals(button.Content,"打开恢复中心")),"Help does not route to the unified recovery center."); help.Close();
        var dialog=RecoveryCenter(session,root);
        var content=(FrameworkElement)dialog.Content; content.SetValue(TextElement.ForegroundProperty,Application.Current.FindResource("Text"));
        content.Measure(new Size(760,600)); content.Arrange(new Rect(0,0,760,600)); content.UpdateLayout();
        var tabs=StorageChildren(dialog).OfType<TabControl>().Single();
        Assert(tabs.Items.Count == 5 && tabs.Items.Cast<TabItem>().All(item=>item.ActualWidth > 0) && tabs.ActualWidth <= 720,"Recovery tabs are clipped in the compact layout.");
        var close=StorageChildren(dialog).OfType<Button>().Single(button=>Equals(button.Content,"关闭"));
        Point position=close.TranslatePoint(new Point(),content);
        Assert(position.Y+close.ActualHeight <= 600 && close.ActualHeight > 0,"Recovery close action is unreachable.");
        var picture=new RenderTargetBitmap(760,600,96,96,PixelFormats.Pbgra32); picture.Render(content);
        var encoder=new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(picture));
        using(var output=File.Create(Path.Combine(AppContext.BaseDirectory,"preview11-recovery.png"))) encoder.Save(output);
        dialog.Close();
        bool opened=false;
        var timer=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(15) };
        timer.Tick+=(_,_)=>
        {
            var center=Application.Current.Windows.Cast<Window>().FirstOrDefault(item=>item.GetType().Name == "RecoveryWindow" && item.IsVisible);
            if(center is null || ((ListBox)Field(center,"records")!).Items.Count == 0) return;
            if (Application.Current.Windows.Cast<Window>().Any(item=>item.GetType().Name == "OperationWindow" && item.IsVisible)) return;
            opened=true; timer.Stop(); center.Close();
        };
        timer.Start(); try { ((Task)Call(window,"ShowRecoveryAsync")!).GetAwaiter().GetResult(); } finally { timer.Stop(); }
        Assert(opened && window.IsEnabled && ReferenceEquals(Field(window,"workspace"),session),"Main recovery route failed or changed active ownership.");
    }
}
