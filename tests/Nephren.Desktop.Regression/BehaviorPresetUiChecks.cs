using System.Collections;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Threading;
using Nephren.Core;
using Nephren.Desktop;

internal static partial class DesktopRegression
{
    private static void PresetHelp(Window owner, string article, bool keyboard = false)
    {
        if(keyboard) StabilizeKeyboardFixture(owner,FocusManager.GetFocusedElement(owner) as UIElement ?? owner);
        bool inspected = false;
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            var dialog = Application.Current.Windows.Cast<Window>().Single(item => item.Title == "功能说明");
            Assert(ReferenceEquals(dialog.Owner, owner) && !owner.IsEnabled, "Contextual help did not belong to and protect its editor.");
            var guide = (UserControl)Field(dialog, "guide")!; var topics = (ListBox)Field(guide, "topics")!;
            Assert(topics.SelectedItem.GetType().GetProperty("Id")!.GetValue(topics.SelectedItem)?.ToString() == article, "Contextual help did not open the current function.");
            dialog.Width = 540; dialog.Height = 480; ReviewLayout(dialog);
            var scroll = (ScrollViewer)Field(guide, "scroll")!; scroll.ScrollToEnd(); ReviewLayout(dialog);
            Assert(scroll.ActualHeight > 100 && scroll.ActualWidth > 240 && scroll.VerticalOffset > 0, "Compact preset instructions cannot be read to the end.");
            SaveVisual((FrameworkElement)dialog.Content, (int)((FrameworkElement)dialog.Content).ActualWidth, (int)((FrameworkElement)dialog.Content).ActualHeight, Path.Combine(DisplayEvidence(), article + "-help.png"));
            inspected = true; dialog.Close();
        }));
        if (keyboard)
        {
            Console.WriteLine("INFO Preset help F1 modifiers="+System.Windows.Input.Keyboard.Modifiers+", enabled="+owner.IsEnabled+", active="+owner.IsActive);
            var key = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(owner), 0, System.Windows.Input.Key.F1) { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
            owner.RaiseEvent(key); Assert(key.Handled, "F1 did not open contextual preset help.");
        }
        else StorageChildren(owner).OfType<Button>().Single(button => button.Content?.ToString() == "功能说明").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert(inspected && owner.IsEnabled, "Closing contextual help did not restore the editor.");
    }
    private static void PresetWait(Task task)
    {
        if (task.IsCompleted) { task.GetAwaiter().GetResult(); return; }
        var frame = new DispatcherFrame(); var timeout = DateTime.UtcNow.AddSeconds(15);
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(10) };
        timer.Tick += (_, _) => { if (task.IsCompleted || DateTime.UtcNow > timeout) frame.Continue = false; }; timer.Start(); Dispatcher.PushFrame(frame); timer.Stop();
        Assert(task.IsCompleted, "Preset UI operation timed out."); task.GetAwaiter().GetResult();
    }
    private static void BehaviorPresetUi(MainWindow window, LordWorkspaceSession session, string root)
    {
        var document = (LordDocument)Field(window, "lord")!; var source = LordDocument.Parse(document.ToJson()); var gold = LordSchema.Fields.Single(item => item.Id == "base_gold_reserves"); source.Set(gold, 2345);
        var preset = LordBehaviorPreset.Capture("资金预设", source, [gold.Id, "lord_hps_percent"]);
        var library = new LordPresetLibrary(Path.Combine(root, "behavior-presets")); library.Add(preset);
        var deployment = new LordDeployment(session.DataDirectory); deployment.CreateCustom("Beta", document, CastleDocument.New());
        ((RadioButton)Field(window, "LordTab")!).IsChecked = true; window.Show(); window.UpdateLayout(); string before = document.ToJson(); bool inspected = false;
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            var dialog = Application.Current.Windows.Cast<Window>().Single(item => item.Title == "行为预设"); dialog.UpdateLayout();
            Assert(!window.IsEnabled, "Preset preview did not protect its owner.");
            PresetHelp(dialog, "behavior-presets"); Assert(document.ToJson() == before, "Opening preset help changed the document.");
            var grid = (DataGrid)Field(dialog, "grid")!; Assert(grid.Items.Count == 2 && ((TextBlock)Field(dialog, "status")!).Text.Contains("1 项差异"), "Preset did not show current values and parameter differences.");
            var hpRow = grid.Items.Cast<object>().Single(row => row.GetType().GetProperty("Id")!.GetValue(row)?.ToString() == "lord_hps_percent"); hpRow.GetType().GetProperty("Use")!.SetValue(hpRow, false);
            StorageChildren(dialog).OfType<Button>().Single(button => button.Content?.ToString() == "应用所选参数").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(document.Value(gold.Id) == 2345, "Applying a preset did not update the active workspace document.");
            Assert(!grid.Items.Cast<object>().Where(row => row.GetType().GetProperty("Id")!.GetValue(row)?.ToString() == "lord_hps_percent").Any(row => (bool)row.GetType().GetProperty("Use")!.GetValue(row)!), "Applying a subset silently reselected other parameters for the next operation.");
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                var capture = Application.Current.Windows.Cast<Window>().Single(item => item.Title == "保存行为预设");
                var name = StorageChildren(capture).OfType<TextBox>().Single(box => box.Text == "新行为预设"); name.Text = "资金副本";
                PresetHelp(capture, "behavior-presets", true); Assert(name.Text == "资金副本", "Contextual help discarded the unsaved preset name.");
                var captureGrid = StorageChildren(capture).OfType<DataGrid>().Single();
                var captureRow = captureGrid.Items.Cast<object>().Single(row => row.GetType().GetProperty("Id")!.GetValue(row)?.ToString() == gold.Id);
                Assert(!captureGrid.Items.Cast<object>().Any(row => (bool)row.GetType().GetProperty("Use")!.GetValue(row)!), "Capture silently selected unrelated parameters.");
                captureGrid.ScrollIntoView(captureRow); capture.UpdateLayout();
                var captureBox = ReviewVisuals(captureGrid).OfType<CheckBox>().Single(box => ReferenceEquals(box.DataContext, captureRow));
                Assert(captureBox.IsEnabled && captureBox.IsHitTestVisible, "Preset parameter checkbox cannot be used."); captureBox.IsChecked = true;
                Assert((bool)captureRow.GetType().GetProperty("Use")!.GetValue(captureRow)!, "Preset parameter checkbox did not update selection.");
                StorageChildren(capture).OfType<Button>().Single(button => button.Content?.ToString() == "保存预设").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }));
            StorageChildren(dialog).OfType<Button>().Single(button => button.Content?.ToString() == "从当前行为创建…").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(library.List().Count == 2 && library.List().Single(item => item.Name == "资金副本").Preset.Fields.SequenceEqual([gold.Id]), "Capture UI saved unselected parameters.");
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                var batch = Application.Current.Windows.Cast<Window>().Single(item => item.Title == "批量应用行为预设"); batch.UpdateLayout();
                var targets = (DataGrid)Field(batch, "targets")!; Assert(targets.Items.Count == 1 && targets.Items[0].GetType().GetProperty("Owner")!.GetValue(targets.Items[0])?.ToString() == "Beta", "Batch included the active lord or omitted other targets.");
                targets.Items[0].GetType().GetProperty("Use")!.SetValue(targets.Items[0], true);
                PresetWait((Task)Call(batch, "Preview", false)!);
                Assert(((DataGrid)Field(batch, "changes")!).Items.Count == 1 && ((Button)Field(batch, "apply")!).IsEnabled, "Batch preview did not show its concrete changes.");
                var plan = Field(batch, "plan"); PresetHelp(batch, "behavior-batch");
                Assert(ReferenceEquals(plan, Field(batch, "plan")) && ((Button)Field(batch, "apply")!).IsEnabled, "Batch help changed or invalidated the reviewed application plan.");
                PresetWait((Task)Call(batch, "Apply")!);
                var betaPath = deployment.Installed().Single(owner => owner.Name == "Beta").Files(".lordjson").Single();
                Assert(LordDocument.Load(betaPath).Value(gold.Id) == 2345, "Batch UI did not write the reviewed file.");
                PresetWait((Task)Call(batch, "Preview", true)!); PresetWait((Task)Call(batch, "Apply")!);
                Assert(LordDocument.Load(betaPath).Value(gold.Id) != 2345, "Batch UI could not restore its backup.");
                SaveVisual((FrameworkElement)batch.Content, (int)((FrameworkElement)batch.Content).ActualWidth, (int)((FrameworkElement)batch.Content).ActualHeight, Path.Combine(DisplayEvidence(), "behavior-batch.png"));
                batch.Close();
            }));
            StorageChildren(dialog).OfType<Button>().Single(button => button.Content?.ToString() == "批量应用…").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            SaveVisual((FrameworkElement)dialog.Content, (int)((FrameworkElement)dialog.Content).ActualWidth, (int)((FrameworkElement)dialog.Content).ActualHeight, Path.Combine(DisplayEvidence(), "behavior-presets.png"));
            inspected = true; dialog.Close();
        }));
        Call(window, "ShowBehaviorPresets"); Assert(inspected, "Behavior preset entry did not open."); Call(window, "Undo");
        Assert(((LordDocument)Field(window, "lord")!).ToJson() == before, "Applying a preset was not one workspace undo operation.");
    }
    private static void ColdNumberMetrics(MainWindow window, LordWorkspaceSession session, string root)
    {
        var canvas = new CastleCanvas();
        foreach (double dpi in new[] { 1, 1.25, 1.5, 2 }) foreach (int index in Enumerable.Range(0, 10).Concat(Enumerable.Range(0, 239).Select(value => value * 137)))
        {
            double width = (double)Call(canvas, "NumberWidth", index, dpi)!; var glyph = Call(canvas, "NumberText", index, dpi)!;
            double expected = (double)glyph.GetType().GetProperty("Width")!.GetValue(glyph)!;
            Assert(Math.Abs(width - expected) < .0001, "Fast step-number width changed badge placement.");
        }
        var doc = CastleDocument.Create(100, [new(61, [8050], false), .. Enumerable.Range(0, 3999).Select(index => new CastleStep(25, [1010 + index % 80 + index / 80 * 100], false))], []);
        canvas.Show(doc.Steps, doc.Markers, 3999, true, true, new HashSet<int>(), null); RenderMap(canvas);
        Assert(((IDictionary)Field(canvas, "numberTexts")!).Count < 600, "Dense number layout formatted invisible badges.");
        var layers = (IList)Field(canvas, "sceneDrawings")!; var last = layers[layers.Count - 1]!; var scene = last.GetType().GetProperty("Layers")!.GetValue(last)!;
        var built = (DrawingGroup)scene.GetType().GetField("BuiltSteps", Hidden)!.GetValue(scene)!;
        Assert(built.Children.Count == 1, "Dense walls created empty per-step drawing nodes.");
    }
}
