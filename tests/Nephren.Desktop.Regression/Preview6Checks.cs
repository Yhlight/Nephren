using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Nephren.Core;
using Nephren.Desktop;

internal static partial class DesktopRegression
{
    private static Point BlueprintPoint(CastleCanvas map, int x, int y)
    {
        var rect=(Rect)Call(map,"CellRect",new CastleCell(x,y))!;
        return new(rect.X+rect.Width/2,rect.Y+rect.Height/2);
    }

    private static CastleGesture Pointer(CastleCanvas map, Point from, Point to, ModifierKeys modifiers=ModifierKeys.None)
    {
        Call(map,"BeginPointerGesture",from,modifiers);
        var result=(CastleGesture)Call(map,"FinishPointerGesture",to)!;
        Call(map,"CancelGesture");
        return result;
    }

    private static void BlueprintRevisionControlDrag(MainWindow window,LordWorkspaceSession session,string root)
    {
        var editor=CopyEditor(window); var document=CopyDocument(window); var map=(CastleCanvas)Field(editor,"Map")!;
        document.InsertSteps(1,[new(110,[4040],false),new(144,[6060],false)]);
        document.InsertMarker(6,3030);
        Call(editor,"SelectSteps",new[]{1,2},2,new[]{0}); RenderMap(map);
        string original=document.ToJson();
        var move=Pointer(map,BlueprintPoint(map,40,40),BlueprintPoint(map,44,40),ModifierKeys.Control);
        Assert(move.Kind==CastleGestureKind.Move,"Ctrl drag did not retain the selected move gesture.");
        var preview=Call(editor,"PlanMove",move)!;
        Assert((string?)preview.GetType().GetProperty("Problem")!.GetValue(preview) is null,"Ctrl move preview contains an unexpected conflict.");
        Call(editor,"CanvasGesture",map,move);
        Assert(document.Steps[1].Offsets[0]==4044 && document.Steps[2].Offsets[0]==6064 && document.Markers[0].Offset==3034,
            "Ctrl drag dropped a selected building or marker from the moving group.");
        document.Undo(); Assert(document.ToJson()==original,"Ctrl group movement did not undo atomically.");
        Call(editor,"SelectSteps",new[]{1},1,null);
        move=Pointer(map,BlueprintPoint(map,40,40),BlueprintPoint(map,44,40),ModifierKeys.Control);
        Call(editor,"CanvasGesture",map,move);
        Assert(document.Steps[1].Offsets[0]==4044,"Ctrl dragging the only selected building deselected it.");
        document.Undo(); Call(editor,"SelectSteps",new[]{1},1,null);
        var click=Pointer(map,BlueprintPoint(map,40,40),BlueprintPoint(map,40,40),ModifierKeys.Control);
        Call(editor,"CanvasGesture",map,click);
        Assert(((HashSet<int>)Field(editor,"selection")!).Count==0 && document.ToJson()==original,"Ctrl click no longer toggles selection without editing.");
        Call(editor,"SelectSteps",new[]{2},2,new[]{0});
        Call(editor,"CanvasGesture",map,new CastleGesture(new(39,44),[new(39,44),new(44,36)],ModifierKeys.Control|ModifierKeys.Shift,CastleGestureKind.Marquee));
        Assert(((HashSet<int>)Field(editor,"selection")!).SetEquals([1,2]) && ((HashSet<int>)Field(editor,"selectedMarkers")!).SetEquals([0]),
            "Additive marquee dropped prior click/list selections outside the box.");
    }

