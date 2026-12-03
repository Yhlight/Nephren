using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Nephren.Core;

namespace Nephren.Desktop;

public partial class CastleEditor
{
    private int InsertIndex => InsertionMode.SelectedIndex == 1 ? steps.Count : Math.Clamp(insertionAnchor + 1, 0, steps.Count);
    private string InsertionDescription => InsertionMode.SelectedIndex==1 ? "追加至末尾" : InsertIndex==0 ? "插入最前" : $"插入第 {InsertIndex} 步之后";
    private void InsertionModeChanged(object sender,SelectionChangedEventArgs e)
    {
        if(document is null) return;
        if(InsertionSummary is not null) InsertionSummary.Text=InsertionDescription;
        if(pasteDraft is {} draft) { pasteDraft=draft with { InsertIndex=InsertIndex }; ShowPasteDraft(); }
        else if(brushDraft is not null) ShowBrushDraft([],null);
    }
    private bool MatchesTimeline(StepRow row)
    {
        if (filteredStage is { } id && document?.Stages.FirstOrDefault(stage => stage.Id == id) is { } stage && (row.Index < stage.First || row.Index > stage.Last)) return false;
        string query = TimelineSearch.Text.Trim();
        string group = steps[row.Index].Type is >= 181 and <= 186 ? "墙体与地面" : CastleCatalog.Find(steps[row.Index].Type)?.Group ?? "其他建筑";
        return (TimelineType.SelectedIndex <= 0 || (string)TimelineType.SelectedItem == group) &&
            (query.Length == 0 || row.Label.Contains(query, StringComparison.OrdinalIgnoreCase) || steps[row.Index].Type.ToString().Contains(query, StringComparison.Ordinal));
    }
    private void ClearTimelineFilters()
    {
        bool previous = updating; updating = true;
        try { TimelineSearch.Text = ""; TimelineType.SelectedIndex = 0; RefreshTimeline(); }
        finally { updating = previous; }
    }
    private void TimelineFiltersChanged(object sender, RoutedEventArgs e)
    {
        if (updating || document is null || TimelineSearch is null || TimelineType is null) return;
        if (!ResolveBrushDraft()) { ClearTimelineFilters(); return; }
        updating = true;
        try
        {
            // Filtering changes the list, not selection or the insertion anchor.
            RefreshTimeline();
            foreach(var row in Timeline.Items.OfType<StepRow>().Where(row=>selection.Contains(row.Index))) Timeline.SelectedItems.Add(row);
            UpdateDetails();
        }
        finally { updating = false; }
    }
    private void StepJumpKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true; JumpStepClick(sender, e);
    }
    private void JumpStepClick(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (!int.TryParse(StepJump.Text.Trim(), out int number) || number < 1 || number > steps.Count)
            throw new System.IO.InvalidDataException($"请输入 1 到 {steps.Count} 之间的步号。");
        FocusStep(number - 1);
    });
    private void MoveSelectionClick(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (document is null || selection.Count == 0 || !ResolveBrushDraft()) return;
        var dialog = new MoveCastleStepsWindow(steps.Count) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() == true) MoveSelectedSteps(selection.ToHashSet(), dialog.Target, dialog.After);
    });
    private void MoveSelectionAdjacent(bool after) => Run(() =>
    {
        if (selection.Count == 0) return;
        int edge = after ? selection.Max() : selection.Min();
        int target = edge + (after ? 1 : -1);
        if (target >= 0 && target < steps.Count) MoveSelectedSteps(selection.ToHashSet(), target, after);
    });
    private void MoveSelectedSteps(HashSet<int> chosen, int target, bool after)
    {
        if (document is null || !ResolveBrushDraft()) return;
        int oldPreview=previewIndex, oldAnchor=insertionAnchor, oldCurrent=stepIndex;
        suppressFollowSelection=true;
        try
        {
            var map=document.MoveSteps(chosen,target,after);
            previewIndex=map.GetValueOrDefault(oldPreview,-1); insertionAnchor=map.GetValueOrDefault(oldAnchor,-1);
            SelectSteps(chosen.Select(index=>map[index]).ToArray(),map.GetValueOrDefault(oldCurrent,chosen.Select(index=>map[index]).Max()),selectedMarkers.ToArray());
        }
        finally { suppressFollowSelection=false; }
    }
}

internal sealed class MoveCastleStepsWindow : EditorDialog
{
    internal int Target { get; private set; }
    internal bool After { get; private set; }
    internal MoveCastleStepsWindow(int count) : base("移动施工步骤", 360)
    {
        AddTitle("移动所选步骤");
        var number = TextField("目标步号", "1");
        var side = new ComboBox { ItemsSource = new[] { "目标步骤之前", "目标步骤之后" }, SelectedIndex = 0 };
        Panel.Children.Add(side); var error = AddNote();
        AddActions("移动", () =>
        {
            if (!int.TryParse(number.Text, out int value) || value < 1 || value > count) { ShowError(error, $"请输入 1 到 {count} 之间的步号。"); return; }
            Target = value - 1; After = side.SelectedIndex == 1; DialogResult = true;
        });
    }
}
