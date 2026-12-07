using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Nephren.Core;

namespace Nephren.Desktop;

public enum CastleGestureKind { Click, Marquee, Move, Draw, Measure }

public sealed class CastleGesture(CastleCell start, IReadOnlyList<CastleCell> cells, ModifierKeys modifiers, CastleGestureKind? kind = null) : EventArgs
{
    public CastleGestureKind? Kind { get; } = kind;
    public CastleCell Start { get; } = start;
    public IReadOnlyList<CastleCell> Cells { get; } = cells;
    public CastleCell End => Cells[^1];
    public ModifierKeys Modifiers { get; } = modifiers;
    internal CastleHit? StartHit { get; init; }
    internal ModifierKeys? ReleaseModifiers { get; set; }
    internal bool SnapNormalized { get; init; }
}

public sealed partial class CastleCanvas : FrameworkElement
{
    private static readonly Brush Outside = MakeBrush("#14191D");
    private static readonly Brush Ground = MakeBrush("#253333");
    private static readonly Brush Reserved = MakeBrush("#3A4949");
    private static readonly Brush Footprint = MakeBrush("#48687968");
    private static readonly Brush FootprintHatch = CreateFootprintHatch();
    private static readonly Brush Future = MakeBrush("#3A4546");
    private static readonly Brush MarkerBrush = MakeBrush("#E2A866");
    private static readonly Brush MarkerText = MakeBrush("#191B19");
    private static readonly Brush Selected = MakeBrush("#F4D093");
    private static readonly Brush SelectionFill = MakeBrush("#28F4D093");
    private static readonly Brush ConflictFill = MakeBrush("#64DB675F");
    private static readonly Pen FineGrid = MakePen("#304040", 1);
    private static readonly Pen MajorGrid = MakePen("#3F5150", 1);
    private static readonly Pen Outline = MakePen("#162322", 1);
    private static readonly Pen SelectionOutline = MakePen("#F4D093", 2);
    private static readonly Pen CursorOutline = MakePen("#BBD7CB", 1.25);
    private static readonly Pen ConflictOutline = MakePen("#FF9D91", 1.4);
    private static readonly Typeface Labels = new("Segoe UI");
    private static readonly Dictionary<string, Brush> Colors = new()
    {
        ["城堡"] = MakeBrush("#A5957B"), ["城门与吊桥"] = MakeBrush("#B8A584"),
        ["军事建筑"] = MakeBrush("#A47871"), ["工业"] = MakeBrush("#527C88"),
        ["食物"] = MakeBrush("#859363"), ["城镇"] = MakeBrush("#6D8B9A"),
        ["有益装饰"] = MakeBrush("#9B8264"), ["有害设施"] = MakeBrush("#8A717D")
    };
    private double cellSize = 10;
    private Point center = new(50, 50);
    private Point? panStart;
    private Point panCenter;
    private CastleCell? hover;
    private CastleCell? dragStart;
    private ModifierKeys dragModifiers;
    private Point pointerStart;
    private bool passedDragThreshold, spacePan;
    private CastleGestureKind pointerKind;
    private CastleHit pointerHit;
    internal Func<CastleHit,bool>? IsSelectionAt { get; set; }
    private readonly List<CastleCell> dragCells = [];
    private IReadOnlyList<CastleStep> steps = [];
    private IReadOnlyList<CastleMarker> markers = [];
    private IReadOnlySet<int> selected = new HashSet<int>();
    private int? selectedMarker;
    private IReadOnlySet<int> selectedMarkers = new HashSet<int>();
    private bool pasteMode;
    private int stepIndex;
    private bool showFuture;
    private bool showMarkers;
    private bool showArtwork = true;
    private bool showGrid = true;
    private bool showFootprints = true;
    private bool showLabels = true;
    private bool mosques;
    private CastleArtwork? artwork;
    private CastlePlacement? stagedPlacement;
    private CastlePlacement? dropPlacement;
    private IReadOnlyList<int> mergePreview = [];
    private IReadOnlyList<CastleCellBounds> mergeAreas = [];

