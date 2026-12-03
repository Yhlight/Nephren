using System.Text;
using System.Windows;
using Nephren.Core;

namespace Nephren.Desktop;

public partial class CastleEditor
{
    private CastleStatistics? statistics;
    private (CastleStatistics Source, int Scope, int Preview, Guid? Stage, int First, int Last, CastleSelection? Selection)? statisticsKey;
    private int statisticsBuildCount;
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
        CastleStatisticsResult result;
        if (scope == 2) result = statistics.Selection(CurrentSelection());
        else if (scope == 3)
        {
            var stage = chosenStage;
            if (stage is null) { StatisticsText.Text = "先在时间轴选择连续步骤，右键创建阶段。"; return; }
            result = statistics.Range(stage.First, stage.Last);
        }
        else result = statistics.Range(0, scope == 1 ? previewIndex : steps.Count - 1, includeMarkers: scope == 0);
        var text = new StringBuilder();
        text.AppendLine($"{result.Steps} 个施工步骤").AppendLine($"建筑 {result.Buildings} 次 · 墙体与地面 {result.TileCells} 格");
        if (scope == 1) text.AppendLine($"剩余施工 {result.RemainingSteps} 步");
        text.AppendLine($"重复位置建造 {result.RepeatedPlacements} 次").AppendLine();
        text.AppendLine("材料成本" + (result.UnknownTypes.Count > 0 ? "（已核实部分）" : ""));
        for (int index = 0; index < result.Materials.Length; index++) text.AppendLine($"{statistics.Profile.Resources[index]}  {result.Materials[index]:N0}");
        if (result.UnknownTypes.Count > 0) text.AppendLine("未覆盖：" + string.Join("、", result.UnknownTypes.Select(type => CastleCatalog.Name(type))));
        text.AppendLine().AppendLine("建造记录");
        foreach (var (type, amount) in result.Quantities.OrderBy(pair => CastleCatalog.Name(pair.Key))) text.AppendLine($"{CastleCatalog.Name(type)}  {amount}");
        if (scope is 0 or 2)
        {
            text.AppendLine().AppendLine($"驻军与器械标记 {result.MarkerCounts.Values.Sum()} 个");
            foreach (var (type, amount) in result.MarkerCounts) text.AppendLine($"{CastleCatalog.Name(type)}  {amount}");
        }
        else text.AppendLine().AppendLine("驻军与器械标记不隶属施工步骤，可在整图或选区中统计。");
        StatisticsText.Text = text.ToString();
        StatisticsBasis.Text = "成本基准：" + statistics.Profile.GameVersion;
        StatisticsBasis.ToolTip = "按游戏名义造价累计建造记录；重复建造分别计价。不包含免费建造额度、模式减免、收入或 AI 实际扣款。\n" + statistics.Profile.Source;
    }
}
