using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Nephren.Core;

namespace Nephren.Desktop;

public sealed partial class CastleCanvas
{
    private readonly Dictionary<int, double> numberWidths = [];
    private double numberWidthDpi;
    private double NumberWidth(int index, double dpi)
    {
        if (numberWidthDpi != dpi) { numberWidths.Clear(); numberWidthDpi = dpi; }
        int digits = (index + 1).ToString(CultureInfo.InvariantCulture).Length;
        if (!numberWidths.TryGetValue(digits, out double width))
        {
            width = new FormattedText(new string('8', digits), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Labels, 11, Brushes.White, dpi).Width + 8;
            numberWidths[digits] = width;
        }
        return width;
    }
    private sealed record NumberAnchor(CastleCell Cell, int Size, CastleCell[] Tiles, CastleCellBounds Bounds);
    private NumberAnchor?[] numberAnchors = [];
    private sealed record NumberGlyph(DrawingGroup Drawing, double Width);
    private readonly Dictionary<(int Index, bool Future), NumberGlyph> numberTexts = new();
    private readonly LinkedList<(int Index, bool Future)> numberTextOrder = new();
    private readonly Dictionary<(int Index,bool Future),LinkedListNode<(int Index,bool Future)>> numberTextNodes=[];
    private double numberDpi;
    private DrawingGroup? numberLayer;
    private Point numberCenter;
    private double numberZoom;
    private Size numberSize;
    private int numberStep;
    private bool numberFuture;
    private readonly List<Rect> numberBadges = [];
    private readonly Dictionary<int, Rect> numberPositions = [];
    private readonly Dictionary<int,DrawingGroup> numberPlacements=[];
    internal int NumberLayoutBuildCount { get; private set; }
    private sealed record NumberLayerCache(DrawingGroup Drawing, Point Center, double Zoom, Size Size, int Step, bool Future, Rect[] Badges, Dictionary<int,Rect> Positions, Dictionary<int,DrawingGroup> Placements)
    { internal int Phase { get; set; }=Step; }
    private readonly List<NumberLayerCache> numberLayers = [];
    internal int LastStepNumberCount { get; private set; }
    private void PrepareStepNumbers(IReadOnlyList<CastleStep> values)
    {
        numberTexts.Clear(); numberTextOrder.Clear(); numberTextNodes.Clear();
        numberLayer = null;
        numberLayers.Clear();
        numberAnchors = values.Select(step =>
        {
            var cells = step.Offsets.Where(offset => offset is >= 0 and <= 9999).Select(CastleCell.FromOffset).ToArray();
            if (cells.Length == 0) return null;
            int size = CastleCatalog.Find(step.Type) is { Kind: CastleToolKind.Building } building ? building.Size : 1;
            int left = cells.Min(cell => cell.X), right = cells.Max(cell => cell.X) + size - 1;
            int top = cells.Max(cell => cell.Y), bottom = cells.Min(cell => cell.Y) - size + 1;
            var center = new Point((left + right) / 2d, (top + bottom) / 2d);
            var anchor = cells.MinBy(cell => (new Point(cell.X, cell.Y) - center).LengthSquared);
            return new NumberAnchor(anchor, size, cells, new(left, bottom, right, top));
        }).ToArray();
    }
    private void DrawStepNumbers(DrawingContext drawing)
    {
        LastStepNumberCount = 0;
        if (!displayOptions.ShowStepNumbers) return;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (dpi != numberDpi) { numberTexts.Clear(); numberTextOrder.Clear(); numberTextNodes.Clear(); numberLayers.Clear(); numberLayer = null; numberDpi = dpi; }
        var shift = new Vector((numberCenter.X - center.X) * cellSize, (center.Y - numberCenter.Y) * cellSize);
        if (numberLayer is null || Math.Abs(numberZoom - cellSize) > 1e-7 || numberSize != RenderSize || !showFuture && numberStep != stepIndex || numberFuture != showFuture ||
            Math.Abs(shift.X) > 48 || Math.Abs(shift.Y) > 48)
        {
            var cached = numberLayers.LastOrDefault(item => Math.Abs(item.Zoom - cellSize) <= 1e-7 && item.Size == RenderSize && (showFuture || item.Phase == stepIndex) &&
                item.Future == showFuture && Math.Abs(item.Center.X - center.X) * cellSize <= 48 && Math.Abs(item.Center.Y - center.Y) * cellSize <= 48);
            if (cached is not null)
            {
                numberLayer = cached.Drawing; numberCenter = cached.Center; numberZoom = cached.Zoom; numberSize = cached.Size; numberStep = cached.Phase; numberFuture = cached.Future;
                numberBadges.Clear(); numberBadges.AddRange(cached.Badges); numberPositions.Clear(); foreach(var pair in cached.Positions) numberPositions[pair.Key]=pair.Value;
                numberPlacements.Clear(); foreach(var pair in cached.Placements) numberPlacements[pair.Key]=pair.Value;
                shift = new((numberCenter.X - center.X) * cellSize, (center.Y - numberCenter.Y) * cellSize);
            }
            else
            {
                numberBadges.Clear(); numberPositions.Clear(); numberPlacements.Clear(); numberCenter = center; numberZoom = cellSize; numberSize = RenderSize; numberStep = stepIndex; numberFuture = showFuture;
                var layer = new DrawingGroup();
                using (var context = layer.Open()) BuildLayer(context, dpi);
                numberLayer = layer; NumberLayoutBuildCount++; shift = new();
                numberLayers.Add(new(layer, center, cellSize, RenderSize, stepIndex, showFuture, numberBadges.ToArray(), new(numberPositions),new(numberPlacements)));
                if (numberLayers.Count > 4) numberLayers.RemoveAt(0);
            }
        }
        if(showFuture && numberStep!=stepIndex)
        {
            // Positions stay fixed when all steps are visible. Only recolor the steps crossing the preview boundary.
            for(int index=Math.Max(0,Math.Min(numberStep,stepIndex)+1);index<=Math.Max(numberStep,stepIndex);index++)
                if(numberPlacements.TryGetValue(index,out var placed)) placed.Children[0]=NumberText(index,dpi).Drawing;
            numberStep=stepIndex;
            var cached=numberLayers.FirstOrDefault(item=>ReferenceEquals(item.Drawing,numberLayer)); if(cached is not null) cached.Phase=stepIndex;
        }
        drawing.PushTransform(new TranslateTransform(shift.X, shift.Y)); drawing.DrawDrawing(numberLayer); drawing.Pop();
        var viewport = new Rect(RenderSize);
        LastStepNumberCount = numberBadges.Count(badge => { badge.Offset(shift); return badge.IntersectsWith(viewport); });
    }