    internal Func<CastleTool, CastleGesture, CastlePlacement?>? PlanPlacement { get; set; }
    internal Func<CastleGesture, CastlePlacement?>? PlanMove { get; set; }
    internal CastleCell GetCell(Point point) => CellAt(point);
    internal void SetPasteMode(bool value)
    {
        pasteMode = value;
        if (value) ClearMarkerHover();
        InvalidateVisual();
    }

    internal void SetDropPlacement(CastlePlacement? value)
    {
        dropPlacement = value;
        InvalidateVisual();
    }

    internal void SetMergePreview(IReadOnlyList<int> offsets)
    {
        mergePreview = offsets;
        InvalidateVisual();
    }

    internal void SetMergeAreas(IReadOnlyList<CastleCellBounds> areas)
    {
        mergeAreas = areas;
        InvalidateVisual();
    }

    internal void SetStagedPlacement(CastlePlacement? value)
    {
        stagedPlacement = value;
        InvalidateVisual();
    }

    public CastleCanvas()
    {
        Focusable = true;
        ClipToBounds = true;
        Cursor = Cursors.Cross;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        System.Windows.Automation.AutomationProperties.SetName(this, "城堡画布");
        markerHoverDelay.Tick += ShowMarkerHover;
        IsVisibleChanged += (_, _) => { ClearMarkerHover(); StopKeyboardPan(); };
        InitializeKeyboardPan();
        InitializeDrawingLayers();
    }

    public CastleTool? Tool { get; set; }
    public event EventHandler<CastleGesture>? Gesture;
    public event EventHandler<CastleCell?>? CellChanged;
    public event EventHandler? ViewChanged;

    public double Zoom => cellSize;
    internal double MinimumZoom { get; set; } = 2;
    internal (double Zoom, double X, double Y) CaptureViewport() => (cellSize, center.X, center.Y);
    internal void RestoreViewport(double zoom, double x, double y)
    {
        if (!double.IsFinite(zoom) || !double.IsFinite(x) || !double.IsFinite(y)) return;
        cellSize = Math.Clamp(zoom, MinimumZoom, 40);
        center = new Point(Math.Clamp(x, -20, 120), Math.Clamp(y, -20, 120));
        RefreshView();
    }
    internal bool IsDragging => dragStart is not null || panStart is not null;

    internal void SetArtwork(CastleArtwork? value)
    {
        InvalidateScene();
        artwork = value;
        ClearMarkerHover();
        InvalidateVisual();
    }

    internal void SetLayers(bool renderArtwork, bool grid, bool footprints, bool labels, bool mosqueAppearance)
    {
        if (showArtwork != renderArtwork || showGrid != grid || showFootprints != footprints || showLabels != labels || mosques != mosqueAppearance) InvalidateScene();
        if (showArtwork != renderArtwork || mosques != mosqueAppearance)
            ClearMarkerHover();
        showArtwork = renderArtwork;
        showGrid = grid;
        showFootprints = footprints;
        showLabels = labels;
        mosques = mosqueAppearance;
    }

    public void Show(IReadOnlyList<CastleStep> value, IReadOnlyList<CastleMarker> markerValues, int step,
        bool future, bool markersVisible, IReadOnlySet<int> selection, int? marker, IReadOnlySet<int>? markerSelection = null)
    {
        bool contentChanged=!ReferenceEquals(steps,value), visibilityChanged=showFuture!=future;
        if (contentChanged || !ReferenceEquals(markers, markerValues) || visibilityChanged || showMarkers != markersVisible) InvalidateScene();
        if (contentChanged) { PrepareStepNumbers(value); BuildHitIndex(value); hasTileSteps=value.Any(item=>IsTileLayerType(item.Type)); }
        if (!ReferenceEquals(steps, value) || stepIndex != step || showFuture != future)
        {
            int firstFuture = Math.Clamp(step, -1, value.Count - 1) + 1;
            bool tilesChanged=contentChanged || visibilityChanged || value.Skip(Math.Max(0,Math.Min(stepIndex,step)+1)).Take(Math.Abs(step-stepIndex)).Any(item=>IsTileLayerType(item.Type) || IsWallSupport(item.Type));
            if(tilesChanged)
            {
                builtTiles = hasTileSteps ? CollectTiles(value.Take(firstFuture)) : [];
                futureTiles = hasTileSteps && future ? CollectTiles(value.Skip(firstFuture).Reverse()) : [];
            }
            IndexHoverBuildings(value, firstFuture, future,contentChanged || visibilityChanged);
        }
        if (!ReferenceEquals(markers, markerValues) || showMarkers != markersVisible)
            ClearMarkerHover();
        steps = value;
        markers = markerValues;
        stepIndex = step;
        showFuture = future;
        showMarkers = markersVisible;
        selected = selection;
        selectedMarker = marker;
        selectedMarkers = markerSelection ?? new HashSet<int>();
        InvalidateVisual();
    }

