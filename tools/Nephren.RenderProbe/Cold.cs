using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;

internal static partial class RenderProbe
{
    private static void MeasureCold(Assembly assembly, Assembly core, string directory, string blueprint, string game, string output, string[] options)
    {
        var app = (Application)System.Windows.Markup.XamlReader.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestTheme.xaml")).Replace("x:Class=\"Nephren.Desktop.App\"", "")); app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var results = new Dictionary<string, double>(); var timer = Stopwatch.StartNew();
        void Lap(string name) { results[name] = timer.Elapsed.TotalMilliseconds; timer.Restart(); }
        var doc = core.GetType("Nephren.Core.CastleDocument")!.GetMethod("Parse")!.Invoke(null, [File.ReadAllText(blueprint)])!; Lap("parse");
        var editor = (FrameworkElement)Activator.CreateInstance(assembly.GetType("Nephren.Desktop.CastleEditor")!)!; Lap("editor");
        if (!options.Contains("--no-artwork")) Invoke(editor, "SetArtwork", Activator.CreateInstance(assembly.GetType("Nephren.Desktop.CastleArtwork")!, Flags, null, [game], null)); Lap("artwork");
        Invoke(editor, "ShowDocument", doc); Lap("document");
        var host = new Window { Title = "Nephren 首次加载性能测试", Width = 1340, Height = 840, Content = editor, ShowActivated = false }; host.Show(); host.UpdateLayout(); Lap("initialLayout");
        var canvas = (FrameworkElement)editor.GetType().GetField("Map", Flags)!.GetValue(editor)!;
        Invoke(canvas, "Fit", false); Invoke(canvas, "UpdateDrawingLayers"); host.UpdateLayout(); Lap("fit");
        var tiles = canvas.GetType().GetField("builtTiles", Flags)!.GetValue(canvas);
        var visual = new DrawingVisual(); using (var dc = visual.RenderOpen()) Invoke(canvas, "DrawTileGeometry", dc, tiles, 1d, null, new Rect(canvas.RenderSize), null); Lap("tileCachedUnits");
        using (var dc = visual.RenderOpen()) Invoke(canvas, "DrawTileGeometryReference", dc, tiles, 1d, null, new Rect(canvas.RenderSize), null); Lap("tileFlatReference");
        Invoke(editor, "ReviewTo", 0); Lap("reviewUpdate"); Invoke(canvas, "UpdateDrawingLayers"); Lap("reviewLayers"); host.UpdateLayout(); Lap("reviewLayout");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        File.WriteAllText(output, JsonSerializer.Serialize(new { applicationDirectory = directory, blueprint, dpi = VisualTreeHelper.GetDpi(host).PixelsPerDip, measurements = results }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine(File.ReadAllText(output)); host.Close(); app.Shutdown();
    }
}
