using System.Collections;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

internal static partial class RenderProbe
{
    private static void MeasureMemory(FrameworkElement canvas,Assembly assembly,string blueprint,string output,object steps,object markers,int count,List<object> targets)
    {
        var limits=new Dictionary<string,int> { ["sceneDrawings"]=4,["tileDrawings"]=8,["numberLayers"]=4,["numberTexts"]=2048,["labelDrawings"]=256,
            ["stepDrawings"]=4096,["tileShapes"]=2048,["placedTileShapes"]=8192 };
        void Frame(int frame)
        {
            Set(canvas,"hover",targets[frame*29%targets.Count]); Set(canvas,"center",new Point(48+frame%36*.1,50));
            Set(canvas,"cellSize",frame%600<300?28.8:28.8*1.16);
            Invoke(canvas,"Show",steps,markers,Math.Max(0,count-1-frame%Math.Min(64,count)),true,true,new HashSet<int>(),null,null);
            Invoke(canvas,"UpdateDrawingLayers");
        }
        var samples=new List<(long Managed,long Working,Dictionary<string,int> Caches)>();
        void Sample()
        {
            var bitmap=new RenderTargetBitmap(1100,650,96,96,PixelFormats.Pbgra32); bitmap.Render(canvas);
            Dispatcher.CurrentDispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            var caches=limits.Keys.ToDictionary(name=>name,name=>((ICollection)canvas.GetType().GetField(name,Flags)!.GetValue(canvas)!).Count);
            if(caches.Any(pair=>pair.Value>limits[pair.Key])) throw new InvalidOperationException("A drawing cache exceeded its bound.");
            samples.Add((GC.GetTotalMemory(false),Environment.WorkingSet,caches));
        }
        for(int frame=0;frame<300;frame++) Frame(frame); Sample();
        for(int block=1;block<=10;block++) { for(int frame=0;frame<200;frame++) Frame(block*200+frame); Sample(); }
        long drift=samples.TakeLast(4).Max(item=>item.Managed)-samples.Skip(1).Take(4).Min(item=>item.Managed);
        bool passed=drift<=32L*1024*1024;
        var report=new {version=assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion,
            assemblySha256=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(assembly.Location))),blueprintSha256=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(blueprint))),
            warmupFrames=300,measuredUpdates=2000,limits,managedDriftBytes=drift,passed,
            samples=samples.Select((item,index)=>new {block=index,managedBytes=item.Managed,workingSet=item.Working,caches=item.Caches}),
            methodology="Same process, real fixture and artwork. Hover, pan, two zoom levels and 64 construction phases. Sample after compositor flush and full managed GC. Working set includes native caches; bounded caches and <=32 MiB steady managed drift are checked."};
        string json=JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true});
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!); File.WriteAllText(output,json); Console.WriteLine(json);
        if(!passed) throw new InvalidOperationException("Managed memory did not stabilize.");
    }
}
