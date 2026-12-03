using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Nephren.Core;

namespace Nephren.Desktop;

public sealed partial class CastleCanvas
{
    private IReadOnlyList<int> partialOffsets = [];
    internal void SetPartialCells(IReadOnlyList<int> offsets)
    {
        if (partialOffsets.SequenceEqual(offsets)) return;
        partialOffsets = offsets.ToArray(); InvalidateVisual();
    }
    private void DrawPartialCells(DrawingContext drawing)
    {
        foreach (int offset in partialOffsets) drawing.DrawRectangle(SelectionFill, SelectionOutline, CellRect(CastleCell.FromOffset(offset)));
    }
    private void DrawMeasurement(DrawingContext drawing, CastleCell start, CastleCell end)
    {
        var a = CellRect(start); var b = CellRect(end);
        var from = new Point(a.X + a.Width / 2, a.Y + a.Height / 2); var to = new Point(b.X + b.Width / 2, b.Y + b.Height / 2);
        drawing.DrawLine(SelectionOutline, from, to);
        int dx = end.X - start.X, dy = end.Y - start.Y;
        string label = $"ΔX {dx} · ΔY {dy} · 直线 {Math.Sqrt((double)dx * dx + (double)dy * dy):0.##} 格";
        var text = new FormattedText(label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Labels, 13, Selected, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        var box = new Rect(Math.Clamp(to.X + 12, 0, Math.Max(0, ActualWidth - text.Width - 12)), Math.Clamp(to.Y + 12, 0, Math.Max(0, ActualHeight - text.Height - 8)), text.Width + 12, text.Height + 8);
        drawing.DrawRoundedRectangle(Outside, CursorOutline, box, 4, 4); drawing.DrawText(text, new(box.X + 6, box.Y + 4));
    }
}
