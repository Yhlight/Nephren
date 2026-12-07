using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Nephren.Desktop;

public partial class CastleEditor
{
    private DispatcherTimer? playbackTimer;
    private bool playing;
    private StepRow? previewRow;
    private void InitializePlayback()
    {
        playbackTimer = new(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromSeconds(1d / editorPreferences.PreviewSpeed) };
        playbackTimer.Tick += (_, _) => PlaybackTick();
        IsVisibleChanged += (_, _) => { if (!IsVisible) StopPlayback(); };
        IsEnabledChanged += (_, _) => { if (!IsEnabled) StopPlayback(); };
        Unloaded += (_, _) => StopPlayback();
        PreviewGotKeyboardFocus += (_, e) =>
        {
            if (e.NewFocus is DependencyObject node && NavigationInputBlocked(node, false)) StopPlayback();
        };
        PreviewMouseDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left || Keyboard.IsKeyDown(Key.Space)) return;
            for (var node = e.OriginalSource as DependencyObject; node is not null; node = InputParent(node))
                if (ReferenceEquals(node, Map)) { StopPlayback(); return; }
        };
    }
    private string? PlaybackBlock => document is null || steps.Count == 0 ? "打开有施工步骤的蓝图后播放。"
        : OperationWindow.IsBusy || !IsEnabled ? "当前操作完成后可播放。"
        : HasToolPaletteGesture || orderSelection is not null || HasPlacementDraft || Map.HasPointerGesture ? "先完成或取消当前放置、拖动或顺序调整。" : null;
    private void TogglePlayback()
    {
        if (playing) { StopPlayback(); return; }
        if (Map.IsDragging) { Message?.Invoke(this, "先松开鼠标，再开始播放。"); return; }
        if (PlaybackBlock is { } problem) { Message?.Invoke(this, problem); return; }
        if (previewIndex >= steps.Count - 1)
        {
            ReviewTo(0);
            if (steps.Count == 1 || editorPreferences.StopAtPause && steps[0].Pause) return;
        }
        playing = true;
        playbackTimer!.Interval = TimeSpan.FromSeconds(1d / editorPreferences.PreviewSpeed);
        playbackTimer.Start(); UpdatePlaybackUi();
    }
    private void StopPlayback()
    {
        playing = false; playbackTimer?.Stop();
        if (PlayButton is not null) UpdatePlaybackUi();
    }
    private void PlaybackTick()
    {
        if (!playing) return;
        if (PlaybackBlock is not null || !IsVisible || !IsLoaded || Window.GetWindow(this)?.IsActive == false ||
            NavigationInputBlocked(Keyboard.FocusedElement as DependencyObject, false)) { StopPlayback(); return; }
        // One step per delivered tick: a slow render never queues catch-up updates.
        int next = previewIndex + 1;
        if (next >= steps.Count) { StopPlayback(); return; }
        ReviewTo(next);
        if (next == steps.Count - 1 || editorPreferences.StopAtPause && steps[next].Pause) StopPlayback();
    }
    private void ReviewTo(int index)
    {
        previewIndex = Math.Clamp(index, -1, steps.Count - 1);
        TimelineTitle.Text = $"施工预览  {Math.Max(0, previewIndex + 1)} / {steps.Count}";
        UpdatePreviewCursor(); UpdateView(); UpdateStatistics();
    }
    private void UpdatePreviewCursor()
    {
        if (previewRow?.Index == previewIndex && Timeline.Items.Contains(previewRow)) return;
        if (previewRow is not null) previewRow.Preview = false;
        previewRow = Timeline.Items.OfType<StepRow>().FirstOrDefault(row => row.Index == previewIndex);
        if (previewRow is null) return;
        previewRow.Preview = true;
        if (playing)
        {
            var row = Timeline.ItemContainerGenerator.ContainerFromItem(previewRow) as FrameworkElement ?? PlaybackVisuals(Timeline).OfType<ListBoxItem>().FirstOrDefault(item => ReferenceEquals(item.Content, previewRow));
            if (row is null || !row.IsVisible) Timeline.ScrollIntoView(previewRow);
            else if (row.TranslatePoint(new Point(), Timeline).Y < 0 || row.TranslatePoint(new Point(0, row.ActualHeight), Timeline).Y > Timeline.ActualHeight)
            {
                // BringIntoView traverses the grouped hierarchy and repeatedly measures it.
                // Follow cached rows directly and leave room for the next ones.
                var scroll = PlaybackVisuals(Timeline).OfType<ScrollViewer>().FirstOrDefault();
                if (scroll is not null)
                {
                    double delta = row.TranslatePoint(new Point(), Timeline).Y - Math.Max(0, (Timeline.ActualHeight - row.ActualHeight) / 2);
                    if (scroll.ViewportHeight < Timeline.ActualHeight / 2) delta = delta > 0 ? Math.Ceiling(delta / row.ActualHeight) : Math.Floor(delta / row.ActualHeight);
                    scroll.ScrollToVerticalOffset(Math.Max(0, scroll.VerticalOffset + delta));
                }
                else Timeline.ScrollIntoView(previewRow);
            }
        }
    }
    private static IEnumerable<DependencyObject> PlaybackVisuals(DependencyObject root)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index); yield return child;
            foreach (var descendant in PlaybackVisuals(child)) yield return descendant;
        }
    }
    private void JumpPause(bool after)
    {
        StopPlayback();
        int target = after ? Enumerable.Range(0, steps.Count).FirstOrDefault(index => index > previewIndex && steps[index].Pause, -1)
            : Enumerable.Range(0, steps.Count).LastOrDefault(index => index < previewIndex && steps[index].Pause, -1);
        if (target >= 0) ReviewTo(target);
    }
    private void UpdatePlaybackUi()
    {
        PlayButton.Content = playing ? "暂停" : "播放";
        PlayButton.ToolTip = $"画布中按 P 播放 / 暂停 · {editorPreferences.PreviewSpeed} 步/秒；右键设置速度和暂停点。仅改变施工预览，新内容仍插入原位置。";
    }
    private void PlayClick(object sender, RoutedEventArgs e) => TogglePlayback();
    private void PlaybackContextOpening(object sender, ContextMenuEventArgs e)
    {
        if (IsReadOnly) { e.Handled = true; return; }
        var menu = PlayButton.ContextMenu; menu.Items.Clear(); AddReviewMenu(menu, true);
    }
    private void AddReviewMenu(ContextMenu menu, bool inline = false)
    {
        var review = new MenuItem { Header = "施工审阅", ToolTip = "播放和暂停点跳转只改变预览位置，保留选区与新内容插入位置。" };
        var items = inline ? menu.Items : review.Items;
        if (!inline) menu.Items.Add(review);
        void Add(string title, Action action) { var item = new MenuItem { Header = title }; item.Click += (_, _) => action(); items.Add(item); }
        Add(playing ? "暂停播放" : "播放", TogglePlayback);
        Add("上一个暂停点", () => JumpPause(false)); Add("下一个暂停点", () => JumpPause(true));
        items.Add(new Separator());
        foreach (int value in new[] { 1, 2, 4, 8 })
        {
            var item = new MenuItem { Header = $"{value} 步/秒", IsCheckable = true, IsChecked = editorPreferences.PreviewSpeed == value };
            item.Click += (_, _) => { editorPreferences = editorPreferences with { PreviewSpeed = value }; playbackTimer!.Interval = TimeSpan.FromSeconds(1d / value); UpdatePlaybackUi(); };
            items.Add(item);
        }
        var stop = new MenuItem { Header = "遇暂停点停下", IsCheckable = true, IsChecked = editorPreferences.StopAtPause,
            ToolTip = "停在标有暂停的施工步骤；再次播放从下一步继续。关闭后连续播放到末步。" };
        stop.Click += (_, _) => editorPreferences = editorPreferences with { StopAtPause = stop.IsChecked }; items.Add(stop);
    }
    private sealed class StepRow(int index, string number, string label, string note, OptionSection? stage = null) : INotifyPropertyChanged
    {
        public OptionSection? Stage { get; } = stage;
        public int Index { get; } = index;
        public string Number { get; } = number;
        public string Label { get; } = label;
        public string Note { get; } = note;
        public override string ToString() => $"{Number} · {Label}" + (Stage is null ? "" : $" · {Stage.Title}");
        private bool preview;
        public bool Preview { get => preview; set { if (preview == value) return; preview = value; PropertyChanged?.Invoke(this, new(nameof(Cursor))); } }
        public string Cursor => Preview ? "▶" : "";
        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
