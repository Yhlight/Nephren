using System.Collections;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Nephren.Core;
using Nephren.Desktop;

internal static partial class DesktopRegression
{
    private static void BlueprintContextPolish(MainWindow window,LordWorkspaceSession session,string root)
    {
        var editor=CopyEditor(window); var document=CopyDocument(window);
        document.InsertSteps(1,[new(110,[8020],false),new(25,[8040,8041],false),new(144,[8050],false)]);
        Call(editor,"SelectSteps",new[] {1,2},2,null);
        var toolbar=(WrapPanel)((Button)Field(editor,"FragmentLibraryButton")!).Parent;
        Assert(!toolbar.Children.OfType<Button>().Any(button=>button.Content is string label &&
            new[] {"复制选区","粘贴选区","旋转","镜像","保存为片段"}.Any(label.Contains)),"Selection commands still occupy the blueprint toolbar.");
        var map=(CastleCanvas)Field(editor,"Map")!;
        void Open()
        {
            var args=(ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),Hidden,null,[map,true,-1d,-1d],null)!;
            Call(editor,"MapContextOpening",map,args); Assert(!args.Handled,"Blueprint right-click menu was blocked.");
        }
        Open();
        MenuItem Item(string text) => map.ContextMenu.Items.OfType<MenuItem>().Single(item=>Equals(item.Header,text));
        Assert(Item("复制选区").IsEnabled && Item("保存为片段…").IsEnabled && Item("旋转 / 镜像").Items.Count==4,"Context menu omitted selection commands.");
        Assert(((HashSet<int>)Field(editor,"selection")!).SetEquals([1,2]),"Opening a menu discarded multi-selection.");
        var order=Item("施工顺序"); order.Items.OfType<MenuItem>().Single(item=>Equals(item.Header,"下移一位")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert(document.Steps[2].Type==110 && document.Steps[3].Type==25,"Right-click sorting did not move the selected block."); document.Undo();
        var insertion=(ComboBox)Field(editor,"InsertionMode")!;
        Assert(insertion.ToolTip is string tip && tip.Contains("新建筑") && tip.Contains("插入"),"Insertion mode does not explain which operations it affects.");
        foreach (var option in insertion.Items.OfType<ComboBoxItem>()) Assert(option.ToolTip is string { Length: >10 },"Insertion options lack distinct descriptions.");
        foreach(string name in new[] {"ShowGrid","ShowFootprints","ShowLabels","ShowStepNumbers","ShowFuture","ShowMarkers","MarkerScale","HoverScale","ConfirmBrush"})
            Assert(((FrameworkElement)Field(editor,name)!).ToolTip is not null,"Missing blueprint option explanation: "+name);
        Open(); Assert(!map.ContextMenu.Items.OfType<MenuItem>().Any(item=>Equals(item.Header,"新内容插入位置")),"Object menu includes unrelated insertion settings.");
        Call(editor,"BuildMapContextMenu",null,false);
        Item("新内容插入位置").Items.OfType<MenuItem>().Single(item=>Equals(item.Header,"序列末尾")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert(insertion.SelectedIndex==1,"Context insertion preference is not synchronized with the inspector.");
        string original=document.ToJson(); Call(editor,"BeginPasteFragment",CastleFragment.Parse(CopyWall())); Open();
        Assert(map.ContextMenu.Items.OfType<MenuItem>().Any(item=>Equals(item.Header,"取消预览")) && !map.ContextMenu.Items.OfType<MenuItem>().Any(item=>Equals(item.Header,"删除所选步骤与标记")),"Placement menu exposes edits to the underlying source.");
        Item("取消预览").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Assert(document.ToJson()==original,"Canceling a context preview changed the blueprint.");
        var content=(FrameworkElement)editor.Content; string evidence=DisplayEvidence();
        Rc3Layout(content,1100,780); SaveVisual(content,1100,780,Path.Combine(evidence,"context-toolbar.png"));
        Rc3Layout(content); SaveVisual(content,760,600,Path.Combine(evidence,"compact-context-toolbar.png"));
    }

    private static void BlueprintSceneCaching(MainWindow window,LordWorkspaceSession session,string root)
    {
        var document=CastleDocument.Create(100,[new(61,[8050],false),new(110,[6040],false),new(144,[6030],false),new(25,Enumerable.Range(30,35).Select(x=>new CastleCell(x,30).Offset).ToArray(),false)], [new(6,6041,0)]);
        string original=document.ToJson(); var steps=document.Steps; var markers=document.Markers; var selected=new HashSet<int>();
        var map=new CastleCanvas(); Call(map,"SetDisplayOptions",new BlueprintDisplayOptions(1,1,false));
        var artworkType=typeof(MainWindow).Assembly.GetType("Nephren.Desktop.CastleArtwork")!;
        var artwork=Activator.CreateInstance(artworkType,[Path.Combine(root,"no-game")])!;
        byte[] pixels=Enumerable.Range(0,16*16).SelectMany(_=>new byte[] {80,130,200,255}).ToArray();
        var sprite=BitmapSource.Create(16,16,96,96,PixelFormats.Bgra32,null,pixels,64); sprite.Freeze(); artworkType.GetMethod("SetOverride")!.Invoke(artwork,[110,sprite]);
        Call(map,"SetArtwork",artwork); map.Show(steps,markers,3,true,true,selected,null); map.CenterOn(new(45,50)); RenderMap(map);
        int Count() => (int)map.GetType().GetProperty("SceneBuildCount",Hidden)!.GetValue(map)!;
        int initial=Count();
        for(int index=0;index<30;index++)
        {
            map.GetType().GetField("hover",Hidden)!.SetValue(map,new CastleCell(30+index%20,50));
            var visual=new DrawingVisual(); using(var drawing=visual.RenderOpen()) Call(map,"DrawSnapshot",drawing);
        }
        Assert(Count()==initial,"Hovering rebuilds static building and wall geometry.");
        map.GetType().GetField("hover",Hidden)!.SetValue(map,null);
        for(int index=0;index<18;index++)
        {
            map.GetType().GetField("center",Hidden)!.SetValue(map,new Point(45.5+index*.15,50.5));
            var visual=new DrawingVisual(); using(var drawing=visual.RenderOpen()) Call(map,"DrawSnapshot",drawing);
        }
        Assert(Count()<=initial+2,"Panning rebuilds the entire scene every frame.");
        void FreshMatches()
        {
            var cached=MapPixels(RenderMap(map)); Call(map,"InvalidateScene"); ((IList)Field(map,"tileDrawings")!).Clear(); var fresh=MapPixels(RenderMap(map));
            int changed=0; for(int index=0;index<cached.Length;index++) if(Math.Abs(cached[index]-fresh[index])>4) changed++;
            Assert(changed<=64,"Retained scene differs from fresh rendering after pan or a display change: "+changed);
        }
        FreshMatches(); selected.Add(1); map.Show(steps,markers,3,true,true,selected,null); int before=Count(); RenderMap(map); Assert(Count()>before,"Selection reused an unhighlighted scene."); FreshMatches();
        foreach(var layers in new[] {(true,false,true,true,false),(true,true,false,true,false),(true,true,true,false,false),(false,true,true,true,false)})
        { Call(map,"SetLayers",layers.Item1,layers.Item2,layers.Item3,layers.Item4,layers.Item5); before=Count(); RenderMap(map); Assert(Count()>before,"Layer change retained stale cached pixels."); FreshMatches(); }
        Call(map,"SetDisplayOptions",new BlueprintDisplayOptions(2,1,false)); before=Count(); RenderMap(map); Assert(Count()>before,"Marker scaling retained a stale scene."); FreshMatches();
        map.Show(steps,markers,1,false,false,selected,null); FreshMatches();
        VisualTreeHelper.SetRootDpi(map,new DpiScale(1.5,1.5)); FreshMatches();
        VisualTreeHelper.SetRootDpi(map,new DpiScale(2,2)); FreshMatches();
        Assert(document.ToJson()==original,"Rendering optimization edited document content.");
    }
}
