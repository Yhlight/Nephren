using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Input;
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

    private void IndexHoverBuildings(IReadOnlyList<CastleStep> mapSteps, int firstFuture, bool future,bool rebuild=true)
    {
        ClearMarkerHover();
        if(rebuild)
        {
            hoverBuildings.Clear(); foreach(var cell in hitSteps.Keys) Update(cell);
        }
        else
            for(int index=Math.Max(0,Math.Min(stepIndex+1,firstFuture));index<Math.Min(mapSteps.Count,Math.Max(stepIndex+1,firstFuture));index++)
                foreach(var cell in stepHitCells[index]) Update(cell);
        void Update(CastleCell cell)
        {
            var entries=hitSteps[cell];
            for(int slot=entries.Count-1;slot>=0;slot--) if(entries[slot].Step<firstFuture) { hoverBuildings[cell]=entries[slot]; return; }
            if(future) hoverBuildings[cell]=entries[0]; else hoverBuildings.Remove(cell);
        }
    }

    private void IndexBuilding(CastleStep step, int index)
    {
        foreach (int offset in step.Offsets.Where(offset => offset is >= 0 and <= 9999))
        {
            CastleCell anchor = CastleCell.FromOffset(offset);
            var target = new MarkerHoverTarget(step.Type, anchor, index);
            // Stair subtypes and unrecognized types are painted too; index their solid cells.
            foreach (var tile in CastleCatalog.Footprint(step.Type, anchor).Where(tile => !tile.Reserved))
                hoverBuildings[tile.Cell] = target;
        }
    }

    private void UpdateMarkerHover(CastleCell cell)
    {
        if (!cell.IsInterior || pasteMode || dragStart is not null)
        {
            ClearMarkerHover();
            return;
        }
        var hit = HitTestSelection(Mouse.GetPosition(this));
        if (hit.Marker >= 0) cell = CastleCell.FromOffset(markers[hit.Marker].Offset);
        var target = new MarkerHoverTarget(0, cell);
        if (hit.Step >= 0 && hitSteps.TryGetValue(cell, out var entries)) target = entries.First(value => value.Step == hit.Step);
        else if (hit.Marker >= 0 && selectionScope == BlueprintSelectionScope.All && hoverBuildings.TryGetValue(cell,out var building)) target=building;
        if (hit.Step < 0 && hit.Marker < 0)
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
            return markers.Where((marker,index) => AllowsMarker(index) && marker.Offset == target.Anchor.Offset);
        return markers.Where((marker,index) => AllowsMarker(index) && marker.Offset is >= 0 and <= 9999 &&
            hitSteps.TryGetValue(CastleCell.FromOffset(marker.Offset), out var entries) && entries.Contains(target));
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
        if (groups.Length == 0 && target.Step < 0)
            return null;

        var content = new StackPanel { MinWidth = 112 };
        content.LayoutTransform = new ScaleTransform(displayOptions.HoverScale, displayOptions.HoverScale);
        content.MaxWidth = Math.Max(180, Math.Min(380, SystemParameters.WorkArea.Width / displayOptions.HoverScale - 40));
        content.Children.Add(new TextBlock
        {
            Text = target.Type == 0 ? "驻军与器械" : CastleCatalog.Name(target.Type, mosques),
            FontWeight = FontWeights.SemiBold,
            Foreground = Selected,
            Margin = new Thickness(0, 0, 0, 4)
        });
        if (target.Step >= 0)
        {
            string timing = target.Step > stepIndex ? " · 后续施工" : target.Step == stepIndex ? " · 当前步骤" : "";
            content.Children.Add(new TextBlock { Text = $"第 {target.Step + 1} / {steps.Count} 步{timing}",
                Foreground = AreaLabel, TextWrapping = TextWrapping.Wrap });
            string area = CastleCatalog.Find(target.Type) is { Kind: CastleToolKind.Building } building ? $"占地 {building.Size} × {building.Size} · " : "";
            content.Children.Add(new TextBlock { Text = $"{area}坐标（{target.Anchor.X}，{target.Anchor.Y}）",
                Foreground = AreaLabel, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, groups.Length > 0 ? 5 : 0) });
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
