using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Nephren.Core;
using Nephren.Desktop;

internal static partial class DesktopRegression
{
    private static void StagingUiRetry(MainWindow window, LordWorkspaceSession session, string root)
    {
        var file = session.Snapshot.Files.Single(file => file.Path.EndsWith(".lordjson"));
        HpInput(window).Text = "161";
        using (var held = new FileStream(session.Resolve(file.Path), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Call(Field(window, "LordPane")!, "ApplyPending");
            Assert(session.HasUnstagedChanges && session.IsDirty && HpInput(window).Text == "161", "UI discarded or hid a failed edit.");
            Call(window, "UpdateState");
            Assert(((TextBlock)Field(window, "PendingSummary")!).Text.Contains("尚未暂存"), "UI reported all changes saved.");
            try { Call(window, "PrepareWorkspaceSnapshot"); throw new InvalidOperationException("Output prepared stale content."); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            Assert(((LordDocument)session.OpenDocument(session.Resolve(file.Path))).Value("lord_hps_percent") == 161, "Failed output reset the memory document.");
            bool clicked = false;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
            var watch = Stopwatch.StartNew();
            timer.Tick += (_, _) =>
            {
                nint dialog = FindStagingDialog("#32770", "未保存的作品");
                if (dialog != 0)
                {
                    GetStagingDialogProcess(dialog, out uint processId);
                    if (processId == Environment.ProcessId) { clicked = true; PostStagingDialog(dialog, 0x0111, 2, 0); timer.Stop(); }
                }
                if (watch.Elapsed > TimeSpan.FromSeconds(5)) { timer.Stop(); throw new TimeoutException("Unsaved staging confirmation was not shown."); }
            };
            timer.Start();
            try { Assert(!(bool)Call(window, "ConfirmWorkspaceLeave")!, "Cancel allowed the workspace to close."); }
            finally { timer.Stop(); }
            Assert(clicked && session.HasUnstagedChanges, "Closing bypassed or discarded the failed edit.");
        }
        Assert((bool)Call(window, "SaveWorkspace")! && !session.IsDirty && !session.HasUnstagedChanges, "UI retry did not save and clear the failure state.");
        Assert(LordDocument.Load(Path.Combine(session.TargetDirectory, Path.GetFileName(file.Path))).Value("lord_hps_percent") == 161, "UI saved the previous value.");
    }
    private static void StagingBrushRetry(MainWindow window, LordWorkspaceSession session, string root)
    {
        Call(window, "DetachCastle", false);
        var detached = (Window)Field(window, "blueprintWindow")!;
        var editor = (CastleEditor)Field(window, "CastlePane")!;
        ((CheckBox)Field(editor, "ConfirmBrush")!).IsChecked = true;
        Call(editor, "PlaceNew", CastleCatalog.Find(25), new CastleGesture(new(20, 20), new CastleCell[] { new(20, 20), new(21, 20) }, ModifierKeys.None));
        var file = session.Snapshot.Files.Single(file => file.Path.EndsWith(".aivjson"));
        var document = (CastleDocument)session.OpenDocument(session.Resolve(file.Path));
        using (var held = new FileStream(Path.Combine(session.CacheDirectory, "workspace.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Call(editor, "CommitBrushDraft");
            Assert(document.Steps.Count == 2 && session.HasUnstagedChanges && !(bool)editor.GetType().GetProperty("HasBrushDraft", Hidden)!.GetValue(editor)!, "Failed staging retained a replayable brush or lost its steps.");
        }
        Assert((bool)Call(window, "SaveWorkspace")! && document.Steps.Count == 2 && !session.HasUnstagedChanges, "Detached save replayed a brush.");
        Assert(CastleDocument.Load(Path.Combine(session.TargetDirectory, Path.GetFileName(file.Path))).Steps.Count == 2, "Detached retry output differs from the canvas.");
        detached.Close();
    }
    private static void CapacityUiDraft(MainWindow window, LordWorkspaceSession session, string root)
    {
        string raw = LordDocument.Load(Path.Combine(AppContext.BaseDirectory, "Sample.lordjson")).ToJson().Trim();
        string source = raw[..^1] + ",\"future_text\":\"" + new string('\u2028', 6_000_000) + "\"}";
        string path = session.AddDocument(LordDocument.Parse(source), "Large");
        Call(window, "OpenWorkspaceFile", path);
        HpInput(window).Text = "171";
        try { Call(window, "PrepareWorkspaceSnapshot"); throw new InvalidOperationException("Oversized UI edit was accepted."); }
        catch (InvalidDataException) { }
        Assert(HpInput(window).Text == "171" && ((LordDocument)session.OpenDocument(path)).Value("lord_hps_percent") == 100, "Capacity rejection discarded raw input or changed the document.");
        Assert((bool)Field(window, "LordPane")!.GetType().GetProperty("HasPendingEdits", Hidden)!.GetValue(Field(window, "LordPane"))!, "Capacity rejection cleared the retryable input.");
        HpInput(window).Text = "100";
    }
    private static void StagingBackupRetry(MainWindow window, LordWorkspaceSession session, string root)
    {
        var file = session.Snapshot.Files.Single(item => item.Path.EndsWith(".lordjson"));
        using (var held = new FileStream(Path.Combine(session.CacheDirectory, "workspace.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
            ((LordDocument)session.OpenDocument(session.Resolve(file.Path))).Set(LordSchema.Fields.Single(item => item.Id == "lord_hps_percent"), 181);
        Assert(session.HasUnstagedChanges, "Backup fixture did not fail staging.");
        int uiThread = Environment.CurrentManagedThreadId; bool wrongThread = false;
        session.Changed += (_, _) => wrongThread |= Environment.CurrentManagedThreadId != uiThread;
        var dialog = RecoveryCenter(session, root); Call(dialog, "RefreshRecords");
        string backup = Path.Combine(root, "retry-ui.nephren-backup"); Call(dialog, "BackupSelectedTo", backup);
        var info = LordWorkspaceSession.InspectBackup(backup);
        using var restored = LordWorkspaceSession.RestoreBackup(backup, info.Fingerprint, session.DataDirectory, "Backup retry", cacheRoot: Path.Combine(root, "restored"));
        var restoredFile = restored.Snapshot.Files.Single(item => item.Path.EndsWith(".lordjson"));
        Assert(!wrongThread && !session.HasUnstagedChanges && ((LordDocument)restored.OpenDocument(restored.Resolve(restoredFile.Path))).Value("lord_hps_percent") == 181, "Backup retried on a worker or saved stale content.");
        dialog.Close();
    }
    [DllImport("user32.dll", EntryPoint = "FindWindowW", CharSet = CharSet.Unicode)] private static extern nint FindStagingDialog(string className, string title);
    [DllImport("user32.dll", EntryPoint = "GetWindowThreadProcessId")] private static extern uint GetStagingDialogProcess(nint window, out uint process);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] private static extern bool PostStagingDialog(nint window, uint message, nint wParam, nint lParam);
}
