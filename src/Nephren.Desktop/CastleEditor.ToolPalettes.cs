using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Nephren.Core;

namespace Nephren.Desktop;

public partial class CastleEditor
{
    private sealed record ToolPalette(Border Frame, ListBox List, TextBlock Empty, Button Collapse, Button Home, Thumb Resize, Thumb HeightResize, Grid ResizeArea);
    private readonly Dictionary<string, ToolPalette> toolPalettes = [];
    private string? paletteDragCategory;
    private Point paletteDragStart, paletteDragPoint;
    private bool paletteDragMoved;
    private Thumb? paletteGestureThumb;
    private BlueprintToolPalettePlacement? paletteResizeOriginal;
    private Point paletteResizePointer;
    private Rect paletteResizeBounds;
    private bool paletteResizeWidth;
    private bool HasToolPaletteGesture => paletteDragCategory is not null || paletteResizeOriginal is not null;

    private void InitializeToolPalettes()
    {
        ToolsToggle.ToolTip = "显示或隐藏工具列表。拖动分类标题可浮动、吸附工具栏；右键恢复默认布局。";
        ToolsToggle.ContextMenu = new ContextMenu();
        ToolsToggle.ContextMenuOpening += (_, _) =>
        {
            var menu = ToolsToggle.ContextMenu; menu.Items.Clear();
            ContextActions.Add(menu, "恢复默认工具布局", (_, _) => ResetToolPaletteLayout(),
                editorPreferences.ToolPalettes is { Length: > 0 });
        };
        PreviewKeyDown += (_, e) =>
        {
            if (!HasToolPaletteGesture) return;
            if (e.Key == Key.Escape) CancelToolPaletteGesture();
            e.Handled = true;
        };
        IsEnabledChanged += (_, _) => { if (!IsEnabled) CancelToolPaletteGesture(); };
    }

    private BlueprintToolPalettePlacement ToolPalettePlacement(string category) =>
        editorPreferences.ToolPalettes?.FirstOrDefault(item => item.Category == category) ?? new(category, BlueprintToolDock.Toolbox);

    private void SetToolPalettePlacement(BlueprintToolPalettePlacement placement)
    {
        if (!toolSections.ContainsKey(placement.Category)) return;
        var next = (editorPreferences.ToolPalettes ?? []).Where(item => item.Category != placement.Category).ToList();
        if (placement.Dock != BlueprintToolDock.Toolbox) next.Add(placement);
        var preferences = editorPreferences with { ToolPalettes = next.ToArray() };
        preferences.Validate();
        editorPreferences = preferences;
        RefreshToolList();
    }

    private void ResetToolPaletteLayout()
    {
        CancelToolPaletteGesture();
        editorPreferences = editorPreferences with { ToolPalettes = [] };
        RefreshToolList();
        toolsPane.SetExpanded(true);
    }