    private static void BlueprintRevisionScaledHit(MainWindow window,LordWorkspaceSession session,string root)
    {
        var editor=CopyEditor(window); var document=CopyDocument(window); var map=(CastleCanvas)Field(editor,"Map")!;
        document.InsertSteps(1,[new(110,[4040],false)]); document.InsertMarker(6,4040); document.InsertMarker(7,4041);
        Call(editor,"SetDisplayOptions",new BlueprintDisplayOptions(3));
        Call(editor,"SelectSteps",Array.Empty<int>(),1,new[]{0}); RenderMap(map);
        var bounds=(Rect)Call(map,"MarkerBounds",document.Markers[0])!;
        var edge=new Point(bounds.Left+1,bounds.Y+bounds.Height/2);
        Assert(((CastleCell)Call(map,"GetCell",edge)!).Offset!=4040,"Scaled marker fixture did not reach outside its anchor cell.");
        var hit=Call(map,"HitTestContent",edge)!;
        Assert((int)hit.GetType().GetProperty("Marker")!.GetValue(hit)! ==0,"Visible scaled marker edge missed its active topmost marker.");
        var move=Pointer(map,edge,new Point(edge.X+map.Zoom*3,edge.Y),ModifierKeys.Control);
        Assert(move.Kind==CastleGestureKind.Move,"Scaled marker edge starts marquee instead of moving the selected marker.");
        string original=document.ToJson(); Call(editor,"CanvasGesture",map,move);
        Assert(document.Markers[0].Offset==4043 && document.Markers[1].Offset==4041 && document.Steps[1].Offsets[0]==4040,
            "Scaled marker drag moved the wrong marker or the building below it.");
        document.Undo(); Assert(document.ToJson()==original,"Scaled marker movement did not undo.");
        Call(editor,"SelectSteps",new[]{1},1,Array.Empty<int>());
        var overlap=BlueprintPoint(map,41,40); hit=Call(map,"HitTestContent",overlap)!;
        Assert((int)hit.GetType().GetProperty("Marker")!.GetValue(hit)! ==1,"Overlapping marker order differs from painting order.");
        Assert(Pointer(map,overlap,new Point(overlap.X+map.Zoom,overlap.Y)).Kind==CastleGestureKind.Marquee,
            "Selected building below an unselected marker incorrectly starts a move.");
        Call(editor,"CanvasGesture",map,Pointer(map,edge,edge));
        Assert(((HashSet<int>)Field(editor,"selectedMarkers")!).SetEquals([0]) && ((HashSet<int>)Field(editor,"selection")!).Count==0,
            $"Scaled marker click does not use the same hit as drag and hover: markers={string.Join(',',(HashSet<int>)Field(editor,"selectedMarkers")!)}, steps={string.Join(',',(HashSet<int>)Field(editor,"selection")!)}, hit={Call(map,"HitTestContent",edge)}.");
    }

    private static void BlueprintRevisionFocusBounds(MainWindow window,LordWorkspaceSession session,string root)
    {
        var editor=CopyEditor(window); var document=CopyDocument(window); var map=(CastleCanvas)Field(editor,"Map")!;
        document.InsertSteps(1,[new(110,[4040],false),new(25,[2020,2021,2022],false)]); document.InsertMarker(6,6060);
        Call(editor,"SelectSteps",new[]{0},0,null); RenderMap(map);
        string original=document.ToJson(); double zoom=map.Zoom;
        int preview=(int)Field(editor,"previewIndex")!, anchor=(int)Field(editor,"insertionAnchor")!;
        Check([0],[]);
        Assert((int)Field(editor,"previewIndex")! ==preview && (int)Field(editor,"insertionAnchor")! ==anchor,"F changed construction anchors.");
        Check([1,2],[0]); Check([],[0]);
        Point before=(Point)Field(map,"center")!; Check([],[]);
        Assert((Point)Field(map,"center")! ==before && document.ToJson()==original && map.Zoom==zoom,"F altered geometry, zoom or an empty selection view.");
        void Check(int[] chosen,int[] markerIndexes)
        {
            Call(editor,"SelectSteps",chosen,chosen.LastOrDefault(),markerIndexes);
            var cells=chosen.SelectMany(index=>document.Steps[index].Offsets.SelectMany(offset=>CastleCatalog.Footprint(document.Steps[index].Type,CastleCell.FromOffset(offset))))
                .Where(tile=>!tile.Reserved).Select(tile=>tile.Cell).Concat(markerIndexes.Select(index=>CastleCell.FromOffset(document.Markers[index].Offset))).ToArray();
            Call(editor,"FocusSelection");
            if(cells.Length>0) Assert((Point)Field(map,"center")! ==new Point((cells.Min(c=>c.X)+cells.Max(c=>c.X)+1)/2d,(cells.Min(c=>c.Y)+cells.Max(c=>c.Y)+1)/2d),
                "F did not center the union of solid occupied cells and marker anchors.");
        }
    }

