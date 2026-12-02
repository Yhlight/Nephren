using System.Collections;
using System.IO;
using System.Text.Json.Nodes;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Nephren.Core;
using Nephren.Desktop;

internal static partial class DesktopRegression
{
    private static string DisplayEvidence()
    {
        string path = Path.GetFullPath(Path.Combine("artifacts", "blueprint-display", DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff")));
        Directory.CreateDirectory(path); return path;
    }
    private static RenderTargetBitmap RenderMap(CastleCanvas map)
    {
        map.Measure(new Size(800, 600)); map.Arrange(new Rect(0, 0, 800, 600)); map.UpdateLayout();
        var visual = new DrawingVisual(); using (var drawing = visual.RenderOpen()) Call(map, "DrawSnapshot", drawing);
        var image = new RenderTargetBitmap(800, 600, 96, 96, PixelFormats.Pbgra32); image.Render(visual); return image;
    }
    private static void SaveMap(CastleCanvas map, string path)
    { var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(RenderMap(map))); using var output = File.Create(path); encoder.Save(output); }
    private static byte[] MapPixels(RenderTargetBitmap bitmap)
    {
        byte[] bytes = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4]; bitmap.CopyPixels(bytes, bitmap.PixelWidth * 4, 0); return bytes;
    }
    private static CastleDocument DisplaySample() => CastleDocument.Create(100,
        [new(61, [5544], false), new(25, [3030,3031,3032,3033,3034,3035,3036,3037], false), new(75, [4242], true), new(74, [6070], false)], [new(6, 4645, 1), new(16, 5450, 2)]);
    private static void BlueprintOrderRendering(MainWindow window, LordWorkspaceSession session, string root)
    {
        var document = DisplaySample(); string original = document.ToJson(); var map = new CastleCanvas();
        Call(map, "SetLayers", false, false, true, true, false);
        map.Show(document.Steps, document.Markers, 2, true, true, new HashSet<int>(), null);
        map.CenterOn(new(44, 43));
        byte[] normal = MapPixels(RenderMap(map)); string evidence = DisplayEvidence(); SaveMap(map, Path.Combine(evidence, "normal.png"));
        var legacy = JsonSerializer.Deserialize<BlueprintDisplayOptions>("{\"ConstructionOrder\":true,\"MarkerScale\":1,\"HoverScale\":1}")!;
        Call(map, "SetDisplayOptions", legacy);
        Assert(normal.SequenceEqual(MapPixels(RenderMap(map))), "A retired tint setting still changes the view.");
        var targets = (IDictionary)Field(map, "hoverBuildings")!;
        var wallTip = (StackPanel)Call(map, "CreateMarkerHoverContent", targets[new CastleCell(30, 30)])!;
        string wallText = string.Join(" ", StorageChildren(wallTip).OfType<TextBlock>().Select(item => item.Text));
        Assert(wallText.Contains("第 2 / 4 步"), "A grouped wall does not use its real construction step.");
        var futureTip = (StackPanel)Call(map, "CreateMarkerHoverContent", targets[new CastleCell(70, 60)])!;
        Assert(StorageChildren(futureTip).OfType<TextBlock>().Any(item => item.Text.Contains("第 4 / 4 步") && item.Text.Contains("后续施工")), "Future building tooltip has the wrong step.");
        Call(map, "SetDisplayOptions", new BlueprintDisplayOptions());
        Assert(normal.SequenceEqual(MapPixels(RenderMap(map))) && document.ToJson() == original, "Disabling construction mode did not restore the original view or changed data.");
        Console.WriteLine("INFO Blueprint construction display " + evidence);
    }
    private static void BlueprintMarkerScaleAndFootprints(MainWindow window, LordWorkspaceSession session, string root)
    {
        var document = DisplaySample(); var map = new CastleCanvas();
        var artworkType = typeof(MainWindow).Assembly.GetType("Nephren.Desktop.CastleArtwork")!;
        object artwork = Activator.CreateInstance(artworkType, [Path.Combine(root, "no-game")])!;
        byte[] data = new byte[16 * 16 * 4];
        for (int y = 4; y < 12; y++) for (int x = 4; x < 12; x++) { int at = (y * 16 + x) * 4; data[at] = 30; data[at + 1] = 100; data[at + 2] = 180; data[at + 3] = 255; }
        var sprite = BitmapSource.Create(16, 16, 96, 96, PixelFormats.Bgra32, null, data, 64); sprite.Freeze();
        artworkType.GetMethod("SetOverride")!.Invoke(artwork, [75, sprite]);
        Call(map, "SetArtwork", artwork); Call(map, "SetLayers", true, false, true, false, false);
        map.Show(document.Steps, document.Markers, 3, false, true, new HashSet<int>(), null); map.CenterOn(new(44,43));
        string evidence = DisplayEvidence();
        Call(map, "SetDisplayOptions", new BlueprintDisplayOptions(0.5, 1)); byte[] small = MapPixels(RenderMap(map));
        SaveMap(map, Path.Combine(evidence, "markers-50.png"));
        Call(map, "SetDisplayOptions", new BlueprintDisplayOptions(3, 2)); byte[] big = MapPixels(RenderMap(map));
        SaveMap(map, Path.Combine(evidence, "markers-300.png"));
        Assert(!small.SequenceEqual(big), "Changing marker size did not affect schematic markers.");
        SaveMap(map, Path.Combine(evidence, "artwork-hatching.png"));
        var tip = (StackPanel)Call(map, "CreateMarkerHoverContent", ((IDictionary)Field(map, "hoverBuildings")!)[new CastleCell(42, 42)])!;
        Assert(tip.LayoutTransform is ScaleTransform { ScaleX: 2, ScaleY: 2 }, "Tooltip magnification did not scale its content.");
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
        var hatch = (DrawingBrush)typeof(CastleCanvas).GetField("FootprintHatch", flags)!.GetValue(null)!;
        var footprint = ((SolidColorBrush)typeof(CastleCanvas).GetField("Footprint", flags)!.GetValue(null)!).Color;
        Assert(footprint == (Color)ColorConverter.ConvertFromString("#48687968") && hatch.IsFrozen && hatch.TileMode == TileMode.Tile, "Original footprint tone or cached hatching was lost.");
        Call(map, "SetDisplayOptions", new BlueprintDisplayOptions(3, 2, false)); byte[] noNumbers = MapPixels(RenderMap(map));
        Call(map, "SetDisplayOptions", new BlueprintDisplayOptions(3, 2, true)); byte[] numbers = MapPixels(RenderMap(map));
        var badges = ((IEnumerable<Rect>)Field(map,"numberBadges")!).Select(rect => { rect.Inflate(2,2); return rect; }).ToArray();
        int changed = 0;
        for (int index = 0; index < noNumbers.Length; index += 4)
        {
            if (noNumbers.AsSpan(index,4).SequenceEqual(numbers.AsSpan(index,4))) continue;
            changed++; var pixel = new Point(index / 4 % 800, index / 4 / 800);
            Assert(badges.Any(rect => rect.Contains(pixel)), "Step numbers changed artwork outside label bounds.");
        }
        Assert(changed > 0, "Enabling step numbers did not draw any labels.");
        Console.WriteLine("INFO Blueprint marker and artwork display " + evidence);
    }
    private static void BlueprintNavigationAndPreferences(MainWindow window, LordWorkspaceSession session, string root)
    {
        var editor = CopyEditor(window); var map = (CastleCanvas)Field(editor, "Map")!; string original = CopyDocument(window).ToJson();
        Point center = (Point)Field(map, "center")!;
        Assert((bool)Call(map, "BeginKeyboardPan", Key.W, ModifierKeys.None)!, "W did not begin view navigation.");
        Call(map, "PanKeyboard", 0.1); Call(map, "StopKeyboardPan");
        Assert(((Point)Field(map, "center")!).Y > center.Y && CopyDocument(window).ToJson() == original, "Navigation moved document objects.");
        Assert(!(bool)Call(map, "BeginKeyboardPan", Key.S, ModifierKeys.Control)!, "View navigation intercepted Ctrl+S.");
        HpInput(window).Text = "retained-raw-field";
        Call(editor, "SetDisplayOptions", new BlueprintDisplayOptions(1.5, 2, false));
        Call(window, "SaveSettings", null, session.DataDirectory, Field(window, "artworkBindings"), null, true);
        var settings = new ConfigurationStore(Path.Combine(root,"settings.json")).Load().Values!;
        Assert(settings["BlueprintDisplay"]!["MarkerScale"]!.GetValue<double>() == 1.5 && HpInput(window).Text == "retained-raw-field", "Preferences were not persisted independently of editor drafts.");
        var reopened = ConfiguredWindow(Path.Combine(root, "settings.json"));
        var preferences = (BlueprintDisplayOptions)typeof(CastleEditor).GetProperty("DisplayOptions", Hidden)!.GetValue(Field(reopened, "CastlePane"))!;
        Assert(preferences == new BlueprintDisplayOptions(1.5, 2, false), "Restart lost blueprint display preferences."); reopened.Close();
        Assert(!CopyKey(editor, Key.W, ModifierKeys.None, true), "Navigation intercepted a text edit.");
    }
    private static void BlueprintHoverScaleLayout(MainWindow window, LordWorkspaceSession session, string root)
    {
        var editor = CopyEditor(window); Call(editor, "SetDisplayOptions", new BlueprintDisplayOptions(2, 2));
        var content = (FrameworkElement)editor.Content;
        foreach (var size in new[] { new Size(1200, 800), new Size(640, 540) })
        {
            Rc3Layout(content, size.Width, size.Height);
            Assert(((Button)Field(editor, "SaveBlueprintButton")!).ActualHeight > 0 && editor.FindName("ConstructionOrder") is null, "Compact layout lost save or retained tint controls.");
        }
        string evidence = DisplayEvidence(); Rc3Layout(content, 1200, 800); SaveVisual(content, 1200, 800, Path.Combine(evidence, "editor-display-options.png"));
        Console.WriteLine("INFO Blueprint display controls " + evidence);
    }
}