    private ToolPalette CreateToolPalette(string category)
    {
        var header = new Thumb { Tag = category, Style = (Style)FindResource("ToolPaletteGrip") };
        header.ToolTip = category + " · 拖动标题可浮动或吸附到画布左右侧。右键选择位置，Esc 取消拖动。";
        AutomationProperties.SetName(header, "移动工具栏 · " + category);
        header.DragStarted += ToolPaletteDragStarted; header.DragDelta += ToolPaletteDragDelta; header.DragCompleted += ToolPaletteDragCompleted;
        header.PreviewMouseRightButtonDown += ToolPaletteRightDown; header.PreviewMouseRightButtonUp += ToolPaletteRightUp;
        var collapse = new Button { Content = "−", Padding = new Thickness(4, 0, 4, 0), MinHeight = 23, Width = 23, MinWidth = 23,
            ToolTip = "收起或展开此工具栏" };
        collapse.Click += (_, _) => ToggleToolPalette(category);
        var home = new Button { Content = "↩", Padding = new Thickness(4, 0, 4, 0), MinHeight = 23, Width = 23, MinWidth = 23,
            ToolTip = "放回左侧工具列表" };
        home.Click += (_, _) => SetToolPalettePlacement(ToolPalettePlacement(category) with { Dock = BlueprintToolDock.Toolbox });
        AutomationProperties.SetName(collapse, "收起或展开 · " + category);
        AutomationProperties.SetName(home, "工具归位 · " + category);
        var title = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(home, Dock.Right); title.Children.Add(home);
        DockPanel.SetDock(collapse, Dock.Right); title.Children.Add(collapse); title.Children.Add(header);
        var list = new ListBox { Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            ItemTemplate = ToolList.ItemTemplate, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Auto);
        AutomationProperties.SetName(list, category + "绘图工具");
        list.SelectionChanged += ToolChanged;
        list.PreviewMouseLeftButtonDown += ToolDragMouseDown; list.PreviewMouseMove += ToolDragMouseMove;
        AttachToolMenu(list);
        var empty = new TextBlock { Text = "没有匹配的工具", Margin = new Thickness(6), TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)FindResource("Muted"), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        var body = new Grid(); body.Children.Add(list); body.Children.Add(empty);
        var resize = CreateToolPaletteResize(category, true);
        var heightResize = CreateToolPaletteResize(category, false);
        var resizeArea = new Grid(); resizeArea.ColumnDefinitions.Add(new()); resizeArea.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        resizeArea.Children.Add(heightResize); Grid.SetColumn(resize, 1); resizeArea.Children.Add(resize);
        var grid = new Grid();
        grid.RowDefinitions.Add(new() { Height = GridLength.Auto }); grid.RowDefinitions.Add(new()); grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        grid.Children.Add(title); Grid.SetRow(body, 1); grid.Children.Add(body); Grid.SetRow(resizeArea, 2); grid.Children.Add(resizeArea);
        var frame = new Border { Child = grid, Padding = new Thickness(3), Margin = new Thickness(2), CornerRadius = new CornerRadius(5),
            Background = (Brush)FindResource("Surface"), BorderBrush = (Brush)FindResource("Border"), BorderThickness = new Thickness(1) };
        frame.PreviewMouseDown += (_, _) => { if (frame.Parent == FloatingToolPalettes) Panel.SetZIndex(frame, ++paletteZIndex); };
        return new(frame, list, empty, collapse, home, resize, heightResize, resizeArea);
    }
    private int paletteZIndex;