    private static void BlueprintRevisionTargetClicks(MainWindow window,LordWorkspaceSession session,string root)
    {
        var editor=CopyEditor(window); var document=CopyDocument(window); var map=(CastleCanvas)Field(editor,"Map")!;
        document.InsertSteps(1,[new(110,[4040],false),new(144,[6060],false),new(75,[2020],false)]);
        string original=document.ToJson(); Call(editor,"SelectSteps",new[]{1},1,null); Call(editor,"BeginOrderTarget");
        foreach(var kind in new[]{CastleGestureKind.Marquee,CastleGestureKind.Move,CastleGestureKind.Draw})
            Call(editor,"CanvasGesture",map,new CastleGesture(new(20,20),[new(20,20),new(24,20)],ModifierKeys.None,kind));
        Assert(document.ToJson()==original && Field(editor,"orderSelection") is not null,"Dragging committed or canceled target sorting.");
        Call(editor,"BeginTimelineOrderPointer",new Point(10,10),3); Call(editor,"TrackTimelineOrderPointer",new Point(50,10));
        Call(editor,"FinishTimelineOrderPointer",new Point(10,10),3,false);
        Assert(document.ToJson()==original && Field(editor,"orderSelection") is not null,"A timeline drag returning to its source was treated as a click.");
        var click=new CastleGesture(new(20,20),[new(20,20)],ModifierKeys.None,CastleGestureKind.Click);
        click.GetType().GetProperty("ReleaseModifiers",Hidden)!.SetValue(click,ModifierKeys.Shift);
        Call(editor,"CanvasGesture",map,click);
        Assert(document.Steps.Select(step=>step.Type).SequenceEqual(new[]{61,144,110,75}),"Canvas commit ignored the Shift state at release.");
        document.Undo(); Assert(document.ToJson()==original,"Click target sorting did not undo atomically.");
        Call(editor,"SelectSteps",new[]{1},1,null); Call(editor,"BeginOrderTarget");
        Call(editor,"BeginTimelineOrderPointer",new Point(10,10),3); Call(editor,"FinishTimelineOrderPointer",new Point(10.5,10),3,true);
        Assert(document.Steps.Select(step=>step.Type).SequenceEqual(new[]{61,144,110,75}),"Timeline completed click did not use original indices and side.");
        document.Undo(); Call(editor,"SelectSteps",new[]{1},1,null); Call(editor,"BeginOrderTarget");
        Call(editor,"UpdateOrderTargetIndex",0,true);
        Assert(!((Button)Field(editor,"PlacementCommit")!).IsEnabled && ((TextBlock)Field(editor,"PlacementProblem")!).Visibility==Visibility.Visible,
            "Invalid keep target did not expose a disabled commit and reason.");
        Call(editor,"StopInteractionOnDeactivate",null,EventArgs.Empty);
        Assert(Field(editor,"orderSelection") is null && document.ToJson()==original,"Deactivation kept a target transaction or edited data.");
    }

    private static void BlueprintRevisionEscapePriority(MainWindow window,LordWorkspaceSession session,string root)
    {
        var editor=CopyEditor(window); var document=CopyDocument(window); var map=(CastleCanvas)Field(editor,"Map")!;
        document.InsertSteps(1,[new(25,[2020,2021],false)]); string original=document.ToJson();
        ((CheckBox)Field(editor,"ConfirmBrush")!).IsChecked=true;
        Call(editor,"ToggleFocusMode");
        Call(editor,"PlaceNew",CastleCatalog.Find(25)!,new CastleGesture(new(30,30),[new(30,30),new(31,30)],ModifierKeys.None,CastleGestureKind.Draw));
        Assert((bool)editor.GetType().GetProperty("HasPlacementDraft",Hidden)!.GetValue(editor)!,"Escape fixture did not create a brush draft.");
        Assert((bool)Call(editor,"HandleInteractionKey",Key.Escape,ModifierKeys.None,map)! && (bool)Field(editor,"focusMode")!,
            "First Escape left focus mode before canceling the brush draft.");
        Assert(!(bool)editor.GetType().GetProperty("HasPlacementDraft",Hidden)!.GetValue(editor)! && document.ToJson()==original,"Escape did not cancel the brush draft without editing.");
        Call(editor,"HandleInteractionKey",Key.Escape,ModifierKeys.None,map);
        Assert(!(bool)Field(editor,"focusMode")!,"Second Escape failed to restore editor panes.");
        Call(map,"BeginSpacePan"); Call(editor,"StopInteractionOnDeactivate",null,EventArgs.Empty);
        Assert(!(bool)Field(map,"spacePan")! && !(bool)map.GetType().GetProperty("IsDragging",Hidden)!.GetValue(map)!,"Deactivation left temporary pan or capture active.");
    }

