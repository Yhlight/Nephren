using System.Text.Json;
using System.IO;
using System.Windows;
using Nephren.Core;

namespace Nephren.Desktop;

public partial class CastleEditor
{
    private sealed record CanvasDraft(BrushDraft? Brush, int Index, string? Delay, PasteDraft? Paste = null, TransformDraft? Transform = null,int? PreviewIndex=null,int? InsertionAnchor=null, SpatialDraft? Spatial=null);
    public event EventHandler? PendingChanged;
    internal Window? DraftOwner { get; set; }
    internal string? DraftContext { get; set; }
    internal void CancelWorkspaceDraft() => CancelPlacement();
    internal bool HasPendingEdits => document is not null && (HasPlacementDraft || PauseDelay.Text.Trim() != displayedDelay);

    internal string CaptureDraft() => !HasPendingEdits ? "" : JsonSerializer.Serialize(new CanvasDraft(brushDraft, stepIndex,
        PauseDelay.Text.Trim() == displayedDelay ? null : PauseDelay.Text, pasteDraft, transformDraft,previewIndex,insertionAnchor,spatialDraft));

    internal static bool CanReadRecoveryDraft(string source)
    {
        var draft = JsonSerializer.Deserialize<CanvasDraft>(source);
        if (draft is null) return false;
        if (draft.Brush is { } brush && (brush.Steps is null || brush.Steps.Any(step=>step is null || step.Offsets is null))) return false;
        if (draft.Paste is { } paste) _ = CastleFragment.Parse(paste.Fragment);
        if (draft.Transform is { } transform) { _ = CastleFragment.Parse(transform.Fragment); _ = CastleFragment.Parse(transform.Source); if (transform.Steps is null || transform.Markers is null) return false; }
        if (draft.Spatial is { } spatial)
        {
            if (spatial.Full is null || spatial.Cells is null || spatial.Markers is null || spatial.Source is null || !Enum.IsDefined(spatial.Operation) ||
                spatial.Layout is { } layout && !Enum.IsDefined(layout) || spatial.Cells.Values.Any(cells => cells is null)) return false;
            var sourceDocument = CastleDocument.Parse(spatial.Source);
            if (spatial.Full.Concat(spatial.Cells.Keys).Any(index => index < 0 || index >= sourceDocument.Steps.Count) || spatial.Markers.Any(index => index < 0 || index >= sourceDocument.Markers.Count)) return false;
        }
        return true;
    }

    internal void RestoreDraft(string? source)
    {
        if (string.IsNullOrEmpty(source) || document is null) return;
        var draft = JsonSerializer.Deserialize<CanvasDraft>(source);
        if (draft is null) return;
        stepIndex = Math.Clamp(draft.Index, 0, Math.Max(0, steps.Count - 1));
        previewIndex=Math.Clamp(draft.PreviewIndex ?? draft.Index,-1,Math.Max(0,steps.Count-1));
        insertionAnchor=Math.Clamp(draft.InsertionAnchor ?? draft.Index,-1,Math.Max(0,steps.Count-1));
        if (draft.Delay is not null) PauseDelay.Text = draft.Delay;
        brushDraft = draft.Brush;
        if (brushDraft is not null) ShowBrushDraft([], null);
        if (draft.Paste is { } paste)
        {
            pasteFragment = CastleFragment.Parse(paste.Fragment);
            brushDraft = null;
            pasteDraft = paste with { InsertIndex = Math.Clamp(paste.InsertIndex, 0, steps.Count) };
            ShowPasteDraft();
        }
        if (draft.Transform is { } transform)
        {
            brushDraft = null; pasteDraft = null; pasteFragment = null;
            transformDraft = transform; Map.SetPasteMode(true); ShowTransformDraft();
        }
        if (draft.Spatial is { } spatial) { brushDraft = null; pasteDraft = null; transformDraft = null; spatialDraft = spatial; Map.SetPasteMode(true); ShowSpatialDraft(); }
        bool previous=updating; updating=true; try { UpdateDetails(); } finally { updating=previous; }
    }

    internal bool ResolveBrushDraft()
    {
        if (!HasPlacementDraft) return true;
        var answer = WorkspaceMessageBox.Show(Window.GetWindow(this) ?? DraftOwner, (DraftContext is null ? "" : DraftContext + "\n") + "当前有尚未确认的绘图、粘贴或变换。\n\n是：确认并继续\n否：舍弃并继续\n取消：返回编辑",
            "处理绘图草稿", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
        if (answer == MessageBoxResult.Cancel) return false;
        if (answer == MessageBoxResult.No) { CancelPlacement(); return true; }
        CommitBrushDraft();
        return true;
    }

    private void CommitBrushDraft()
    {
        if (spatialDraft is not null) { CommitSpatialDraft(); return; }
        if (pasteDraft is not null) { CommitPasteDraft(); return; }
        if (transformDraft is not null) { CommitTransformDraft(); return; }
        if (brushDraft is not { } draft) return;
        if (Map.IsDragging) throw new InvalidOperationException("请先松开鼠标，再提交绘图草稿。");
        if (draft.Steps.SelectMany(step => step.Offsets).Any(offset => !CastleCell.FromOffset(offset).IsInterior || occupancy.ContainsKey(CastleCell.FromOffset(offset))))
            throw new InvalidDataException("绘图草稿与当前布局冲突，请调整或取消。");
        int index = document!.InsertSteps(InsertIndex, draft.Steps);
        CancelPlacement();
        Navigate(index);
    }
}
