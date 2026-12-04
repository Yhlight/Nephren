namespace Nephren.Core;

public sealed record BlueprintSnapResult(int Dx, int Dy, double? GuideX, double? GuideY);
public static class BlueprintSnapping
{
    public static BlueprintSnapResult Snap(CastleCellBounds bounds, int dx, int dy, IEnumerable<CastleGuide> guides, IEnumerable<CastleCellBounds> targets, double tolerance)
    {
        if (!double.IsFinite(tolerance) || tolerance < 0) throw new ArgumentOutOfRangeException(nameof(tolerance));
        double[] x = [bounds.Left + dx, bounds.Right + 1 + dx, (bounds.Left + bounds.Right + 1) / 2d + dx];
        double[] y = [bounds.Bottom + dy, bounds.Top + 1 + dy, (bounds.Bottom + bounds.Top + 1) / 2d + dy];
        var lines = guides.ToArray(); var boxes = targets.ToArray();
        (int Delta, double? Line) Axis(double[] anchors, IEnumerable<double> coordinates)
        {
            double best = tolerance + 1e-9; int result = 0; double? line = null;
            foreach (double target in coordinates.Distinct()) foreach (double anchor in anchors)
            {
                double change = target - anchor;
                if (Math.Abs(change - Math.Round(change)) > 1e-7 || Math.Abs(change) >= best) continue;
                best = Math.Abs(change); result = (int)Math.Round(change); line = target;
            }
            return (result, line);
        }
        var sx = Axis(x, lines.Where(line => line.Axis == CastleGuideAxis.Vertical).Select(line => (double)line.Coordinate)
            .Concat(boxes.SelectMany(box => new[] { (double)box.Left, box.Right + 1, (box.Left + box.Right + 1) / 2d })));
        var sy = Axis(y, lines.Where(line => line.Axis == CastleGuideAxis.Horizontal).Select(line => (double)line.Coordinate)
            .Concat(boxes.SelectMany(box => new[] { (double)box.Bottom, box.Top + 1, (box.Bottom + box.Top + 1) / 2d })));
        return new(dx + sx.Delta, dy + sy.Delta, sx.Line, sy.Line);
    }
}
