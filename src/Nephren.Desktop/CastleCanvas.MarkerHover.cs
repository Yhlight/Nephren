using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Nephren.Core;

namespace Nephren.Desktop;

public sealed partial class CastleCanvas
{
    private readonly record struct MarkerHoverTarget(int Type, CastleCell Anchor, int Step = -1);

    private readonly Dictionary<CastleCell, MarkerHoverTarget> hoverBuildings = new();
    private readonly DispatcherTimer markerHoverDelay = new() { Interval = TimeSpan.FromMilliseconds(330) };
    private MarkerHoverTarget? markerHoverTarget;
    private ToolTip? markerHoverTip;

    private void IndexHoverBuildings(IReadOnlyList<CastleStep> mapSteps, int firstFuture, bool future)
    {
        ClearMarkerHover();
        hoverBuildings.Clear();
        if (future)
            for (int index = mapSteps.Count - 1; index >= firstFuture; index--)
                IndexBuilding(mapSteps[index], index);
        for (int index = 0; index < firstFuture; index++)
            IndexBuilding(mapSteps[index], index);
    }

    private void IndexBuilding(CastleStep step, int index)
    {
        if (CastleCatalog.Find(step.Type) is not { Kind: CastleToolKind.Building } building)
            return;
        foreach (int offset in step.Offsets.Where(offset => offset is >= 0 and <= 9999))
        {
            CastleCell anchor = CastleCell.FromOffset(offset);
            var target = new MarkerHoverTarget(building.Id, anchor, index);
            // Keep the hit area identical to the solid footprint used to draw the building.
            for (int row = 0; row < building.Size; row++)
                for (int column = 0; column < building.Size; column++)
                    hoverBuildings[new CastleCell(anchor.X + column, anchor.Y - row)] = target;
        }
    }

    private void UpdateMarkerHover(CastleCell cell)
    {
        if (!cell.IsInterior || (Tool?.Kind != CastleToolKind.Select && (!showMarkers || markers.Count == 0)))
        {
            ClearMarkerHover();
            return;
        }
        var target = hoverBuildings.GetValueOrDefault(cell, new MarkerHoverTarget(0, cell));
        if (target.Type == 0 && (!showMarkers || markers.Count == 0))
        {
            ClearMarkerHover();
            return;
        }
        if (markerHoverTarget == target)
            return;
        ClearMarkerHover();
        markerHoverTarget = target;
        markerHoverDelay.Start();
    }

    private IEnumerable<CastleMarker> MarkersForHover(MarkerHoverTarget target)
    {
        if (target.Type == 0)
            return markers.Where(marker => marker.Offset == target.Anchor.Offset);
        return markers.Where(marker => marker.Offset is >= 0 and <= 9999 &&
            hoverBuildings.TryGetValue(CastleCell.FromOffset(marker.Offset), out var building) && building == target);
    }

    private void ShowMarkerHover(object? sender, EventArgs e)
    {
        markerHoverDelay.Stop();
        if (markerHoverTarget is not { } target || !IsMouseOver || !IsVisible)
            return;
        if (CreateMarkerHoverContent(target) is not { } content)
            return;

        markerHoverTip ??= new ToolTip
        {
            PlacementTarget = this, Placement = PlacementMode.MousePoint, HorizontalOffset = 14, VerticalOffset = 19,
            IsHitTestVisible = false, Background = Outside, Foreground = AreaLabel, BorderBrush = MajorGrid.Brush,
            Padding = new Thickness(9, 7, 9, 7), FontSize = 13
        };
        markerHoverTip.Content = content;
        markerHoverTip.IsOpen = true;
    }

    private StackPanel? CreateMarkerHoverContent(MarkerHoverTarget target)
    {
        var groups = showMarkers ? MarkersForHover(target).GroupBy(marker => marker.Type).OrderBy(group => group.Key).ToArray() : [];
        if (groups.Length == 0 && (target.Step < 0 || Tool?.Kind != CastleToolKind.Select))
            return null;

        var content = new StackPanel { MinWidth = 112 };
        content.Children.Add(new TextBlock
        {
            Text = target.Type == 0 ? "驻军与器械" : CastleCatalog.Name(target.Type, mosques),
            FontWeight = FontWeights.SemiBold,
            Foreground = Selected,
            Margin = new Thickness(0, 0, 0, 4)
        });
        if (target.Step >= 0 && CastleCatalog.Find(target.Type) is { Size: int width })
        {
            string timing = target.Step > stepIndex ? " · 后续施工" : "";
            content.Children.Add(new TextBlock { Text = $"第 {target.Step + 1} 步 · 占地 {width} × {width}{timing}",
                Foreground = AreaLabel, Margin = new Thickness(0, 0, 0, groups.Length > 0 ? 5 : 0) });
        }
        if (groups.Length == 0)
            return content;
        var details = new UniformGrid { Columns = groups.Length > 10 ? 2 : 1 };
        content.Children.Add(details);
        foreach (var group in groups)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 8, 0) };
            if (showArtwork && artwork?.Get(CastleToolKind.Marker, group.Key) is { } image)
                row.Children.Add(new Image { Source = image, Width = 26, Height = 26, Margin = new Thickness(0, 0, 7, 0) });
            string name = CastleCatalog.Name(group.Key);
            if (group.Key is 6 or 16)
                name = group.Key == 6 ? "十字军弓箭手" : "阿拉伯弓箭手";
            row.Children.Add(new TextBlock
            {
                Text = $"{name} ×{group.Count()}", VerticalAlignment = VerticalAlignment.Center,
                MinHeight = 22, Margin = new Thickness(0, 2, 0, 0)
            });
            details.Children.Add(row);
        }
        return content;
    }

    private void ClearMarkerHover()
    {
        markerHoverDelay.Stop();
        markerHoverTarget = null;
        if (markerHoverTip is not null)
            markerHoverTip.IsOpen = false;
    }
}
