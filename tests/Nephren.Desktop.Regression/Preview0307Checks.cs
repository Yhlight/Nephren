using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Nephren.Core;
using Nephren.Desktop;

internal static partial class DesktopRegression
{
    private static object[] Candidates(CastleCanvas map, Point point, bool locked=true) => ((IEnumerable)Call(map,"CandidatesAt",point,locked)!).Cast<object>().ToArray();
    private static (int Index,bool Marker) Target(object target) => ((int)target.GetType().GetProperty("Index")!.GetValue(target)!, (bool)target.GetType().GetProperty("Marker")!.GetValue(target)!);
    private static void BlueprintSelectionScopes(MainWindow window,LordWorkspaceSession session,string root)
    {
        var editor=CopyEditor(window); var doc=CopyDocument(window); var map=(CastleCanvas)Field(editor,"Map")!;
        doc.InsertSteps(1,[new(110,[4040],false),new(25,[4040],false),new(181,[4040],false),new(1700,[6060],false)]);
        doc.InsertMarker(6,4040); doc.InsertMarker(7,4040);
        Call(editor,"Navigate",4); RenderMap(map); var point=BlueprintPoint(map,40,40);
        Assert(Candidates(map,point).Select(Target).SequenceEqual(new[]{(1,true),(0,true),(3,false),(2,false),(1,false)}),"Candidate list disagrees with visible paint order.");
        var scope=(ComboBox)Field(editor,"SelectionScopeBox")!;
        scope.SelectedIndex=1;
        Assert(Candidates(map,point).Select(Target).SequenceEqual(new[]{(1,false)}),"Building scope did not filter walls, stairs and markers.");
        Call(editor,"CanvasGesture",map,Pointer(map,point,point)); Assert(((HashSet<int>)Field(editor,"selection")!).SetEquals([1]),"Filtered click did not select the building below the wall.");
        Call(editor,"ReviewTo",4); scope.SelectedIndex=2; Assert(Candidates(map,point).Select(Target).SequenceEqual(new[]{(3,false),(2,false)}),"Ground scope did not include stair subtypes.");
        scope.SelectedIndex=3; Assert(Candidates(map,point).Select(Target).All(item=>item.Marker),"Marker scope includes a construction step.");
        scope.SelectedIndex=0; doc.SetLayoutLocks(new HashSet<int>{1,3},new HashSet<int>{1},true);
        Assert(Candidates(map,point,false).Select(Target).SequenceEqual(new[]{(0,true),(2,false)}) && Candidates(map,point).Length==5,"Normal hit testing or explicit chooser lost the lock policy.");
        Call(editor,"CanvasGesture",map,new CastleGesture(new(39,42),[new(39,42),new(44,37)],ModifierKeys.Shift,CastleGestureKind.Marquee));
        Assert(((HashSet<int>)Field(editor,"selection")!).SetEquals([2]) && ((HashSet<int>)Field(editor,"selectedMarkers")!).SetEquals([0]),"Marquee selected locked objects.");
        ((CheckBox)Field(editor,"ShowFuture")!).IsChecked=false; Call(editor,"ReviewTo",0);
        Assert(!Candidates(map,point).Any(value=>!Target(value).Marker),"Hidden future steps remain in the candidate list.");
        scope.SelectedIndex=1; ((CheckBox)Field(editor,"ShowFuture")!).IsChecked=true;
        Assert(Candidates(map,BlueprintPoint(map,60,60)).Select(Target).SequenceEqual(new[]{(4,false)}),"Unknown painted types lost building selection.");
    }
    private static void BlueprintCandidateReview(MainWindow window,LordWorkspaceSession session,string root)
    {
        var editor=CopyEditor(window); var doc=CopyDocument(window); var map=(CastleCanvas)Field(editor,"Map")!;
        doc.InsertSteps(1,[new(110,[4040],false),new(25,[4040],false)]); doc.InsertMarker(6,4040);
        ShowReview(window,editor); Call(editor,"SelectSteps",new[]{1},1,Array.Empty<int>()); RenderMap(map);
        ((TextBox)Field(editor,"PauseDelay")!).Text="raw pause draft";
        string original=doc.ToJson(); int anchor=(int)Field(editor,"insertionAnchor")!, preview=(int)Field(editor,"previewIndex")!;
        var choices=Candidates(map,BlueprintPoint(map,40,40));
        var array=Array.CreateInstance(choices[0].GetType(),choices.Length); for(int index=0;index<choices.Length;index++) array.SetValue(choices[index],index);
        bool observed=false;
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>
        {
            var picker=Application.Current.Windows.Cast<Window>().Single(item=>item.Title=="选择此处对象");
            var list=StorageChildren(picker).OfType<ListBox>().Single(); list.SelectedIndex=choices.Length-1;
            Assert(Field(map,"candidatePreview") is not null && ((HashSet<int>)Field(editor,"selection")!).SetEquals([1]),"Candidate hover committed selection.");
            Assert(VirtualizingPanel.GetIsVirtualizing(list) && VirtualizingPanel.GetVirtualizationMode(list)==VirtualizationMode.Recycling,"Chooser disabled virtualization.");
            observed=true; picker.DialogResult=false;
        }));
        Call(editor,"ChooseCandidate",array);
        Assert(observed && Field(map,"candidatePreview") is null && (int)Field(editor,"insertionAnchor")! ==anchor && (int)Field(editor,"previewIndex")! ==preview &&
            ((TextBox)Field(editor,"PauseDelay")!).Text=="raw pause draft" && doc.ToJson()==original,"Canceling the chooser changed editing state.");
        Call(editor,"SelectCandidate",choices[0],true);
        Assert(((HashSet<int>)Field(editor,"selection")!).SetEquals([1]) && ((HashSet<int>)Field(editor,"selectedMarkers")!).SetEquals([0]),"Ctrl candidate selection did not add a marker.");
        Call(editor,"SelectCandidate",choices[0],true); Assert(((HashSet<int>)Field(editor,"selectedMarkers")!).Count==0,"Ctrl candidate selection did not toggle off.");
    }
    private static void BlueprintLockWorkspace(MainWindow window,LordWorkspaceSession session,string root)
    {
        var editor=CopyEditor(window); var doc=CopyDocument(window);
        doc.InsertSteps(1,[new(110,[4040],false)]); string first=doc.FilePath!;
        doc.SetLayoutLocks(new HashSet<int>{1},new HashSet<int>(),true);
        string second=session.AddDocument(CastleDocument.New(),"Other"); Call(window,"OpenWorkspaceFile",second); Call(window,"OpenWorkspaceFile",first);
        Assert(CopyDocument(window).LockedSteps.SetEquals([1]),"File switching lost transient locks.");
        doc=CopyDocument(window); doc.SetPause(1,true); Call(window,"Undo");
        Assert(CopyDocument(window).LockedSteps.SetEquals([1]),"Workspace undo/rebinding lost locks.");
        Call(window,"RedoWorkspace"); Assert(CopyDocument(window).LockedSteps.SetEquals([1]),"Workspace redo/rebinding lost locks.");
        string renamed=session.RenameFile(first,"Locked Renamed"); Call(window,"OpenWorkspaceFile",renamed);
        Assert(CopyDocument(window).LockedSteps.SetEquals([1]),"Renaming a file lost its lock session.");
        Call(window,"DetachCastle",false); Assert(CopyDocument(window).LockedSteps.SetEquals([1]),"Detaching lost lock state.");
        ((Window)Field(window,"blueprintWindow")!).Close(); Assert(CopyDocument(window).LockedSteps.SetEquals([1]),"Docking lost lock state.");
        Call(editor,"SelectSteps",new[]{1},1,Array.Empty<int>());
        string before=CopyDocument(window).ToJson(); string? problem=null; editor.Message+=(_,message)=>problem=message;
        ShowReview(window,editor);
        Call(editor,"MapKeyDown",Field(editor,"Map"),new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(window)!,0,Key.Delete) {RoutedEvent=Keyboard.KeyDownEvent});
        Assert(CopyDocument(window).ToJson()==before && problem?.Contains("锁定")==true,"Keyboard deletion bypassed layout locking.");
        Call(window,"ReleaseWorkspace"); Assert(((IDictionary)Field(window,"castleEditingSessions")!).Count==0,"Closing a workspace retained lock sessions.");
    }
    private static void ShowReview(MainWindow window,CastleEditor editor)
    {
        ((System.Windows.Controls.Primitives.ToggleButton)Field(window,"CastleTab")!).IsChecked=true;
        window.Show(); window.Activate(); window.UpdateLayout();
        Dispatcher.CurrentDispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
        ((CastleCanvas)Field(editor,"Map")!).Focus();
    }
    private static void StartReview(CastleEditor editor)
    {
        Call(editor,"TogglePlayback"); ((DispatcherTimer)Field(editor,"playbackTimer")!).Stop();
        Assert((bool)Field(editor,"playing")!,"Review did not start.");
    }
    private static void BlueprintPlaybackIsolation(MainWindow window,LordWorkspaceSession session,string root)
    {
        var editor=CopyEditor(window); var doc=CopyDocument(window);
        doc.InsertSteps(1,[new(110,[4040],true),new(110,[6060],false),new(25,[7070],false)]); doc.InsertMarker(6,3030);
        ShowReview(window,editor); Call(editor,"SelectSteps",new[]{2},2,new[]{0});
        ((TextBox)Field(editor,"PauseDelay")!).Text="retained invalid delay";
        ((TextBox)Field(editor,"StepJump")!).Text="uncommitted jump";
        Call(editor,"ReviewTo",0); string original=doc.ToJson(); int anchor=(int)Field(editor,"insertionAnchor")!; bool undo=doc.CanUndo;
        StartReview(editor); Call(editor,"PlaybackTick");
        Assert((int)Field(editor,"previewIndex")! ==1 && !(bool)Field(editor,"playing")!,"Playback did not stop on the next pause marker.");
        StartReview(editor); Call(editor,"PlaybackTick"); Assert((int)Field(editor,"previewIndex")! ==2,"Resuming repeated the paused step.");
        Call(editor,"PlaybackTick"); Assert((int)Field(editor,"previewIndex")! ==3 && !(bool)Field(editor,"playing")!,"Playback did not stop at the end.");
        StartReview(editor); Assert((int)Field(editor,"previewIndex")! ==0,"Play from the end did not restart."); Call(editor,"StopPlayback");
        Call(editor,"JumpPause",true); Assert((int)Field(editor,"previewIndex")! ==1,"Next pause jump missed its target.");
        Call(editor,"ReviewTo",3); Call(editor,"JumpPause",false);
        Assert((int)Field(editor,"previewIndex")! ==1 && (int)Field(editor,"insertionAnchor")! ==anchor && (int)Field(editor,"stepIndex")! ==2 &&
            ((HashSet<int>)Field(editor,"selection")!).SetEquals([2]) && ((HashSet<int>)Field(editor,"selectedMarkers")!).SetEquals([0]) &&
            ((TextBox)Field(editor,"PauseDelay")!).Text=="retained invalid delay" && ((TextBox)Field(editor,"StepJump")!).Text=="uncommitted jump" && doc.ToJson()==original && doc.CanUndo==undo,
            "Playback or pause navigation changed selection, insertion, drafts or history.");
        var timeline=(ListBox)Field(editor,"Timeline")!;
        Assert(timeline.Items.Cast<object>().Count(row=>(string)row.GetType().GetProperty("Cursor")!.GetValue(row)! =="▶")==1,"Timeline has no unique preview cursor.");
    }
    private static void BlueprintPlaybackLifecycle(MainWindow window,LordWorkspaceSession session,string root)
    {
        var editor=CopyEditor(window); var doc=CopyDocument(window); var map=(CastleCanvas)Field(editor,"Map")!;
        doc.InsertSteps(1,[new(110,[4040],true),new(110,[6060],false),new(25,[7070],false)]); ShowReview(window,editor);
        Call(editor,"SetEditorPreferences",new BlueprintEditorPreferences(SelectionScope:BlueprintSelectionScope.Ground,PreviewSpeed:8,StopAtPause:false));
        Call(editor,"ReviewTo",0); StartReview(editor); Call(editor,"PlaybackTick");
        Assert((bool)Field(editor,"playing")! && ((DispatcherTimer)Field(editor,"playbackTimer")!).Interval.TotalMilliseconds==125,"Continuous review ignored speed or stopped at a pause.");
        Call(map,"BeginSpacePan"); Call(editor,"PlaybackTick"); Call(map,"EndSpacePan");
        Call(editor,"ZoomInClick",null,new RoutedEventArgs()); Assert((bool)Field(editor,"playing")!,"Panning or zooming stopped review.");
        Call(editor,"TogglePlayback"); Assert(!(bool)Field(editor,"playing")!,"A second play command did not pause review.");
        Call(editor,"ReviewTo",0); StartReview(editor); Call(editor,"StopInteractionOnDeactivate",null,EventArgs.Empty); Assert(!(bool)Field(editor,"playing")!,"Deactivation retained playback.");
        StartReview(editor); ((TextBox)Field(editor,"PauseDelay")!).Focus(); Assert(!(bool)Field(editor,"playing")!,"Text focus retained playback."); map.Focus();
        StartReview(editor); Call(editor,"SelectSteps",new[]{1},1,null); Assert(!(bool)Field(editor,"playing")!,"Object selection retained playback.");
        Call(editor,"ReviewTo",0); StartReview(editor); Assert((bool)Call(editor,"HandleInteractionKey",Key.Escape,ModifierKeys.None,map)! && !(bool)Field(editor,"playing")!,"Escape failed to stop review.");
        Call(editor,"BeginOrderTarget"); Call(editor,"TogglePlayback"); Assert(!(bool)Field(editor,"playing")!,"Review started during an order gesture."); Call(editor,"CancelOrderTarget");
        StartReview(editor); doc.SetPauseDelay(125); Assert(!(bool)Field(editor,"playing")!,"Document mutation retained playback.");
        var prefs=(BlueprintEditorPreferences)editor.GetType().GetProperty("EditorPreferences",Hidden)!.GetValue(editor)!;
        Assert(prefs.SelectionScope==BlueprintSelectionScope.Ground && prefs.PreviewSpeed==8 && !prefs.StopAtPause,"Review preferences were not retained.");
        try { (prefs with { PreviewSpeed=3 }).Validate(); throw new InvalidOperationException("Unsupported speed was accepted."); } catch(System.IO.InvalidDataException) { }
        Assert(new BlueprintEditorPreferences().SelectionScope==BlueprintSelectionScope.All && new BlueprintEditorPreferences().StopAtPause,"Legacy preferences did not get safe defaults.");
    }
    private static void BlueprintBatchPauses(MainWindow window,LordWorkspaceSession session,string root)
    {
        var editor=CopyEditor(window); var doc=CopyDocument(window);
        doc.InsertSteps(1,[new(110,[4040],true),new(110,[6060],false)]); doc.InsertMarker(6,3030);
        Call(editor,"SelectSteps",new[]{1,2},2,new[]{0});
        var pause=(CheckBox)Field(editor,"PauseStep")!;
        Assert(pause.IsChecked is null && pause.IsEnabled,"A mixed step/marker selection has no mixed pause state.");
        ((TextBox)Field(editor,"PauseDelay")!).Text="raw global pause"; string before=doc.ToJson();
        Call(editor,"PauseChanged",pause,new RoutedEventArgs());
        Assert(doc.Steps[1].Pause && doc.Steps[2].Pause && pause.IsChecked==true && ((TextBox)Field(editor,"PauseDelay")!).Text=="raw global pause","Mixed batch setting changed drafts or missed a step.");
        doc.Undo(); Assert(doc.ToJson()==before,"Batch pause toggle was not atomic.");
        Call(editor,"SelectSteps",Array.Empty<int>(),1,new[]{0}); Assert(!pause.IsEnabled,"Marker-only selection enabled construction pauses.");
    }
    private static void BlueprintIncrementalReview(MainWindow window,LordWorkspaceSession session,string root)
    {
        var doc=CastleDocument.Create(100,[new(61,[8050],false),new(110,[4040],false),new(25,[4039,4038,4037,4040,4041],false),new(26,[4139,4140,4141],false),new(110,[5040],false),new(99,[6064,6065],false)],[]);
        var map=new CastleCanvas(); var steps=doc.Steps; var markers=doc.Markers;
        Call(map,"SetLayers",false,true,true,true,false); map.Show(steps,markers,0,true,false,new HashSet<int>(),null); RenderMap(map);
        int count=(int)map.GetType().GetProperty("NumberLayoutBuildCount",Hidden)!.GetValue(map)!;
        for(int cycle=0;cycle<2;cycle++) foreach(int index in new[]{1,2,4,5,3,0})
        {
            map.Show(steps,markers,index,true,false,new HashSet<int>(),null); var retained=MapPixels(RenderMap(map));
            Assert((int)map.GetType().GetProperty("NumberLayoutBuildCount",Hidden)!.GetValue(map)! ==count,"Changing review phase rebuilt ordinary number positions.");
            Call(map,"InvalidateScene"); ((IList)Field(map,"tileDrawings")!).Clear();
            var fresh=MapPixels(RenderMap(map)); int changed=0;
            for(int pixel=0;pixel<fresh.Length;pixel++) if(Math.Abs(fresh[pixel]-retained[pixel])>4) changed++;
            Assert(changed<=64,"Incremental playback disagrees with a fresh scene, including wall support: "+changed);
        }
        var image=(System.Windows.Media.ImageSource)Call(map,"CreateThumbnail",new Size(320,240))!;
        Assert(image.IsFrozen,"Thumbnail was not isolated as a frozen snapshot.");
        map.Show(steps,markers,5,true,false,new HashSet<int>(),null); RenderMap(map);
        map.Show(steps,markers,0,false,false,new HashSet<int>(),null); RenderMap(map);
        map.Show(steps,markers,5,false,false,new HashSet<int>(),null); var last=MapPixels(RenderMap(map));
        Call(map,"InvalidateScene"); Assert(last.SequenceEqual(MapPixels(RenderMap(map))),"Hidden future steps became stale during review.");
        byte[] TilePixels(bool chunked)
        {
            var visual=new System.Windows.Media.DrawingVisual();
            using(var context=visual.RenderOpen())
            {
                if(chunked) Call(map,"DrawTileGeometry",context,Field(map,"builtTiles"),1d,null,new Rect(0,0,800,600),null);
                else Call(map,"DrawTileGeometryReference",context,Field(map,"builtTiles"),1d,null,new Rect(0,0,800,600),null);
            }
            var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap(800,600,96,96,System.Windows.Media.PixelFormats.Pbgra32); bitmap.Render(visual); return MapPixels(bitmap);
        }
        var tiled=TilePixels(true); var whole=TilePixels(false); int tileDifferences=0;
        for(int index=0;index<tiled.Length;index++) if(Math.Abs(tiled[index]-whole[index])>4) tileDifferences++;
        int maxDifference=tiled.Select((value,index)=>Math.Abs(value-whole[index])).Max();
        Assert(tileDifferences<=64,"Cached tile geometry changed the original tile appearance: "+tileDifferences+", max="+maxDifference);
    }
    private static void BlueprintCompactSelectionPalette(MainWindow window,LordWorkspaceSession session,string root)
    {
        var editor=CopyEditor(window); window.Width=760; window.Height=460; ShowReview(window,editor);
        var list=(ListBox)Field(editor,"ToolList")!; var scope=(ComboBox)Field(editor,"SelectionScopeBox")!;
        Assert(list.ActualHeight>=32 && scope.IsVisible && scope.ActualHeight>=25,"Selection presets squeezed the drawing palette out of the compact viewport: "+list.ActualHeight);
        var filters=(Button)Field(editor,"ToolFiltersButton")!;
        Assert(filters.IsVisible,"Short palette has no reachable filter controls.");
        Call(editor,"ToolFiltersClick",filters,new RoutedEventArgs()); window.UpdateLayout();
        var popup=(System.Windows.Controls.Primitives.Popup)Field(editor,"ToolFiltersPopup")!;
        Assert(popup.IsOpen && ((CheckBox)Field(editor,"LocalCells")!).IsVisible && ((TextBox)Field(editor,"ToolSearch")!).IsVisible && ((ComboBox)Field(editor,"ToolPage")!).IsVisible,"Compact filters omitted local selection, search or tool history.");
        popup.IsOpen=false;
        Call(editor,"FocusToolSearch"); window.UpdateLayout();
        Assert(popup.IsOpen && ((TextBox)Field(editor,"ToolSearch")!).IsKeyboardFocused,"Tool search shortcut did not open compact filters.");
        popup.IsOpen=false;
        window.Width=1100; window.Height=780; window.UpdateLayout();
        Assert(list.ActualHeight>100 && ((TextBlock)Field(editor,"ToolsHeading")!).IsVisible,"Normal layout did not restore the tool heading and palette.");
        Assert(!filters.IsVisible && ((CheckBox)Field(editor,"LocalCells")!).IsVisible,"Normal palette did not restore inline filters.");
    }
}
