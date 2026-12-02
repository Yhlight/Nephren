using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Nephren.Core;

namespace Nephren.Desktop;

public sealed partial class CastleCanvas
{
    private sealed record NumberAnchor(CastleCell Cell, int Size, CastleCell[] Tiles, CastleCellBounds Bounds);
    private NumberAnchor?[] numberAnchors = [];
    private sealed record NumberGlyph(DrawingGroup Drawing, double Width);
    private readonly Dictionary<int, NumberGlyph> numberTexts = new();
    private double numberDpi;
    private DrawingGroup? numberLayer;
    private Point numberCenter;
    private double numberZoom;
    private Size numberSize;
    private int numberStep;
    private bool numberFuture;
    private HashSet<int> numberPriority = [];
    private readonly List<Rect> numberBadges = [];
    private sealed record NumberLayerCache(DrawingGroup Drawing, Point Center, double Zoom, Size Size, int Step, bool Future, HashSet<int> Priority, Rect[] Badges);
    private readonly List<NumberLayerCache> numberLayers = [];
    internal int LastStepNumberCount { get; private set; }
    private void PrepareStepNumbers(IReadOnlyList<CastleStep> values)
    {
        numberTexts.Clear();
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
        if (dpi != numberDpi) { numberTexts.Clear(); numberLayers.Clear(); numberLayer = null; numberDpi = dpi; }
        int hovered = hover is { } here && hoverBuildings.TryGetValue(here, out var hit) ? hit.Step : -1;
        var priority = selected.Where(index => index >= 0 && index < numberAnchors.Length).Append(hovered).Where(index => index >= 0).Distinct().ToArray();
        var prioritySet = priority.ToHashSet();
        var shift = new Vector((numberCenter.X - center.X) * cellSize, (center.Y - numberCenter.Y) * cellSize);
        if (numberLayer is null || Math.Abs(numberZoom - cellSize) > 1e-7 || numberSize != RenderSize || numberStep != stepIndex || numberFuture != showFuture ||
            !numberPriority.SetEquals(prioritySet) || Math.Abs(shift.X) > 48 || Math.Abs(shift.Y) > 48)
        {
            var cached = numberLayers.LastOrDefault(item => Math.Abs(item.Zoom - cellSize) <= 1e-7 && item.Size == RenderSize && item.Step == stepIndex &&
                item.Future == showFuture && item.Priority.SetEquals(prioritySet) && Math.Abs(item.Center.X - center.X) * cellSize <= 48 && Math.Abs(item.Center.Y - center.Y) * cellSize <= 48);
            if (cached is not null)
            {
                numberLayer = cached.Drawing; numberCenter = cached.Center; numberZoom = cached.Zoom; numberSize = cached.Size; numberStep = cached.Step; numberFuture = cached.Future; numberPriority = cached.Priority;
                numberBadges.Clear(); numberBadges.AddRange(cached.Badges);
                shift = new((numberCenter.X - center.X) * cellSize, (center.Y - numberCenter.Y) * cellSize);
            }
            else
            {
                numberBadges.Clear(); numberCenter = center; numberZoom = cellSize; numberSize = RenderSize; numberStep = stepIndex; numberFuture = showFuture; numberPriority = prioritySet;
                var layer = new DrawingGroup();
                using (var context = layer.Open()) BuildLayer(context, priority, prioritySet, dpi);
                layer.Freeze(); numberLayer = layer; shift = new();
                numberLayers.Add(new(layer, center, cellSize, RenderSize, stepIndex, showFuture, prioritySet, numberBadges.ToArray()));
                if (numberLayers.Count > 4) numberLayers.RemoveAt(0);
            }
        }
        drawing.PushTransform(new TranslateTransform(shift.X, shift.Y)); drawing.DrawDrawing(numberLayer); drawing.Pop();
        var viewport = new Rect(RenderSize);
        LastStepNumberCount = numberBadges.Count(badge => { badge.Offset(shift); return badge.IntersectsWith(viewport); });
    }

    private void BuildLayer(DrawingContext drawing, int[] priority, HashSet<int> prioritySet, double dpi)
    {
        var occupied = new HashSet<(int, int)>();
        // A small overscan keeps pan frames on a frozen drawing instead of repeating label layout.
        var visible = new Rect(-72, -72, ActualWidth + 144, ActualHeight + 144);
        foreach (int index in priority) Draw(index, true);
        for (int index = 0; index < numberAnchors.Length; index++) if (!prioritySet.Contains(index)) Draw(index, false);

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
            if (!numberTexts.TryGetValue(index, out var text))
            {
                var formatted = new FormattedText((index + 1).ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    Labels, 11, Brushes.White, dpi);
                var glyph = new DrawingGroup(); double width = formatted.Width + 8;
                using (var context = glyph.Open())
                {
                    context.DrawRoundedRectangle(Outside, null, new Rect(0, 0, width, 18), 3, 3);
                    context.DrawText(formatted, new Point(4, (18 - formatted.Height) / 2));
                }
                glyph.Freeze(); text = new(glyph, width);
                numberTexts[index] = text;
            }
            var badge = new Rect(position.X - text.Width / 2, position.Y - 9, text.Width, 18);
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
                drawing.PushOpacity(index > stepIndex ? 0.65 : 0.94);
                drawing.PushTransform(new TranslateTransform(rect.X, rect.Y)); drawing.DrawDrawing(text.Drawing); drawing.Pop();
                if (important) drawing.DrawRoundedRectangle(null, CursorOutline, rect, 3, 3);
                drawing.Pop(); numberBadges.Add(rect);
            }
        }
    }
}