    private void BuildLayer(DrawingContext drawing, double dpi)
    {
        var occupied = new HashSet<(int, int)>();
        // A small overscan keeps pan frames on a frozen drawing instead of repeating label layout.
        var visible = new Rect(-72, -72, ActualWidth + 144, ActualHeight + 144);
        for (int index = 0; index < numberAnchors.Length; index++) Draw(index, false);

        void Draw(int index, bool important)
        {
            if (index >= numberAnchors.Length || !showFuture && index > stepIndex || numberAnchors[index] is not { } anchor) return;
            var bounds = CellRect(new(anchor.Bounds.Left, anchor.Bounds.Top));
            bounds.Union(CellRect(new(anchor.Bounds.Right, anchor.Bounds.Bottom)));
            if (!bounds.IntersectsWith(visible)) return;
            var cell = CellRect(anchor.Cell);
            var position = new Point(cell.X + anchor.Size * cellSize / 2, cell.Y + anchor.Size * cellSize / 2);
            if (!visible.Contains(position))
            {
                Point? closest = null; double distance = double.MaxValue;
                foreach (var tile in anchor.Tiles)
                {
                    var rect = CellRect(tile); rect.Size = new Size(anchor.Size * cellSize, anchor.Size * cellSize); rect.Intersect(visible);
                    if (rect.IsEmpty || rect.Width <= 0 || rect.Height <= 0) continue;
                    var candidate = new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
                    double nextDistance = (candidate - new Point(ActualWidth / 2, ActualHeight / 2)).LengthSquared;
                    if (nextDistance < distance) { distance = nextDistance; closest = candidate; }
                }
                if (closest is not { } found) return;
                position = found;
            }
            double width = NumberWidth(index,dpi);
            var badge = new Rect(position.X - width / 2, position.Y - 9, width, 18);
            var choices = new[] { new Vector(0, 0), new Vector(0, -20), new Vector(0, 20), new Vector(badge.Width + 3, 0), new Vector(-badge.Width - 3, 0) };
            foreach (var shift in choices)
            {
                var candidate = badge; candidate.Offset(shift);
                if (!visible.Contains(candidate)) continue;
                int left = (int)Math.Floor(candidate.Left / 28), right = (int)Math.Floor(candidate.Right / 28);
                int top = (int)Math.Floor(candidate.Top / 20), bottom = (int)Math.Floor(candidate.Bottom / 20);
                bool free = true;
                for (int x = left; x <= right; x++) for (int y = top; y <= bottom; y++) if (occupied.Contains((x, y))) free = false;
                if (!free) continue;
                for (int x = left; x <= right; x++) for (int y = top; y <= bottom; y++) occupied.Add((x, y));
                Paint(candidate); return;
            }
            if (important) Paint(badge);
            void Paint(Rect rect)
            {
                var text = NumberText(index,dpi);
                var placed=new DrawingGroup {Transform=new TranslateTransform(rect.X,rect.Y)};
                placed.Children.Add(text.Drawing); numberPlacements[index]=placed; drawing.DrawDrawing(placed);
                if (important) drawing.DrawRoundedRectangle(null, CursorOutline, rect, 3, 3);
                numberBadges.Add(rect); numberPositions[index]=rect;
            }
        }
    }
    private NumberGlyph NumberText(int index,double dpi)
    {
        var key=(index,index>stepIndex);
        if(numberTexts.TryGetValue(key,out var cached))
        { var node=numberTextNodes[key]; numberTextOrder.Remove(node); numberTextOrder.AddLast(node); return cached; }
        var formatted=new FormattedText((index+1).ToString(CultureInfo.InvariantCulture),CultureInfo.InvariantCulture,FlowDirection.LeftToRight,
            Labels,11,key.Item2 ? MakeBrush("#A8B5B0") : Brushes.White,dpi);
        var group=new DrawingGroup(); double width=formatted.Width+8;
        using(var context=group.Open())
        {
            context.DrawRoundedRectangle(Outside,null,new Rect(0,0,width,18),3,3);
            context.DrawText(formatted,new Point(4,(18-formatted.Height)/2));
        }
        group.Freeze(); var glyph=new NumberGlyph(group,width);
        if(numberTexts.Count>=2048) { var oldest=numberTextOrder.First!.Value; numberTexts.Remove(oldest); numberTextNodes.Remove(oldest); numberTextOrder.RemoveFirst(); }
        numberTexts[key]=glyph; numberTextNodes[key]=numberTextOrder.AddLast(key); return glyph;
    }
    private void DrawImportantNumbers(DrawingContext drawing)
    {
        if(!displayOptions.ShowStepNumbers) return;
        double dpi=VisualTreeHelper.GetDpi(this).PixelsPerDip;
        foreach(int index in selected) Draw(index);
        if(hover is {} cell && HoverStepAt(cell) is >=0 and var hovered && !selected.Contains(hovered)) Draw(hovered);
        void Draw(int index)
        {
            if(index<0 || index>=numberAnchors.Length || !showFuture && index>stepIndex || numberAnchors[index] is not {} anchor) return;
            var shift=new Vector((numberCenter.X-center.X)*cellSize,(center.Y-numberCenter.Y)*cellSize);
            if(numberPositions.TryGetValue(index,out var existing))
            { existing.Offset(shift); drawing.DrawRoundedRectangle(null,CursorOutline,existing,3,3); return; }
            var viewport=new Rect(RenderSize); Rect? location=null;
            foreach(var tile in anchor.Tiles)
            {
                var bounds=CellRect(tile); bounds.Size=new Size(anchor.Size*cellSize,anchor.Size*cellSize); bounds.Intersect(viewport);
                if(!bounds.IsEmpty && bounds.Width>0 && bounds.Height>0) { location=bounds; break; }
            }
            if(location is not {} visible) return;
            var glyph=NumberText(index,dpi);
            var rect=new Rect(Math.Clamp(visible.X+(visible.Width-glyph.Width)/2,0,Math.Max(0,ActualWidth-glyph.Width)),
                Math.Clamp(visible.Y+(visible.Height-18)/2,0,Math.Max(0,ActualHeight-18)),glyph.Width,18);
            drawing.PushTransform(new TranslateTransform(rect.X,rect.Y)); drawing.DrawDrawing(glyph.Drawing); drawing.Pop();
            drawing.DrawRoundedRectangle(null,CursorOutline,rect,3,3); LastStepNumberCount++;
        }
    }

}
