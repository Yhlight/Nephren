using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal static partial class RenderProbe
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    [STAThread]
    public static void Main(string[] args)
    {
        if (args is not [string directory, string blueprint, string game, string output, .. var options]) throw new ArgumentException("Usage: RenderProbe application-directory blueprint game-directory output.json [--quick] [--linear] [--no-artwork] [--no-footprints] [--no-future] [--no-numbers] [--hit-hover] [--comparison] [--playback] [--statistics] [--unattended] [--dpi=1|1.5|2] [--screen]");
        directory = Path.GetFullPath(directory);
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            string path = Path.Combine(directory, name.Name + ".dll");
            return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
        };
        var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(directory, "Nephren.dll"));
        var core = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(directory, "Nephren.Core.dll"));
        if (options.Contains("--cold")) { MeasureCold(assembly, core, directory, blueprint, game, output, options); return; }
        if (options.Contains("--playback")) { MeasurePlayback(assembly, core, directory, blueprint, game, output, options); return; }
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var document = core.GetType("Nephren.Core.CastleDocument")!.GetMethod("Parse")!.Invoke(null, [File.ReadAllText(blueprint)])!;
        object steps = document.GetType().GetProperty("Steps")!.GetValue(document)!;
        object markers = document.GetType().GetProperty("Markers")!.GetValue(document)!;
        int count = ((IEnumerable)steps).Cast<object>().Count();
        int markerCount = ((IEnumerable)markers).Cast<object>().Count();
        var canvas = (FrameworkElement)Activator.CreateInstance(assembly.GetType("Nephren.Desktop.CastleCanvas")!)!;
        if (options.Contains("--linear")) RenderOptions.SetBitmapScalingMode(canvas,BitmapScalingMode.Linear);
        object artwork = Activator.CreateInstance(assembly.GetType("Nephren.Desktop.CastleArtwork")!, Flags, null, [game], null)!;
        Invoke(canvas, "SetArtwork", artwork);
        Invoke(canvas, "SetLayers", !options.Contains("--no-artwork"), true, !options.Contains("--no-footprints"), true, false);
        var displayType = core.GetType("Nephren.Core.BlueprintDisplayOptions")!;
        Invoke(canvas,"SetDisplayOptions",Activator.CreateInstance(displayType,[1d,1d,!options.Contains("--no-numbers")])!);
        Invoke(canvas, "Show", steps, markers, Math.Max(0,count-21), !options.Contains("--no-future"), true, new HashSet<int>(), null, null);
        if (options.Contains("--comparison")) EnableCanvasComparison(core, document, canvas);
        canvas.Measure(new Size(1100,650)); canvas.Arrange(new Rect(0,0,1100,650)); canvas.UpdateLayout();
        var hitCells = new List<object>(); var hitSteps = new HashSet<int>();
        var hitMap = (IDictionary)canvas.GetType().GetField("hoverBuildings",Flags)!.GetValue(canvas)!;
        var entries = hitMap.GetEnumerator();
        while(entries.MoveNext())
        {
            object cell = entries.Key, target = entries.Value!;
            int x = (int)cell.GetType().GetProperty("X")!.GetValue(cell)!, y = (int)cell.GetType().GetProperty("Y")!.GetValue(cell)!;
            int index = (int)target.GetType().GetProperty("Step")!.GetValue(target)!;
            if(Math.Abs(x-50)<17 && Math.Abs(y-50)<9 && hitSteps.Add(index)) hitCells.Add(cell);
        }
        if(options.Contains("--hit-hover") && hitCells.Count<2) throw new InvalidOperationException("Too few visible building targets.");
        double dpi=double.Parse(options.FirstOrDefault(value=>value.StartsWith("--dpi="))?[6..] ?? "1",System.Globalization.CultureInfo.InvariantCulture);
        VisualTreeHelper.SetRootDpi(canvas,new DpiScale(dpi,dpi));
        if(options.Contains("--memory")) { MeasureMemory(canvas,assembly,blueprint,output,steps,markers,count,hitCells); app.Shutdown(); return; }
        var retained=canvas.GetType().GetMethod("UpdateDrawingLayers",Flags);
        var records = new List<object>();
        foreach (string scenario in new[] { "hover", "pan", "zoom" })
        {
            var samples = new List<double>(); var allocations = new List<long>(); var rasterSamples = new List<double>();
            int layerChanges=0, comparisonGeometryChanges=0; int frames=options.Contains("--quick") ? 24 : 110, warm=options.Contains("--quick") ? 8 : 50;
            for (int frame = 0; frame < frames; frame++)
            {
                Set(canvas,"center",new Point(scenario == "pan" ? 45 + frame % 70 * 0.17 : 50,50));
                Set(canvas,"cellSize",scenario == "zoom" ? 28.8 * Math.Pow(1.16,frame%4-1) : 28.8);
                if (scenario == "hover") Set(canvas,"hover",options.Contains("--hit-hover") ? hitCells[frame%hitCells.Count] : Activator.CreateInstance(core.GetType("Nephren.Core.CastleCell")!,[40+frame%20,50])!);
                object? previousLayer = canvas.GetType().GetField("numberLayer",Flags)!.GetValue(canvas);
                int previousGeometry = (int?)canvas.GetType().GetProperty("ComparisonGeometryBuildCount", Flags)?.GetValue(canvas) ?? 0;
                var visual = new DrawingVisual(); long before = GC.GetAllocatedBytesForCurrentThread(); var clock = Stopwatch.StartNew();
                if(retained is not null) retained.Invoke(canvas,null);
                else { using var drawing=visual.RenderOpen(); Invoke(canvas,"OnRender",drawing); }
                clock.Stop();
                if (frame >= warm)
                {
                    if(!ReferenceEquals(previousLayer,canvas.GetType().GetField("numberLayer",Flags)!.GetValue(canvas))) layerChanges++;
                    comparisonGeometryChanges += ((int?)canvas.GetType().GetProperty("ComparisonGeometryBuildCount", Flags)?.GetValue(canvas) ?? 0) - previousGeometry;
                    samples.Add(clock.Elapsed.TotalMilliseconds); allocations.Add(GC.GetAllocatedBytesForCurrentThread()-before);
                    if (frame % 8 == 0)
                    {
                        canvas.InvalidateVisual(); canvas.UpdateLayout();
                        var bitmap = new RenderTargetBitmap((int)(1100*dpi),(int)(650*dpi),96*dpi,96*dpi,PixelFormats.Pbgra32); clock.Restart(); bitmap.Render(canvas); clock.Stop(); rasterSamples.Add(clock.Elapsed.TotalMilliseconds);
                    }
                }
            }
            samples.Sort(); allocations.Sort(); rasterSamples.Sort();
            records.Add(new { scenario, layerChanges, comparisonGeometryChanges, measuredFrames=samples.Count, medianRecordMs=samples[samples.Count/2], p95RecordMs=samples[(int)(samples.Count*.95)], medianAllocatedBytes=allocations[allocations.Count/2], medianRasterMs=rasterSamples[rasterSamples.Count/2] });
        }
        object? screen=options.Contains("--screen") ? MeasureScreen(canvas,core,hitCells) : null;
        string json = JsonSerializer.Serialize(new { version=assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion, applicationDirectory=directory,
            assemblySha256=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(assembly.Location))), blueprintSha256=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(blueprint))), options, dpi, measurementPath=retained is null ? "OnRender" : "retained-layers", numberLayoutBuilds=canvas.GetType().GetProperty("NumberLayoutBuildCount",Flags)?.GetValue(canvas), visibleHitTargets=hitCells.Count, steps=count, markers=markerCount,
            artwork=game, tier=RenderCapability.Tier >> 16, scaling=RenderOptions.GetBitmapScalingMode(canvas).ToString(), viewport=new {width=1100,height=650}, measurements=records, screen }, new JsonSerializerOptions { WriteIndented=true });
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!); File.WriteAllText(output,json); Console.WriteLine(json); app.Shutdown();
    }
    private static object MeasureScreen(FrameworkElement canvas,Assembly core,List<object> targets)
    {
        var host=new Window { Title="Nephren 性能测试画布",Width=1120,Height=700,Content=canvas,ShowActivated=false,WindowStartupLocation=WindowStartupLocation.CenterScreen };
        var dispatcherFrame=new System.Windows.Threading.DispatcherFrame(); var intervals=new List<double>(); var updates=new List<double>();
        TimeSpan previous=TimeSpan.Zero; int frame=0;
        EventHandler render=(_,eventArgs)=>
        {
            var stamp=((RenderingEventArgs)eventArgs).RenderingTime;
            if(frame>=30 && previous!=TimeSpan.Zero) intervals.Add((stamp-previous).TotalMilliseconds);
            previous=stamp;
        };
        var timer=new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Input) { Interval=TimeSpan.FromMilliseconds(16) };
        timer.Tick+=(_,_)=>
        {
            if(frame>=150) { timer.Stop(); dispatcherFrame.Continue=false; return; }
            if(targets.Count>0) Set(canvas,"hover",targets[frame%targets.Count]);
            var clock=Stopwatch.StartNew(); canvas.InvalidateVisual(); canvas.UpdateLayout(); clock.Stop();
            if(frame>=30) updates.Add(clock.Elapsed.TotalMilliseconds); frame++;
        };
        host.Show(); CompositionTarget.Rendering+=render; timer.Start();
        try { System.Windows.Threading.Dispatcher.PushFrame(dispatcherFrame); }
        finally { timer.Stop(); CompositionTarget.Rendering-=render; host.Close(); }
        intervals.Sort(); updates.Sort();
        return new { dpi=VisualTreeHelper.GetDpi(canvas).PixelsPerDip, metric="WPF composition event cadence and UI update time; not GPU presentation FPS", frames=intervals.Count,
            medianIntervalMs=intervals.Count>0 ? intervals[intervals.Count/2] : 0,p95IntervalMs=intervals.Count>0 ? intervals[(int)(intervals.Count*.95)] : 0,
            longIntervalsOver50Ms=intervals.Count(value=>value>50),p95UpdateMs=updates.Count>0 ? updates[(int)(updates.Count*.95)] : 0 };
    }
    private static void Set(object value,string name,object field) => value.GetType().GetField(name,Flags)!.SetValue(value,field);
    private static object? Invoke(object value,string method,params object?[] arguments)
    {
        try { return value.GetType().GetMethod(method,Flags)!.Invoke(value,arguments); }
        catch(TargetInvocationException error) { throw error.InnerException!; }
    }
}
