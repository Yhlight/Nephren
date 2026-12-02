using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Nephren.Core;
using Nephren.Desktop;

internal static partial class DesktopRegression
{
    private sealed class BlueprintClipboardScope : IDisposable
    {
        private readonly FieldInfo read = typeof(MainWindow).Assembly.GetType("Nephren.Desktop.CastleClipboard")!.GetField("Read", BindingFlags.Static | BindingFlags.NonPublic)!;
        private readonly FieldInfo write = typeof(MainWindow).Assembly.GetType("Nephren.Desktop.CastleClipboard")!.GetField("Write", BindingFlags.Static | BindingFlags.NonPublic)!;
        private readonly object originalRead;
        private readonly object originalWrite;
        internal string? Text;
        internal bool FailWrite;
        internal BlueprintClipboardScope()
        {
            originalRead = read.GetValue(null)!; originalWrite = write.GetValue(null)!;
            read.SetValue(null, new Func<string?>(() => Text));
            write.SetValue(null, new Action<string>(text => { if (FailWrite) throw new ExternalException("clipboard busy fixture"); Text = text; }));
        }
        public void Dispose() { read.SetValue(null, originalRead); write.SetValue(null, originalWrite); }
    }
    private static string CopyWall() => CastleDocument.Create(100,[new(25,[2020,2021,2022],true)],[new(6,2021,3)])
        .CopySelection(new HashSet<int>{0},new HashSet<int>{0}).ToJson();
    private static CastleEditor CopyEditor(MainWindow window) => (CastleEditor)Field(window,"CastlePane")!;
    private static CastleDocument CopyDocument(MainWindow window) => (CastleDocument)Field(window,"castle")!;
    private static void PasteTarget(CastleEditor editor, int x, int y) => Call(editor,"CellChanged",Field(editor,"Map"),new CastleCell(x,y));
    private static bool CopyKey(CastleEditor editor, Key key, ModifierKeys modifiers = ModifierKeys.None, bool text = false) => (bool)Call(editor,"HandleSelectionKey",key,modifiers,text)!;

