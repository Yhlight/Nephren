using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Nephren.Core;

namespace Nephren.Desktop;

internal static class CastleClipboard
{
    private const string Format = "Nephren.CastleFragment.v1";
    internal static Func<string?> Read = () => Clipboard.GetData(Format) as string;
    internal static Action<string> Write = text =>
    {
        var data = new DataObject();
        data.SetData(Format, text);
        Clipboard.SetDataObject(data, true);
    };
}

public partial class CastleEditor
{
    private sealed record PasteDraft(string Fragment, int InsertIndex, CastleCell? Target);
    private PasteDraft? pasteDraft;
    private CastleFragment? pasteFragment;
    private CastlePastePreview? pastePreview;
    internal bool HasPlacementDraft => brushDraft is not null || pasteDraft is not null || transformDraft is not null || spatialDraft is not null;

    private void CopySelectionClick(object sender, RoutedEventArgs e) => Run(CopySelection);
    private void PasteSelectionClick(object sender, RoutedEventArgs e) => Run(BeginPaste);
    private void CopySelection()
    {
        if (document is null || !ResolveBrushDraft()) return;
        var fragment = document.CopySelection(CurrentSelection());
        CastleClipboard.Write(fragment.ToJson());
        Message?.Invoke(this, $"已复制 {fragment.StepCount} 个施工步骤、{fragment.MarkerCount} 个标记。可切换蓝图后粘贴。");
    }
    private void BeginPaste()
    {
        CancelOrderTarget();
        if (document is null) return;
        string? source = CastleClipboard.Read();
        if (source is null) { Message?.Invoke(this, "剪贴板没有蓝图选区，请先在画布或时间轴选择并复制。"); return; }
        var fragment = CastleFragment.Parse(source);
        BeginPasteFragment(fragment);
    }
    private void BeginPasteFragment(CastleFragment fragment)
    {
        CancelOrderTarget();
        if (document is null) return;
        if (!ResolveBrushDraft()) return;
        fragment = fragment.Normalize();
        SelectDefaultTool();
        pasteFragment = fragment;
        pasteDraft = new(fragment.ToJson(), InsertIndex, hover);
        Map.SetPasteMode(true);
        ShowPasteDraft();
        Map.Focus();
    }
    private void UpdatePasteTarget(CastleCell? cell)
    {
        if (pasteDraft is null) return;
        if (cell is { } target) pasteDraft = pasteDraft with { Target = pasteFragment is { } fragment ? SnapFragmentTarget(target, fragment) : target };
        ShowPasteDraft();
    }
    private void ShowPasteDraft()
    {
        if (pasteDraft is not { } draft || pasteFragment is not { } fragment || document is null) return;
        Map.SetPasteMode(true);
        pastePreview = draft.Target is { } target ? document.PreviewPaste(fragment, draft.InsertIndex, target) : null;
        string where = draft.InsertIndex == steps.Count ? "追加至末尾" : draft.InsertIndex == 0 ? "插入最前" : $"插入第 {draft.InsertIndex} 步之后";
        PlacementStatus.Text = $"粘贴 · {fragment.StepCount} 步、{fragment.MarkerCount} 个标记 · {where}";
        string? problem = pastePreview?.Problem;
        string hint = draft.Target is null ? "移动鼠标选择位置；点击或 Enter 放置，Esc 取消。" : "点击或 Enter 放置，Esc 取消。标记按目标空闲编号分配。";
        if (pastePreview?.UsesTargetPauseDelay == true) hint += $" 暂停使用目标蓝图的 {document.PauseDelay} 时长。";
        PlacementProblem.Text = problem ?? hint;
        PlacementProblem.Foreground = (System.Windows.Media.Brush)FindResource(problem is null ? "Muted" : "Error");
        PlacementProblem.Visibility = Visibility.Visible;
        PlacementCommit.Content = "放置选区";
        PlacementCommit.IsEnabled = pastePreview?.CanPaste == true;
        PlacementBar.Visibility = Visibility.Visible;
        TransformActions.Visibility = Visibility.Visible;
        Map.SetStagedPlacement(pastePreview is { } preview ? new("粘贴选区", preview.Cells,
            preview.Problems.SelectMany(item => item.Cells).Distinct().ToArray(), problem, preview.Steps, Markers: preview.Markers) : null);
        PendingChanged?.Invoke(this, EventArgs.Empty);
    }
    private void CommitPasteDraft()
    {
        if (pasteDraft is not { Target: { } target } draft || pasteFragment is not { } fragment || document is null)
            throw new InvalidDataException("请先在画布中选择粘贴位置。");
        if (Map.IsDragging) throw new InvalidOperationException("请先松开鼠标，再放置选区。");
        try
        {
            var result = document.Paste(fragment, draft.InsertIndex, target);
            CancelPlacement();
            ClearMergeAreas();
            markerIndex = null;
            SelectSteps(Enumerable.Range(result.FirstStep, result.StepCount),
                result.StepCount == 0 ? stepIndex : result.FirstStep + result.StepCount - 1,
                Enumerable.Range(result.FirstMarker, result.MarkerCount));
            Message?.Invoke(this, $"已粘贴 {result.StepCount} 个施工步骤、{result.MarkerCount} 个标记，可整次撤销。");
            if (editorPreferences.RepeatPaste) { pasteFragment = fragment; pasteDraft = new(fragment.ToJson(), InsertIndex, null); Map.SetPasteMode(true); ShowPasteDraft(); }
        }
        catch (InvalidDataException) { ShowPasteDraft(); throw; }
    }
    private void EditorKeyDown(object sender, KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (IsReadOnly)
        {
            if (e.OriginalSource is TextBoxBase or PasswordBox || Keyboard.FocusedElement is TextBoxBase or PasswordBox) return;
            if (key == Key.C && Keyboard.Modifiers == ModifierKeys.Control) { Run(CopySelection); e.Handled = true; return; }
            if (HandleBlueprintCommandKey(key, Keyboard.Modifiers, e.OriginalSource as DependencyObject) || TryHandleNavigationKey(key, Keyboard.Modifiers, e.OriginalSource as DependencyObject))
            { e.Handled = true; return; }
            if (key is Key.Delete or Key.Insert || Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && key is Key.V or Key.X or Key.Z or Key.Y || Keyboard.Modifiers.HasFlag(ModifierKeys.Alt) && key is Key.Left or Key.Right or Key.Up or Key.Down)
                e.Handled = true;
            return;
        }
        if (!e.Handled) e.Handled = HandleInteractionKey(key,Keyboard.Modifiers,e.OriginalSource as DependencyObject);
        if (!e.Handled) e.Handled = HandleSelectionKey(key, Keyboard.Modifiers,
            e.OriginalSource is TextBoxBase or PasswordBox || Keyboard.FocusedElement is TextBoxBase or PasswordBox);
        if (!e.Handled) e.Handled = TryHandleNavigationKey(key, Keyboard.Modifiers, e.OriginalSource as DependencyObject);
    }
    private bool HandleSelectionKey(Key key, ModifierKeys modifiers, bool editingText)
    {
        if (editingText || document is null) return false;
        if (modifiers == ModifierKeys.Control && key is Key.C or Key.V)
        {
            Run(key == Key.C ? CopySelection : BeginPaste);
            return true;
        }
        if (spatialDraft is not null && key is Key.Escape or Key.Enter)
        {
            if (key == Key.Escape) { Map.CancelGesture(); CancelPlacement(); } else Run(CommitSpatialDraft);
            return true;
        }
        if (pasteDraft is not null && key is Key.Escape or Key.Enter)
        {
            if (key == Key.Escape) { Map.CancelGesture(); CancelPlacement(); }
            else Run(CommitPasteDraft);
            return true;
        }
        if (transformDraft is not null && key is Key.Escape or Key.Enter)
        {
            if (key == Key.Escape) { Map.CancelGesture(); CancelPlacement(); }
            else Run(CommitTransformDraft);
            return true;
        }
        if (modifiers == ModifierKeys.Alt && key is Key.Left or Key.Right or Key.Up or Key.Down &&
            !NavigationInputBlocked(Keyboard.FocusedElement as DependencyObject, false))
        {
            (int x, int y) = key switch { Key.Left => (-1,0), Key.Right => (1,0), Key.Up => (0,1), _ => (0,-1) };
            if (pasteDraft is { } draft)
            {
                var origin = draft.Target ?? new CastleCell(50,50);
                UpdatePasteTarget(new(origin.X + x, origin.Y + y)); return true;
            }
            if (transformDraft is { } transformed) { UpdateTransformTarget(new(transformed.Target.X + x, transformed.Target.Y + y)); return true; }
            if (selection.Count + selectedMarkers.Count > 0)
            { Run(() => Translate(x, y, selection, selectedMarkers)); return true; }
        }
        return false;
    }
    private void AddCopyActions(ContextMenu menu, bool includePaste = true, bool includeTransform = true)
    {
        bool selected = selection.Count + selectedMarkers.Count > 0 && !HasPlacementDraft;
        if (selected) ContextActions.Add(menu, "复制选区", CopySelectionClick, true,
            "复制当前选区及标记，可跨蓝图粘贴；局部格子模式只复制选中的墙格。");
        if (selected) ((MenuItem)menu.Items[^1]).InputGestureText = "Ctrl+C";
        if (includePaste) ContextActions.Add(menu, "粘贴选区…", PasteSelectionClick, document is not null && !HasPlacementDraft,
            "按施工插入位置加入复制内容。移动鼠标预览，点击或 Enter 放置，Esc 取消。");
        if (includePaste) ((MenuItem)menu.Items[^1]).InputGestureText = "Ctrl+V";
        if (selected && includeTransform && partialCells.Count == 0 && (selection.Count > 0 || selectedMarkers.Count > 1)) AddTransformMenu(menu);
        if (selected) ContextActions.Add(menu, "保存为片段…", SaveFragmentClick, true,
            "将选中的步骤、局部格子和标记保存到本地片段库，之后可在其他蓝图插入或导出分享。");
    }
}
