using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Nephren.Core;
using Nephren.Desktop;

internal static partial class DesktopRegression
{
    private static ListBox Lords(MainWindow window) => (ListBox)Field(window,"LibraryList")!;
    private static string Label(object entry) => (string)entry.GetType().GetProperty("Label")!.GetValue(entry)!;
    private static string[] LordNames(MainWindow window) => Lords(window).Items.Cast<object>().Select(Label).ToArray();
    private static object LordEntry(MainWindow window,string name) => Lords(window).Items.Cast<object>().Single(entry=>Label(entry) == name);
    private static void SeedLibrary(LordWorkspaceSession session,params string[] names)
    {
        var deployment=new LordDeployment(session.DataDirectory);
        foreach(string name in names) deployment.CreateCustom(name,LordDocument.Load(Path.Combine(AppContext.BaseDirectory,"Sample.lordjson")),CastleDocument.New());
    }
    private static void UiTask(Func<Task> action)
    {
        Exception? failure=null; var frame=new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(new Action(async ()=>
        { try { await action(); } catch(Exception error) { failure=error; } finally { frame.Continue=false; } }));
        Dispatcher.PushFrame(frame); if(failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }
    private static void OpenLord(MainWindow window,string name)
    { var entry=LordEntry(window,name); UiTask(()=>(Task)Call(window,"OpenLibraryLord",entry)!); }
    private static bool MoveLord(MainWindow window,string source,string target,bool after=false) =>
        (bool)Call(window,"MoveLibraryEntry",Call(window,"LibraryEntryKey",LordEntry(window,source)),Call(window,"LibraryEntryKey",LordEntry(window,target)),after)!;
    private static void LibraryStableOpening(MainWindow window,LordWorkspaceSession session,string root)
    {
        SeedLibrary(session,"Alpha","Zulu"); Call(window,"RefreshLibrary"); string[] before=LordNames(window);
        foreach(string name in new[]{"Alpha","Zulu","Test Lord","Alpha"})
        {
            OpenLord(window,name);
            Assert(LordNames(window).SequenceEqual(before),"Opening a lord moved its library position.");
            Assert(Label(Lords(window).SelectedItem) == "Test Lord","Opening a lord unexpectedly replaced the browsing selection.");
        }
        var current=(LordWorkspaceSession)Field(window,"workspace")!;
        Lords(window).SelectedItem=LordEntry(window,current.Name); HpInput(window).Text="145"; Call(window,"StoreEditorDrafts"); Call(window,"RefreshLibrary");
        Assert(LordNames(window).SequenceEqual(before) && Label(Lords(window).SelectedItem) == current.Name,"Dirty-state refresh moved the selected lord or lost its identity.");
        current.Discard();
    }
    private static void LibraryMovePersistence(MainWindow window,LordWorkspaceSession session,string root)
    {
        SeedLibrary(session,"Alpha","Zulu"); Call(window,"RefreshLibrary"); HpInput(window).Text="raw library input";
        byte[] source=File.ReadAllBytes(Path.Combine(session.TargetDirectory,"行为配置.lordjson"));
        Assert(MoveLord(window,"Zulu","Test Lord"),"Reordering a lord had no effect."); string[] order=LordNames(window);
        Assert(Array.IndexOf(order,"Zulu")+1 == Array.IndexOf(order,"Test Lord") && HpInput(window).Text == "raw library input","Moving a lord lost raw input or used the wrong insertion point.");
        var search=(TextBox)Field(window,"LibrarySearch")!; search.Text="a";
        Assert(LordNames(window).SequenceEqual(order.Where(name=>name.Contains('a',StringComparison.OrdinalIgnoreCase))),"Search changed relative library ordering.");
        search.Clear(); ((ComboBox)Field(window,"LibraryScope")!).SelectedIndex=1;
        Assert(LordNames(window).SequenceEqual(order),"Scope filtering reset the custom ordering.");
        string copy=Path.Combine(root,"reopened-settings.json"); File.Copy(Path.Combine(root,"settings.json"),copy);
        var reopened=ConfiguredWindow(copy);
        try { Call(reopened,"RefreshLibrary"); Assert(LordNames(reopened).SequenceEqual(order),"Custom ordering did not survive a new window/configuration read."); }
        finally { reopened.Close(); }
        Assert(File.ReadAllBytes(Path.Combine(session.TargetDirectory,"行为配置.lordjson")).SequenceEqual(source) && HpInput(window).Text == "raw library input","Reordering published a draft or changed saved lord data.");
    }
    private static void LibraryRenameOrder(MainWindow window,LordWorkspaceSession session,string root)
    {
        SeedLibrary(session,"Alpha","Zulu"); Call(window,"RefreshLibrary"); MoveLord(window,"Test Lord","Alpha",true);
        string[] before=LordNames(window); int position=Array.IndexOf(before,"Test Lord");
        session.Rename("Renamed"); Assert(LordNames(window)[position] == "Renamed","An unsaved rename lost its original position.");
        Assert((bool)Call(window,"SaveWorkspace")! && LordNames(window)[position] == "Renamed","Saving a rename lost the custom position.");
        session.Undo(); Assert(LordNames(window)[position] == "Test Lord","Undoing a saved rename changed the library position.");
        Assert((bool)Call(window,"SaveWorkspace")! && LordNames(window)[position] == "Test Lord","Saving a rename undo did not migrate the ordering key.");
        var orders=new ConfigurationStore(Path.Combine(root,"settings.json")).Load().Values!["LibraryOrders"]![session.DataDirectory]!.AsArray();
        Assert(orders.Count(node=>node!.GetValue<string>().Equals("custom:Test Lord",StringComparison.OrdinalIgnoreCase)) == 1,"Rename migration introduced duplicate order keys.");
    }
    private static void LibraryOrderScopes(MainWindow window,LordWorkspaceSession session,string root)
    {
        SeedLibrary(session,"Alpha"); Call(window,"RefreshLibrary"); MoveLord(window,"Alpha","Test Lord"); string[] first=LordNames(window);
        var store=(ConfigurationStore)Field(window,"configurationStore")!; var state=store.Load();
        string backup=Path.Combine(root,"library.nephren-settings"); store.Export(state,backup);
        string restoredPath=Path.Combine(root,"scoped-settings.json"); var restored=new ConfigurationStore(restoredPath); var restoredState=restored.Restore(restored.Load(),restored.InspectBackup(backup));
        string other=Path.Combine(root,"different data"); var deployment=new LordDeployment(other);
        foreach(string name in new[]{"One","Two"}) deployment.CreateCustom(name,LordDocument.Load(Path.Combine(AppContext.BaseDirectory,"Sample.lordjson")),CastleDocument.New());
        restored.Save(restoredState,new JsonObject { ["DataDirectory"]=other }); var second=ConfiguredWindow(restoredPath);
        try
        {
            Call(second,"RefreshLibrary"); MoveLord(second,"Two","One");
            var all=restored.Load().Values!["LibraryOrders"]!.AsObject();
            Assert(all.ContainsKey(session.DataDirectory) && all.ContainsKey(other) && all[session.DataDirectory]!.AsArray().Select(node=>node!.GetValue<string>()).SequenceEqual(state.Values!["LibraryOrders"]![session.DataDirectory]!.AsArray().Select(node=>node!.GetValue<string>())),"Changing output directories overwrote another library's order.");
            Assert(LordNames(window).SequenceEqual(first),"A second library altered the current browser.");
        }
        finally { second.Close(); }
    }
    private static void LibraryBlueprintDefault(MainWindow window,LordWorkspaceSession session,string root)
    {
        session.AddDocument(CastleDocument.New(),"Alpha"); session.AddDocument(CastleDocument.New(),"Beta"); new WorkspaceCommitService().Commit(session);
        Call(window,"ReleaseWorkspace"); OpenLord(window,"Test Lord");
        var current=(LordWorkspaceSession)Field(window,"workspace")!;
        string expected=Path.GetFileName(current.Owner.Files(".aivjson").First());
        Assert(Path.GetFileName(((CastleDocument)Field(window,"castle")!).FilePath) == expected,"Opening a multi-blueprint lord did not choose the first visible file: "+expected);
        var overview=Field(window,"OverviewPane")!; var files=(ListBox)Field(overview,"Files")!;
        string first=files.Items.Cast<object>().Where(file=>(string)file.GetType().GetProperty("Kind")!.GetValue(file)! == "蓝图").Select(file=>(string)file.GetType().GetProperty("Name")!.GetValue(file)!).First();
        Assert(first == Path.GetFileNameWithoutExtension(expected),"The default blueprint does not match the visible file order.");
        Call(window,"OpenWorkspaceFile",current.Resolve("lord/Beta.aivjson")); Call(window,"SaveSettings",null,current.DataDirectory,Field(window,"artworkBindings"),null,true);
        Call(window,"ReleaseWorkspace"); OpenLord(window,"Test Lord"); current=(LordWorkspaceSession)Field(window,"workspace")!;
        Assert(Path.GetFileName(((CastleDocument)Field(window,"castle")!).FilePath) == "Beta.aivjson","Opening a lord discarded its last chosen blueprint.");
        current.RemoveFile(current.Resolve("lord/Beta.aivjson"));
        Assert(Path.GetFileName(((CastleDocument)Field(window,"castle")!).FilePath) == Path.GetFileName(current.Owner.Files(".aivjson").First()),"Removing the selected blueprint did not fall back to the first file.");
        current.Discard();
    }
    private static DragEventArgs LibraryDragEvent(DataObject data,ListBoxItem row,RoutedEvent routedEvent)
    {
        var args=(DragEventArgs)Activator.CreateInstance(typeof(DragEventArgs),Hidden,null,[data,DragDropKeyStates.LeftMouseButton,DragDropEffects.Move,row,new Point(5,0)],null)!;
        args.RoutedEvent=routedEvent; return args;
    }
    private static void LibraryDragRouting(MainWindow window,LordWorkspaceSession session,string root)
    {
        SeedLibrary(session,"Alpha","Zulu"); Call(window,"RefreshLibrary");
        var list=Lords(window); list.ApplyTemplate(); list.Measure(new Size(350,500)); list.Arrange(new Rect(0,0,350,500)); list.UpdateLayout();
        var source=LordEntry(window,"Zulu"); var target=LordEntry(window,"Test Lord");
        var data=(DataObject)Call(window,"CreateLibraryDragData",source)!;
        Assert(data.GetData("Nephren.LibraryEntry.v1") is string && Call(window,"LibraryDragSource",data) is not null,"Drag payload cannot cross the WPF drag/drop boundary.");
        var row=(ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(target)!;
        var over=LibraryDragEvent(data,row,DragDrop.PreviewDragOverEvent); row.RaiseEvent(over); Assert(over.Effects == DragDropEffects.Move,"Lord drag-over did not advertise a move.");
        var drop=LibraryDragEvent(data,row,DragDrop.PreviewDropEvent); row.RaiseEvent(drop);
        Assert(drop.Effects == DragDropEffects.Move && Array.IndexOf(LordNames(window),"Zulu") < Array.IndexOf(LordNames(window),"Test Lord"),"Routed drop did not reorder the target library.");
        var payload=JsonNode.Parse((string)data.GetData("Nephren.LibraryEntry.v1")!)!.AsObject(); payload["Root"]=Path.Combine(root,"foreign");
        Assert(Call(window,"LibraryDragSource",new DataObject("Nephren.LibraryEntry.v1",payload.ToJsonString())) is null &&
            Call(window,"LibraryDragSource",new DataObject("Nephren.LibraryEntry.v1","invalid")) is null &&
            Call(window,"LibraryDragSource",new DataObject(DataFormats.FileDrop,new[]{"sample.aivjson"})) is null,"Foreign or external file data was accepted as a library move.");
        string[] before=LordNames(window); string settings=Path.Combine(root,"settings.json"); bool refused=false;
        using(File.Open(settings,FileMode.Open,FileAccess.Read,FileShare.Read))
            try { MoveLord(window,"Alpha","Zulu"); } catch(Exception error) when(error is IOException or UnauthorizedAccessException) { refused=true; }
        Assert(refused && LordNames(window).SequenceEqual(before),"A failed settings write left a nonpersistent order on screen.");
        Call(window,"LoadSettings"); Call(window,"UpdateConfigurationStatus");
        Call(window,"SetRecoveryMode",true); Assert(Call(window,"LibraryDragSource",data) is null,"Deleted-lord view accepted normal library dragging."); Call(window,"SetRecoveryMode",false);
        var content=(FrameworkElement)window.Content; content.Measure(new Size(1100,760)); content.Arrange(new Rect(0,0,1100,760)); content.UpdateLayout();
        var picture=new RenderTargetBitmap(1100,760,96,96,PixelFormats.Pbgra32); picture.Render(content); var encoder=new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(picture));
        using var output=File.Create(Path.Combine(AppContext.BaseDirectory,"preview14-library.png")); encoder.Save(output);
    }
}
