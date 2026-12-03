using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

internal static partial class RenderProbe
{
    private static void MeasurePlayback(Assembly assembly, Assembly core, string directory, string blueprint, string game, string output, string[] options)
    {
        var app=(Application)System.Windows.Markup.XamlReader.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"TestTheme.xaml")).Replace("x:Class=\"Nephren.Desktop.App\"",""));
        app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        var document=core.GetType("Nephren.Core.CastleDocument")!.GetMethod("Parse")!.Invoke(null,[File.ReadAllText(blueprint)])!;
        var editor=(FrameworkElement)Activator.CreateInstance(assembly.GetType("Nephren.Desktop.CastleEditor")!)!;
        var artwork=Activator.CreateInstance(assembly.GetType("Nephren.Desktop.CastleArtwork")!,Flags,null,[game],null)!;
        Invoke(editor,"SetArtwork",artwork); Invoke(editor,"ShowDocument",document);
        if (options.Contains("--statistics"))
        {
            int count = ((System.Collections.IEnumerable)document.GetType().GetProperty("Steps")!.GetValue(document)!).Cast<object>().Count();
            if (count >= 2)
            {
                Invoke(document,"AddStage","前半阶段",0,count/2-1); Invoke(document,"AddStage","后半阶段",count/2,count-1);
            }
            ((TabControl)editor.GetType().GetField("InspectorTabs",Flags)!.GetValue(editor)!).SelectedIndex=3;
            ((ComboBox)editor.GetType().GetField("StatisticsScope",Flags)!.GetValue(editor)!).SelectedIndex=1;
        }
        var preferences=assembly.GetType("Nephren.Desktop.BlueprintEditorPreferences")!; var constructor=preferences.GetConstructors()[0];
        var values=constructor.GetParameters().Select(parameter=>parameter.Name switch { "PreviewSpeed" => (object)8, "StopAtPause" => false, "InspectorTab" when options.Contains("--statistics") => 3, _=>parameter.DefaultValue }).ToArray();
        Invoke(editor,"SetEditorPreferences",constructor.Invoke(values));
        double dpi=double.Parse(options.FirstOrDefault(value=>value.StartsWith("--dpi="))?[6..] ?? "1",System.Globalization.CultureInfo.InvariantCulture);
        var host=new Window {Title="Nephren 施工审阅性能测试",Width=1340,Height=840,Content=editor,WindowStartupLocation=WindowStartupLocation.CenterScreen}; app.MainWindow=host;
        host.Show(); host.Activate(); VisualTreeHelper.SetRootDpi(host,new(dpi,dpi)); host.UpdateLayout();
        var canvas=(FrameworkElement)editor.GetType().GetField("Map",Flags)!.GetValue(editor)!; canvas.Focus();
        Invoke(editor,"ReviewTo",0); Invoke(canvas,"Fit",false); host.UpdateLayout(); Invoke(canvas,"UpdateDrawingLayers");
        // Warm every content type and connection shape once, and report that cold traversal separately.
        // Eight initial timer ticks alone do not reach the walls/stairs later in the real blueprint.
        int stepCount=((System.Collections.IEnumerable)document.GetType().GetProperty("Steps")!.GetValue(document)!).Cast<object>().Count();
        var coldSamples=new List<double>();
        for(int index=1;index<stepCount;index++)
        {
            var cold=Stopwatch.StartNew(); Invoke(editor,"ReviewTo",index); Invoke(canvas,"UpdateDrawingLayers"); host.UpdateLayout(); coldSamples.Add(cold.Elapsed.TotalMilliseconds);
        }
        Invoke(editor,"ReviewTo",0); Invoke(canvas,"UpdateDrawingLayers"); host.UpdateLayout(); coldSamples.Sort();
        string before=(string)Invoke(document,"ToJson")!; object? rows=((ItemsControl)editor.GetType().GetField("Timeline",Flags)!.GetValue(editor)!).ItemsSource;
        object? anchor=editor.GetType().GetField("insertionAnchor",Flags)!.GetValue(editor);
        bool dirty=(bool)document.GetType().GetProperty("IsDirty")!.GetValue(document)!;
        Invoke(editor,"TogglePlayback"); ((DispatcherTimer)editor.GetType().GetField("playbackTimer",Flags)!.GetValue(editor)!).Stop();
        var frame=new DispatcherFrame(); var samples=new List<double>(); var intervals=new List<double>(); var tickSamples=new List<double>(); var layoutSamples=new List<double>(); var layerSamples=new List<double>(); var sceneSamples=new List<double>(); var rawSamples=new List<object>(); int delivered=0, warm=8, measured=options.Contains("--quick")?24:64;
        long previous=0; Exception? failure=null;
        var timer=new DispatcherTimer(DispatcherPriority.Background) {Interval=TimeSpan.FromMilliseconds(125)};
        timer.Tick+=(_,_)=>
        {
            try
            {
                long start=Stopwatch.GetTimestamp(); if(previous!=0 && delivered>=warm) intervals.Add(Stopwatch.GetElapsedTime(previous,start).TotalMilliseconds); previous=start;
                var clock=Stopwatch.StartNew(); Invoke(editor,"PlaybackTick"); double tick=clock.Elapsed.TotalMilliseconds;
                Invoke(canvas,"GetSceneDrawing"); double scene=clock.Elapsed.TotalMilliseconds-tick;
                Invoke(canvas,"UpdateDrawingLayers"); double layers=clock.Elapsed.TotalMilliseconds-tick-scene;
                host.UpdateLayout(); clock.Stop();
                if(delivered>=warm) { samples.Add(clock.Elapsed.TotalMilliseconds); tickSamples.Add(tick); layoutSamples.Add(clock.Elapsed.TotalMilliseconds-tick-layers-scene); layerSamples.Add(layers); sceneSamples.Add(scene); rawSamples.Add(new {step=delivered+1,tickMs=tick,sceneMs=scene,layersMs=layers,totalMs=clock.Elapsed.TotalMilliseconds}); } delivered++;
                int cursor=(int)editor.GetType().GetField("previewIndex",Flags)!.GetValue(editor)!;
                if(cursor!=delivered) throw new InvalidOperationException($"Playback stopped, skipped or repeated a step: {cursor}/{delivered}.");
                if(delivered>=warm+measured) { timer.Stop(); frame.Continue=false; }
            }
            catch(Exception error) { failure=error; timer.Stop(); frame.Continue=false; }
        };
        timer.Start(); Dispatcher.PushFrame(frame); Invoke(editor,"StopPlayback");
        if(failure is not null) throw new InvalidOperationException("Playback probe failed.",failure);
        samples.Sort(); intervals.Sort();
        bool isolated=before==(string)Invoke(document,"ToJson")! && dirty==(bool)document.GetType().GetProperty("IsDirty")!.GetValue(document)! &&
            Equals(anchor,editor.GetType().GetField("insertionAnchor",Flags)!.GetValue(editor)) && ReferenceEquals(rows,((ItemsControl)editor.GetType().GetField("Timeline",Flags)!.GetValue(editor)!).ItemsSource);
        double p95=samples[(int)(samples.Count*.95)]; bool passed=p95<=30 && intervals[0]>=80 && isolated;
        string json=JsonSerializer.Serialize(new {version=assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion,applicationDirectory=directory,
            assemblySha256=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(assembly.Location))),
            blueprintSha256=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(blueprint))),dpi,speed=8,warmTicks=warm,measuredTicks=samples.Count,
            medianUpdateMs=samples[samples.Count/2],p95UpdateMs=p95,maxUpdateMs=samples[^1],medianTickIntervalMs=intervals[intervals.Count/2],minTickIntervalMs=intervals[0],maxTickIntervalMs=intervals[^1],
            coldTraversal=new {steps=coldSamples.Count,p95UpdateMs=coldSamples[(int)(coldSamples.Count*.95)],maxUpdateMs=coldSamples[^1]},
            stages=new {tickP95Ms=tickSamples.Order().ElementAt((int)(tickSamples.Count*.95)),sceneP95Ms=sceneSamples.Order().ElementAt((int)(sceneSamples.Count*.95)),layoutP95Ms=layoutSamples.Order().ElementAt((int)(layoutSamples.Count*.95)),layersP95Ms=layerSamples.Order().ElementAt((int)(layerSamples.Count*.95))},rawSamples,
            stateAndTimelinePreserved=isolated,passed,methodology="One complete cold traversal (reported separately), then 8 warm timer ticks and actual background-priority 125 ms dispatcher deliveries. Each measures PlaybackTick + scene/layer preparation + layout. No raster/GPU FPS claim. Editor timer is stopped to avoid double delivery. No catch-up loop. Diagnostic DPI only."},new JsonSerializerOptions{WriteIndented=true});
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!); File.WriteAllText(output,json); Console.WriteLine(json);
        host.Close(); app.Shutdown(); if(!passed) throw new InvalidOperationException("Playback performance or isolation gate failed.");
    }
}
