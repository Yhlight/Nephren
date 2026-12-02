using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal static class RenderProbe
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    [STAThread]
    public static void Main(string[] args)
    {
        if (args is not [string directory, string blueprint, string game, string output, .. var options]) throw new ArgumentException("Usage: RenderProbe application-directory blueprint game-directory output.json [--quick] [--linear] [--no-artwork] [--no-footprints] [--no-future]");
        directory = Path.GetFullPath(directory);
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            string path = Path.Combine(directory, name.Name + ".dll");
            return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
        };
        var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(directory, "Nephren.dll"));
        var core = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(directory, "Nephren.Core.dll"));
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
        Invoke(canvas, "Show", steps, markers, Math.Max(0,count-21), !options.Contains("--no-future"), true, new HashSet<int>(), null, null);
        canvas.Measure(new Size(1100,650)); canvas.Arrange(new Rect(0,0,1100,650)); canvas.UpdateLayout();
        var records = new List<object>();
        foreach (string scenario in new[] { "hover", "pan", "zoom" })
        {
            var samples = new List<double>(); var allocations = new List<long>(); var rasterSamples = new List<double>();
            int frames=options.Contains("--quick") ? 24 : 110, warm=options.Contains("--quick") ? 8 : 50;
            for (int frame = 0; frame < frames; frame++)
            {
                Set(canvas,"center",new Point(scenario == "pan" ? 45 + frame % 70 * 0.17 : 50,50));
                Set(canvas,"cellSize",scenario == "zoom" ? 28.8 * Math.Pow(1.16,frame%4-1) : 28.8);
                if (scenario == "hover") Set(canvas,"hover",Activator.CreateInstance(core.GetType("Nephren.Core.CastleCell")!,[40+frame%20,50])!);
                var visual = new DrawingVisual(); long before = GC.GetAllocatedBytesForCurrentThread(); var clock = Stopwatch.StartNew();
                using (var drawing = visual.RenderOpen()) Invoke(canvas,"OnRender",drawing);
                clock.Stop();
                if (frame >= warm)
                {
                    samples.Add(clock.Elapsed.TotalMilliseconds); allocations.Add(GC.GetAllocatedBytesForCurrentThread()-before);
                    if (frame % 8 == 0)
                    {
                        canvas.InvalidateVisual(); canvas.UpdateLayout();
                        var bitmap = new RenderTargetBitmap(1100,650,96,96,PixelFormats.Pbgra32); clock.Restart(); bitmap.Render(canvas); clock.Stop(); rasterSamples.Add(clock.Elapsed.TotalMilliseconds);
                    }
                }
            }
            samples.Sort(); allocations.Sort(); rasterSamples.Sort();
            records.Add(new { scenario, medianRecordMs=samples[samples.Count/2], p95RecordMs=samples[(int)(samples.Count*.95)], medianAllocatedBytes=allocations[allocations.Count/2], medianRasterMs=rasterSamples[rasterSamples.Count/2] });
        }
        string json = JsonSerializer.Serialize(new { version=assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion, applicationDirectory=directory,
            assemblySha256=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(assembly.Location))), blueprintSha256=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(blueprint))), options, steps=count, markers=markerCount,
            artwork=game, tier=RenderCapability.Tier >> 16, scaling=RenderOptions.GetBitmapScalingMode(canvas).ToString(), viewport=new {width=1100,height=650}, measurements=records }, new JsonSerializerOptions { WriteIndented=true });
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!); File.WriteAllText(output,json); Console.WriteLine(json); app.Shutdown();
    }
    private static void Set(object value,string name,object field) => value.GetType().GetField(name,Flags)!.SetValue(value,field);
    private static object? Invoke(object value,string method,params object?[] arguments)
    {
        try { return value.GetType().GetMethod(method,Flags)!.Invoke(value,arguments); }
        catch(TargetInvocationException error) { throw error.InnerException!; }
    }
}
