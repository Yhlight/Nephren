using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Nephren.Core;

namespace Nephren.Desktop;

public partial class CastleEditor
{
    private readonly List<CastleCellBounds> mergeAreas = [];
    private bool canMerge;
    private string MergeLabel => mergeAreas.Count > 0 ? $"快捷合并（{mergeAreas.Count} 块）…" : "快捷合并…";

    private void SetMergeAreas()
    {
        Map.SetMergeAreas(mergeAreas.ToArray());
    }

    private void ClearMergeAreas()
    {
        if (mergeAreas.Count == 0)
            return;
        mergeAreas.Clear();
        SetMergeAreas();
    }

    private void QuickMergeClick(object sender, RoutedEventArgs e) => Run(() => QuickMerge());

    private void QuickMerge(int preferred = 0)
    {
        if (document is not { } active)
            return;
        if (HasPlacementDraft)
        {
            Message?.Invoke(this, "请先提交或取消当前绘制草稿。");
            return;
        }
        var candidates = steps.Where(step => CastleCatalog.IsTileGroup(step.Type))
            .GroupBy(step => step.Type).Where(group => group.Count() > 1)
            .OrderByDescending(group => group.Count()).Select(group => group.Key).ToArray();
        if (candidates.Length == 0)
        {
            Message?.Invoke(this, "蓝图中还没有可合并的同类步骤。");
            return;
        }
        if (preferred == 0 && mergeAreas.Count <= 1 && stepIndex >= 0 && stepIndex < steps.Count)
            preferred = steps[stepIndex].Type;
        var dialog = new MergeTilesWindow(active, candidates, preferred, selection.ToHashSet(), mergeAreas.ToArray(),
            offsets => Map.SetMergePreview(offsets), partialCells.Count > 0 ? partialCells.ToDictionary(pair => pair.Key, pair => pair.Value) : null) { Owner = Window.GetWindow(this) };
        try
        {
            if (dialog.ShowDialog() == true)
            {
                Navigate(active.MergeTilesBatch(dialog.Ranges));
                Message?.Invoke(this, $"已一次提交 {dialog.Ranges.Count} 组快捷合并。");
            }
        }
        finally { Map.SetMergePreview([]); }
    }
}

internal sealed class MergeTilesWindow : EditorDialog
{
    private sealed record TileChoice(int Type, string Label);

    public IReadOnlyList<CastleMergeRange> Ranges { get; private set; } = [];