    private void RefreshToolPalettes(ToolItem[] items, int active)
    {
        var placements = editorPreferences.ToolPalettes ?? [];
        foreach (string category in toolPalettes.Keys.Where(category => !placements.Any(item => item.Category == category && item.Dock != BlueprintToolDock.Toolbox)).ToArray())
        {
            RemovePaletteParent(toolPalettes[category].Frame); toolPalettes.Remove(category);
        }
        foreach (var placement in placements.Where(item => item.Dock != BlueprintToolDock.Toolbox))
        {
            if (!toolPalettes.TryGetValue(placement.Category, out var palette))
                toolPalettes[placement.Category] = palette = CreateToolPalette(placement.Category);
            var source = items.Where(item => item.Category.Title == placement.Category).ToArray();
            palette.List.ItemsSource = source; palette.List.SelectedItem = source.FirstOrDefault(item => item.Tool.Id == active);
            palette.Empty.Visibility = source.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            Panel host = placement.Dock switch { BlueprintToolDock.Left => LeftToolPalettes, BlueprintToolDock.Right => RightToolPalettes, _ => FloatingToolPalettes };
            if (!ReferenceEquals(palette.Frame.Parent, host)) { RemovePaletteParent(palette.Frame); host.Children.Add(palette.Frame); }
        }
        LayoutToolPalettes();
    }
    private static void RemovePaletteParent(FrameworkElement frame) { if (frame.Parent is Panel panel) panel.Children.Remove(frame); }
    private void ToolPaletteWorkspaceSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (paletteResizeOriginal is not null) CancelToolPaletteGesture();
        LayoutToolPalettes();
    }
    private void LayoutToolPalettes()
    {
        if (CanvasWorkspace is null || FloatingToolPalettes is null || LeftToolDock is null) return;
        double width = Math.Max(0, CanvasWorkspace.ActualWidth), height = Math.Max(0, CanvasWorkspace.ActualHeight - 33);
        double dockWidth = Math.Min(210, Math.Max(60, width * .23));
        LeftToolDock.Width = RightToolDock.Width = dockWidth;
        LeftToolDock.Visibility = !focusMode && LeftToolPalettes.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RightToolDock.Visibility = !focusMode && RightToolPalettes.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        FloatingToolPalettes.Visibility = focusMode ? Visibility.Collapsed : Visibility.Visible;
        foreach (var (category, palette) in toolPalettes)
        {
            var placement = ToolPalettePlacement(category); bool floating = placement.Dock == BlueprintToolDock.Floating;
            palette.Frame.Width = floating ? Math.Min(placement.Width, Math.Max(0, FloatingPaletteArea().Width - 4)) : Math.Max(0, dockWidth - 4);
            palette.Frame.Height = placement.Collapsed ? 36 : Math.Min(placement.Height, Math.Max(36, height - 4));
            palette.List.Visibility = placement.Collapsed ? Visibility.Collapsed : Visibility.Visible;
            palette.Empty.Visibility = !placement.Collapsed && palette.List.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            palette.Collapse.Content = placement.Collapsed ? "+" : "−";
            palette.ResizeArea.Visibility = floating && !placement.Collapsed ? Visibility.Visible : Visibility.Collapsed;
            palette.Home.Visibility = floating ? Visibility.Visible : Visibility.Collapsed;
            if (!floating) continue;
            var rect = FloatingPaletteBounds(placement);
            Canvas.SetLeft(palette.Frame, rect.X); Canvas.SetTop(palette.Frame, rect.Y);
        }
    }
    // Normalized positions remain reachable after resizing, DPI changes, and moving to the other host.
    private static Rect ToolPaletteBounds(BlueprintToolPalettePlacement placement, double width, double height)
    {
        double w = Math.Min(placement.Width + 4, Math.Max(0, width)), h = Math.Min(placement.Collapsed ? 40 : placement.Height + 4, Math.Max(0, height));
        return new(Math.Max(0, width - w) * placement.X, Math.Max(0, height - h) * placement.Y, w, h);
    }
    private Rect FloatingPaletteArea()
    {
        double left = LeftToolDock.Visibility == Visibility.Visible ? LeftToolDock.Width : 0;
        double right = RightToolDock.Visibility == Visibility.Visible ? RightToolDock.Width : 0;
        return new(left, 0, Math.Max(0, CanvasWorkspace.ActualWidth - left - right), Math.Max(0, CanvasWorkspace.ActualHeight - 33));
    }
    private Rect FloatingPaletteBounds(BlueprintToolPalettePlacement placement)
    {
        var area = FloatingPaletteArea(); var bounds = ToolPaletteBounds(placement, area.Width, area.Height);
        bounds.Offset(area.Left, area.Top); return bounds;
    }
    private void ToggleToolPalette(string category)
    {
        var placement = ToolPalettePlacement(category);
        if (placement.Dock == BlueprintToolDock.Toolbox) toolSections[category].IsExpanded = !toolSections[category].IsExpanded;
        else SetToolPalettePlacement(placement with { Collapsed = !placement.Collapsed });
    }

    private void ToolPaletteRightDown(object sender, MouseButtonEventArgs e) => e.Handled = true;
    private void ToolPaletteRightUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (sender is not Thumb { Tag: string category } header || HasToolPaletteGesture || OperationWindow.IsBusy ||
            !WorkspaceMessageBox.CanInteractWith(Window.GetWindow(this))) return;
        var menu = new ContextMenu { PlacementTarget = header };
        PopulateToolPalettePositions(menu, category);
        menu.IsOpen = true;
    }
    private void PopulateToolPalettePositions(ItemsControl menu, string category)
    {
        void Add(string label, BlueprintToolDock dock)
        {
            var item = new MenuItem { Header = label, IsCheckable = true, IsChecked = ToolPalettePlacement(category).Dock == dock };
            item.Click += (_, _) => SetToolPalettePlacement(ToolPalettePlacement(category) with { Dock = dock }); menu.Items.Add(item);
        }
        Add("浮动工具栏", BlueprintToolDock.Floating); Add("吸附画布左侧", BlueprintToolDock.Left);
        Add("吸附画布右侧", BlueprintToolDock.Right); Add("放回工具列表", BlueprintToolDock.Toolbox);
    }
    private void ToolPaletteDragStarted(object sender, DragStartedEventArgs e)
    {
        if (sender is not Thumb { Tag: string category } thumb) return;
        if (HasToolPaletteGesture || document is null || OperationWindow.IsBusy) { thumb.CancelDrag(); return; }
        paletteGestureThumb = thumb;
        BeginToolPaletteDrag(category, Mouse.GetPosition(CanvasWorkspace));
        e.Handled = true;
    }
    private void BeginToolPaletteDrag(string category, Point start)
    {
        paletteDragCategory = category; paletteDragStart = paletteDragPoint = start; paletteDragMoved = false;
        StopPlayback(); Map.EndSpacePan(); draggedTool = null;
    }
    private void ToolPaletteDragDelta(object sender, DragDeltaEventArgs e)
    {
        PreviewToolPaletteDrag(Mouse.GetPosition(CanvasWorkspace)); e.Handled = true;
    }
    private bool OverToolList(Point point)
    {
        if (!ToolList.IsVisible) return false;
        Point local = CanvasWorkspace.TranslatePoint(point, ToolList);
        return new Rect(ToolList.RenderSize).Contains(local);
    }
    private BlueprintToolPalettePlacement PaletteDropPlacement(string category, Point point)
    {
        var placement = ToolPalettePlacement(category);
        if (OverToolList(point)) return placement with { Dock = BlueprintToolDock.Toolbox };
        double width = CanvasWorkspace.ActualWidth, height = Math.Max(0, CanvasWorkspace.ActualHeight - 33);
        const double snap = 36;
        if (point.Y >= -snap && point.Y <= height + snap)
        {
            if (point.X <= snap && point.X >= -snap) return placement with { Dock = BlueprintToolDock.Left };
            if (point.X >= width - snap && point.X <= width + snap) return placement with { Dock = BlueprintToolDock.Right };
        }
        var area = FloatingPaletteArea(); var bounds = ToolPaletteBounds(placement with { X = 0, Y = 0 }, area.Width, area.Height);
        return placement with { Dock = BlueprintToolDock.Floating,
            X = Math.Clamp((point.X - area.Left - Math.Min(60, bounds.Width / 2)) / Math.Max(1, area.Width - bounds.Width), 0, 1),
            Y = Math.Clamp((point.Y - 14) / Math.Max(1, area.Height - bounds.Height), 0, 1) };
    }
    private void PreviewToolPaletteDrag(Point point)
    {
        if (paletteDragCategory is not { } category) return;
        paletteDragPoint = point;
        paletteDragMoved |= (point - paletteDragStart).Length >= SystemParameters.MinimumHorizontalDragDistance;
        if (!paletteDragMoved) return;
        var placement = PaletteDropPlacement(category, point);
        double width = CanvasWorkspace.ActualWidth, height = Math.Max(0, CanvasWorkspace.ActualHeight - 33);
        Rect bounds = placement.Dock switch
        {
            BlueprintToolDock.Left => new(0, 0, LeftToolDock.Width, height),
            BlueprintToolDock.Right => new(Math.Max(0, width - RightToolDock.Width), 0, RightToolDock.Width, height),
            BlueprintToolDock.Toolbox => new(0, 0, Math.Min(width, 180), Math.Min(height, 44)),
            _ => FloatingPaletteBounds(placement)
        };
        string label = placement.Dock switch { BlueprintToolDock.Left => "吸附左侧", BlueprintToolDock.Right => "吸附右侧", BlueprintToolDock.Toolbox => "放回工具列表", _ => category + " · 浮动" };
        ToolPaletteOverlay.Children.Clear();
        var hint = new Border { Width = bounds.Width, Height = bounds.Height, BorderThickness = new Thickness(2),
            BorderBrush = (Brush)FindResource("Accent"), Background = new SolidColorBrush(Color.FromArgb(70, 212, 178, 113)), CornerRadius = new CornerRadius(5),
            Child = new TextBlock { Text = label, Margin = new Thickness(6), TextWrapping = TextWrapping.Wrap, Foreground = (Brush)FindResource("Text") } };
        Canvas.SetLeft(hint, bounds.X); Canvas.SetTop(hint, bounds.Y); ToolPaletteOverlay.Children.Add(hint);
    }
    private void ToolPaletteDragCompleted(object sender, DragCompletedEventArgs e)
    {
        CompleteToolPaletteDrag(e.Canceled); e.Handled = true;
    }
    private void CompleteToolPaletteDrag(bool canceled)
    {
        string? category = paletteDragCategory; bool moved = paletteDragMoved;
        var placement = category is not null && moved && !canceled ? PaletteDropPlacement(category, paletteDragPoint) : null;
        paletteDragCategory = null; paletteGestureThumb = null; ToolPaletteOverlay.Children.Clear();
        if (placement is not null) SetToolPalettePlacement(placement);
        else if (category is not null && !canceled && !moved) ToggleToolPalette(category);
    }
    private Thumb CreateToolPaletteResize(string category, bool width)
    {
        var grip = new Thumb { Style = (Style)FindResource(width ? "ToolPaletteCornerGrip" : "ToolPaletteHeightGrip"),
            ToolTip = width ? "拖动右下角调整工具栏宽度和高度；Esc 取消" : "上下拖动调整工具栏高度；Esc 取消" };
        AutomationProperties.SetName(grip, (width ? "调整工具栏宽高 · " : "调整工具栏高度 · ") + category);
        grip.DragStarted += (_, e) =>
        {
            if (BeginToolPaletteResize(category, width, Mouse.GetPosition(CanvasWorkspace))) paletteGestureThumb = grip;
            else grip.CancelDrag();
            e.Handled = true;
        };
        grip.DragDelta += (_, e) => { UpdateToolPaletteResize(Mouse.GetPosition(CanvasWorkspace)); e.Handled = true; };
        grip.DragCompleted += (_, e) => { CompleteToolPaletteResize(e.Canceled); e.Handled = true; };
        return grip;
    }
    private bool BeginToolPaletteResize(string category, bool width, Point pointer)
    {
        if (HasToolPaletteGesture || OperationWindow.IsBusy || !IsEnabled) return false;
        var placement = ToolPalettePlacement(category);
        if (placement.Dock != BlueprintToolDock.Floating || placement.Collapsed) return false;
        paletteResizeOriginal = placement; paletteResizePointer = pointer; paletteResizeWidth = width;
        paletteResizeBounds = FloatingPaletteBounds(placement);
        StopPlayback(); Map.EndSpacePan(); return true;
    }
    private void UpdateToolPaletteResize(Point pointer)
    {
        if (paletteResizeOriginal is not { } original) return;
        // Thumb deltas use the grip's changing local coordinates. Measure the total pointer
        // displacement in the stable workspace instead, always against the original bounds.
        Vector delta = pointer - paletteResizePointer; var area = FloatingPaletteArea();
        double maxWidth = Math.Max(120, Math.Min(1000, area.Right - paletteResizeBounds.Left - 4));
        double maxHeight = Math.Max(72, Math.Min(2000, area.Bottom - paletteResizeBounds.Top - 4));
        double width = paletteResizeWidth ? Math.Clamp(paletteResizeBounds.Width - 4 + delta.X, 120, maxWidth) : original.Width;
        double height = Math.Clamp(paletteResizeBounds.Height - 4 + delta.Y, 72, maxHeight);
        double freeX = Math.Max(0, area.Width - Math.Min(width + 4, area.Width));
        double freeY = Math.Max(0, area.Height - Math.Min(height + 4, area.Height));
        var resized = original with { Width = width, Height = height,
            X = freeX > 0 ? Math.Clamp((paletteResizeBounds.Left - area.Left) / freeX, 0, 1) : 0,
            Y = freeY > 0 ? Math.Clamp((paletteResizeBounds.Top - area.Top) / freeY, 0, 1) : 0 };
        // Keep the top-left corner fixed while resizing and retain pointer capture by updating
        // only the existing frame. Refreshing the tool sources here would replace its controls.
        editorPreferences = editorPreferences with { ToolPalettes = (editorPreferences.ToolPalettes ?? []).Select(item => item.Category == original.Category ? resized : item).ToArray() };
        LayoutToolPalettes();
    }
    private void CompleteToolPaletteResize(bool canceled)
    {
        var original = paletteResizeOriginal;
        if (original is null) return;
        paletteResizeOriginal = null; paletteGestureThumb = null;
        if (canceled) RestorePaletteResize(original);
    }
    private void RestorePaletteResize(BlueprintToolPalettePlacement original)
    {
        editorPreferences = editorPreferences with { ToolPalettes = (editorPreferences.ToolPalettes ?? []).Select(item => item.Category == original.Category ? original : item).ToArray() };
        LayoutToolPalettes();
    }
    private void CancelToolPaletteGesture()
    {
        var thumb = paletteGestureThumb;
        CompleteToolPaletteResize(true); CompleteToolPaletteDrag(true);
        thumb?.CancelDrag();
    }

    private IEnumerable<ListBox> ToolLists() => new[] { ToolList }.Concat(toolPalettes.Values.Select(palette => palette.List));
    private void SyncToolSelections()
    {
        updatingTools = true;
        try { foreach (var list in ToolLists()) list.SelectedItem = list.Items.OfType<ToolItem>().FirstOrDefault(item => item.Tool.Id == Map.Tool?.Id); }
        finally { updatingTools = false; }
    }
}
