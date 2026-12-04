using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Nephren.Core;
using Nephren.Desktop;

internal static partial class DesktopRegression
{
    private static void BlueprintInspectorTabPositions(MainWindow window, LordWorkspaceSession session, string root)
    {
        var editor = CopyEditor(window);
        window.Width = 1100; window.Height = 780; ShowReview(window, editor);
        var tabs = (TabControl)Field(editor, "InspectorTabs")!;
        var column = (ColumnDefinition)Field(editor, "InspectorColumn")!;
        var expected = new[] { "对象属性", "显示设置", "阶段", "统计" };
        void Layout(Window host)
        {
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            host.UpdateLayout();
        }
        Assert(tabs.Items.Cast<TabItem>().Select(item => (string)item.Header).SequenceEqual(expected), "Inspector logical tab order changed.");
        Rect[] Bounds() => tabs.Items.Cast<TabItem>().Select(item => new Rect(item.TranslatePoint(new Point(), tabs), new Size(item.ActualWidth, item.ActualHeight))).ToArray();
        void Check(Window host)
        {
            foreach (double width in new[] { 154d, 195d, 320d })
            {
                column.Width = new GridLength(width); tabs.SelectedIndex = 0; Layout(host);
                var baseline = Bounds();
                foreach (int index in new[] { 2, 1, 3, 0, 3, 2 })
                {
                    tabs.SelectedIndex = index; Layout(host); var actual = Bounds();
                    var presenter = (ContentPresenter)tabs.Template.FindName("PART_SelectedContentHost", tabs);
                    Assert(tabs.SelectedContent is FrameworkElement { IsVisible: true, ActualHeight: > 0 } && presenter.Content is not null && presenter.ActualHeight > 0,
                        $"Inspector {expected[index]} lost its selected content: index={tabs.SelectedIndex}, selected={tabs.SelectedContent?.GetType().Name}, presenter={presenter.Content?.GetType().Name}, height={presenter.ActualHeight}, tabsVisible={tabs.IsVisible}, editorVisible={editor.IsVisible}, contentVisible={(tabs.SelectedContent as FrameworkElement)?.IsVisible}, contentHeight={(tabs.SelectedContent as FrameworkElement)?.ActualHeight}, hostVisible={host.IsVisible}.");
                    for (int item = 0; item < expected.Length; item++)
                        Assert(Math.Abs(actual[item].X - baseline[item].X) < 0.5 && Math.Abs(actual[item].Y - baseline[item].Y) < 0.5,
                            $"Inspector tab moved after selecting {expected[index]} at width {width}: {expected[item]} {baseline[item]} -> {actual[item]}.");
                }
                Assert(baseline[0].Y == baseline[1].Y && baseline[2].Y == baseline[3].Y && baseline[0].Y < baseline[2].Y &&
                    baseline[0].X < baseline[1].X && baseline[2].X < baseline[3].X, "Inspector headers are not a fixed two-by-two grid.");
            }
        }
        Check(window);
        Call(window, "DetachCastle", false); var detached = (Window)Field(window, "blueprintWindow")!;
        detached.Width = 760; detached.Height = 460; detached.Show(); Layout(detached); Check(detached);
        column.Width = new GridLength(195); tabs.SelectedIndex = 3; Layout(detached);
        SaveVisual(editor, 760, 460, Path.Combine(DisplayEvidence(), "fixed-inspector-tabs.png"));
        detached.Close();
    }
}
