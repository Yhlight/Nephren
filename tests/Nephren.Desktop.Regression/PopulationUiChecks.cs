using System.Windows;
using System.Windows.Controls;
using Nephren.Core;
using Nephren.Desktop;

internal static partial class DesktopRegression
{
    private static void PopulationStatistics(MainWindow window, LordWorkspaceSession session, string root)
    {
        var doc = CopyDocument(window); var editor = CopyEditor(window);
        doc.InsertSteps(1, [new(54, [3030], false), new(54, [3040], false)]);
        doc.AddStage("民居", 1, 2);
        window.Width = 1000; window.Height = 700; ShowReview(window, editor);
        ((TabControl)Field(editor, "InspectorTabs")!).SelectedIndex = 3;
        var scope = (ComboBox)Field(editor, "StatisticsScope")!;
        string Report() => string.Join("\n", ((StackPanel)Field(editor, "StatisticsLines")!).Children.OfType<TextBlock>().Select(row => row.Text));
        foreach (bool detached in new[] { false, true })
        {
            if (detached) Call(window, "DetachCastle", true);
            Window host = detached ? (Window)Field(window, "blueprintWindow")! : window;
            scope.SelectedIndex = 0; Call(editor, "UpdateStatistics"); ReviewLayout(host);
            Assert(Report().Contains("人口容量 26 人") && Report().Contains("主堡 10 人 · 民居 2 座 × 8 人"), "Whole-blueprint capacity was missing in an editor host.");
            scope.SelectedIndex = 1;
            foreach (var (cursor, capacity) in new[] { (0, 10), (1, 18), (2, 26) })
            {
                Call(editor, "ReviewTo", cursor); ReviewLayout(host);
                Assert(Report().Contains($"人口容量 {capacity} 人"), "Progress statistics retained stale population capacity.");
            }
            Call(editor, "SelectSteps", new[] { 1 }, 1, Array.Empty<int>()); scope.SelectedIndex = 2; Call(editor, "UpdateStatistics");
            Assert(Report().Contains("范围内人口容量 8 人") && Report().Contains("主堡 0 人"), "Selection capacity included an unselected keep.");
            scope.SelectedIndex = 3;
            ((ComboBox)Field(editor, "StatisticsStage")!).SelectedIndex = 0; Call(editor, "UpdateStatistics");
            Assert(Report().Contains("范围内人口容量 16 人"), "Stage capacity counted the entire blueprint.");
        }
        ((Window)Field(window, "blueprintWindow")!).Close();
    }
}
