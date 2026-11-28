using System.Text.Json;
using System.IO;
using System.Windows;
using Nephren.Core;

namespace Nephren.Desktop;

public partial class CastleEditor
{
    private sealed record CanvasDraft(BrushDraft? Brush, int Index, string? Delay);
    public event EventHandler? PendingChanged;
    internal void CancelWorkspaceDraft() => CancelPlacement();
    internal bool HasPendingEdits => document is not null && (brushDraft is not null || PauseDelay.Text.Trim() != displayedDelay);

    internal string CaptureDraft() => !HasPendingEdits ? "" : JsonSerializer.Serialize(new CanvasDraft(brushDraft, stepIndex,
        PauseDelay.Text.Trim() == displayedDelay ? null : PauseDelay.Text));

    internal void RestoreDraft(string? source)
    {
        if (string.IsNullOrEmpty(source) || document is null) return;
        var draft = JsonSerializer.Deserialize<CanvasDraft>(source);
        if (draft is null) return;
        stepIndex = Math.Clamp(draft.Index, 0, Math.Max(0, steps.Count - 1));
        if (draft.Delay is not null) PauseDelay.Text = draft.Delay;
        brushDraft = draft.Brush;
        if (brushDraft is not null) ShowBrushDraft([], null);
    }

    internal bool ResolveBrushDraft()
    {
        if (brushDraft is null) return true;
        var answer = WorkspaceMessageBox.Show(Window.GetWindow(this), "当前有尚未确认的绘图草稿。\n\n是：提交草稿并继续\n否：舍弃草稿并继续\n取消：返回编辑",
            "处理绘图草稿", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
        if (answer == MessageBoxResult.Cancel) return false;
        if (answer == MessageBoxResult.No) { CancelPlacement(); return true; }
        CommitBrushDraft();
        return true;
    }

    private void CommitBrushDraft()
    {
        if (brushDraft is not { } draft) return;
        if (Map.IsDragging) throw new InvalidOperationException("请先松开鼠标，再提交绘图草稿。");
        if (draft.Steps.SelectMany(step => step.Offsets).Any(offset => !CastleCell.FromOffset(offset).IsInterior || occupancy.ContainsKey(CastleCell.FromOffset(offset))))
            throw new InvalidDataException("绘图草稿与当前布局冲突。草稿仍保留，请调整或取消。");
        int index = document!.InsertSteps(stepIndex + 1, draft.Steps);
        CancelPlacement();
        Navigate(index);
    }
}
