using System.Windows;
using System.Windows.Controls;
using Nephren.Core;

namespace Nephren.Desktop;

public partial class CastleEditor
{
    private CastleComparisonSnapshot? comparisonBaseline;
    private CastleComparisonResult? comparisonResult;
    private int comparisonBuildCount;
    internal void SetComparisonBaseline(CastleComparisonSnapshot? baseline)
    {
        CompareSaved.IsEnabled = baseline is not null;
        CompareSaved.ToolTip = baseline is null ? "首次保存蓝图后可查看改动对照。" : "查看相对最近保存版本的新增、删除、位置、顺序和墙组变化。";
        if (comparisonBaseline?.Fingerprint == baseline?.Fingerprint) return;
        comparisonBaseline = baseline;
        if (baseline is null) CompareSaved.IsChecked = false;
        UpdateComparison();
    }
    internal void SetComparisonError(string message) { SetComparisonBaseline(null); CompareSaved.ToolTip = "保存版本读取失败：" + message; }
    private void ComparisonToggled(object sender, RoutedEventArgs e) { StopPlayback(); UpdateComparison(); }
    private void ComparisonFilterChanged(object sender, SelectionChangedEventArgs e) { if (ComparisonList is not null) RefreshComparisonList(); }
    private void UpdateComparison()
    {
        bool enabled = CompareSaved.IsChecked == true && comparisonBaseline is not null && document is not null;
        ComparisonPane.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        if (!enabled) { Map.SetComparison(null); return; }
        var current = document!.CaptureComparison();
        if (comparisonResult?.Baseline != comparisonBaseline!.Fingerprint || comparisonResult.Current != current.Fingerprint)
        {
            comparisonResult = CastleComparison.Compare(comparisonBaseline, current); comparisonBuildCount++;
            RefreshComparisonList();
        }
        else RefreshComparisonList();
    }
    private void RefreshComparisonList()
    {
        var rows = comparisonResult?.Changes ?? [];
        int filter = Math.Max(0, ComparisonFilter.SelectedIndex);
        var visible = rows.Where(row => filter == 0 || (int)row.Kind == filter - 1).ToArray();
        ComparisonList.ItemsSource = visible;
        ComparisonSummary.Text = rows.Count == 0 ? "与已保存版本一致" : $"{rows.Count} 项改动 · 当前显示 {visible.Length} 项\n绿：新增 · 红虚线：原位置 · 金：移动 · 蓝：顺序 · 紫：墙组";
        if (CompareSaved.IsChecked == true) Map.SetComparison(comparisonResult, visible);
    }
    private void ComparisonSelected(object sender, SelectionChangedEventArgs e)
    {
        if (ComparisonList.SelectedItem is not CastleChangeItem row) return;
        Map.SetComparisonFocus(row.BeforeCells.Concat(row.AfterCells).ToArray());
        Map.CenterOnBounds(row.BeforeCells.Concat(row.AfterCells));
    }
}
