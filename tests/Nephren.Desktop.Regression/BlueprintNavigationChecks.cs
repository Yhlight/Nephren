using System.Collections;
using System.IO;
using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Nephren.Core;
using Nephren.Desktop;

internal static partial class DesktopRegression
{
    private static void BlueprintKeyboardFocusRoutes(MainWindow window, LordWorkspaceSession session, string root)
    {
        var editor = CopyEditor(window); var map = (CastleCanvas)Field(editor, "Map")!;
        var document = CopyDocument(window); string original = document.ToJson();
        Assert(((HashSet<int>)Field(editor,"selection")!).Count == 0, "Opening a blueprint silently selected a building.");
        var tab = (RadioButton)Field(window,"CastleTab")!; tab.IsChecked = true;
        window.Show(); window.Activate(); window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        tab.Focus();
        StabilizeKeyboardFixture(window,tab);
        Assert(!map.IsKeyboardFocusWithin, "Focus fixture did not start outside the canvas.");
        Point before = (Point)Field(map,"center")!;
        Route(tab, Key.W);
        Assert(map.IsKeyboardFocusWithin && ((Point)Field(map,"center")!).Y > before.Y && document.ToJson() == original,
            "WASD still requires clicking or middle-dragging the canvas. modifiers="+Keyboard.Modifiers+", active="+window.IsActive+", focus="+Keyboard.FocusedElement?.GetType().Name+", before="+before+", after="+Field(map,"center"));
        foreach (Key key in new[] { Key.Left,Key.Right,Key.Up,Key.Down })
        {
            Call(editor,"SelectSteps",Array.Empty<int>(),0,null); Route(map,key);
            Assert(document.ToJson() == original, "Arrow navigation moved an unselected building.");
            Call(editor,"SelectSteps",new[] { 0 },0,null); Route(map,key);
            Assert(document.ToJson() == original, "Arrow navigation moved a selected building without an explicit modifier.");
        }
        Call(editor,"SelectSteps",new[] { 0 },0,null);
        Assert((bool)Call(editor,"HandleSelectionKey",Key.Right,ModifierKeys.Alt,false)!, "Explicit Alt+arrow nudge is unavailable.");
        Assert(document.ToJson() != original, "Explicit Alt+arrow did not move a chosen object."); document.Undo();
        Assert(document.ToJson() == original, "Explicit nudge could not be undone.");
        var input = (TextBox)Field(editor,"PauseDelay")!; input.Focus(); before=(Point)Field(map,"center")!;
        Route(input,Key.W,false);
        Assert(((Point)Field(map,"center")!) == before && input.IsKeyboardFocusWithin, "View navigation stole text input.");
        map.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,Environment.TickCount) { RoutedEvent=Mouse.MouseEnterEvent });
        Assert(input.IsKeyboardFocusWithin,"Entering the canvas interrupted a text edit.");
        ((TabControl)Field(editor,"InspectorTabs")!).SelectedIndex=1; window.UpdateLayout();
        var combo = (ComboBox)Field(editor,"MarkerScale")!;
        Assert(!(bool)Call(editor,"TryHandleNavigationKey",Key.Down,ModifierKeys.None,combo)!, "View navigation intercepted a size selector.");
        combo.Focus(); map.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,Environment.TickCount) { RoutedEvent=Mouse.MouseEnterEvent });
        Assert(map.IsKeyboardFocusWithin,"Returning from a closed size selector still required a mouse button.");
        var timeline = (ListBox)Field(editor,"Timeline")!;
        Assert(!(bool)Call(editor,"TryHandleNavigationKey",Key.Down,ModifierKeys.None,timeline)!, "View navigation intercepted timeline keyboard selection.");
        timeline.Focus(); map.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,Environment.TickCount) { RoutedEvent=Mouse.MouseEnterEvent });
        Assert(map.IsKeyboardFocusWithin,"Entering the canvas from a list still required a mouse button.");
        Assert(document.ToJson() == original, "Focus routing changed the blueprint.");
        void Route(UIElement source, Key key, bool shouldHandle = true)
        {
            var presentation = PresentationSource.FromVisual(window)!;
            var down = new KeyEventArgs(Keyboard.PrimaryDevice,presentation,Environment.TickCount,key) { RoutedEvent=Keyboard.PreviewKeyDownEvent };
            source.RaiseEvent(down);
            if(shouldHandle) Assert(down.Handled,"Navigation key was not routed from the active window: "+key);
            map.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,presentation,Environment.TickCount,key) { RoutedEvent=Keyboard.PreviewKeyUpEvent });
            Assert(((HashSet<Key>)Field(map,"panKeys")!).Count == 0,"Releasing a navigation key did not stop panning.");
        }
    }
    private static void BlueprintDetachedKeyboardRoutes(MainWindow window, LordWorkspaceSession session, string root)
    {
        var editor = CopyEditor(window); var map = (CastleCanvas)Field(editor,"Map")!;
        string original=CopyDocument(window).ToJson(); Call(window,"DetachCastle",true);
        var detached=(Window)Field(window,"blueprintWindow")!;
        detached.Activate(); detached.UpdateLayout();
        detached.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
        var toolbar=StorageChildren(detached).OfType<Button>().First(button=>button.IsEnabled && button.IsVisible && button.Focusable);
        toolbar.Focus();StabilizeKeyboardFixture(detached,toolbar);
        Point before=(Point)Field(map,"center")!;
        var presentation=PresentationSource.FromVisual(detached)!;
        var args=new KeyEventArgs(Keyboard.PrimaryDevice,presentation,Environment.TickCount,Key.D) { RoutedEvent=Keyboard.PreviewKeyDownEvent };
        toolbar.RaiseEvent(args);
        map.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,presentation,Environment.TickCount,Key.D) { RoutedEvent=Keyboard.PreviewKeyUpEvent });
        Assert(args.Handled && map.IsKeyboardFocusWithin && ((Point)Field(map,"center")!).X > before.X && CopyDocument(window).ToJson()==original,"Detached navigation still depends on previous mouse focus.");
        detached.Close();
    }
    private static void BlueprintLightweightRendering(MainWindow window, LordWorkspaceSession session, string root)
    {
        var steps=Enumerable.Range(0,1000).Select(index=>new CastleStep(25,[new CastleCell(2+index%94,2+index/94).Offset],false)).ToArray();
        var map=new CastleCanvas(); Call(map,"SetLayers",false,true,true,false,false);
        map.Show(steps,[],steps.Length-1,false,false,new HashSet<int>(),null); map.CenterOn(new(48,8)); RenderMap(map);
        int visible=steps.Count(step=>((Rect)Call(map,"CellRect",CastleCell.FromOffset(step.Offsets[0]))!).IntersectsWith(new Rect(0,0,800,600)));
        Assert(visible>=700,"Performance scene did not place enough construction steps in the viewport.");
        byte[] baseline=MapPixels(RenderMap(map));
        var legacy=JsonSerializer.Deserialize<BlueprintDisplayOptions>("{\"ConstructionOrder\":true,\"MarkerScale\":1,\"HoverScale\":1}")!;
        Call(map,"SetDisplayOptions",legacy);
        Assert(baseline.SequenceEqual(MapPixels(RenderMap(map))),"Retired tint settings still trigger canvas overlays.");
        var samples=new List<double>();
        for(int index=0;index<12;index++)
        {
            map.CenterOn(new(48+index%3,8));
            var watch=Stopwatch.StartNew(); var visual=new DrawingVisual();
            using(var drawing=visual.RenderOpen()) Call(map,"DrawSnapshot",drawing);
            samples.Add(watch.Elapsed.TotalMilliseconds);
        }
        samples.Sort();
        Console.WriteLine("PERF "+JsonSerializer.Serialize(new { blueprintView="step-numbers",steps=steps.Length,visible,medianDrawMs=samples[samples.Count/2],maxDrawMs=samples[^1] }));
    }
}
