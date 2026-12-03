using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Nephren.Core;
using Nephren.Desktop;

internal static partial class DesktopRegression
{
    private static void BlueprintTimelineEditing(MainWindow window, LordWorkspaceSession session, string root)
    {
        var editor=CopyEditor(window); var document=CopyDocument(window);
        document.InsertSteps(1,[new(144,[8020],false),new(25,[8040,8041],false),new(185,[3020],false),new(110,[1020],false)]);
        string original=document.ToJson(); var search=(TextBox)Field(editor,"TimelineSearch")!; var timeline=(ListBox)Field(editor,"Timeline")!;
        Call(editor,"SelectSteps",new[] {1,3},3,null);
        search.Text="高墙";
        Assert(timeline.Items.Count==1 && ((HashSet<int>)Field(editor,"selection")!).SetEquals([1,3]),"Filtering changed the selection or lost matches.");
        var row=timeline.Items[0]; Assert((int)row.GetType().GetProperty("Index")!.GetValue(row)! == 2,"Filtering renumbered construction steps.");
        ((TextBox)Field(editor,"StepJump")!).Text="4"; Call(editor,"JumpStepClick",editor,new RoutedEventArgs());
        Assert(search.Text=="" && ((HashSet<int>)Field(editor,"selection")!).SetEquals([3]),"Jump did not clear a hiding filter or select the true step.");
        Call(editor,"SelectSteps",new[] {1,3},3,null); Call(editor,"MoveSelectedSteps",new HashSet<int> {1,3},4,true);
        Assert(document.Steps[3].Type==144 && document.Steps[4].Type==185 && ((HashSet<int>)Field(editor,"selection")!).SetEquals([3,4]),"Batch move lost relative order or selection.");
        document.Undo(); Assert(document.ToJson()==original,"UI batch move was not one undo.");
        ((ComboBox)Field(editor,"InsertionMode")!).SelectedIndex=1;
        Assert((int)editor.GetType().GetProperty("InsertIndex",Hidden)!.GetValue(editor)! == document.Steps.Count,"Append mode did not choose the actual last step.");
        ((ComboBox)Field(editor,"InsertionMode")!).SelectedIndex=0;
        Rc3Layout(editor); SaveVisual(editor,1000,760,Path.Combine(DisplayEvidence(),"timeline-editing.png"));
    }
    private static void BlueprintTransformEditing(MainWindow window, LordWorkspaceSession session, string root)
    {
        var editor=CopyEditor(window); var document=CopyDocument(window);
        document.InsertSteps(1,[new(144,[8020],true),new(185,[7020],false)]); document.InsertMarker(6,8021);
        string original=document.ToJson(); Call(editor,"SelectSteps",new[] {1,2},2,new[] {0});
        Call(editor,"BeginTransform"); Call(editor,"TransformPreview",CastleTransform.RotateRight); Call(editor,"UpdateTransformTarget",new CastleCell(10,90));
        Assert(document.ToJson()==original && ((CastlePastePreview)Field(editor,"transformPreview")!).CanPaste,"Transform preview changed the document or rejected a valid location.");
        Rc3Layout(editor); SaveVisual(editor,1000,760,Path.Combine(DisplayEvidence(),"transform-preview.png"));
        string draft=(string)Call(editor,"CaptureDraft")!;
        Call(editor,"CancelPlacement"); Call(editor,"RestoreDraft",draft);
        Assert((string)Call(editor,"CaptureDraft")! == draft,"Transform recovery lost its matrix, source or selection.");
        Call(window,"DetachCastle",false); Call(editor,"CommitTransformDraft");
        Assert(document.Steps[1].Type==145 && document.Steps[1].Pause && document.Steps[2].Type==185 && document.Markers[0].Number==0,"Transform lost gate direction, pause, stair height or marker identity.");
        document.Undo(); Assert(document.ToJson()==original,"Detached transform was not one undo operation.");
        ((Window)Field(window,"blueprintWindow")!).Close();
        Call(editor,"SelectSteps",new[] {1,2},2,new[] {0}); Call(editor,"BeginTransform");
        document.SetPause(1,false);
        Assert(!((Button)Field(editor,"PlacementCommit")!).IsEnabled,"Source changes authorized a stale transform.");
        Call(editor,"HandleSelectionKey",Key.Escape,ModifierKeys.None,false);
        Assert(Field(editor,"transformDraft") is null,"Escape did not cancel transform preview.");
    }
    private static void BlueprintFragmentEditing(MainWindow window, LordWorkspaceSession session, string root)
    {
        var editor=CopyEditor(window); var document=CopyDocument(window); document.InsertSteps(1,[new(110,[8020],false)]);
        var library=(CastleFragmentLibrary)Field(editor,"fragmentLibrary")!;
        Assert(library.DirectoryPath.StartsWith(root,StringComparison.OrdinalIgnoreCase),"Custom settings did not isolate fragment storage.");
        var item=library.Add("塔楼",document.CopySelection(new HashSet<int> {1})); library.Add("另一片段",item.Fragment);
        var type=typeof(MainWindow).Assembly.GetType("Nephren.Desktop.CastleFragmentWindow")!;
        var dialog=(Window)Activator.CreateInstance(type,Hidden,null,[library,null],null)!;
        var list=(ListBox)Field(dialog,"list")!; Assert(list.Items.Count==2,"Fragment window omitted saved items.");
        var thumbnail=list.Items[0].GetType().GetProperty("Thumbnail")!.GetValue(list.Items[0]); Assert(thumbnail is ImageSource,"Fragment thumbnail did not render.");
        var drawing=((DrawingImage)thumbnail!).Drawing as DrawingGroup;
        int GeometryCount(Drawing value) => value is DrawingGroup group ? group.Children.Sum(GeometryCount) : value is GeometryDrawing or ImageDrawing ? 1 : 0;
        Assert(drawing is not null && GeometryCount(drawing)>3,"Fragment thumbnail contains only an empty background.");
        ((TextBox)Field(dialog,"search")!).Text="塔楼"; Assert(list.Items.Count==1,"Fragment search lost matching entries.");
        Rc3Layout((FrameworkElement)dialog.Content); SaveVisual((Visual)dialog.Content,760,600,Path.Combine(DisplayEvidence(),"fragment-library.png")); dialog.Close();
        Call(editor,"SelectSteps",new[] {1},1,null);
        Call(editor,"BeginPasteFragment",item.Fragment); Call(editor,"TransformPreview",CastleTransform.MirrorHorizontal); Call(editor,"UpdatePasteTarget",new CastleCell(20,70));
        Call(editor,"CommitPasteDraft"); Assert(document.Steps.Count==3 && document.Steps[2].Offsets[0]==7020,"Saved fragment did not use the normal paste preview and insertion workflow.");
        document.Undo(); Assert(document.Steps.Count==2,"Fragment insertion was not one undo.");
    }
    private static void BlueprintStepNumberBudget(MainWindow window,LordWorkspaceSession session,string root)
    {
        var edgeMap=new CastleCanvas();
        edgeMap.Show([new(110,[5001],false),new(25,[2001,2098],false)],[],1,false,false,new HashSet<int>(),null);
        edgeMap.CenterOn(new(50,50)); RenderMap(edgeMap);
        edgeMap.CenterOn(new(1,50)); RenderMap(edgeMap);
        Assert((int)edgeMap.GetType().GetProperty("LastStepNumberCount",Hidden)!.GetValue(edgeMap)!>0,"Clipped footprints or disjoint groups lost edge labels.");
        var steps=Enumerable.Range(0,1000).Select(index=>new CastleStep(25,[new CastleCell(2+index%94,2+index/94).Offset],false)).ToArray();
        var map=new CastleCanvas(); Call(map,"SetLayers",false,true,true,false,false);
        map.Show(steps,[],999,false,false,new HashSet<int>(),null); map.CenterOn(new(48,8)); RenderMap(map);
        int drawn=(int)map.GetType().GetProperty("LastStepNumberCount",Hidden)!.GetValue(map)!;
        Assert(drawn>0 && drawn<800,"Dense step numbers were absent or did not simplify.");
        var offSamples=new List<double>(); var onSamples=new List<double>();
        for(int index=0;index<160;index++)
        {
            bool enabled=index%2==0;
            Call(map,"SetDisplayOptions",new BlueprintDisplayOptions(1,1,enabled));
            map.CenterOn(new(48+index%3,8));
            if (index % 2 == 0) map.ZoomBy(index % 4 == 0 ? 1.2 : 1 / 1.2);
            var watch=Stopwatch.StartNew(); var visual=new DrawingVisual();
            using(var context=visual.RenderOpen()) Call(map,"DrawSnapshot",context);
            if(index>=80) (enabled?onSamples:offSamples).Add(watch.Elapsed.TotalMilliseconds);
        }
        offSamples.Sort(); onSamples.Sort(); double without=offSamples[offSamples.Count/2],with=onSamples[onSamples.Count/2];
        Console.WriteLine("PERF "+JsonSerializer.Serialize(new {stepNumbers=new {steps=steps.Length,drawn,withoutMs=without,withMs=with,ratio=with/without}}));
        Assert(with<=Math.Max(without*1.5,without+0.25),"Step number overlay exceeded the steady render budget.");
        Call(map,"SetDisplayOptions",new BlueprintDisplayOptions());
        foreach(double scale in new[] {1d,1.5,2d})
        { VisualTreeHelper.SetRootDpi(map,new(scale,scale)); RenderMap(map); Assert((int)map.GetType().GetProperty("LastStepNumberCount",Hidden)!.GetValue(map)!>0,"DPI change lost step labels."); }
        SaveMap(map,Path.Combine(DisplayEvidence(),"step-numbers.png"));
    }
    private sealed class LimitedUiHandler(byte[]? feed = null) : HttpMessageHandler
    {
        internal bool Reject = true;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            if (!Reject && feed is not null) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(feed) });
            var response=new HttpResponseMessage(request.RequestUri!.Host=="api.github.com"?HttpStatusCode.Forbidden:HttpStatusCode.NotFound) { Content=new StringContent("rate limit exceeded") };
            if(request.RequestUri.Host=="api.github.com") { response.Headers.Add("x-ratelimit-remaining","0"); response.Headers.RetryAfter=new(TimeSpan.FromMinutes(2)); }
            return Task.FromResult(response);
        }
    }
    private static void UpdateRateLimitUi(MainWindow window,LordWorkspaceSession session,string root)
    {
        using var client=new HttpClient(new LimitedUiHandler()); var service=new GitHubUpdates(client,Path.Combine(root,"updates"));
        var type=typeof(MainWindow).Assembly.GetType("Nephren.Desktop.UpdateWindow")!;
        var dialog=(Window)Activator.CreateInstance(type,Hidden,null,[service,"0.3.0-preview.2",true,null,Path.Combine(root,"downloads")],null)!;
        ((Task)Call(dialog,"Check")!).GetAwaiter().GetResult();
        string status=((TextBlock)Field(dialog,"status")!).Text;
        Assert(status.Contains("额度") && status.Contains("重试") && !status.Contains("Response status") && !status.Contains("最新版本") && !((Button)Field(dialog,"download")!).IsEnabled,"Rate-limit UI exposed raw English or claimed success.");
        Assert(((TextBox)Field(dialog,"notes")!).Visibility==Visibility.Collapsed,"Failed update check retained an empty notes panel.");
        Rc3Layout((FrameworkElement)dialog.Content); SaveVisual((Visual)dialog.Content,760,600,Path.Combine(DisplayEvidence(),"update-rate-limit.png")); dialog.Close();
        byte[] feed=Encoding.UTF8.GetBytes("""
            {"schemaVersion":1,"generatedUtc":"2026-12-02T00:00:00Z","releases":[{"tag_name":"v0.4.0","draft":false,"prerelease":false,"body":"cached notes","assets":[{"name":"Nephren-0.4.0-win-x64.zip","state":"uploaded","size":123,"digest":"sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","browser_download_url":"https://github.com/Yhlight/Nephren/releases/download/v0.4.0/Nephren-0.4.0-win-x64.zip"}]}]}
            """);
        var now=DateTimeOffset.UtcNow; using var handler=new LimitedUiHandler(feed) { Reject=false }; using var cachedClient=new HttpClient(handler);
        var cachedService=new GitHubUpdates(cachedClient,null,()=>now); cachedService.CheckDetailedAsync("0.3.0-preview.2",true).GetAwaiter().GetResult();
        now=now.AddHours(7); handler.Reject=true;
        var cachedDialog=(Window)Activator.CreateInstance(type,Hidden,null,[cachedService,"0.3.0-preview.2",true,null,Path.Combine(root,"cached-downloads")],null)!;
        ((Task)Call(cachedDialog,"Check")!).GetAwaiter().GetResult();
        Assert(((Button)Field(cachedDialog,"download")!).IsEnabled && ((TextBlock)Field(cachedDialog,"status")!).Text.Contains("缓存") && ((TextBox)Field(cachedDialog,"notes")!).Text=="cached notes","A failed refresh discarded verified cached release notes or download availability.");
        cachedDialog.Close();
    }
}