    public void Fit(bool entireGrid = false)
    {
        if (ActualWidth < 50 || ActualHeight < 50)
            return;
        var cells = steps.SelectMany(step => step.Offsets.Where(offset => offset is >= 0 and <= 9999)
                .SelectMany(offset => CastleCatalog.Footprint(step.Type, CastleCell.FromOffset(offset)).Select(tile => tile.Cell)))
            .Concat(markers.Where(marker => marker.Offset is >= 0 and <= 9999).Select(marker => CastleCell.FromOffset(marker.Offset)))
            .Where(cell => cell.IsInterior).ToList();
        if (entireGrid || cells.Count == 0)
        {
            center = new Point(CastleCell.GridSize / 2d, CastleCell.GridSize / 2d);
            cellSize = Math.Clamp((Math.Min(ActualWidth, ActualHeight) - 30) / (CastleCell.Last - CastleCell.First + 1), MinimumZoom, 40);
        }
        else
        {
            int minX = cells.Min(cell => cell.X), maxX = cells.Max(cell => cell.X);
            int minY = cells.Min(cell => cell.Y), maxY = cells.Max(cell => cell.Y);
            double width = Math.Max(24, maxX - minX + 9);
            double height = Math.Max(24, maxY - minY + 9);
            center = new Point((maxX + minX + 1) / 2d, (maxY + minY + 1) / 2d);
            cellSize = Math.Clamp(Math.Min(ActualWidth / width, ActualHeight / height), MinimumZoom, 40);
        }
        RefreshView();
    }

    public void CenterOn(CastleCell cell)
    {
        center = new Point(cell.X + 0.5, cell.Y + 0.5);
        RefreshView();
    }

    internal void CenterOnBounds(IEnumerable<CastleCell> cells)
    {
        var points = cells.ToArray();
        if (points.Length == 0) return;
        center = new Point((points.Min(cell => cell.X) + points.Max(cell => cell.X) + 1) / 2d,
            (points.Min(cell => cell.Y) + points.Max(cell => cell.Y) + 1) / 2d);
        RefreshView();
    }