    private static void BlueprintRevisionTimelineClick(MainWindow window,LordWorkspaceSession session,string root)
    {
        var editor=CopyEditor(window); var document=CopyDocument(window);
        document.InsertSteps(1,[new(110,[4040],false),new(144,[6060],false)]); document.InsertMarker(6,3030);
        Call(editor,"SelectSteps",new[]{1,2},2,new[]{0}); string original=document.ToJson();
        Call(editor,"BeginTimelineSelectionPointer",new Point(10,10),1);
        Call(editor,"FinishTimelineSelectionPointer",new Point(40,10),1);
        Assert(((HashSet<int>)Field(editor,"selection")!).SetEquals([1,2]),"Timeline drag collapsed its source group.");
        Call(editor,"BeginTimelineSelectionPointer",new Point(10,10),1);
        Call(editor,"StopInteractionOnDeactivate",null,EventArgs.Empty);
        Call(editor,"FinishTimelineSelectionPointer",new Point(10,10),1);
        Assert(((HashSet<int>)Field(editor,"selection")!).SetEquals([1,2]),"Deactivation retained a deferred timeline click.");
        Call(editor,"BeginTimelineSelectionPointer",new Point(10,10),1);
        Call(editor,"FinishTimelineSelectionPointer",new Point(10.5,10),1);
        Assert(((HashSet<int>)Field(editor,"selection")!).SetEquals([1]) && ((HashSet<int>)Field(editor,"selectedMarkers")!).Count==0 &&
            ((System.Collections.ICollection)Field(editor,"mergeAreas")!).Count==0 && document.ToJson()==original,
            "Completed plain click did not collapse timeline selection without editing geometry.");
    }

    private static void BlueprintRevisionToolScope(MainWindow window,LordWorkspaceSession session,string root)
    {
        var editor=CopyEditor(window); var document=CopyDocument(window); var map=(CastleCanvas)Field(editor,"Map")!;
        Call(editor,"SetEditorPreferences",new BlueprintEditorPreferences(Favorites:[110],Recent:[110],ToolPage:1));
        ((TextBox)Field(editor,"ToolSearch")!).Text="tower";
        editor.ShowDocument(CastleDocument.New());
        Assert(((ComboBox)Field(editor,"ToolPage")!).SelectedIndex==1 && ((TextBox)Field(editor,"ToolSearch")!).Text=="tower" && map.Tool?.Id==0,
            "Opening a blueprint reset restored favorites scope/search or left a drawing tool active.");
        Assert(((ListBox)Field(editor,"ToolList")!).Items.Count==1,"Restored favorite tools disappeared when the selection tool is outside the filter.");
        editor.ShowDocument(document);
        Assert(((ComboBox)Field(editor,"ToolPage")!).SelectedIndex==1 && map.Tool?.Id==0,"Switching documents discarded tool scope or default selection behavior.");
    }

    private static void BlueprintRevisionFallbackTypes(MainWindow window,LordWorkspaceSession session,string root)
    {
        var editor=CopyEditor(window); var document=CopyDocument(window); var map=(CastleCanvas)Field(editor,"Map")!;
        document.InsertSteps(1,[new(181,[3030],false),new(182,[3031],false),new(1700,[4040],false)]);
        RenderMap(map); string original=document.ToJson();
        foreach(var item in new[]{(Index:1,X:30,Y:30),(Index:2,X:31,Y:30),(Index:3,X:40,Y:40)})
        {
            var point=BlueprintPoint(map,item.X,item.Y);
            Call(editor,"CanvasGesture",map,Pointer(map,point,point));
            Assert(((HashSet<int>)Field(editor,"selection")!).SetEquals([item.Index]),"A painted stair subtype or unknown type cannot be selected.");
            var target=((System.Collections.IDictionary)Field(map,"hoverBuildings")!)[new CastleCell(item.X,item.Y)]!;
            var tip=(StackPanel)Call(map,"CreateMarkerHoverContent",target)!;
            Assert(StorageChildren(tip).OfType<TextBlock>().Any(text=>text.Text.Contains($"第 {item.Index+1} / 4 步",StringComparison.Ordinal)),
                "A stair subtype or unknown type lost its original construction number in the tooltip.");
        }
        var move=Pointer(map,BlueprintPoint(map,40,40),BlueprintPoint(map,43,40));
        Assert(move.Kind==CastleGestureKind.Move,"Unknown selected type did not retain move behavior.");
        Call(editor,"CanvasGesture",map,move);
        Assert(document.Steps[3].Type==1700 && document.Steps[3].Offsets[0]==4043,"Moving an unknown type changed or dropped its type.");
        document.Undo(); Assert(document.ToJson()==original,"Undo changed fallback type data.");
        ((CheckBox)Field(editor,"ShowFuture")!).IsChecked=false; Call(editor,"Navigate",0);
        var hit=Call(map,"HitTestCell",new CastleCell(40,40))!;
        Assert((int)hit.GetType().GetProperty("Step")!.GetValue(hit)! ==-1,"Hidden future fallback steps remain hit-testable.");
    }
}
