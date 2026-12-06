using System.Text;
using System.Windows;
using System.Windows.Controls;
using Nephren.Core;

namespace Nephren.Desktop;

public partial class CastleEditor
{
    private CastleStatistics? statistics;
    private (CastleStatistics Source, int Scope, int Preview, Guid? Stage, int First, int Last, CastleSelection? Selection)? statisticsKey;
    private int statisticsBuildCount;
    private CastleStatisticsResult? displayedStatistics;
    private System.Windows.Threading.DispatcherTimer? statisticsFocusTimer;
    private void StatisticsScopeChanged(object sender, RoutedEventArgs e) { if (!updating) UpdateStatistics(); }
    private void UpdateStatistics()
    {
        if (document is null || statistics is null || StatisticsScope is null || StatisticsText is null) return;
        int scope = Math.Max(0, StatisticsScope.SelectedIndex);
        StatisticsStage.Visibility = scope == 3 ? Visibility.Visible : Visibility.Collapsed;
        var chosenStage = scope == 3 ? document.Stages.FirstOrDefault(stage => stage.Id == (StatisticsStage.SelectedItem as StageRow)?.Id) : null;
        var key = (statistics, scope, scope == 1 ? previewIndex : -1, chosenStage?.Id, chosenStage?.First ?? -1, chosenStage?.Last ?? -1, scope == 2 ? selectionIdentities : null);
        if (statisticsKey == key) return;
        statisticsKey = key; statisticsBuildCount++;
        displayedStatistics = null; CostDetailsButton.IsEnabled = false;
        CastleStatisticsResult result;
        if (scope == 2) result = statistics.Selection(CurrentSelection());
        else if (scope == 3)
        {
            var stage = chosenStage;
            if (stage is null) { StatisticsText.Text = "先在时间轴选择连续步骤，右键创建阶段。"; StatisticsLines.Children.Clear(); return; }
            result = statistics.Range(stage.First, stage.Last);
        }
        else result = statistics.Range(0, scope == 1 ? previewIndex : steps.Count - 1, includeMarkers: scope == 0);
        displayedStatistics = result;
        CostDetailsButton.IsEnabled = true;
        var text = new StringBuilder();
        text.AppendLine($"{result.Steps} 个施工步骤").AppendLine($"建筑 {result.Buildings} 次 · 墙体与地面 {result.TileCells} 格");
        text.AppendLine($"{(scope is 2 or 3 ? "范围内人口容量" : "人口容量")} {result.Population.TotalCapacity:N0} 人");
        text.AppendLine($"主堡 {result.Population.KeepCapacity} 人 · 民居 {result.Population.Houses} 座 × {CastlePopulationResult.PeoplePerHouse} 人");
        if (scope == 1) text.AppendLine($"剩余施工 {result.RemainingSteps} 步");
        text.AppendLine($"重复位置建造 {result.RepeatedPlacements} 次").AppendLine();
        text.AppendLine("材料合计");
        for (int index = 0; index < result.Materials.Length; index++) text.AppendLine($"{statistics.Profile.Resources[index]}  {result.Materials[index]:N0}");
        if (result.UnknownTypes.Count > 0) text.AppendLine($"待定价 {result.UnknownTypes.Count} 类：" + string.Join("、", result.UnknownTypes.Select(type => CastleCatalog.Name(type))));
        text.AppendLine().AppendLine("建造记录");
        foreach (var (type, amount) in result.Quantities.OrderBy(pair => CastleCatalog.Name(pair.Key))) text.AppendLine($"{CastleCatalog.Name(type)}  {amount}");
        if (scope is 0 or 2)
        {
            text.AppendLine().AppendLine($"驻军与器械标记 {result.MarkerCounts.Values.Sum()} 个");
            foreach (var (type, amount) in result.MarkerCounts) text.AppendLine($"{CastleCatalog.Name(type)}  {amount}");
        }
        else text.AppendLine().AppendLine("整图与选区统计包含驻军和器械标记。");
        var lines = text.ToString().TrimEnd().Split('\n');
        StatisticsText.Text = lines[0].TrimEnd('\r');
        // Keep unchanged rows measured during playback instead of reshaping the whole report.
        while (StatisticsLines.Children.Count > lines.Length - 1) StatisticsLines.Children.RemoveAt(StatisticsLines.Children.Count - 1);
        for (int index = 1; index < lines.Length; index++)
        {
            if (StatisticsLines.Children.Count < index) StatisticsLines.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap });
            var row = (TextBlock)StatisticsLines.Children[index - 1];
            string value = lines[index].TrimEnd('\r');
            if (value.Length == 0) value = " ";
            if (row.Text != value) row.Text = value;
        }
        StatisticsBasis.Text = "成本基准：" + statistics.Profile.GameVersion;
        StatisticsBasis.ToolTip = "人口容量按范围内主堡 10 人、每座民居 8 人计算，同位置民居不重复累计；实际人口由对局决定。选区和阶段只统计该范围。\n高墙、垛口和楼梯每 2 格 1 石料，矮墙每 4 格 1 石料。材料合计按整单位备料。";
    }

    private void CostDetailsClick(object sender, RoutedEventArgs e)
    {
        if (document is null || statistics is null || displayedStatistics is null) return;
        StopPlayback();
        int scope = Math.Max(0, StatisticsScope.SelectedIndex);
        var stage = scope == 3 ? document.Stages.FirstOrDefault(item => item.Id == (StatisticsStage.SelectedItem as StageRow)?.Id) : null;
        var targets = steps.Select((step, index) => (step, index))
            .Where(item => scope switch { 1 => item.index <= previewIndex, 2 => selection.Contains(item.index), 3 => stage is not null && item.index >= stage.First && item.index <= stage.Last, _ => true })
            .GroupBy(item => item.step.Type).ToDictionary(group => group.Key, group => group.SelectMany(item => scope == 2 && partialCells.TryGetValue(item.index, out var part)
                ? part.Select(CastleCell.FromOffset) : item.step.Offsets.SelectMany(offset => CastleCatalog.Footprint(item.step.Type, CastleCell.FromOffset(offset))).Where(tile => !tile.Reserved).Select(tile => tile.Cell)).Distinct().ToArray());
        var dialog = new CastleCostWindow(displayedStatistics, statistics.Profile, ((ComboBoxItem)StatisticsScope.SelectedItem).Content.ToString()!) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true || dialog.SelectedType is not int type || !targets.TryGetValue(type, out var cells)) return;
        Map.CenterOnBounds(cells); Map.SetComparisonFocus(cells);
        statisticsFocusTimer?.Stop();
        var timer = statisticsFocusTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        timer.Tick += (_, _) => { timer.Stop(); Map.SetComparisonFocus([]); }; timer.Start();
    }
}
