using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Nephren.Core;
using Nephren.Desktop;
using Nephren.Desktop.Workspaces;

internal static partial class DesktopRegression
{
    private static void Polish12Checkpoint(MainWindow window,LordWorkspaceSession session,string root)
    {
        string source=LooseLord(root,"Checkpoint owner"),before=File.ReadAllText(source);
        using var document=new DocumentEditSession(LordDocument.Load(source),source,Path.Combine(root,"checkpoint-documents"));
        document.Checkpoint();
        using(var trace=WorkflowTrace.Capture())
        {
            for(int i=0;i<20;i++) Call(document,"CheckpointIfChanged");
            Assert(trace.Records.Count(step=>step.Phase=="document-checkpoint-current")==20 && trace.Records.All(step=>step.Phase!="document-checkpoint"),"Unchanged inactive inputs repeated storage validation.");
        }
        string metadata=Path.Combine(document.CacheDirectory,"document.json");
        document.Editors.Drafts[document.DraftKey]="retained raw input";
        using(File.Open(metadata,FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            try { Call(document,"CheckpointIfChanged");throw new InvalidOperationException("Changed input skipped a failed checkpoint."); }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException) { }
        }
        Assert(document.CheckpointError is not null && document.Editors.Drafts[document.DraftKey]=="retained raw input","Failure lost raw input or accepted the cached checkpoint.");
        Call(document,"CheckpointIfChanged");Assert(document.CheckpointError is null,"Unchanged failed input did not retry.");
        using var json=JsonDocument.Parse(File.ReadAllText(metadata));
        string hash=json.RootElement.GetProperty("History")[0].GetProperty("Data").GetString()!;
        string block=Path.Combine(document.CacheDirectory,"blobs",hash);byte[] bytes=File.ReadAllBytes(block);File.WriteAllBytes(block,[1]);
        try
        {
            Call(document,"CheckpointIfChanged");
            try { document.Checkpoint();throw new InvalidOperationException("Forced checkpoint skipped damaged retained content."); }
            catch(InvalidDataException) { }
            Assert(File.ReadAllText(source)==before,"Checkpoint validation changed the source file.");
        }
        finally { File.WriteAllBytes(block,bytes); }
        _=window;_=session;
    }
    private static void Polish12Layout(MainWindow window, LordWorkspaceSession session, string root)
    {
        window.Show();
        foreach (double dpi in new[] { 1d, 1.5, 2d })
        {
            VisualTreeHelper.SetRootDpi(window, new(dpi, dpi));
            foreach (var size in new[] { new Size(1440, 900), new Size(900, 640), new Size(760, 560) })
            {
                window.Width = size.Width; window.Height = size.Height; Call(window, "UpdateCompactLayout", size);
                foreach (var page in new[] { WorkspacePage.Behavior, WorkspacePage.Castle, WorkspacePage.Assets })
                {
                    Call(window, "SelectPage", page); ReviewLayout(window);
                    foreach (var header in ReviewVisuals(window).OfType<AdaptiveHeader>().Where(header => header.IsVisible))
                    {
                        Assert(header.ActualHeight > 0, "Shared header collapsed.");
                        foreach (var button in ReviewVisuals(header).OfType<Button>().Where(button => button.IsVisible))
                        {
                            var point = button.TranslatePoint(new Point(), header);
                            Assert(point.X >= -1 && point.X + button.ActualWidth <= header.ActualWidth + 1 && point.Y + button.ActualHeight <= header.ActualHeight + 1,
                                $"Header action clipped: {page}, {size}, dpi={dpi}, {button.Content}");
                        }
                    }
                }
            }
        }
        VisualTreeHelper.SetRootDpi(window, new(1, 1));
        var input = new TextBox(); ReadOnlyInteraction.SetIsReadOnly(input, true);
        var textHost=new Window { Content=input,Width=300,Height=150 };textHost.Show();ReviewLayout(textHost);
        input.IsReadOnly = false; Assert(input.IsReadOnly && input.IsEnabled, "Readonly text became editable or stopped supporting selection/copy.");
        ReadOnlyInteraction.SetIsReadOnly(input, false); Assert(!input.IsReadOnly, "Leaving readonly did not restore text editing.");
        textHost.Close();
        var dialog = (Window)Activator.CreateInstance(typeof(MainWindow).Assembly.GetType("Nephren.Desktop.SettingsWindow")!, Hidden, null,
            new object?[] { null, session.DataDirectory, null, true, null }, null)!;
        dialog.Width = 300; dialog.FontSize = 20; dialog.Show(); ReviewLayout(dialog);
        var save = (Button)Field(dialog, "saveSettings")!;
        var pointSave = save.TranslatePoint(new Point(), dialog);
        Assert(pointSave.X >= 0 && pointSave.X + save.ActualWidth <= dialog.ActualWidth + 1 && pointSave.Y + save.ActualHeight <= dialog.ActualHeight + 1,
            "Settings footer clipped its primary action at compact width and enlarged text.");
        Call(dialog, "ShowError", Field(dialog, "error"), "测试：很长的目录或配置错误应换行，保存和取消操作仍可用。" );
        ReviewLayout(dialog);
        Assert(((TextBlock)Field(dialog, "error")!).TextWrapping == TextWrapping.Wrap && save.IsEnabled, "Error rendering hid or disabled retry.");
        dialog.Close();
        var closed = Polish12ClosedReadonly();
        ReviewLayout(window); GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        Assert(closed.All(reference => !reference.IsAlive), "Readonly text property monitoring retained a closed window.");
        _ = session; _ = root;
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference[] Polish12ClosedReadonly()
    {
        var text=new TextBox { Text="Readonly selection remains usable" };ReadOnlyInteraction.SetIsReadOnly(text,true);
        var host=new Window { Content=text,Width=300,Height=150 };host.Show();ReviewLayout(host);host.Close();
        return [new(text),new(host)];
    }
    private static void Polish12Library(MainWindow window, LordWorkspaceSession session, string root)
    {
        session.PutFile("lord/Avatar.png", File.ReadAllBytes(CreationPng(root, "first.png", 40)));
        Call(window, "RefreshLibrary");
        object image = Call(window, "WorkspacePortrait", session)!;
        SeedLibrary(session, "Peer"); Call(window, "RefreshLibrary"); OpenLord(window, "Peer");
        var peer = Manager(window).Active!; var first = Manager(window).Sessions.Single(project => project.Workspace == session);
        using (var trace = WorkflowTrace.Capture())
        {
            for (int i = 0; i < 3; i++) { Call(window, "ActivateProject", first, null); Call(window, "ActivateProject", peer, null); }
            Assert(trace.Records.All(timing => timing.Phase != "library-source-scan"), "Switching rescanned installed lords.");
        }
        Assert(ReferenceEquals(image, Call(window, "WorkspacePortrait", session)), "Switching decoded unchanged portrait again.");
        session.PutFile("lord/Avatar.png", File.ReadAllBytes(CreationPng(root, "second.png", 200)));
        Assert(!ReferenceEquals(image, Call(window, "WorkspacePortrait", session)), "Portrait content change reused stale image.");
        session.Undo(); Assert(!ReferenceEquals(image, Call(window, "WorkspacePortrait", session)), "Undo retained the replaced portrait.");
        SeedLibrary(session, "External newcomer"); Call(window, "RefreshLibrary");
        Assert(Lords(window).Items.Cast<object>().Any(entry => (string)Field(entry, "Label")! == "External newcomer"), "Explicit refresh missed installed changes.");
        File.AppendAllText(Path.Combine(session.TargetDirectory, "行为配置.lordjson"), " ");
        Call(window, "ActivateProject", first, null);
        Assert(first.SourceChanged, "Cached library bypassed external file protection.");
    }
    private sealed class Polish12Progress(Action<WorkspaceOperationProgress> action) : IProgress<WorkspaceOperationProgress>
    { public void Report(WorkspaceOperationProgress value) => action(value); }
    private static void Polish12Media(MainWindow window, LordWorkspaceSession session, string root)
    {
        var workflow = new LordMediaWorkflow(session);
        string imports = Path.Combine(root, "imports"); Directory.CreateDirectory(imports);
        File.WriteAllBytes(Path.Combine(imports, "TAUNT1.wav"), Media09Wave()); File.WriteAllBytes(Path.Combine(imports, "TAUNT2.wav"), [1, 2, 3]);
        string before = JsonSerializer.Serialize(session.Snapshot.Files);
        try { UiTask(() => workflow.ImportSpeechAsync(imports, null)); throw new InvalidOperationException("Invalid batch was accepted."); }
        catch (InvalidDataException) { }
        Assert(!workflow.IsBusy && JsonSerializer.Serialize(session.Snapshot.Files) == before, "Failed batch changed files or kept the work busy.");
        File.WriteAllBytes(Path.Combine(imports, "TAUNT2.wav"), Media09Wave());
        Task? reentry = null; bool changed = false;
        try
        {
            UiTask(() => workflow.ImportSpeechAsync(imports, null, new Polish12Progress(_ =>
            {
                reentry ??= workflow.ClearSpeechAsync();
                if (!changed) { changed = true; session.Rename("Renamed during import"); }
            })));
            throw new InvalidOperationException("Changed target was overwritten.");
        }
        catch (IOException) { }
        Assert(reentry?.IsFaulted == true && !workflow.IsBusy && !File.Exists(session.Resolve("media/TAUNT1.wav")), "Reentry or target change escaped command ownership.");
        UiTask(() => workflow.ImportSpeechAsync(imports, null));
        Assert(File.Exists(session.Resolve("media/TAUNT2.wav")), "Retry did not stage imported media.");
        session.Undo(); Assert(!File.Exists(session.Resolve("media/TAUNT1.wav")), "Batch import did not undo in one step.");
        object stale = Media09Row(Media09Pane(window), "TAUNT1.wav");
        SeedLibrary(session, "Peer"); Call(window, "RefreshLibrary"); OpenLord(window, "Peer"); var peer = Manager(window).Active!;
        UiTask(() => workflow.AssignAsync("TAUNT1.wav", Path.Combine(imports, "TAUNT1.wav"), null));
        Assert(File.Exists(session.Resolve("media/TAUNT1.wav")) && !File.Exists(peer.Workspace.Resolve("media/TAUNT1.wav")), "Inactive command wrote to the active peer.");
        peer.Workspace.PutFile("media/TAUNT1.wav", Media09Wave());
        var peerBefore = peer.Workspace.Snapshot;
        foreach (string command in new[] { "RemoveClick", "RestoreClick", "NormalizeClick", "AssignClick" })
            Call(Media09Pane(window), command, new Button { DataContext = stale }, new RoutedEventArgs());
        Assert(ReferenceEquals(peerBefore, peer.Workspace.Snapshot) && File.Exists(peer.Workspace.Resolve("media/TAUNT1.wav")), "Stale media row changed the newly active owner or opened a picker.");
        UiTask(() => workflow.RemoveAsync("TAUNT1.wav")); session.Undo();
        Assert(File.Exists(session.Resolve("media/TAUNT1.wav")), "Remove lost its undo boundary.");
        try { UiTask(() => workflow.AssignAsync("../other.wav", Path.Combine(imports, "TAUNT1.wav"), null)); throw new InvalidOperationException("Invalid slot accepted."); }
        catch (InvalidDataException) { }
        using var closed = LordWorkspaceSession.Clone(session.DataDirectory, session.Snapshot, "Closed target", Path.Combine(root, "closed-work"));
        var closedCommand = new LordMediaWorkflow(closed); closed.Dispose();
        try { UiTask(() => closedCommand.AssignAsync("TAUNT1.wav", Path.Combine(imports, "TAUNT1.wav"), null)); throw new InvalidOperationException("Closed work accepted media."); }
        catch (ObjectDisposedException) { }
        Assert(!closedCommand.IsBusy, "Closed target did not release command state.");
    }
}
