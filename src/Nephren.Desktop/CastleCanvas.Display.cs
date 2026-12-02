using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Nephren.Core;

namespace Nephren.Desktop;

public sealed partial class CastleCanvas
{
    private BlueprintDisplayOptions displayOptions = new();
    private static readonly Brush OrderTint = MakeBrush("#6DD6E4");
    private static readonly Brush OrderBadge = MakeBrush("#10262F");
    private static readonly Brush OrderText = MakeBrush("#F1FCFF");
    private readonly Dictionary<BitmapSource, ImageBrush> orderMasks = [];

    internal void SetDisplayOptions(BlueprintDisplayOptions options)
    {
        options.Validate(); displayOptions = options; ClearMarkerHover(); InvalidateVisual();
    }

    private Rect MarkerBounds(CastleMarker marker)
    {
        Rect cell = CellRect(CastleCell.FromOffset(marker.Offset));
        bool sprite = showArtwork && cellSize >= 8 && artwork?.Get(CastleToolKind.Marker, marker.Type) is not null;
        double width = (sprite ? Math.Clamp(cellSize, 14, 34) : 2 * Math.Clamp(cellSize * 0.52, 2.5, 10)) * displayOptions.MarkerScale;
        return new Rect(cell.X + (cell.Width - width) / 2, cell.Y + (cell.Height - width) / 2, width, width);
    }

    private void DrawConstructionOrder(DrawingContext drawing)
    {
        var viewport = new Rect(RenderSize);
        var badges = new List<(Rect Bounds, int Step, bool Future)>();
        int firstFuture = Math.Clamp(stepIndex + 1, 0, steps.Count);
        var order = (showFuture ? Enumerable.Range(firstFuture, steps.Count - firstFuture).Reverse() : []).Concat(Enumerable.Range(0, firstFuture));
        foreach (int index in order)
        {
            bool later = index > stepIndex;
            if (later && !showFuture) continue;
            var step = steps[index]; var tool = CastleCatalog.Find(step.Type);
            if (tool is null) continue;
            var cells = step.Offsets.Where(offset => offset is >= 0 and <= 9999).Select(CastleCell.FromOffset).ToArray();
            if (cells.Length == 0) continue;
            bool building = tool.Kind == CastleToolKind.Building;
            Rect? groupBadge = null;
            foreach (var cell in cells)
            {
                Rect bounds = CellRect(cell);
                if (building) bounds.Size = new Size(tool.Size * cellSize, tool.Size * cellSize);
                if (!bounds.IntersectsWith(viewport)) continue;
                drawing.PushOpacity(later ? 0.2 : 0.48);
                if (building && showArtwork && artwork?.Get(CastleToolKind.Building, step.Type, mosques) is { } sprite)
                {
                    if (!orderMasks.TryGetValue(sprite, out var mask))
                    {
                        mask = new ImageBrush(sprite) { Stretch = Stretch.Fill }; mask.Freeze(); orderMasks[sprite] = mask;
                    }
                    double scale = 0.92 * Math.Min(bounds.Width / sprite.PixelWidth, bounds.Height / sprite.PixelHeight);
                    var imageBounds = new Rect(bounds.X + (bounds.Width - sprite.PixelWidth * scale) / 2,
                        bounds.Y + (bounds.Height - sprite.PixelHeight * scale) / 2, sprite.PixelWidth * scale, sprite.PixelHeight * scale);
                    drawing.PushOpacityMask(mask); drawing.DrawRectangle(OrderTint, null, imageBounds); drawing.Pop();
                }
                else drawing.DrawRectangle(OrderTint, null, bounds);
                drawing.Pop();
                if (building) badges.Add((bounds, index, later));
                else if (groupBadge is null || (bounds.Top < groupBadge.Value.Top)) groupBadge = bounds;
                if (selected.Contains(index)) drawing.DrawRectangle(null, SelectionOutline, bounds);
            }
            if (!building && groupBadge is { } group) badges.Add((group, index, later));
        }
        var occupied = new List<Rect>();
        foreach (var badge in badges.OrderByDescending(item => selected.Contains(item.Step)).ThenBy(item => item.Future).ThenBy(item => item.Step))
        {
            string text = (badge.Step + 1).ToString(CultureInfo.InvariantCulture);
            double width = Math.Max(24, 9 + 7 * text.Length);
            var rect = new Rect(badge.Bounds.X + (badge.Bounds.Width - width) / 2, badge.Bounds.Y, width, 19);
            if (cellSize < 5 && !selected.Contains(badge.Step) || !viewport.IntersectsWith(rect) || occupied.Any(other => other.IntersectsWith(rect))) continue;
            occupied.Add(rect);
            drawing.DrawRoundedRectangle(OrderBadge, selected.Contains(badge.Step) ? SelectionOutline : FootprintOutline, rect, 3, 3);
            DrawText(drawing, text, rect, badge.Future ? AreaLabel : OrderText, 12);
        }
    }
}
