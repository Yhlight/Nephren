using System.Collections;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Nephren.Core;
using Nephren.Desktop;

internal static partial class DesktopRegression
{
    private static void BlueprintPointerTransactions(MainWindow window,LordWorkspaceSession session,string root)
    {
        var editor=CopyEditor(window); var document=CopyDocument(window);
        document.InsertSteps(1,[new(110,[4040],false),new(25,[3030,3031],false),new(144,[6060],false)]);
        Call(editor,"SelectSteps",Array.Empty<int>(),3,null); var map=(CastleCanvas)Field(editor,"Map")!; RenderMap(map);
        Point At(int x,int y) { var rect=(Rect)Call(map,"CellRect",new CastleCell(x,y))!; return new(rect.X+rect.Width/2,rect.Y+rect.Height/2); }
        var bounds=(Rect)Call(map,"CellRect",new CastleCell(40,40))!; var edge=new Point(bounds.Right-.4,bounds.Y+4);
        Call(map,"BeginPointerGesture",edge,ModifierKeys.None);
        var click=(CastleGesture)Call(map,"FinishPointerGesture",new Point(edge.X+.8,edge.Y))!;
        Assert(click.Kind==CastleGestureKind.Click && click.Start==click.End,"Crossing a cell edge below the drag threshold moved an object."); Call(map,"CancelGesture");
        Call(map,"BeginPointerGesture",At(39,44),ModifierKeys.None);
        var box=(CastleGesture)Call(map,"FinishPointerGesture",At(44,36))!;
        Assert(box.Kind==CastleGestureKind.Marquee,"Blank dragging does not start a default marquee."); Call(map,"CancelGesture");
        Call(editor,"CanvasGesture",map,box);
        Assert(((HashSet<int>)Field(editor,"selection")!).SetEquals([1]),"Default marquee did not select the complete building.");
        Call(map,"BeginPointerGesture",At(40,40),ModifierKeys.Shift);
        var forced=(CastleGesture)Call(map,"FinishPointerGesture",At(43,37))!; Assert(forced.Kind==CastleGestureKind.Marquee,"Shift failed to force a marquee over selected content."); Call(map,"CancelGesture");
        Call(editor,"CanvasGesture",map,new CastleGesture(new(30,30),[new(30,30)],ModifierKeys.Control,CastleGestureKind.Click));
        Call(editor,"CanvasGesture",map,new CastleGesture(new(30,30),[new(30,30)],ModifierKeys.Control,CastleGestureKind.Click));
        Assert((int)Field(editor,"stepIndex")! ==1,"Removing a member left construction properties bound to the removed step.");
        string original=document.ToJson(); Call(map,"BeginPointerGesture",At(40,40),ModifierKeys.None);
        var move=(CastleGesture)Call(map,"FinishPointerGesture",At(44,40))!; Assert(move.Kind==CastleGestureKind.Move,"Dragging selected content did not start a move.");
        Call(map,"CancelGesture"); Assert(document.ToJson()==original,"Canceling a pointer transaction modified the document.");
        Call(editor,"CanvasGesture",map,move); Assert(document.Steps[1].Offsets[0]==4044,"A selected drag did not commit the intended cell offset.");
        document.Undo(); Assert(document.ToJson()==original,"Moving the selection was not one undo.");
        Call(map,"BeginSpacePan"); Call(map,"EndSpacePan"); Assert(!(bool)Field(map,"spacePan")!,"Releasing the temporary grab tool left panning active.");
    }
    private static void BlueprintTargetInsertion(MainWindow window,LordWorkspaceSession session,string root)
    {
        var editor=CopyEditor(window); var document=CopyDocument(window);
        document.InsertSteps(1,[new(110,[4040],false),new(144,[6060],false),new(75,[2020],false)]);
        document.InsertMarker(6,4039); string original=document.ToJson();
        Call(editor,"SelectSteps",new[]{1,3},3,new[]{0}); Call(editor,"BeginOrderTarget");
        ((TextBox)Field(editor,"TimelineSearch")!).Text="小南北";
        Assert(((HashSet<int>)Field(editor,"selection")!).SetEquals([1,3]),"Filtering target choices discarded the locked source selection.");
        Call(editor,"UpdateOrderTargetIndex",2,false);
        Assert(document.ToJson()==original && ((HashSet<int>)Field(editor,"selection")!).SetEquals([1,3]),"Picking a target changed the source selection or document.");
        Assert(((CastleStepMovePreview)Field(editor,"orderPreview")!).CanMove,"A valid target preview was rejected.");
        Call(editor,"CommitCurrentOrderTarget");
        Assert(document.Steps.Select(step=>step.Type).SequenceEqual(new[]{61,144,110,75}) && document.Markers.Single().Offset==4039,"Target insertion changed geometry, markers or selected relative order.");
        document.Undo(); Assert(document.ToJson()==original,"Target insertion was not one undo.");
        Call(editor,"SelectSteps",new[]{1},1,null); Call(editor,"BeginOrderTarget"); Call(editor,"UpdateOrderTargetIndex",1,false);
        Assert(!((CastleStepMovePreview)Field(editor,"orderPreview")!).CanMove && document.ToJson()==original,"A source member was accepted as its own target.");
        Call(editor,"CancelOrderTarget");
        ((CheckBox)Field(editor,"FollowSelection")!).IsChecked=false; Call(editor,"Navigate",0); Call(editor,"SelectSteps",new[]{2},2,null);
        Assert((int)Field(editor,"previewIndex")! ==0 && (int)Field(editor,"insertionAnchor")! ==0,"Selecting a building changed the fixed preview or insertion anchor.");
        Call(editor,"BeginOrderTarget"); Call(editor,"UpdateOrderTargetIndex",0,true);
        Assert(!((CastleStepMovePreview)Field(editor,"orderPreview")!).CanMove,"Target preview allowed construction before the keep.");
        ((Button)Field(editor,"PlacementCommit")!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Assert(document.ToJson()==original,"An invalid target was committed.");
        Call(editor,"CancelPlacementClick",editor,new RoutedEventArgs()); Assert(Field(editor,"orderSelection") is null,"The preview cancel button did not exit target insertion.");
        Call(editor,"SelectSteps",new[]{1},1,null); Call(editor,"BeginOrderTarget"); document.SetPause(2,true);
        Assert(Field(editor,"orderSelection") is null,"A changed document retained a stale target transaction."); document.Undo();
        ((TextBox)Field(editor,"PauseDelay")!).Text="raw independent draft";
        string draft=(string)Call(editor,"CaptureDraft")!; Call(editor,"Navigate",3); Call(editor,"RestoreDraft",draft);
        Assert((int)Field(editor,"previewIndex")! ==0 && (int)Field(editor,"insertionAnchor")! ==0,"Recovery lost independent construction anchors.");
    }
    private static void BlueprintQuickToolsPreferences(MainWindow window,LordWorkspaceSession session,string root)
    {
        var editor=CopyEditor(window); var document=CopyDocument(window); document.InsertSteps(1,[new(110,[4040],false)]); string original=document.ToJson();
        var map=(CastleCanvas)Field(editor,"Map")!; var list=(ListBox)Field(editor,"ToolList")!;
        ((TextBox)Field(editor,"ToolSearch")!).Text="tower";
        Assert(list.Items.Count>0 && map.Tool?.Kind==CastleToolKind.Select,"Searching aliases changed the current drawing tool.");
        Call(editor,"SampleTool",1); Assert(map.Tool?.Id==110,"Sampling a building did not select its drawing tool.");
        var args=(ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),Hidden,null,[list,true,-1d,-1d],null)!; list.RaiseEvent(args);
        list.ContextMenu.Items.OfType<MenuItem>().Single(item=>Equals(item.Header,"收藏此工具")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        ((ComboBox)Field(editor,"ToolPage")!).SelectedIndex=1; Assert(list.Items.Count==1,"Favorites did not limit the tool list.");
        ((ComboBox)Field(editor,"ToolPage")!).SelectedIndex=2; Assert(list.Items.Count>0,"Sampled drawing tools were not remembered.");
        ((CheckBox)Field(editor,"FollowSelection")!).IsChecked=false; ((TabControl)Field(editor,"InspectorTabs")!).SelectedIndex=1;
        var prefs=(BlueprintEditorPreferences)editor.GetType().GetProperty("EditorPreferences",Hidden)!.GetValue(editor)!;
        var other=new CastleEditor(); Call(other,"SetEditorPreferences",prefs);
        Assert(((BlueprintEditorPreferences)other.GetType().GetProperty("EditorPreferences",Hidden)!.GetValue(other)!).Favorites!.Contains(110),"Restoring editor preferences lost favorites.");
        Call(window,"SaveSettings",null,session.DataDirectory,Field(window,"artworkBindings"),null,true);
        var stored=new ConfigurationStore(Path.Combine(root,"settings.json")).Load().Values!["BlueprintEditor"]!.Deserialize<BlueprintEditorPreferences>()!;
        Assert(!stored.FollowSelection && stored.Recent!.Contains(110) && stored.InspectorTab==1,"Configuration persistence lost blueprint preferences.");
        bool tools=((FrameworkElement)Field(editor,"ToolsPane")!).Visibility==Visibility.Visible;
        Call(editor,"ToggleFocusMode"); Assert(((FrameworkElement)Field(editor,"ToolsPane")!).Visibility==Visibility.Collapsed,"Focus mode did not release canvas space.");
        Call(editor,"ToggleFocusMode"); Assert((((FrameworkElement)Field(editor,"ToolsPane")!).Visibility==Visibility.Visible)==tools,"Leaving focus mode did not restore the layout.");
        Assert(document.ToJson()==original,"Tool and layout preferences edited the blueprint.");
        ((RadioButton)Field(window,"CastleTab")!).IsChecked=true; window.Show(); window.UpdateLayout();
        var content=(FrameworkElement)editor.Content; Rc3Layout(content,1100,780); SaveVisual(content,1100,780,Path.Combine(DisplayEvidence(),"preview5-tools-layout.png"));
    }
    private static void BlueprintStableStepLayers(MainWindow window,LordWorkspaceSession session,string root)
    {
        var steps=Enumerable.Range(0,500).Select(index=>new CastleStep(110,[new CastleCell(3+index%22*4,3+index/22*4).Offset],false)).ToArray();
        var map=new CastleCanvas(); var selected=new HashSet<int>(); map.Show(steps,[],499,true,false,selected,null); map.CenterOn(new(45,45)); RenderMap(map);
        int Count() => (int)map.GetType().GetProperty("NumberLayoutBuildCount",Hidden)!.GetValue(map)!;
        int before=Count();
        for(int frame=0;frame<120;frame++)
        {
            map.GetType().GetField("hover",Hidden)!.SetValue(map,new CastleCell(35+frame%6*4,43));
            var visual=new DrawingVisual(); using(var drawing=visual.RenderOpen()) Call(map,"DrawSnapshot",drawing);
        }
        Assert(Count()==before,"Switching hovered buildings rebuilt ordinary step labels.");
        selected.Add(250); map.Show(steps,[],499,true,false,selected,null); RenderMap(map);
        Assert(Count()==before,"Selection changes rebuilt ordinary step labels.");
        Call(map,"UpdateDrawingLayers");
        var layers = Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(map)).Select(index => VisualTreeHelper.GetChild(map, index)).ToArray();
        var required = new[] { "backgroundVisual", "comparisonVisual", "numbersVisual", "interactionVisual" }.Select(name => (DependencyObject)Field(map, name)!).ToArray();
        Assert(required.Distinct().Count() == required.Length && required.All(layers.Contains),"The canvas does not isolate background, comparison, labels and interaction visuals.");
        var actual=new RenderTargetBitmap(800,600,96,96,PixelFormats.Pbgra32); actual.Render(map);
        var snapshot=RenderMap(map); var first=MapPixels(actual); var second=MapPixels(snapshot);
        int changed=0; for(int index=0;index<first.Length;index++) if(Math.Abs(first[index]-second[index])>12) changed++;
        Assert(changed<first.Length/50,"Screen layers and the shared snapshot omit or disagree on visible content.");
        foreach(double dpi in new[]{1d,1d,1.5,1.5,2d,2d,1d})
        {
            double previousDpi=VisualTreeHelper.GetDpi(map).PixelsPerDip;
            VisualTreeHelper.SetRootDpi(map,new(dpi,dpi));
            var visual=new DrawingVisual(); using(var drawing=visual.RenderOpen()) Call(map,"DrawSnapshot",drawing);
            Assert(VisualTreeHelper.GetDpi(map).PixelsPerDip==dpi,"The diagnostic DPI was not applied.");
            Assert(dpi==previousDpi ? Count()==before : Count()>before,
                dpi==previousDpi ? "Unchanged DPI rebuilt the number layout." : "DPI changes kept a stale number layout: "+dpi);
            before=Count();
        }
    }
}
