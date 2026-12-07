using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Nephren.Core;

namespace Nephren.Desktop;

public partial class CastleEditor : UserControl
{
    private CastleDocument? document;
    private long displayedContentVersion = -1;
    private IReadOnlyList<CastleStep> steps = [];
    private IReadOnlyList<CastleMarker> markers = [];
    private readonly Dictionary<CastleCell, int> occupancy = new();
    private readonly HashSet<int> selection = [];
    private readonly HashSet<int> selectedMarkers = [];
    private readonly WorkspacePane toolsPane;
    private readonly WorkspacePane timelinePane;
    private readonly WorkspacePane inspectorPane;
    private int stepIndex = -1;
    private int pauseCount;
    private int? markerIndex;
    private CastleCell? hover;
    private bool updating;
    private bool updatingTools;
    private string displayedDelay = "";
    private Point dragStart;
    private int? timelineDrag;
    private DispatcherOperation? timelineScroll;
    private CastleArtwork? artwork;
    private bool lordUsesMosques;
    private bool mosques;
    private readonly Dictionary<string, OptionSection> toolSections = CastleCatalog.Tools.Select(tool => tool.Group).Distinct()
        .ToDictionary(group => group, group => new OptionSection(group, group == "编辑"));
    private sealed record ToolItem(CastleTool Tool, OptionSection Category, CastleArtwork? Artwork, bool Mosques)
    {
        public string Name => CastleCatalog.Name(Tool.Id, Mosques);
        public string Help => Tool.Id == 98 ? "单击放置一坑，也可沿路径拖绘。每坑占一个施工步骤。" : Tool.Kind switch
        {
            CastleToolKind.Select => "空白或未选对象上拖动框选，拖动已选对象移动。Shift 强制框选，Ctrl+Shift 追加。",
            CastleToolKind.Delete => "点击城墙或地面删一格，点击建筑删除该步骤。",
            CastleToolKind.FloodDelete => "从点击处清除相连的同类地块。",
            CastleToolKind.DeleteMarker => "只删除点击处的驻军或防御器械标记。",
            CastleToolKind.Stairs => "拖动确定楼梯方向，每段最多五格，按高度逐级施工。",
            CastleToolKind.Tiles => "拖动连续铺设。同类格子可用快捷合并放到同一施工步。",
            CastleToolKind.Marker => "在指定位置安排驻军或器械，可在画布悬停查看已有标记。",
            _ => "单击画布放置，也可从工具栏拖到指定位置。预览会标出占地冲突。"
        };
        public ImageSource? Preview => Artwork?.Get(Tool.Kind, Tool.Id, Mosques) is { } preview
            ? preview : CastleCanvas.TileToolPreview(Tool.Id);
    }
    private sealed record MarkerRow(int Index, string Label);

    public event EventHandler? NewRequested;
    public event RoutedEventHandler? SaveRequested;
    public event RoutedEventHandler? OpenRequested;
    public event EventHandler<string>? Message;
    internal event EventHandler? WindowModeRequested;
    private void RequestWindowMode(object sender, RoutedEventArgs e) => WindowModeRequested?.Invoke(this, EventArgs.Empty);
    internal void SetDetached(bool detached)
    {
        WindowModeButton.Content = detached ? "停靠回主窗口" : "独立窗口";
        WindowModeButton.ToolTip = detached ? "将此编辑器放回主工作区，保留当前视图和草稿。" : "在独立窗口中最大化或按 F11 全屏编辑蓝图。";
    }

    public CastleEditor()
    {
        InitializeComponent();
        Map.ContextMenu = new ContextMenu();
        Timeline.ContextMenu = new ContextMenu();
        MarkerList.ContextMenu = new ContextMenu();
        StageList.ContextMenu = new ContextMenu(); BookmarkList.ContextMenu = new ContextMenu();
        toolsPane = new WorkspacePane(ToolsToggle, ToolsPane, ToolsSplitter, "绘图工具", ToolsColumn, ToolsDivider);
        inspectorPane = new WorkspacePane(InspectorToggle, InspectorPane, InspectorSplitter, "属性", InspectorColumn, InspectorDivider);
        timelinePane = new WorkspacePane(TimelineToggle, TimelinePane, TimelineSplitter, "时间轴", TimelineHeight, TimelineDivider);
        SizeChanged += (_, e) => inspectorPane.UseCompactLayout(e.NewSize.Width < 668);
        Map.PlanPlacement = (tool, gesture) => IsReadOnly ? null : PreviewPlacement(tool, gesture);
        Map.PlanMove = (gesture) => IsReadOnly ? null : PlanMove(gesture);
        Map.IsSelectionAt = IsSelectedAt;
        InitializeInteraction();
        InitializePlayback();
        InitializeToolMenu();
        InitializeToolPalettes();
        WorshipAppearance.SelectedIndex = 0;
        PauseDelay.TextChanged += (_, _) => { if (!updating) PendingChanged?.Invoke(this, EventArgs.Empty); };
        RefreshToolList();
        TimelineType.ItemsSource = new[] { "全部类型" }.Concat(CastleCatalog.Tools.Where(tool => tool.Kind is CastleToolKind.Building or CastleToolKind.Tiles or CastleToolKind.Stairs).Select(tool => tool.Group)).Append("其他建筑").Distinct().ToArray();
        TimelineType.SelectedIndex = 0;
    }

    internal void UseCompactLayout(bool compact)
    {
        timelinePane.UseCompactLayout(compact);
        ToolsHeading.Visibility = ActiveTool.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        SelectionScopeBox.Margin = new Thickness(0, compact ? 0 : 6, 0, 0);
        ToolSearchPanel.Margin = new Thickness(0, compact ? 3 : 7, 0, 0);
    }

