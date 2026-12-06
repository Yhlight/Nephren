using Nephren.Desktop.Workspaces;

namespace Nephren.Desktop;

public partial class CastleEditor
{
    private int viewRevision;
    internal CastleViewState CaptureView()
    {
        var viewport = Map.CaptureViewport();
        return new(stepIndex, previewIndex, insertionAnchor, selection.ToArray(), selectedMarkers.ToArray(),
            partialCells.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray()), viewport.Zoom, viewport.X, viewport.Y,
            ShowFuture.IsChecked == true, ShowMarkers.IsChecked == true);
    }
    internal void RestoreView(CastleViewState view)
    {
        if (document is null) return;
        viewRevision++;
        bool before = updating; updating = true;
        try { ShowFuture.IsChecked = view.Future; ShowMarkers.IsChecked = view.ShowMarkers; }
        finally { updating = before; }
        SelectSteps(view.Steps, view.Step, view.Markers);
        partialCells.Clear();
        foreach (var pair in view.PartialCells.Where(pair => selection.Contains(pair.Key))) partialCells[pair.Key] = pair.Value.ToHashSet();
        previewIndex = Math.Clamp(view.Preview, -1, steps.Count - 1);
        insertionAnchor = Math.Clamp(view.Insertion, -1, steps.Count - 1);
        UpdateDetails();
        Map.RestoreViewport(view.Zoom, view.CenterX, view.CenterY);
    }
}
