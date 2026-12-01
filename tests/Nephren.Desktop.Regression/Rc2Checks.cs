using System.Collections;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Nephren.Core;
using Nephren.Desktop;

internal static partial class DesktopRegression
{
    private static void ExpandedBehaviorFields(MainWindow window, LordWorkspaceSession session, string root)
    {
        var editor = (UserControl)Field(window, "LordPane")!;
        ((RadioButton)Field(window, "LordTab")!).IsChecked = true;
        ((CheckBox)Field(editor, "ShowHelp")!).IsChecked = true;
        var document = (LordDocument)Field(editor, "document")!;
        string original = document.ToJson();
        string evidence = Path.GetFullPath(Path.Combine("artifacts", "rc2-layout", DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff")));
        Directory.CreateDirectory(evidence);
        foreach (string category in new[] { "领主属性", "语音与媒体", "经济与市场", "建造与生产", "招募策略", "开局部队", "防御部队", "骚扰部队", "攻城与盟友" })
        {
            Call(editor, "RefreshFields", category, true, true);
            Layout(1000, 760);
            var form = (StackPanel)Field(editor, "InputsPanel")!;
            Assert(!StorageChildren(form).OfType<Expander>().Any(), "A behavior section or array still has a collapse control: " + category);
            foreach (object input in (IEnumerable)Field(editor, "inputs")!)
            {
                var control = (FrameworkElement)input.GetType().GetProperty("Control")!.GetValue(input)!;
                Assert(control.Visibility == Visibility.Visible && control.ActualHeight > 0, "An input requires expansion before editing: " + category);
            }
            if (category == "建造与生产")
            {
                var all = ((IEnumerable)Field(editor, "inputs")!).Cast<object>().ToArray();
                Assert(all.Count(input => ((LordField)input.GetType().GetProperty("Field")!.GetValue(input)!).Id == "farm_types") == 8 &&
                    all.Count(input => ((LordField)input.GetType().GetProperty("Field")!.GetValue(input)!).Id == "sell_all") == 15, "Expanded arrays omitted slots.");
            }
            if (category == "攻城与盟友")
                Assert(((IEnumerable)Field(editor, "inputs")!).Cast<object>().Count(input => ((LordField)input.GetType().GetProperty("Field")!.GetValue(input)!).Id == "siege_wall_troops") == 24, "The full siege array is not available.");
            if (category is "领主属性" or "建造与生产" or "防御部队" or "语音与媒体")
                SaveVisual((Visual)editor.Content, 1000, 760, Path.Combine(evidence, category + ".png"));
        }
        Assert(document.ToJson() == original, "Browsing expanded inputs changed document data.");
        Call(editor, "OpenProfile"); Layout(1000, 760);
        var titleToggle = VisualDescendants((DependencyObject)editor.Content).OfType<Expander>().Single();
        Assert(Equals(titleToggle.Header, "更多称号"), "An unrelated expander remains, or title expansion was removed.");
        titleToggle.IsExpanded = true; Layout(1000, 760);
        Assert(titleToggle.IsExpanded, "Additional titles cannot be expanded.");
        titleToggle.IsExpanded = false;
        HpInput(window).Text = "147";
        Call(editor, "RefreshFields", "建造与生产", false, true);
        Call(editor, "RefreshFields", "领主属性", false, true);
        Assert(HpInput(window).Text == "147", "Flattening sections lost another category's draft.");
        Call(editor, "Locate", "lord.sell_all[14]");
        Layout(640, 540);
        Assert(((Button)Field(editor, "SaveConfigButton")!).ActualHeight > 0, "Compact expanded editor lost its save command.");
        Assert((bool)Call(window, "SaveWorkspace")!, "Expanded fields cannot use the shared save pipeline.");
        var behavior = session.Snapshot.Files.Single(file => file.Path.EndsWith(".lordjson"));
        Assert(LordDocument.Load(session.Resolve(behavior.Path)).Value("lord_hps_percent") == 147, "Saving lost the retained category draft.");
        Console.WriteLine("INFO Expanded behavior layout " + evidence);

        void Layout(double width, double height)
        {
            var content = (FrameworkElement)editor.Content;
            content.SetValue(TextElement.ForegroundProperty, Application.Current.FindResource("Text"));
            content.Measure(new Size(width, height)); content.Arrange(new Rect(0, 0, width, height)); content.UpdateLayout();
        }
    }

    private static IEnumerable<DependencyObject> VisualDescendants(DependencyObject root)
    {
        yield return root;
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            foreach (var child in VisualDescendants(VisualTreeHelper.GetChild(root, index))) yield return child;
    }
}
