using System.Reflection;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;

internal static partial class RenderProbe
{
    private static object ComparisonBaseline(Assembly core, object document)
    {
        var data = JsonNode.Parse((string)Invoke(document, "ToJson")!)!;
        var frames = data["frames"]!.AsArray();
        for (int index = 1; index < frames.Count; index += 5)
        {
            var offsets = frames[index]?["tilePositionOfsets"]?.AsArray(); if (offsets is null || offsets.Count == 0) continue;
            int dx = offsets.Any(value => value!.GetValue<int>() % 100 >= 98) ? -1 : 1;
            for (int slot = 0; slot < offsets.Count; slot++) offsets[slot] = offsets[slot]!.GetValue<int>() + dx;
        }
        var source = core.GetType("Nephren.Core.CastleDocument")!.GetMethod("Parse")!.Invoke(null, [data.ToJsonString()])!;
        return Invoke(source, "CaptureComparison")!;
    }
    private static void EnableCanvasComparison(Assembly core, object document, FrameworkElement canvas)
    {
        var result = core.GetType("Nephren.Core.CastleComparison")!.GetMethod("Compare")!.Invoke(null, [ComparisonBaseline(core, document), Invoke(document, "CaptureComparison")])!;
        Invoke(canvas, "SetComparison", result, null);
    }
    private static void EnableEditorComparison(Assembly core, object document, FrameworkElement editor)
    {
        Invoke(editor, "SetComparisonBaseline", ComparisonBaseline(core, document));
        var toggle = (CheckBox)editor.GetType().GetField("CompareSaved", Flags)!.GetValue(editor)!;
        toggle.IsChecked = true; Invoke(editor, "ComparisonToggled", toggle, new RoutedEventArgs());
    }
}
