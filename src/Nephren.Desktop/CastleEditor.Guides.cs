using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Nephren.Core;

namespace Nephren.Desktop;

public partial class CastleEditor
{
    private (CastleDocument? Document, long Version, int Preview) snapSource;
    private HashSet<int> snapExcluded = [];
    private CastleCellBounds[] snapTargets = [];
    private CastleFragment? snapFragment;
    private CastleCellBounds? snapFragmentBounds;
    private static CastleCellBounds? BoundsOf(IEnumerable<CastleCell> source)
    {
        var cells = source.ToArray(); return cells.Length == 0 ? null : new(cells.Min(cell => cell.X), cells.Min(cell => cell.Y), cells.Max(cell => cell.X), cells.Max(cell => cell.Y));
    }
    private IEnumerable<CastleCellBounds> SnapTargets(IReadOnlySet<int> excluded)
    {
        if (document is null || !editorPreferences.SnapToBuildings) return [];
        int preview = ShowFuture.IsChecked == true ? int.MaxValue : previewIndex;
        var key = (document, document.ContentVersion, preview);
        if (snapSource != key || !snapExcluded.SetEquals(excluded))
        {
            snapSource = key; snapExcluded = excluded.ToHashSet();
            snapTargets = steps.Select((step, index) => (step, index)).Where(item => item.index <= preview && !excluded.Contains(item.index))
                .Select(item => BoundsOf(item.step.Offsets.SelectMany(offset => CastleCatalog.Footprint(item.step.Type, CastleCell.FromOffset(offset))).Where(tile => !tile.Reserved).Select(tile => tile.Cell)))
                .OfType<CastleCellBounds>().ToArray();
        }
        return snapTargets;
    }
    private bool SnapActive => document is not null && editorPreferences.SnapEnabled && !Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
    private CastleGesture SnapCreationGesture(CastleGesture gesture, CastleTool? tool, bool move = false)
    {
        if (gesture.SnapNormalized || !SnapActive || gesture.Modifiers.HasFlag(ModifierKeys.Control) || tool is null) { if (!gesture.SnapNormalized) Map.SetSnapHint(null, null); return gesture; }
        CastleCellBounds? bounds; var excluded = new HashSet<int>(); int dx = 0, dy = 0;
        if (move)
        {
            var hit = GestureHit(gesture);
            if (hit.Step >= 0) excluded = selection.Contains(hit.Step) ? selection.ToHashSet() : new HashSet<int> { hit.Step };
            var markerIndexes = hit.Marker >= 0 && !selectedMarkers.Contains(hit.Marker) ? new HashSet<int> { hit.Marker } : selectedMarkers;
            bounds = BoundsOf(excluded.SelectMany(index => partialCells.TryGetValue(index, out var part) ? part.Select(CastleCell.FromOffset) : steps[index].Offsets.SelectMany(offset => CastleCatalog.Footprint(steps[index].Type, CastleCell.FromOffset(offset))).Where(tile => !tile.Reserved).Select(tile => tile.Cell))
                .Concat(markerIndexes.Select(index => CastleCell.FromOffset(markers[index].Offset))));
            dx = gesture.End.X - gesture.Start.X; dy = gesture.End.Y - gesture.Start.Y;
        }
        else
        {
            if (tool.Kind is not (CastleToolKind.Building or CastleToolKind.Marker) || tool.Id == 98) return gesture;
            bounds = BoundsOf(tool.Kind == CastleToolKind.Marker ? new[] { gesture.End } : CastleCatalog.Footprint(tool.Id, gesture.End).Where(tile => !tile.Reserved).Select(tile => tile.Cell));
        }
        if (bounds is not { } box) return gesture;
        var snapped = BlueprintSnapping.Snap(box, dx, dy, document!.Guides, SnapTargets(excluded), Math.Clamp(8 / Map.Zoom, 1, 2));
        Map.SetSnapHint(snapped.GuideX, snapped.GuideY);
        int sx = snapped.Dx - dx, sy = snapped.Dy - dy;
        var cells = gesture.Cells.ToArray();
        if (move) cells[^1] = new(cells[^1].X + sx, cells[^1].Y + sy);
        else for (int index = 0; index < cells.Length; index++) cells[index] = new(cells[index].X + sx, cells[index].Y + sy);
        return new(move ? gesture.Start : new(gesture.Start.X + sx, gesture.Start.Y + sy), cells, gesture.Modifiers, gesture.Kind)
        { StartHit = gesture.StartHit, ReleaseModifiers = gesture.ReleaseModifiers, SnapNormalized = true };
    }
    private CastleCell SnapFragmentTarget(CastleCell target, CastleFragment fragment)
    {
        if (!SnapActive) { Map.SetSnapHint(null, null); return target; }
        if (!ReferenceEquals(snapFragment, fragment))
        {
            snapFragment = fragment; var raw = fragment.ReadForPreview();
            snapFragmentBounds = BoundsOf(raw.Steps.SelectMany(step => step.Offsets.SelectMany(offset => CastleCatalog.Footprint(step.Type, CastleCell.FromOffset(offset))).Where(tile => !tile.Reserved).Select(tile => tile.Cell))
                .Concat(raw.Markers.Select(marker => CastleCell.FromOffset(marker.Offset))));
        }
        if (snapFragmentBounds is not { } box) return target;
        int dx = target.X - fragment.Origin.X, dy = target.Y - fragment.Origin.Y;
        var result = BlueprintSnapping.Snap(box, dx, dy, document!.Guides, SnapTargets(new HashSet<int>()), Math.Clamp(8 / Map.Zoom, 1, 2));
        Map.SetSnapHint(result.GuideX, result.GuideY);
        return new(fragment.Origin.X + result.Dx, fragment.Origin.Y + result.Dy);
    }
    private void CreationOptionsChanged(object sender, RoutedEventArgs e)
    {
        if (applyingEditorPreferences || ShowReferenceGuides is null || SnapEnabled is null) return;
        editorPreferences = editorPreferences with { ShowGuides = ShowReferenceGuides.IsChecked == true, SnapEnabled = SnapEnabled.IsChecked == true, SnapToBuildings = SnapBuildings.IsChecked == true };
        if (!editorPreferences.SnapEnabled) Map.SetSnapHint(null, null);
        if (document is not null) UpdateView();
    }
}