    private static void BlueprintCopyFlow(MainWindow window, LordWorkspaceSession session, string root)
    {
        using var clipboard = new BlueprintClipboardScope();
        var editor = CopyEditor(window);
        var source = CopyDocument(window);
        source.InsertSteps(1,[new(25,[2020,2021,2022],true)]);
        source.InsertMarker(6,2021);
        Call(editor,"CanvasGesture",Field(editor,"Map"),new CastleGesture(new(20,20),[new(20,20),new(21,21)],ModifierKeys.Shift));
        Assert(((HashSet<int>)Field(editor,"selection")!).SetEquals(new[]{1}) && ((HashSet<int>)Field(editor,"selectedMarkers")!).SetEquals(new[]{0}),"Rectangle selection did not include steps and visible markers.");
        Assert(CopyKey(editor,Key.C,ModifierKeys.Control),"Ctrl+C did not dispatch blueprint copying.");
        var fragment = CastleFragment.Parse(clipboard.Text!);
        Assert(fragment.StepCount == 1 && fragment.MarkerCount == 1 && fragment.ToJson().Contains("2022"),"Partial wall selection did not copy its complete step.");
        string second = session.AddDocument(CastleDocument.New(),"Paste Target");
        Call(window,"OpenWorkspaceFile",second);
        Assert(CopyKey(editor,Key.V,ModifierKeys.Control),"Ctrl+V did not start a cross-file paste.");
        Assert(CopyDocument(window).Steps.Count == 1 && Field(editor,"pasteDraft") is not null,"Starting a paste changed the target.");
        PasteTarget(editor,20,70);
        var preview = (CastlePastePreview)Field(editor,"pastePreview")!;
        Assert(preview.CanPaste && ((Button)Field(editor,"PlacementCommit")!).IsEnabled,"Valid ghost placement was disabled.");
        Call(editor,"CanvasGesture",Field(editor,"Map"),new CastleGesture(new(20,70),[new(20,70)],ModifierKeys.None));
        Assert(CopyDocument(window).Steps.Count == 2 && CopyDocument(window).Markers.Count == 1 && Field(editor,"pasteDraft") is null,"Canvas confirmation did not atomically paste the selection.");
        Call(window,"Undo");
        Assert(CopyDocument(window).Steps.Count == 1 && CopyDocument(window).Markers.Count == 0,"Unified undo missed part of a paste.");
        Call(window,"RedoWorkspace");
        Assert(CopyDocument(window).Steps.Count == 2 && CopyDocument(window).Markers.Count == 1,"Unified redo missed part of a paste.");
        Call(editor,"SelectSteps",new[]{1},1,new[]{0});
        Call(editor,"DeleteSelection");
        Assert(CopyDocument(window).Steps.Count == 1 && CopyDocument(window).Markers.Count == 0,"Deleting a mixed selection left pasted markers behind.");
        Call(window,"Undo");
        Assert(CopyDocument(window).Steps.Count == 2 && CopyDocument(window).Markers.Count == 1,"Mixed selection deletion was not one undo operation.");
        HpInput(window).Text = "150";
        Assert((bool)Call(window,"SaveWorkspace")!,"Saving pasted blueprints was canceled.");
        Assert(CastleDocument.Load(Path.Combine(session.TargetDirectory,"Paste Target.aivjson")).Steps.Count == 2 &&
            LordDocument.Load(Path.Combine(session.TargetDirectory,"行为配置.lordjson")).Value("lord_hps_percent") == 150,"Save All lost the paste or unrelated field input.");
    }
    private static void BlueprintPasteDraft(MainWindow window, LordWorkspaceSession session, string root)
    {
        using var clipboard = new BlueprintClipboardScope { Text = CopyWall() };
        var editor = CopyEditor(window);
        string first = session.Resolve("lord/城堡蓝图.aivjson");
        string second = session.AddDocument(CastleDocument.New(),"Draft Other");
        CopyKey(editor,Key.V,ModifierKeys.Control);
        PasteTarget(editor,44,55);
        string before = CopyDocument(window).ToJson();
        Assert(!((Button)Field(editor,"PlacementCommit")!).IsEnabled && ((TextBlock)Field(editor,"PlacementProblem")!).Text.Contains("重叠"),"Collision preview did not explain and block placement.");
        try { Call(editor,"CommitPasteDraft"); throw new InvalidOperationException("Colliding paste committed."); } catch (InvalidDataException) { }
        Assert(CopyDocument(window).ToJson() == before && Field(editor,"pasteDraft") is not null,"Failed paste changed target or discarded the draft.");
        PasteTarget(editor,20,70);
        CopyKey(editor,Key.Right,ModifierKeys.Alt);
        Assert(CopyDocument(window).ToJson() == before && ((CastlePastePreview)Field(editor,"pastePreview")!).Cells.Any(cell => cell.X == 21),"Arrow key moved existing objects instead of the ghost.");
        string draft = (string)Call(editor,"CaptureDraft")!;
        Call(window,"OpenWorkspaceFile",second);
        Call(window,"OpenWorkspaceFile",first);
        Assert((string)Call(editor,"CaptureDraft")! == draft,"Switching files lost a paste draft or target position.");
        Call(window,"StoreEditorDrafts");
        string cache = session.CacheDirectory;
        Call(window,"ReleaseWorkspace");
        var recovered = LordWorkspaceSession.Recover(cache);
        Call(window,"AdoptWorkspace",recovered,true);
        editor = CopyEditor(window);
        Assert((string)Call(editor,"CaptureDraft")! == draft && CopyDocument(window).Steps.Count == 1,"Restart recovery installed or discarded a paste preview.");
        Assert(CopyKey(editor,Key.Escape) && Field(editor,"pasteDraft") is null && CopyDocument(window).ToJson() == before,"Esc did not cancel without changing the document.");
        recovered.Discard();
    }
    private static void BlueprintCopyMenus(MainWindow window, LordWorkspaceSession session, string root)
    {
        using var clipboard = new BlueprintClipboardScope();
        var editor = CopyEditor(window);
        var document = CopyDocument(window);
        document.InsertSteps(1,[new(25,[2020],false)]);
        Call(editor,"SelectSteps",new[]{1},1,Array.Empty<int>());
        var timeline = (ListBox)Field(editor,"Timeline")!;
        Call(editor,"TimelineContextOpening",timeline,null);
        var items = timeline.ContextMenu.Items.OfType<MenuItem>().ToArray();
        var copy = items.Single(item => Equals(item.Header,"复制选区"));
        Assert(copy.InputGestureText == "Ctrl+C" && copy.IsEnabled,"Timeline copy action is unavailable.");
        copy.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert(CastleFragment.Parse(clipboard.Text!).StepCount == 1,"Timeline menu copied a different target.");
        items.Single(item => Equals(item.Header,"粘贴选区…")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        PasteTarget(editor,20,70);
        Assert(!CopyKey(editor,Key.V,ModifierKeys.Control,true),"Blueprint shortcuts intercepted text-box paste.");
        CopyKey(editor,Key.Escape);
        string original = document.ToJson();
        clipboard.FailWrite = true;
        string? message = null; editor.Message += (_,text) => message = text;
        Call(editor,"TimelineContextOpening",timeline,null);
        timeline.ContextMenu.Items.OfType<MenuItem>().Single(item=>Equals(item.Header,"复制选区")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert(message?.Contains("clipboard busy fixture") == true && document.ToJson() == original,"A busy clipboard changed data or failed silently.");
        clipboard.Text = "invalid fragment";
        timeline.ContextMenu.Items.OfType<MenuItem>().Single(item=>Equals(item.Header,"粘贴选区…")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert(message?.Contains("无法读取") == true && Field(editor,"pasteDraft") is null && document.ToJson() == original,"Malformed clipboard data left partial UI state.");
    }
    private static void BlueprintPasteDetached(MainWindow window, LordWorkspaceSession session, string root)
    {
        using var clipboard = new BlueprintClipboardScope { Text = CopyWall() };
        var editor = CopyEditor(window);
        CopyKey(editor,Key.V,ModifierKeys.Control); PasteTarget(editor,20,70);
        string draft = (string)Call(editor,"CaptureDraft")!;
        Call(window,"DetachCastle",false);
        var detached = (Window)Field(window,"blueprintWindow")!;
        Call(detached,"SetFullscreen",true);
        Assert((string)Call(editor,"CaptureDraft")! == draft,"Detaching lost the paste preview.");
        CopyKey(editor,Key.Escape);
        Assert((bool)detached.GetType().GetProperty("IsFullscreen",Hidden)!.GetValue(detached)! && Field(editor,"pasteDraft") is null,"Canceling a paste unexpectedly exited fullscreen.");
        CopyKey(editor,Key.V,ModifierKeys.Control); PasteTarget(editor,20,70);
        BlueprintCommand(window,"Undo");
        Assert(CopyDocument(window).Steps.Count == 1 && Field(editor,"pasteDraft") is null,"Undo while pasting altered the saved blueprint.");
        CopyKey(editor,Key.V,ModifierKeys.Control); PasteTarget(editor,20,70);
        Assert(CopyKey(editor,Key.Enter) && CopyDocument(window).Steps.Count == 2,"Enter did not confirm in the detached editor.");
        BlueprintCommand(window,"Undo"); Assert(CopyDocument(window).Steps.Count == 1,"Detached undo did not remove the paste.");
        BlueprintCommand(window,"Redo"); Assert(CopyDocument(window).Steps.Count == 2,"Detached redo did not restore the paste.");
        detached.Close();
    }
    private static void BlueprintPasteLayout(MainWindow window, LordWorkspaceSession session, string root)
    {
        using var clipboard = new BlueprintClipboardScope { Text = CopyWall() };
        var editor = CopyEditor(window);
        Call(window,"DetachCastle",false);
        var detached = (Window)Field(window,"blueprintWindow")!;
        var content = (FrameworkElement)detached.Content;
        content.SetValue(TextElement.ForegroundProperty,Application.Current.FindResource("Text"));
        CopyKey(editor,Key.V,ModifierKeys.Control); PasteTarget(editor,44,55);
        content.Measure(new Size(1000,740)); content.Arrange(new Rect(0,0,1000,740)); content.UpdateLayout();
        Dispatcher.CurrentDispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
        var library = (Button)Field(editor,"FragmentLibraryButton")!;
        Assert(library.ActualWidth > 0 && ((FrameworkElement)Field(editor,"Map")!).ActualHeight >= 120,"Fragment library or canvas was clipped.");
        var picture = new RenderTargetBitmap(1000,740,96,96,PixelFormats.Pbgra32); picture.Render(content);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(picture));
        string path = Path.Combine(AppContext.BaseDirectory,"preview9-ui-preview.png");
        using (var output = File.Create(path)) encoder.Save(output);
        content.Measure(new Size(760,560)); content.Arrange(new Rect(0,0,760,560)); content.UpdateLayout();
        Assert(library.TranslatePoint(new Point(library.ActualWidth,library.ActualHeight),content).X <= 760 &&
            ((FrameworkElement)Field(editor,"Map")!).ActualHeight >= 100,"Fragment library or preview was clipped in compact layout.");
        picture = new RenderTargetBitmap(760,560,96,96,PixelFormats.Pbgra32); picture.Render(content);
        encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(picture));
        using (var output = File.Create(Path.Combine(AppContext.BaseDirectory,"preview9-ui-compact.png"))) encoder.Save(output);
        CopyKey(editor,Key.Escape); detached.Close();
    }
}
