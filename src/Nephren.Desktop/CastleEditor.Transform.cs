using System.IO;
using System.Windows;
using System.Windows.Controls;
using Nephren.Core;

namespace Nephren.Desktop;

public partial class CastleEditor
{
    private sealed record TransformDraft(string Source, string Fragment, int[] Steps, int[] Markers, CastleCell Target);
    private TransformDraft? transformDraft;
    private CastlePastePreview? transformPreview;
    private CastleFragmentLibrary? fragmentLibrary;
    internal void SetFragmentLibrary(CastleFragmentLibrary library) => fragmentLibrary = library;

    private void TransformSelectionClick(object sender, RoutedEventArgs e) => Run(BeginTransform);
    private void BeginTransform()
    {
        CancelOrderTarget();
        if (document is null || !ResolveBrushDraft()) return;
        if (partialCells.Count > 0) throw new InvalidDataException("旋转或镜像前，请先拆分局部格子，或切换为整步选择。");
        if (selection.Count + selectedMarkers.Count == 0) throw new InvalidDataException("请先选择建筑、施工步骤或标记。");
        if (LockedSelectionProblem(selection, selectedMarkers) is { } problem) throw new InvalidDataException(problem);
        var fragment = document.CopySelection(selection, selectedMarkers);
        SelectDefaultTool();
        transformDraft = new(fragment.ToJson(), fragment.Normalize().ToJson(), selection.Order().ToArray(), selectedMarkers.Order().ToArray(), fragment.Origin);
        Map.SetPasteMode(true); ShowTransformDraft(); Map.Focus();
    }
    private void TransformPreviewClick(object sender, RoutedEventArgs e) => Run(() => TransformPreview(Enum.Parse<CastleTransform>((string)((Button)sender).Tag)));
    private void TransformPreview(CastleTransform operation)
    {
        if (pasteDraft is { } pasted && pasteFragment is { } source)
        {
            var changed = source.Transform(operation);
            var origin = pasted.Target ?? source.Origin;
            pasteFragment = changed;
            pasteDraft = pasted with { Fragment = changed.ToJson(), Target = new(origin.X + changed.Origin.X - source.Origin.X, origin.Y + changed.Origin.Y - source.Origin.Y) };
            ShowPasteDraft();
        }
        else if (transformDraft is { } draft)
        {
            var fragment = CastleFragment.Parse(draft.Fragment); var changed = fragment.Transform(operation);
            transformDraft = draft with { Fragment = changed.ToJson(), Target = new(draft.Target.X + changed.Origin.X - fragment.Origin.X, draft.Target.Y + changed.Origin.Y - fragment.Origin.Y) };
            ShowTransformDraft();
        }
    }
    private void UpdateTransformTarget(CastleCell? cell)
    {
        if (transformDraft is not { } draft || cell is null) return;
        transformDraft = draft with { Target = cell.Value }; ShowTransformDraft();
    }
    private void ShowTransformDraft()
    {
        if (document is null || transformDraft is not { } draft) return;
        var fragment = CastleFragment.Parse(draft.Fragment);
        bool same;
        try { same = document.CopySelection(draft.Steps.ToHashSet(), draft.Markers.ToHashSet()).ToJson() == draft.Source; }
        catch (InvalidDataException) { same = false; }
        transformPreview = same ? document.PreviewTransform(draft.Steps.ToHashSet(), draft.Markers.ToHashSet(), fragment, draft.Target) : null;
        PlacementStatus.Text = $"变换选区 · {fragment.StepCount} 步、{fragment.MarkerCount} 个标记";
        PlacementProblem.Text = !same ? "来源步骤已变化，请取消后重新选择。" : transformPreview?.Problem ?? "选择变换；移动鼠标调整位置，Enter 确认，Esc 取消。";
        PlacementProblem.Foreground = (System.Windows.Media.Brush)FindResource(same && transformPreview?.CanPaste == true ? "Muted" : "Error");
        PlacementProblem.Visibility = PlacementBar.Visibility = TransformActions.Visibility = Visibility.Visible;
        PlacementCommit.Content = "应用变换"; PlacementCommit.IsEnabled = same && transformPreview?.CanPaste == true;
        Map.SetStagedPlacement(transformPreview is { } preview ? new("变换选区", preview.Cells,
            preview.Problems.SelectMany(problem => problem.Cells).ToArray(), preview.Problem, preview.Steps, Markers: preview.Markers) : null);
        PendingChanged?.Invoke(this, EventArgs.Empty);
    }
    private void CommitTransformDraft()
    {
        if (document is null || transformDraft is not { } draft) return;
        if (Map.IsDragging) throw new InvalidOperationException("请先松开鼠标，再应用变换。");
        if (document.CopySelection(draft.Steps.ToHashSet(), draft.Markers.ToHashSet()).ToJson() != draft.Source)
            throw new InvalidDataException("来源步骤已变化，请取消后重新选择。");
        var selectedSteps = draft.Steps; var selectedItems = draft.Markers;
        document.TransformSelection(selectedSteps.ToHashSet(), selectedItems.ToHashSet(), CastleFragment.Parse(draft.Fragment), draft.Target);
        CancelPlacement(); SelectSteps(selectedSteps, selectedSteps.Length > 0 ? selectedSteps.Max() : stepIndex, selectedItems);
        Message?.Invoke(this, "已应用选区变换，可整次撤销。");
    }
    private void SaveFragmentClick(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (document is null || !ResolveBrushDraft()) return;
        if (fragmentLibrary is null) throw new InvalidOperationException("片段库尚未连接。");
        var fragment = document.CopySelection(CurrentSelection());
        var dialog = new FragmentNameWindow("保存蓝图片段", "新片段", name => fragmentLibrary.Add(name, fragment)) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() == true) Message?.Invoke(this, "蓝图片段已保存。");
    });
    private void FragmentLibraryClick(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (fragmentLibrary is null || !ResolveBrushDraft()) return;
        var dialog = new CastleFragmentWindow(fragmentLibrary, artwork) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() == true && dialog.Chosen is { } chosen) BeginPasteFragment(chosen.Fragment);
    });
}
