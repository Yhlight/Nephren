using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Nephren.Core;

namespace Nephren.Desktop;

public partial class CastleEditor
{
    private int InsertIndex => InsertionMode.SelectedIndex == 1 ? steps.Count : Math.Clamp(stepIndex + 1, 0, steps.Count);
    private void InsertionModeChanged(object sender,SelectionChangedEventArgs e)
    {
        if (pasteDraft is not { } draft || document is null) return;
        pasteDraft = draft with { InsertIndex = InsertIndex }; ShowPasteDraft();
    }
    private bool MatchesTimeline(StepRow row)
    {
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
        try { selection.Clear(); RefreshTimeline(); UpdateDetails(); }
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
        var map = document.MoveSteps(chosen, target, after);
        SelectSteps(chosen.Select(index => map[index]).ToArray(), map.GetValueOrDefault(stepIndex, chosen.Select(index => map[index]).Max()), selectedMarkers.ToArray());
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