    public void ZoomBy(double factor) => ZoomAt(factor, new Point(ActualWidth / 2, ActualHeight / 2));

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        drawing.DrawRectangle(Brushes.Transparent,null,new Rect(RenderSize));
        UpdateDrawingLayers();
    }

    internal void DrawSnapshot(DrawingContext drawing)
    {
        drawing.DrawRectangle(Outside, null, new Rect(RenderSize));
        int first = CastleCell.First, edge = CastleCell.Last + 1;
        var map = new Rect(Project(first, edge), Project(edge, first));
        drawing.PushClip(new RectangleGeometry(map));
        DrawCachedScene(drawing);
        DrawComparison(drawing);
        DrawGuides(drawing);
        DrawStepNumbers(drawing);
        DrawImportantNumbers(drawing);
        DrawOrderTarget(drawing);
        DrawSnapHint(drawing);
        DrawEditingIndicators(drawing);
        DrawPreview(drawing);
        foreach (var area in mergeAreas)
        {
            Rect bounds = CellRect(new CastleCell(area.Left, area.Bottom));
            bounds.Union(CellRect(new CastleCell(area.Right, area.Top)));
            drawing.DrawRectangle(null, CursorOutline, bounds);
        }
        foreach (int offset in mergePreview)
            drawing.DrawRectangle(SelectionFill, SelectionOutline, CellRect(CastleCell.FromOffset(offset)));
        drawing.Pop();
        drawing.DrawRectangle(null, MajorGrid, map);
    }

    private void DrawSceneContent(DrawingContext drawing)
    {
        int first = CastleCell.First, edge = CastleCell.Last + 1;
        var map = new Rect(Project(first, edge), Project(edge, first));
        drawing.PushClip(new RectangleGeometry(map));
        drawing.DrawRectangle(Ground, null, map);
        if (showArtwork && artwork?.Ground is { } ground)
        {
            var tile = new ImageBrush(ground)
            {
                Viewport = new Rect(map.TopLeft, new Size(cellSize * 3, cellSize * 3)),
                ViewportUnits = BrushMappingMode.Absolute,
                TileMode = TileMode.Tile,
                Stretch = Stretch.UniformToFill,
                Opacity = 0.75
            };
            drawing.DrawRectangle(tile, null, map);
        }
        if (showGrid)
            for (int index = first + 1; index < edge; index++)
            {
                if (cellSize < 4 && index % 10 != 0)
                    continue;
                Pen pen = index % 10 == 0 ? MajorGrid : FineGrid;
                drawing.DrawLine(pen, Project(index, first), Project(index, edge));
                drawing.DrawLine(pen, Project(first, index), Project(edge, index));
            }

        var layers=recordingLayers!;
        layers.Phase=Math.Clamp(stepIndex,-1,steps.Count-1); layers.Built=builtTiles; layers.Future=futureTiles;
        if (showFuture)
        {
            using(var context=layers.FutureTiles.Open()) DrawTileLayer(context, futureTiles, opacity: 0.32, adjoining: builtTiles);
            drawing.DrawDrawing(layers.FutureTiles);
            for (int index = steps.Count - 1; index > stepIndex; index--)
                if (HasStepDrawing(index)) layers.FutureSteps.Children.Add(SceneStep(index,true));
            drawing.DrawDrawing(layers.FutureSteps);
        }
        using(var context=layers.BuiltTiles.Open()) DrawTileLayer(context,builtTiles);
        drawing.DrawDrawing(layers.BuiltTiles);
        for (int index = 0; index <= stepIndex && index < steps.Count; index++)
            if (HasStepDrawing(index)) layers.BuiltSteps.Children.Add(SceneStep(index,false));
        drawing.DrawDrawing(layers.BuiltSteps);
        if (showMarkers)
        {
            for (int index = 0; index < markers.Count; index++)
                if (index != selectedMarker)
                    DrawMarker(drawing, markers[index], highlight: selectedMarkers.Contains(index));
            if (selectedMarker is int marker && marker < markers.Count)
                DrawMarker(drawing, markers[marker], highlight: true);
        }
        drawing.Pop();
    }

    private void DrawStep(DrawingContext drawing, CastleStep step, Brush? faded, bool highlight)
    {
        CastleTool? tool = CastleCatalog.Find(step.Type);
        Brush fill = faded ?? Colors.GetValueOrDefault(tool?.Group ?? "") ?? Colors["城堡"];
        bool building = tool?.Kind == CastleToolKind.Building;
        bool drawnAsTile = IsTileLayerType(step.Type);
        if (drawnAsTile && !highlight)
            return;
        var sprite = building && showArtwork ? artwork?.Get(CastleToolKind.Building, step.Type, mosques) : null;
        var viewport = SceneViewport;
        foreach (int offset in step.Offsets.Where(offset => offset is >= 0 and <= 9999))
        {
            CastleCell cell = CastleCell.FromOffset(offset);
            Rect rect = CellRect(cell);
            if (building)
            {
                double width = tool!.Size * cellSize;
                var buildingRect = new Rect(rect.TopLeft, new Size(width, width));
                if (showFootprints)
                    DrawReservedAreas(drawing, cell, step.Type, viewport, faded is not null);
                if (!buildingRect.IntersectsWith(viewport))
                    continue;
                if (sprite is null)
                {
                    drawing.DrawRoundedRectangle(fill, highlight ? SelectionOutline : Outline, buildingRect, 2, 2);
                    if (showFootprints) drawing.DrawRoundedRectangle(WorldFootprintHatch, null, buildingRect, 2, 2);
                }
                else
                {
                    if (showFootprints || highlight)
                    {
                        drawing.DrawRoundedRectangle(Footprint, null, buildingRect, 2, 2);
                        drawing.DrawRoundedRectangle(showFootprints ? WorldFootprintHatch : null, highlight ? SelectionOutline : Outline, buildingRect, 2, 2);
                    }
                    drawing.PushOpacity(faded is null ? 1 : 0.36);
                    DrawArtwork(drawing, sprite, buildingRect);
                    drawing.Pop();
                }
                if (showLabels && faded is null && width >= 29 && sprite is null)
                    DrawText(drawing, ShortBuildingName(step.Type), buildingRect, MarkerText, Math.Clamp(cellSize + 2, 9, 12));
                else if (showLabels && faded is null && sprite is not null && width >= 40)
                {
                    var label = new Rect(buildingRect.X, buildingRect.Bottom - 14, width, 14);
                    drawing.DrawRoundedRectangle(Outside, null, label, 2, 2);
                    DrawText(drawing, ShortBuildingName(step.Type), label, Selected, 10);
                }
            }
            else if (rect.IntersectsWith(viewport))
            {
                if (drawnAsTile)
                    drawing.DrawRectangle(null, SelectionOutline, rect);
                else
                    drawing.DrawRectangle(highlight ? Selected : fill, cellSize >= 6 ? Outline : null, rect);
            }
        }
    }

    private void DrawMarker(DrawingContext drawing, CastleMarker marker, bool highlight)
    {
        if (marker.Offset is < 0 or > 9999)
            return;
        Rect cell = CellRect(CastleCell.FromOffset(marker.Offset));
        Point point = new(cell.Left + cell.Width / 2, cell.Top + cell.Height / 2);
        var sprite = showArtwork && cellSize >= 8 ? artwork?.Get(CastleToolKind.Marker, marker.Type) : null;
        if (sprite is not null)
        {
            double width = Math.Clamp(cellSize, 14, 34) * displayOptions.MarkerScale;
            var icon = new Rect(point.X - width / 2, point.Y - width / 2, width, width);
            drawing.DrawRoundedRectangle(Outside, highlight ? SelectionOutline : Outline, icon, 3, 3);
            DrawArtwork(drawing, sprite, icon);
            if (width >= 18)
            {
                var badge = new Rect(icon.Right - 11, icon.Bottom - 11, 12, 12);
                drawing.DrawRoundedRectangle(Selected, null, badge, 2, 2);
                DrawText(drawing, (marker.Number + 1).ToString(CultureInfo.InvariantCulture), badge, MarkerText, 8);
            }
            return;
        }
        double size = Math.Clamp(cellSize * 0.52, 2.5, 10) * displayOptions.MarkerScale;
        drawing.DrawEllipse(highlight ? Selected : MarkerBrush, highlight ? SelectionOutline : Outline, point, size, size);
        if (size >= 6)
            DrawText(drawing, (marker.Number + 1).ToString(CultureInfo.InvariantCulture),
                new Rect(point.X - size, point.Y - size, 2 * size, 2 * size), MarkerText, Math.Min(size + 3, 10));
    }

    private static void DrawArtwork(DrawingContext drawing, System.Windows.Media.Imaging.BitmapSource image, Rect bounds)
    {
        double scale = 0.92 * Math.Min(bounds.Width / image.PixelWidth, bounds.Height / image.PixelHeight);
        double width = image.PixelWidth * scale, height = image.PixelHeight * scale;
        drawing.DrawImage(image, new Rect(bounds.X + (bounds.Width - width) / 2, bounds.Y + (bounds.Height - height) / 2, width, height));
    }

    private void DrawPreview(DrawingContext drawing)
    {
        if (pointerKind == CastleGestureKind.Measure && dragStart is { } measureStart) { DrawMeasurement(drawing, measureStart, dragCells[^1]); return; }
        if (pasteMode)
        {
            if (stagedPlacement is { } pasted) DrawPlacement(drawing, pasted);
            return;
        }
        if (dropPlacement is { } drop)
        {
            DrawPlacement(drawing, drop);
            return;
        }
        if (stagedPlacement is { } staged && dragStart is null)
        {
            DrawPlacement(drawing, staged);
            return;
        }
        if (panStart is not null)
            return;
        if (Tool?.Kind == CastleToolKind.Select && dragStart is { IsInterior: true } selectionStart &&
            passedDragThreshold && pointerKind==CastleGestureKind.Marquee)
        {
            Rect bounds = CellRect(selectionStart);
            bounds.Union(CellRect(dragCells[^1]));
            drawing.DrawRectangle(SelectionFill, SelectionOutline, bounds);
            return;
        }
        if (Tool?.Kind == CastleToolKind.Select && passedDragThreshold && pointerKind==CastleGestureKind.Move && dragStart is { IsInterior: true } source && dragCells[^1] != source &&
            PlanMove?.Invoke(new CastleGesture(source, dragCells, dragModifiers, CastleGestureKind.Move) { StartHit = pointerHit }) is { } movement)
        {
            DrawPlacement(drawing, movement);
            return;
        }
        if (Tool is { } tool && (dragStart ?? hover) is { IsInterior: true } start)
        {
            var gesture = new CastleGesture(start, dragStart is null ? [start] : dragCells, Keyboard.Modifiers);
            if (PlanPlacement?.Invoke(tool, gesture) is { } placement)
            {
                DrawPlacement(drawing, placement);
                return;
            }
        }
        if (hover is not { IsInterior: true } cell)
            return;
        drawing.DrawRectangle(null, CursorOutline, CellRect(cell));
    }

    private void DrawPlacement(DrawingContext drawing, CastlePlacement placement)
    {
        if (placement.Steps is { Count: > 0 } steps)
        {
            DrawTileLayer(drawing, CollectTiles(steps), opacity: 0.66, adjoining: builtTiles);
            foreach (var step in steps)
            {
                if (!showArtwork || CastleCatalog.Find(step.Type) is not { Kind: CastleToolKind.Building } tool ||
                    artwork?.Get(tool.Kind, tool.Id, mosques) is not { } picture)
                    continue;
                foreach (int offset in step.Offsets.Where(offset => offset is >= 0 and <= 9999))
                {
                    var box = new Rect(CellRect(CastleCell.FromOffset(offset)).TopLeft, new Size(tool.Size * cellSize, tool.Size * cellSize));
                    drawing.PushOpacity(0.55);
                    DrawArtwork(drawing, picture, box);
                    drawing.Pop();
                }
            }
        }
        foreach (CastleCell cell in placement.Cells)
            drawing.DrawRectangle(SelectionFill, CursorOutline, CellRect(cell));
        foreach (CastleCell cell in placement.Conflicts)
            drawing.DrawRectangle(ConflictFill, ConflictOutline, CellRect(cell));
        if (placement.Markers is { } previewMarkers)
            foreach (var marker in previewMarkers) DrawMarker(drawing, marker, highlight: true);
    }

    private void DrawText(DrawingContext drawing, string text, Rect rect, Brush brush, double size)
    {
        DrawCachedText(drawing,text,rect,brush,size);
    }

    private string ShortBuildingName(int id) => id switch
    {
        61 => "主堡", 77 => "市场", 82 => "长矛", 85 => "皮革", 88 => "工程",
        89 => "地道", 312 => "战犬", 325 or 327 => "池塘", _ => CastleCatalog.Name(id, mosques)
    };

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        ClearMarkerHover();
        Focus();
        var point = e.GetPosition(this);
        if (e.ChangedButton == MouseButton.Middle || e.ChangedButton == MouseButton.Left && spacePan)
        {
            panStart = point;
            panCenter = center;
            Cursor = Cursors.SizeAll;
        }
        else if (e.ChangedButton == MouseButton.Left)
        {
            BeginPointerGesture(point,Keyboard.Modifiers);
        }
        else
            return;
        CaptureMouse();
        e.Handled = true;
        InvalidateVisual();
    }

    internal bool CancelGesture()
    {
        SetSnapHint(null, null);
        if (dragStart is null && panStart is null && !pasteMode)
            return false;
        ReleaseMouseCapture(); dragStart=null; dragCells.Clear(); panStart=null; passedDragThreshold=false; InvalidateVisual();
        return true;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (dragStart is not null && e.Key is Key.LeftShift or Key.RightShift)
            InvalidateVisual();
    }

    protected override void OnPreviewKeyUp(KeyEventArgs e)
    {
        base.OnPreviewKeyUp(e);
        EndKeyboardPan(e.Key);
        if (dragStart is not null && e.Key is Key.LeftShift or Key.RightShift)
            InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Point point = e.GetPosition(this);
        if (panStart is { } start)
        {
            center = new Point(Math.Clamp(panCenter.X - (point.X - start.X) / cellSize, -20, 120),
                Math.Clamp(panCenter.Y + (point.Y - start.Y) / cellSize, -20, 120));
            InvalidateVisual();
            return;
        }
        CastleCell cell = CellAt(point);
        bool wasDragging=passedDragThreshold; TrackPointerGesture(point);
        if(!wasDragging && passedDragThreshold) InvalidateVisual();
        if (dragStart is null && !spacePan)
            UpdateMarkerHover(cell);
        if (hover == cell)
            return;
        hover = cell;
        CellChanged?.Invoke(this, cell.IsInterior ? cell : null);
        InvalidateVisual();
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.ChangedButton == MouseButton.Left && dragStart is CastleCell start)
        {
            var gesture = FinishPointerGesture(e.GetPosition(this));
            gesture.ReleaseModifiers = Keyboard.Modifiers;
            ReleaseMouseCapture();
            Gesture?.Invoke(this, gesture);
        }
        else if (panStart is not null && e.ChangedButton is MouseButton.Middle or MouseButton.Left)
            ReleaseMouseCapture();
        else
            return;
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        passedDragThreshold=false;
        dragStart = null;
        dragCells.Clear();
        panStart = null;
        Cursor = spacePan ? Cursors.Hand : Cursors.Cross;
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        ClearMarkerHover();
        hover = null;
        CellChanged?.Invoke(this, null);
        InvalidateVisual();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        ZoomAt(Math.Pow(1.16, e.Delta / 120d), e.GetPosition(this));
        e.Handled = true;
    }

    private void ZoomAt(double factor, Point point)
    {
        Vector relative = point - new Point(ActualWidth / 2, ActualHeight / 2);
        double old = cellSize;
        cellSize = Math.Clamp(cellSize * factor, MinimumZoom, 40);
        double delta = 1 / old - 1 / cellSize;
        center = new Point(center.X + relative.X * delta, center.Y - relative.Y * delta);
        RefreshView();
    }

    private void RefreshView()
    {
        ClearMarkerHover();
        if (IsMouseOver && dragStart is null && panStart is null)
        {
            hover = CellAt(Mouse.GetPosition(this));
            CellChanged?.Invoke(this, hover.Value.IsInterior ? hover : null);
        }
        InvalidateVisual();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    private Point Project(double x, double y) => new(ActualWidth / 2 + (x - center.X) * cellSize, ActualHeight / 2 - (y - center.Y) * cellSize);
    internal Rect CellRect(CastleCell cell) => new(Project(cell.X, cell.Y + 1), new Size(cellSize, cellSize));
    private CastleCell CellAt(Point point) => new((int)Math.Floor(center.X + (point.X - ActualWidth / 2) / cellSize),
        (int)Math.Floor(center.Y - (point.Y - ActualHeight / 2) / cellSize));

    private static Brush MakeBrush(string color)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(color)!;
        brush.Freeze();
        return brush;
    }

    private static Pen MakePen(string color, double width)
    {
        var pen = new Pen(MakeBrush(color), width);
        pen.Freeze();
        return pen;
    }
}