    private void SelectionPanelSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (LocalCells is null) return;
        bool stacked = e.NewSize.Width < 240;
        Grid.SetRow(LocalCells, stacked ? 1 : 0); Grid.SetColumn(LocalCells, stacked ? 0 : 1);
        Grid.SetColumnSpan(LocalCells, stacked ? 2 : 1);
        Grid.SetColumnSpan(SelectionScopeBox, stacked ? 2 : 1);
        if (!compactToolFilters) LocalCells.Margin = new Thickness(stacked ? 0 : 8, 4, 0, 0);
    }

    private bool compactToolFilters;
    private void ToolPaneSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (ToolFiltersFlyout is null) return;
        bool compact = e.NewSize.Height < 220;
        if (compact == compactToolFilters) return;
        compactToolFilters = compact; ToolFiltersPopup.IsOpen = false;
        if (compact)
        {
            SelectionPanel.Children.Remove(LocalCells); ToolsHeader.Children.Remove(ToolSearchPanel); ToolsGrid.Children.Remove(ToolPage);
            ToolFiltersFlyout.Children.Add(LocalCells); ToolFiltersFlyout.Children.Add(ToolSearchPanel); ToolFiltersFlyout.Children.Add(ToolPage);
            LocalCells.Margin = new Thickness(0, 0, 0, 6);
        }
        else
        {
            ToolFiltersFlyout.Children.Clear();
            SelectionPanel.Children.Add(LocalCells); ToolsHeader.Children.Add(ToolSearchPanel); ToolsGrid.Children.Add(ToolPage);
            LocalCells.Margin = new Thickness(SelectionPanel.ActualWidth < 240 ? 0 : 8, 4, 0, 0);
        }
        ToolFiltersButton.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ToolFiltersClick(object sender, RoutedEventArgs e)
    {
        ToolFiltersPopup.IsOpen = !ToolFiltersPopup.IsOpen;
        if (ToolFiltersPopup.IsOpen) ToolSearch.Focus();
    }

    internal void SetArtwork(CastleArtwork? value)
    {
        artwork = value;
        Map.SetArtwork(value);
        bool available = value?.IsAvailable == true;
        ShowArtwork.IsEnabled = available;
        ArtworkSource.Text = available ? "素材读取自游戏本体" : "原版素材不可用，使用示意图";
        ArtworkSource.ToolTip = value?.GameDirectory;
        RefreshToolList();
        if (document is not null)
            UpdateView();
    }

    internal void SetLordFaction(int? faction)
    {
        lordUsesMosques = faction is 1 or 2 or 6 or 7;
        UpdateWorshipAppearance();
    }

    private void WorshipAppearanceChanged(object sender, SelectionChangedEventArgs e) => UpdateWorshipAppearance();

    private void UpdateWorshipAppearance()
    {
        bool next = WorshipAppearance.SelectedIndex switch { 1 => false, 2 => true, _ => lordUsesMosques };
        if (next == mosques)
            return;
        mosques = next;
        RefreshToolList();
        if (document is not null)
        {
            updating = true;
            try { RefreshTimeline(); }
            finally { updating = false; }
            SelectSteps(selection.ToArray(), stepIndex, selectedMarkers.ToArray());
        }
    }

    private void RefreshToolList()
    {
        int active = Map.Tool?.Id ?? 0;
        var items = CastleCatalog.Tools.Select(tool => new ToolItem(tool, toolSections[tool.Group], artwork, mosques)).Where(MatchesTool).OrderBy(item=>ToolPage?.SelectedIndex==2 ? Array.IndexOf(editorPreferences.Recent ?? [],item.Tool.Id) : ToolPage?.SelectedIndex==1 ? Array.IndexOf(editorPreferences.Favorites ?? [],item.Tool.Id) : 0).ToArray();
        var homeItems = items.Where(item => ToolPalettePlacement(item.Category.Title).Dock == BlueprintToolDock.Toolbox).ToArray();
        var view = new ListCollectionView(homeItems);
        if((ToolSearch?.Text.Trim().Length ?? 0)==0 && (ToolPage?.SelectedIndex ?? 0)==0) view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ToolItem.Category)));
        var tool = items.FirstOrDefault(item => item.Tool.Id == active);
        // A transient empty selection during an asset refresh is not a tool change.
        updatingTools = true;
        try
        {
            ToolList.ItemsSource = view;
            ToolList.SelectedItem = homeItems.FirstOrDefault(item => item.Tool.Id == active);
            RefreshToolPalettes(items, active);
        }
        finally { updatingTools = false; }
        if(tool is not null) UpdateSelectedTool(tool);
        if(ToolEmptyNote is not null) { ToolEmptyNote.Visibility=homeItems.Length==0 ? Visibility.Visible : Visibility.Collapsed; ToolEmptyNote.Text=items.Length > 0 ? "工具已移到画布侧栏或浮动面板。右键绘图工具按钮可恢复默认布局。" : (ToolSearch?.Text.Length ?? 0)>0 ? "未找到工具。" : (ToolPage?.SelectedIndex ?? 0)==1 ? "在工具上右键，可加入常用。" : "使用绘图工具后会显示在这里。"; }
    }

    private void SelectDefaultTool()
    {
        toolSections["编辑"].IsExpanded = true;
        UpdateSelectedTool(new ToolItem(CastleCatalog.Find(0)!,toolSections["编辑"],artwork,mosques));
        RefreshToolList();
    }

    public void ShowDocument(CastleDocument? value)
    {
        // A workspace save can rebind the same live document. Keep its view, tool and selection.
        if (ReferenceEquals(document, value)) return;
        ReadOnlyInteraction.SetIsReadOnly(this, value?.IsReadOnly == true);
        ToolsPane.IsEnabled = FloatingToolPalettes.IsEnabled = LeftToolDock.IsEnabled = RightToolDock.IsEnabled = value?.IsReadOnly != true;
        Map.MinimumZoom = value?.IsReadOnly == true ? 0.5 : 2;
        CanvasHeight.MinHeight = value?.IsReadOnly == true ? 80 : 160;
        CancelToolPaletteGesture();
        CancelOrderTarget();
        CancelPlacement();
        Map.CancelGesture();
        CancelTimelinePointer();
        filteredStage = null; stageSections.Clear();
        ClearTimelineFilters();
        ClearMergeAreas();
        if (document is not null) { document.Changed -= DocumentChanged; document.EditingStateChanged-=EditingStateChanged; }
        StopPlayback();
        document = value;
        statisticsFocusTimer?.Stop();
        CompareSaved.IsChecked = false; ComparisonPane.Visibility = Visibility.Collapsed; comparisonResult = null; ComparisonList.ItemsSource = null; Map.SetComparison(null);
        displayedContentVersion = -1;
        EmptyPane.Visibility = value is null ? Visibility.Visible : Visibility.Collapsed;
        EditorPane.Visibility = value is null ? Visibility.Collapsed : Visibility.Visible;
        selection.Clear(); partialCells.Clear(); selectionIdentities = null;
        selectedMarkers.Clear();
        markerIndex = null;
        if (value is null)
        {
            statistics = null; statisticsKey = null;
            steps = [];
            markers = [];
            occupancy.Clear();
            stepIndex = previewIndex = insertionAnchor = -1;
            return;
        }
        document!.Changed += DocumentChanged;
        document.EditingStateChanged+=EditingStateChanged;
        stepIndex = previewIndex = insertionAnchor = int.MaxValue;
        PauseDelay.Text = displayedDelay = "";
        SelectDefaultTool();
        RefreshDocument();
        int revision = ++viewRevision;
        Dispatcher.BeginInvoke(() => { if (revision == viewRevision && ReferenceEquals(document, value)) Map.Fit(); }, value.IsReadOnly ? DispatcherPriority.ContextIdle : DispatcherPriority.Loaded);
    }

    private void DocumentChanged(object? sender, EventArgs e)
    {
        StopPlayback();
        CancelOrderTarget();
        Map.CancelGesture();
        CancelTimelinePointer();
        ClearMergeAreas();
        RemapSelection();
        RefreshDocument();
        UpdateComparison();
        if (spatialDraft is not null) ShowSpatialDraft();
        if (brushDraft is not null) ShowBrushDraft([], null);
        if (pasteDraft is not null) ShowPasteDraft();
        if (transformDraft is not null) ShowTransformDraft();
    }

    public void Locate(string path)
    {
        if (path == "pauseDelayAmount")
        {
            InspectorTabs.SelectedIndex=0; inspectorPane.SetExpanded(true);
            ConstructionSection.IsExpanded = true;
            PauseDelay.Focus();
            return;
        }
        int left = path.IndexOf('['), right = path.IndexOf(']');
        if (left < 0 || right <= left || !int.TryParse(path.AsSpan(left + 1, right - left - 1), out int index) || index < 0)
            return;
        if (path.StartsWith("tools[", StringComparison.Ordinal))
            RevealTool(index);
        else if (path.StartsWith("frames[", StringComparison.Ordinal) && index < steps.Count)
        {
            timelinePane.SetExpanded(true);
            if (path.EndsWith(".shouldPause", StringComparison.Ordinal))
                ConstructionSection.IsExpanded = true;
            FocusStep(index);
        }
        else if (path.StartsWith("miscItems[", StringComparison.Ordinal) && index < markers.Count)
        {
            InspectorTabs.SelectedIndex=0; inspectorPane.SetExpanded(true);
            MarkersSection.IsExpanded = true;
            ShowMarkers.IsChecked = true;
            MarkerList.SelectedIndex = index;
            MarkerList.ScrollIntoView(MarkerList.SelectedItem);
        }
    }

    private void RefreshDocument()
    {
        if (document is null)
            return;
        if (displayedContentVersion == document.ContentVersion)
        {
            updating = true;
            try { RefreshStages(); RefreshTimeline(); DocumentName.Text = document.Title; }
            finally { updating = false; }
            bool following = suppressFollowSelection; suppressFollowSelection = true;
            try { SelectSteps(selection.ToArray(), stepIndex, selectedMarkers.ToArray()); }
            finally { suppressFollowSelection = following; }
            return;
        }
        displayedContentVersion = document.ContentVersion;
        updating = true;
        try
        {
            steps = document.Steps;
            statistics = new CastleStatistics(document);
            RefreshStages();
            pauseCount = steps.Count(step => step.Pause);
            bool invalidPauses = pauseCount > CastleDocument.MaxPauses ||
                steps.Skip(CastleDocument.LastPausableStep).Any(step => step.Pause);
            PauseCountLabel.Text = $"已设置 {pauseCount} / {CastleDocument.MaxPauses} 个暂停"
                + (invalidPauses ? " · 请取消超限暂停" : "");
            PauseCountLabel.Foreground = (Brush)FindResource(invalidPauses ? "Warning" : "Muted");
            canMerge = steps.Where(step => CastleCatalog.IsTileGroup(step.Type))
                .GroupBy(step => step.Type).Any(group => group.Skip(1).Any());
            markers = document.Markers;
            occupancy.Clear();
            for (int index = 0; index < steps.Count; index++)
            {
                CastleStep step = steps[index];
                foreach (int offset in step.Offsets.Where(offset => offset is >= 0 and <= 9999))
                    foreach (var tile in CastleCatalog.Footprint(step.Type, CastleCell.FromOffset(offset)))
                        occupancy[tile.Cell] = index;
            }

            DocumentName.Text = document.Title;
            string delay = document.PauseDelay?.ToString(CultureInfo.CurrentCulture) ?? "";
            if (displayedDelay != delay || PauseDelay.Text == displayedDelay)
                PauseDelay.Text = delay;
            displayedDelay = delay;
            RefreshTimeline();
            MarkerList.ItemsSource = markers.Select((item, index) => new MarkerRow(index, $"{CastleCatalog.Name(item.Type)}  {item.Number + 1}")).ToArray();
            selection.RemoveWhere(index => index >= steps.Count);
            selectedMarkers.RemoveWhere(index => index >= markers.Count);
            markerIndex = markerIndex < markers.Count ? markerIndex : null;
            stepIndex = Math.Clamp(stepIndex, -1, steps.Count - 1);
            previewIndex=Math.Clamp(previewIndex,-1,steps.Count-1); insertionAnchor=Math.Clamp(insertionAnchor,-1,steps.Count-1);
        }
        finally { updating = false; }
        SelectSteps(selection.ToArray(), stepIndex, selectedMarkers.ToArray());
    }

    private void RefreshTimeline()
    {
        var rows = steps.Select((step, index) =>
        {
            string cells = step.Offsets.Count > 1 ? $"{step.Offsets.Count} 格" : "";
            string note = step.Pause ? cells.Length > 0 ? $"暂停 · {cells}" : "暂停" : cells;
            return new StepRow(index, (index + 1).ToString("000", CultureInfo.InvariantCulture), CastleCatalog.Name(step.Type, mosques), note,
                document is not null && document.Stages.Count > 0 ? TimelineStage(index) : null);
        }).Where(MatchesTimeline).ToArray();
        var view = new ListCollectionView(rows);
        if (document is not null && document.Stages.Count > 0) view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(StepRow.Stage)));
        Timeline.ItemsSource = view;
    }

    private void SelectSteps(IEnumerable<int> indexes, int current, IEnumerable<int>? markerIndexes = null)
    {
        StopPlayback();
        var chosenSteps = indexes.Where(index => index >= 0 && index < steps.Count).Distinct().ToArray();
        updating = true;
        try
        {
            var visibleIndexes = Timeline.Items.OfType<StepRow>().Select(row => row.Index).ToHashSet();
            if (filteredStage is null && chosenSteps.Any(index => !visibleIndexes.Contains(index))) ClearTimelineFilters();
            selection.Clear();
            Timeline.SelectedItems.Clear();
            var rows = Timeline.Items.OfType<StepRow>().ToDictionary(row => row.Index);
            foreach (int index in chosenSteps)
            {
                selection.Add(index);
                if (rows.TryGetValue(index, out var row)) Timeline.SelectedItems.Add(row);
            }
            if(chosenSteps.Length>0 && !chosenSteps.Contains(current)) current=chosenSteps[^1];
            stepIndex = Math.Clamp(current, -1, steps.Count - 1);
            if(editorPreferences.FollowSelection && !suppressFollowSelection) previewIndex=insertionAnchor=stepIndex;
            if (stepIndex >= 0 && timelineScroll is null)
                timelineScroll = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                {
                    timelineScroll = null;
                    if (Timeline.Items.OfType<StepRow>().FirstOrDefault(row => row.Index == stepIndex) is { } row)
                        Timeline.ScrollIntoView(row);
                }));
            var chosenMarkers = (markerIndexes ?? (markerIndex is int marker ? new[] { marker } : [])).Where(index => index >= 0 && index < markers.Count).ToArray();
            selectedMarkers.Clear();
            selectedMarkers.UnionWith(chosenMarkers);
            markerIndex = selectedMarkers.Count == 1 && selection.Count == 0 ? selectedMarkers.Single() : null;
            MarkerList.SelectedItems.Clear();
            foreach (int index in selectedMarkers) MarkerList.SelectedItems.Add(MarkerList.Items[index]);
            UpdateDetails();
        }
        finally { updating = false; }
    }

    private void UpdateDetails()
    {
        string summary = selectedMarkers.Count > 0 && (selection.Count > 0 || selectedMarkers.Count > 1)
            ? $"已选 {selection.Count} 个步骤、{selectedMarkers.Count} 个标记" : markerIndex is int marker
            ? $"{CastleCatalog.Name(markers[marker].Type)} · 标记 {markers[marker].Number + 1}"
            : selection.Count > 1 ? $"已选 {selection.Count} 个步骤" : selection.Count == 1 && stepIndex >= 0
                ? $"{stepIndex + 1}. {CastleCatalog.Name(steps[stepIndex].Type, mosques)}" : "选择施工步骤或标记";
        RememberSelection();
        if (partialCells.Count > 0) summary = $"已选 {selection.Count - partialCells.Count} 个整步、{partialCells.Values.Sum(cells => cells.Count)} 个局部格子、{selectedMarkers.Count} 个标记";
        var listed = Timeline.Items.OfType<StepRow>().Select(row => row.Index).ToHashSet();
        int hidden = selection.Count(index => !listed.Contains(index));
        if (hidden > 0) summary += $" · 列表外 {hidden} 步";
        SelectionLabel.Text = summary + SelectionDimensions();
        UpdateStatistics();
        InsertionSummary.Text=InsertionDescription;
        bool allPaused = selection.Count > 0 && selection.All(index => steps[index].Pause);
        bool somePaused = selection.Any(index => steps[index].Pause);
        var pausePlan = document?.PreviewSetPauses(selection, !allPaused);
        PauseStep.IsEnabled = selection.Count > 0 && pausePlan?.CanApply == true;
        PauseStep.IsChecked = allPaused ? true : somePaused ? null : false;
        PauseStep.Content = selection.Count > 1 ? $"所选 {selection.Count} 步暂停" : "在此步暂停";
        PauseStep.ToolTip = pausePlan?.Problem ?? "为所选施工步骤设置或取消暂停；标记不参与。所有暂停共用全局时长。";
        TimelineTitle.Text = $"施工预览  {Math.Max(0, previewIndex + 1)} / {steps.Count}";
        UpdateView();
    }

    private void UpdateView()
    {
        UpdatePreviewCursor();
        UpdateSelectionPolicy();
        Map.SetGuides(document?.Guides ?? [], editorPreferences.ShowGuides);
        Map.SetLayers(ShowArtwork.IsChecked == true, ShowGrid.IsChecked == true, ShowFootprints.IsChecked == true, ShowLabels.IsChecked == true,
            mosques);
        Map.Show(steps, markers, previewIndex, ShowFuture.IsChecked == true, ShowMarkers.IsChecked == true,
            partialCells.Count == 0 ? selection : selection.Where(index => !partialCells.ContainsKey(index)).ToHashSet(), markerIndex, selectedMarkers);
        Map.SetPartialCells(partialCells.Count == 0 ? [] : partialCells.Values.SelectMany(cells => cells).ToArray());
        ZoomLabel.Text = $"{Map.Zoom:0.#} px";
        MapStatus.Text = hover is CastleCell cell ? $"X {cell.X:00}  ·  Y {cell.Y:00}" : "滚轮缩放 · 中键 / WASD 平移";
    }

    private void RequestNew(object sender, RoutedEventArgs e) => NewRequested?.Invoke(this, EventArgs.Empty);
    private void RequestSave(object sender, RoutedEventArgs e) => SaveRequested?.Invoke(this, e);

    internal void SetSaveLocation(string label, string destination)
    {
        SaveLocation.Text = label;
        SaveLocation.ToolTip = destination;
        SaveBlueprintButton.ToolTip = $"{label}（Ctrl+S）";
    }
    private void RequestOpen(object sender, RoutedEventArgs e) => OpenRequested?.Invoke(this, e);
    private void FitClick(object sender, RoutedEventArgs e) => Map.Fit(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
    private void ZoomInClick(object sender, RoutedEventArgs e) => Map.ZoomBy(1.2);
    private void ZoomOutClick(object sender, RoutedEventArgs e) => Map.ZoomBy(1 / 1.2);
    private void CanvasViewChanged(object? sender, EventArgs e) => ZoomLabel.Text = $"{Map.Zoom:0.#} px";

    private void KeepClick(object sender, RoutedEventArgs e)
    {
        var keep = steps.Select((step, index) => (step, index)).FirstOrDefault(item => item.step.Type == 61 && item.step.Offsets.Count > 0);
        if (keep.step is not null)
        {
            markerIndex = null;
            SelectSteps([keep.index], keep.index, []);
            FocusSelection();
        }
    }

    private void CellChanged(object? sender, CastleCell? cell)
    {
        hover = cell;
        if(orderSelection is not null)
        {
            if(cell is null) Map.CancelGesture();
            UpdateOrderTarget(cell,Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        }
        if (pasteDraft is not null) UpdatePasteTarget(cell);
        if (transformDraft is not null) UpdateTransformTarget(cell);
        MapStatus.Text = cell is CastleCell here ? $"X {here.X:00}  ·  Y {here.Y:00}" : "滚轮缩放 · 中键平移";
    }

    private void LayerChanged(object sender, RoutedEventArgs e)
    {
        if (document is null || updating)
            return;
        if (ReferenceEquals(sender, ShowMarkers) && ShowMarkers.IsChecked == false && selectedMarkers.Count > 0)
        {
            markerIndex = null;
            SelectSteps(selection.ToArray(), stepIndex);
        }
        else
            UpdateView();
    }

    private void ToolChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!updatingTools)
        { var item = (sender as ListBox)?.SelectedItem as ToolItem; if(item is null) return; UpdateSelectedTool(item); RememberTool(item); SyncToolSelections(); }
    }

    private void UpdateSelectedTool(ToolItem? item)
    {
        StopPlayback();
        if(orderSelection is not null && item?.Tool.Id!=Map.Tool?.Id) CancelOrderTarget();
        if (pasteDraft is not null && item?.Tool.Id != Map.Tool?.Id && !ResolveBrushDraft())
        {
            SyncToolSelections();
            return;
        }
        if (brushDraft is { } draft && (item is null || CastleCatalog.BrushType(item.Tool.Id) != draft.Type))
        {
            if (!ResolveBrushDraft())
            {
                SyncToolSelections();
                return;
            }
        }
        Map.Tool = item?.Tool;
        ActiveTool.Text = item is not null ? $"当前 · {item.Name}" : "";
        ActiveTool.ToolTip = item?.Help;
        Map.InvalidateVisual();
    }

    private void TimelineSelected(object sender, SelectionChangedEventArgs e)
    {
        if (!updating) StopPlayback();
        if(orderSelection is not null) return;
        if (updating || document is null)
            return;
        if (!ResolveBrushDraft()) { SelectSteps(selection.ToArray(), stepIndex, selectedMarkers.ToArray()); return; }
        updating = true;
        try
        {
            markerIndex = null;
            selectedMarkers.Clear();
            MarkerList.SelectedIndex = -1;
            partialCells.Clear();
            selection.Clear();
            selection.UnionWith(Timeline.SelectedItems.OfType<StepRow>().Select(row => row.Index));
            if (e.AddedItems.OfType<StepRow>().LastOrDefault() is { } latest)
                stepIndex = latest.Index;
            else if (!selection.Contains(stepIndex) && selection.Count > 0)
                stepIndex = selection.Max();
            if(editorPreferences.FollowSelection) previewIndex=insertionAnchor=stepIndex;
            UpdateDetails();
        }
        finally { updating = false; }
    }

    private void MarkerSelected(object sender, SelectionChangedEventArgs e)
    {
        if (!updating) StopPlayback();
        if (updating || document is null)
            return;
        if (!ResolveBrushDraft()) { SelectSteps(selection.ToArray(), stepIndex, selectedMarkers.ToArray()); return; }
        var chosen = MarkerList.SelectedItems.OfType<MarkerRow>().Select(row => row.Index).ToArray();
        markerIndex = chosen.Length == 1 ? chosen[0] : null;
        SelectSteps([], stepIndex, chosen);
        if (chosen.Length > 0 && markers[chosen[^1]].Offset is >= 0 and <= 9999)
            Map.CenterOn(CastleCell.FromOffset(markers[chosen[^1]].Offset));
    }

    private void FirstStepClick(object sender, RoutedEventArgs e) => Navigate(0);
    private void PreviousStepClick(object sender, RoutedEventArgs e) => Navigate(Math.Max(0, previewIndex - 1));
    private void NextStepClick(object sender, RoutedEventArgs e) => Navigate(Math.Min(steps.Count - 1, previewIndex + 1));
    private void LastStepClick(object sender, RoutedEventArgs e) => Navigate(steps.Count - 1);
    private void Navigate(int index)
    {
        if (!ResolveBrushDraft()) return;
        markerIndex = null;
        previewIndex=insertionAnchor=index;
        SelectSteps([index], index);
    }

    private void CanvasGesture(object? sender, CastleGesture gesture)
    {
        if (IsReadOnly)
        {
            if (gesture.Kind is null or CastleGestureKind.Click or CastleGestureKind.Marquee) SelectOnMap(gesture);
            return;
        }
        if (gesture.Kind == CastleGestureKind.Measure) return;
        if (spatialDraft is not null) { ShowSpatialDraft(); return; }
        if(orderSelection is not null)
        {
            if(gesture.Kind==CastleGestureKind.Click || gesture.Kind is null && gesture.Start==gesture.End)
                CommitOrderTarget(gesture.Start,(gesture.ReleaseModifiers ?? gesture.Modifiers).HasFlag(ModifierKeys.Shift));
            return;
        }
        if (document is null || !gesture.Start.IsInterior || Map.Tool is not { } tool)
            return;
        gesture = SnapCreationGesture(gesture, tool, gesture.Kind == CastleGestureKind.Move);
        if (pasteDraft is not null)
        {
            Run(() => { UpdatePasteTarget(gesture.End); CommitPasteDraft(); });
            return;
        }
        if (transformDraft is not null)
        {
            Run(() => { UpdateTransformTarget(gesture.End); CommitTransformDraft(); });
            return;
        }
        Run(() =>
        {
            switch (tool.Kind)
            {
                case CastleToolKind.Select: SelectOnMap(gesture); break;
                case CastleToolKind.Building or CastleToolKind.Tiles or CastleToolKind.Stairs or CastleToolKind.Marker:
                    PlaceNew(tool, gesture); break;
                case CastleToolKind.Delete or CastleToolKind.FloodDelete or CastleToolKind.DeleteMarker:
                    DeleteAt(tool.Kind, GestureHit(gesture));
                    break;
            }
        });
    }

    private void SelectOnMap(CastleGesture gesture)
    {
        if (!ResolveBrushDraft()) return;
        if (SelectLocal(gesture)) return;
        CastleCell start = gesture.Start;
        CastleCell end = gesture.End;
        bool control = gesture.Modifiers.HasFlag(ModifierKeys.Control);
        bool click = gesture.Kind==CastleGestureKind.Click || gesture.Kind is null && start==end;
        if (gesture.Kind==CastleGestureKind.Marquee || gesture.Kind is null && start != end && gesture.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            int left = Math.Min(start.X, end.X), right = Math.Max(start.X, end.X);
            int bottom = Math.Min(start.Y, end.Y), top = Math.Max(start.Y, end.Y);
            var area = new CastleCellBounds(Math.Max(left, CastleCell.First), Math.Max(bottom, CastleCell.First),
                Math.Min(right, CastleCell.Last), Math.Min(top, CastleCell.Last));
            if (area.Left > area.Right || area.Bottom > area.Top)
                return;
            if (!control)
                mergeAreas.Clear();
            if (!mergeAreas.Contains(area))
                mergeAreas.Add(area);
            SetMergeAreas();
            int[] range = steps.Select((step, index) => (step, index)).Where(item => IsStepShown(item.index) && Map.AllowsStep(item.index) &&
                item.step.Offsets.Any(offset => offset is >= 0 and <= 9999 && CastleCatalog.Footprint(item.step.Type, CastleCell.FromOffset(offset))
                    .Any(tile => !tile.Reserved && mergeAreas.Any(bounds => bounds.Contains(tile.Cell)))))
                .Select(item => item.index).ToArray();
            markerIndex = null;
            var inArea = ShowMarkers.IsChecked == true ? markers.Select((marker, index) => (marker, index))
                .Where(item => Map.AllowsMarker(item.index) && item.marker.Offset is >= 0 and <= 9999 && mergeAreas.Any(bounds => bounds.Contains(CastleCell.FromOffset(item.marker.Offset))))
                .Select(item => item.index).ToArray() : [];
            SelectSteps(control ? selection.Union(range).ToArray() : range,
                range.Length == 0 ? stepIndex : range.Max(), control ? selectedMarkers.Union(inArea).ToArray() : inArea);
            Message?.Invoke(this, $"已框选 {range.Length} 个完整步骤、{inArea.Length} 个标记。Ctrl+C 复制；Ctrl+Shift 拖动追加区域。墙组按整步复制。");
            return;
        }
        if (!control)
            ClearMergeAreas();
        var hit = GestureHit(gesture);
        int marker = hit.Marker;
        if (marker >= 0)
        {
            var chosen = selectedMarkers.Contains(marker) || control ? selectedMarkers.ToHashSet() : [];
            if (control && click && !chosen.Add(marker)) chosen.Remove(marker); else chosen.Add(marker);
            var chosenSteps = selectedMarkers.Contains(marker) || control ? selection.ToHashSet() : [];
            if (start != end) Translate(end.X - start.X, end.Y - start.Y, chosenSteps, chosen);
            markerIndex = chosen.Count == 1 && chosenSteps.Count == 0 ? chosen.Single() : null;
            SelectSteps(chosenSteps, stepIndex, chosen);
            return;
        }
        int index = hit.Step;
        if (index < 0)
        {
            if (click && Map.SelectionBlockReason(start) is { } reason) Message?.Invoke(this, reason);
            markerIndex = null;
            SelectSteps([], stepIndex);
            return;
        }
        var selected = SelectionForDrag(index, control, click);
        var withMarkers = selection.Contains(index) || control ? selectedMarkers.ToHashSet() : [];
        if (start != end && selected.Count > 0)
            Translate(end.X - start.X, end.Y - start.Y, selected, withMarkers);
        markerIndex = null;
        SelectSteps(selected, index, withMarkers);
    }

    private void DeleteAt(CastleToolKind kind, CastleHit hit)
    {
        CastleCell start = hit.Cell;
        int marker = hit.Marker;
        if (marker >= 0 && kind is CastleToolKind.Delete or CastleToolKind.DeleteMarker)
        {
            document!.DeleteMarker(marker);
            markerIndex = null;
            SelectSteps([], stepIndex);
            return;
        }
        int index = hit.Step;
        if (kind == CastleToolKind.DeleteMarker || index < 0)
            return;
        int type = steps[index].Type;
        if (kind == CastleToolKind.Delete)
        {
            document!.DeleteSteps(new HashSet<int> { index }, new HashSet<int> { start.Offset });
            return;
        }

        var visited = new HashSet<CastleCell> { start };
        var queue = new Queue<(CastleCell Cell, int Index)>();
        var remove = new HashSet<int>();
        queue.Enqueue((start, index));
        while (queue.TryDequeue(out var found))
        {
            remove.Add(found.Index);
            foreach (CastleCell next in CastleGeometry.Neighbors(found.Cell, diagonal: true))
                if (TryGetShownStep(next, out int adjacent) && steps[adjacent].Type == type && visited.Add(next))
                    queue.Enqueue((next, adjacent));
        }
        document!.DeleteSteps(remove, visited.Select(cell => cell.Offset).ToHashSet());
    }

    private bool IsStepShown(int index) => ShowFuture.IsChecked == true || index <= previewIndex;

    private bool TryGetShownStep(CastleCell cell, out int index)
    {
        if (!occupancy.TryGetValue(cell, out index))
            return false;
        if (IsStepShown(index))
            return true;

        for (index = previewIndex; index >= 0; index--)
        {
            CastleStep step = steps[index];
            if (step.Offsets.Any(offset => offset is >= 0 and <= 9999 && CastleCatalog.Footprint(step.Type, CastleCell.FromOffset(offset))
                .Any(tile => tile.Cell == cell)))
                return true;
        }
        return false;
    }

    private void PauseChanged(object sender, RoutedEventArgs e)
    {
        if (!updating && PauseStep.IsEnabled && document is not null && selection.Count > 0)
            Run(() =>
            {
                try { document.SetPauses(selection, !selection.All(index => steps[index].Pause)); }
                finally
                {
                    updating = true;
                    try { UpdateDetails(); }
                    finally { updating = false; }
                }
            });
    }

    private string? PauseAdditionBlock(int index) => index >= CastleDocument.LastPausableStep
        ? $"游戏只支持在前 {CastleDocument.LastPausableStep} 个步骤设置暂停。"
        : pauseCount >= CastleDocument.MaxPauses ? "暂停槽已满。请先取消一个已有暂停。" : null;

    public void ApplyPending()
    {
        if (IsReadOnly) return;
        if (document is null)
            return;
        string text = PauseDelay.Text.Trim();
        if (text == displayedDelay)
            return;
        if (!int.TryParse(text, out int delay) || delay is < 0 or > short.MaxValue)
            throw new FormatException("暂停时长需要 0 到 32767 之间的整数。");
        if (delay != document.PauseDelay)
            document.SetPauseDelay(delay);
    }

    private void SetDelayClick(object sender, RoutedEventArgs e) => Run(ApplyPending);
    private void PauseDelayKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            Run(ApplyPending);
        }
    }

    private void MoveStepEarlierClick(object sender, RoutedEventArgs e) => MoveSelectionAdjacent(false);
    private void MoveStepLaterClick(object sender, RoutedEventArgs e) => MoveSelectionAdjacent(true);
    private void Reorder(int from, int to)
    {
        if (document is null || from < 0 || to < 0 || to >= steps.Count)
            return;
        if ((from == 0 || to == 0) && steps[0].Type == 61)
        {
            Message?.Invoke(this, "主堡应保留为第一个施工步骤。");
            return;
        }
        Run(() =>
        {
            document.ReorderStep(from, to);
            Navigate(to);
        });
    }

    private void TimelineMouseDown(object sender, MouseButtonEventArgs e)
    {
        StopPlayback();
        timelineSelectionPointer=null;
        if(orderSelection is not null)
        {
            BeginTimelineOrderPointer(e.GetPosition(Timeline),TimelineRow(e.OriginalSource));
            UpdateOrderTargetIndex(TimelineRow(e.OriginalSource),Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
            e.Handled=true;
            return;
        }
        dragStart = e.GetPosition(Timeline);
        timelineDrag = TimelineRow(e.OriginalSource);
        if (timelineDrag is int row && selection.Count > 1 && selection.Contains(row) && Keyboard.Modifiers==ModifierKeys.None)
        {
            BeginTimelineSelectionPointer(dragStart,row);
            Timeline.Focus();
            e.Handled = true;
        }
    }

    private void TimelineMouseMove(object sender, MouseEventArgs e)
    {
        if (IsReadOnly) return;
        if (orderSelection is not null || e.LeftButton != MouseButtonState.Pressed || timelineDrag is not int from)
            return;
        Vector distance = e.GetPosition(Timeline) - dragStart;
        if (Math.Abs(distance.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(distance.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;
        timelineDrag = null;
        timelineSelectionPointer=null;
        var indexes = selection.Contains(from) ? selection.Order().ToArray() : [from];
        DragDrop.DoDragDrop(Timeline, new DataObject("NephrenCastleSteps", indexes), DragDropEffects.Move);
    }

    private void TimelineDrop(object sender, DragEventArgs e)
    {
        if (IsReadOnly) { e.Handled = true; return; }
        if (e.Data.GetData("NephrenCastleSteps") is int[] chosen && TimelineRow(e.OriginalSource) is int to)
        {
            var container = ItemsControl.ContainerFromElement(Timeline, e.OriginalSource as DependencyObject) as ListBoxItem;
            bool after = container is not null && e.GetPosition(container).Y >= container.ActualHeight / 2;
            Run(() => MoveSelectedSteps(chosen.ToHashSet(), to, after));
        }
    }

    private void TimelineDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && TimelineRow(e.OriginalSource) is int index)
        {
            e.Handled = true;
            FocusStep(index);
        }
    }

    private void TimelineKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && TimelineRow(e.OriginalSource) is int index)
        {
            e.Handled = true;
            FocusStep(index);
        }
    }

    private void FocusStep(int index)
    {
        Navigate(index);
        var step = steps[index];
        var cells = step.Offsets.Where(offset => offset is >= 0 and <= 9999)
            .SelectMany(offset => CastleCatalog.Footprint(step.Type, CastleCell.FromOffset(offset)))
            .Where(tile => !tile.Reserved).Select(tile => tile.Cell).ToArray();
        Map.CenterOnBounds(cells);
    }

    private int? TimelineRow(object origin) => origin is DependencyObject node &&
        ItemsControl.ContainerFromElement(Timeline, node) is ListBoxItem { Content: StepRow row } ? row.Index : null;

    private void DeleteSelectionClick(object sender, RoutedEventArgs e) => Run(DeleteSelection);
    private void DeleteSelection()
    {
        if (document is null)
            return;
        if (partialCells.Count > 0) { BeginSpatial(CastleSelectionEdit.Delete); return; }
        if (selection.Count + selectedMarkers.Count > 0)
        {
            var selected = selection.ToHashSet();
            var markerSet = selectedMarkers.ToHashSet();
            markerIndex = null;
            document.DeleteSelection(selected, markerSet);
            SelectSteps([], stepIndex);
        }
    }

    private void TranslateClick(object sender, RoutedEventArgs e)
    {
        var dialog = new TranslateWindow { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() == true)
            Run(() => Translate(dialog.Dx, dialog.Dy));
    }

    private void Translate(int dx, int dy, IReadOnlySet<int>? selected = null, IReadOnlySet<int>? markerSet = null)
    {
        if (partialCells.Count > 0 && selected is not null) { BeginSpatial(CastleSelectionEdit.Move, dx, dy); return; }
        if (selected is not null)
        {
            var stationary = OccupiedOutside(selected);
            foreach (int index in selected)
            {
                if (MoveFootprint(steps[index], dx, dy).Any(stationary.Contains))
                    throw new InvalidDataException("移动会与已有建筑或预留格重叠。");
            }
        }
        if (markerSet is not null)
        {
            foreach (int index in markerSet)
            {
                var marker = markers[index];
                var cell = CastleCell.FromOffset(marker.Offset);
                var next = new CastleCell(cell.X + dx, cell.Y + dy);
                if (markers.Where((_, other) => !markerSet.Contains(other)).Any(other => other.Type == marker.Type && other.Offset == next.Offset))
                    throw new InvalidDataException("移动后同类标记会重叠。");
            }
        }
        document?.Translate(dx, dy, selected, markerIndexes: markerSet);
    }

    private void MapKeyDown(object sender, KeyEventArgs e)
    {
        if (TryHandleNavigationKey(e.Key, Keyboard.Modifiers, e.OriginalSource as DependencyObject)) { e.Handled = true; return; }
        if (IsReadOnly && e.Key != Key.Escape) { e.Handled = true; return; }
        if (e.Key == Key.Enter && HasPlacementDraft)
            ConfirmPlacement();
        else if ((e.Key == Key.Escape && Map.CancelGesture()) || (HasPlacementDraft && e.Key is Key.Escape or Key.Delete))
            CancelPlacement();
        else if (e.Key == Key.Delete)
            Run(DeleteSelection);
        else if (e.Key == Key.Escape)
        {
            ClearMergeAreas();
            SelectDefaultTool();
            markerIndex = null;
            SelectSteps([], stepIndex);
        }
        else return;
        e.Handled = true;
    }

    private void Run(Action action)
    {
        StopPlayback();
        try { action(); }
        catch (Exception error) when (error is InvalidDataException or ArgumentException or FormatException or System.Runtime.InteropServices.ExternalException)
        {
            Message?.Invoke(this, error.Message);
        }
    }
}
