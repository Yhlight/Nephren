using System.Windows;
using Nephren.Core;

namespace Nephren.Desktop;

internal readonly record struct CastleHit(CastleCell Cell, int Step = -1, int Marker = -1);

public sealed partial class CastleCanvas
{
    internal CastleHit HitTestContent(Point point)
    {
        CastleCell cell = CellAt(point);
        if (!cell.IsInterior) return new(cell);
        int marker = -1;
        if (showMarkers)
        {
            bool Contains(int index) => markers[index].Offset is >= 0 and <= 9999 && MarkerContains(markers[index], point);
            // The active marker is painted last; all other markers use list order.
            if (selectedMarker is int active && active < markers.Count && Contains(active)) marker = active;
            else
                for (int index = markers.Count - 1; index >= 0; index--)
                    if (Contains(index)) { marker = index; break; }
        }
        return new(cell, hoverBuildings.TryGetValue(cell, out var building) ? building.Step : -1, marker);
    }

    internal CastleHit HitTestCell(CastleCell cell)
    {
        Rect bounds = CellRect(cell);
        return HitTestContent(new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2));
    }

    private bool MarkerContains(CastleMarker marker, Point point)
    {
        Rect bounds = MarkerBounds(marker);
        if (!bounds.Contains(point)) return false;
        if (showArtwork && cellSize >= 8 && artwork?.Get(CastleToolKind.Marker, marker.Type) is not null) return true;
        double x = (point.X - bounds.X - bounds.Width / 2) / (bounds.Width / 2);
        double y = (point.Y - bounds.Y - bounds.Height / 2) / (bounds.Height / 2);
        return x * x + y * y <= 1;
    }
}