    public MergeTilesWindow(CastleDocument document, IReadOnlyList<int> candidates, int preferred, IReadOnlySet<int> selected,
        IReadOnlyList<CastleCellBounds> areas, Action<IReadOnlyList<int>> draw, IReadOnlyDictionary<int, IReadOnlySet<int>>? cells = null) : base("快捷合并", 490)
    {
        int count = document.Steps.Count;
        AddTitle("快捷合并");
        AddNote().Text = "每组至少包含两个同类步骤。中间可以穿插其他类型的步骤，且两端之间不能有暂停。";
        AddLabel("施工类型");
        var choices = candidates.Select(id => new TileChoice(id, CastleCatalog.Name(id))).ToArray();
        var all = new TileChoice(0, "所有可合并类型（按同类分组）");
        var type = new ComboBox { ItemsSource = choices.Prepend(all), DisplayMemberPath = nameof(TileChoice.Label),
            SelectedItem = choices.FirstOrDefault(choice => choice.Type == preferred) ?? (areas.Count > 1 ? all : choices[0]),
            Margin = new Thickness(0, 3, 0, 6) };
        Panel.Children.Add(type);
        var first = TextField("起始步骤", (selected.Count > 1 ? selected.Min() + 1 : 1).ToString(CultureInfo.CurrentCulture));
        var last = TextField("结束步骤", (selected.Count > 1 ? selected.Max() + 1 : count).ToString(CultureInfo.CurrentCulture));
        var onlySelected = new CheckBox { Content = $"仅合并当前选中的步骤（{selected.Count} 步）", IsEnabled = selected.Count > 1,
            IsChecked = selected.Count > 1 && areas.Count == 0, Margin = new Thickness(0, 4, 0, 4) };
        Panel.Children.Add(onlySelected);
        if (cells is not null) { onlySelected.IsChecked = true; onlySelected.IsEnabled = false; }
        var onlyArea = new CheckBox { IsEnabled = areas.Count > 0, IsChecked = areas.Count > 0, Margin = new Thickness(0, 2, 0, 4),
            Content = areas.Count > 0 ? $"仅合并框选内的格子（{areas.Count} 块）" : "仅合并框选内的格子",
            ToolTip = "选择工具下按 Shift 拖动框选，按 Ctrl+Shift 拖动追加区域。" };
        Panel.Children.Add(onlyArea);
        var separate = new CheckBox { Content = "每个区域分别合并", IsChecked = areas.Count > 1,
            Visibility = areas.Count > 1 ? Visibility.Visible : Visibility.Collapsed,
            ToolTip = "取消勾选后，各个框选区域内的同类地块可合为一步。", Margin = new Thickness(20, 2, 0, 4) };
        Panel.Children.Add(separate);
        var summary = AddNote();
        var details = new ListBox { MaxHeight = 138, Margin = new Thickness(0, 5, 0, 0) };
        Panel.Children.Add(details);
        var error = AddNote();
        var commit = AddActions("确认合并", () =>
        {
            if (Ranges.Count > 0)
                DialogResult = true;
        });
        type.SelectionChanged += (_, _) => Refresh();
        first.TextChanged += (_, _) => Refresh();
        last.TextChanged += (_, _) => Refresh();
        onlySelected.Checked += (_, _) => Refresh();
        onlySelected.Unchecked += (_, _) => Refresh();
        onlyArea.Checked += (_, _) => Refresh();
        onlyArea.Unchecked += (_, _) => Refresh();
        separate.Checked += (_, _) => Refresh();
        separate.Unchecked += (_, _) => Refresh();
        Refresh();

        void Refresh()
        {
            Ranges = [];
            summary.Text = error.Text = "";
            commit.IsEnabled = false;
            details.Visibility = Visibility.Collapsed;
            separate.IsEnabled = onlyArea.IsChecked == true;
            if (!int.TryParse(first.Text, out int start) || !int.TryParse(last.Text, out int stop) ||
                start < 1 || stop < start || stop > count || type.SelectedItem is not TileChoice item)
            {
                ShowError(error, $"请输入 1–{count} 内的有效施工范围。");
                draw([]);
                return;
            }
            IReadOnlySet<int>? selectedSteps = onlySelected.IsChecked == true ? selected : null;
            var types = item.Type == 0 ? candidates : [item.Type];
            bool perArea = onlyArea.IsChecked == true && separate.IsChecked == true;
            var entries = perArea
                ? areas.SelectMany((area, index) => types.Select(id => (Label: $"区域 {index + 1} · {CastleCatalog.Name(id)}",
                    Range: new CastleMergeRange(id, start - 1, stop - 1, selectedSteps, Area: area, Cells: cells)))).ToArray()
                : types.Select(id => (Label: CastleCatalog.Name(id), Range: new CastleMergeRange(id, start - 1, stop - 1,
                    selectedSteps, Areas: onlyArea.IsChecked == true ? areas : null, Cells: cells))).ToArray();
            var batch = document.PreviewMergeBatch(entries.Select(entry => entry.Range).ToArray());
            var rows = entries.Zip(batch.Groups, (entry, preview) => (entry.Label, entry.Range, Preview: preview))
                .Where(row => item.Type != 0 || row.Preview.Steps > 0).ToArray();
            var ready = rows.Where(row => row.Preview.Problem is null).ToArray();
            draw(ready.SelectMany(row => row.Preview.Offsets).Distinct().ToArray());
            if (rows.Length > 0)
            {
                details.ItemsSource = rows.Select(row => row.Preview.Problem is { } issue
                    ? $"{row.Label} · 保留原步骤 · {issue}"
                    : $"{row.Label} · {row.Preview.Steps} 步、{row.Preview.Offsets.Count} 格 · 合并到原第 {row.Preview.Destination + 1} 步").ToArray();
                details.Visibility = Visibility.Visible;
            }
            if (batch.Problem is not null || ready.Length == 0)
            {
                ShowError(error, batch.Problem ?? "当前范围内没有符合条件的分组。");
                return;
            }
            summary.Text = $"可一次提交 {ready.Length} 组" + (rows.Length > ready.Length ? $"，另有 {rows.Length - ready.Length} 组保留原步骤。" : "。");
            Ranges = ready.Select(row => row.Range).ToArray();
            commit.IsEnabled = true;
        }
    }
}
