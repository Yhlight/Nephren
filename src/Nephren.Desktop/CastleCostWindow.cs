using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Nephren.Core;

namespace Nephren.Desktop;

internal sealed class CastleCostWindow : EditorDialog
{
    private readonly DataGrid rows;
    private readonly ComboBox resource;
    internal int? SelectedType { get; private set; }
    private sealed record CostRow(int Type, string Name, int Quantity, string Unit, string Price, string Subtotal);
    internal CastleCostWindow(CastleStatisticsResult result, CastleCostProfile profile, string scope) : base("蓝图成本明细", 860)
    {
        SizeToContent = SizeToContent.Manual; ResizeMode = ResizeMode.CanResize;
        Width = Math.Min(860, SystemParameters.WorkArea.Width); Height = Math.Min(650, SystemParameters.WorkArea.Height);
        MinWidth = Math.Min(640, Width); MinHeight = Math.Min(420, Height);
        var root = new Grid(); ((Border)Content).Child = root; ((Border)Content).Background = (Brush)FindResource("Background");
        foreach (var size in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto }) root.RowDefinitions.Add(new() { Height = size });
        root.Children.Add(new TextBlock { Text = "成本明细 · " + scope, Style = (Style)FindResource("Heading"), Margin = new Thickness(0, 0, 0, 8) });
        var summary = new TextBlock { Text = string.Join(" · ", profile.Resources.Select((name, index) => $"{name} {result.Materials[index]:N0}")), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
        Grid.SetRow(summary, 1); root.Children.Add(summary);
        resource = new ComboBox { ItemsSource = profile.Resources, SelectedIndex = 0, Width = 170, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 8), Background = (Brush)FindResource("Raised"), Foreground = (Brush)FindResource("Text"), ToolTip = "选择要查看的材料。" };
        AutomationProperties.SetName(resource, "成本明细资源"); Grid.SetRow(resource, 2); root.Children.Add(resource);
        rows = new DataGrid { AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, CanUserDeleteRows = false, HeadersVisibility = DataGridHeadersVisibility.Column,
            Background = (Brush)FindResource("Surface"), Foreground = (Brush)FindResource("Text"), RowBackground = (Brush)FindResource("Surface"), AlternatingRowBackground = (Brush)FindResource("Raised"), BorderBrush = (Brush)FindResource("Border"), GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
            HorizontalGridLinesBrush = (Brush)FindResource("Border"), SelectionMode = DataGridSelectionMode.Single, SelectionUnit = DataGridSelectionUnit.FullRow };
        var headers = new Style(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader)); headers.Setters.Add(new Setter(BackgroundProperty, FindResource("Raised"))); headers.Setters.Add(new Setter(ForegroundProperty, FindResource("Text"))); headers.Setters.Add(new Setter(PaddingProperty, new Thickness(7))); rows.ColumnHeaderStyle = headers;
        var cellStyle = new Style(typeof(DataGridCell)); cellStyle.Setters.Add(new Setter(PaddingProperty, new Thickness(7, 5, 7, 5))); cellStyle.Setters.Add(new Setter(BorderThicknessProperty, new Thickness(0))); rows.CellStyle = cellStyle;
        foreach (var (title, binding, width) in new[] { ("类型", "Name", 2d), ("数量", "Quantity", 1d), ("计价单位", "Unit", 1d), ("单价", "Price", 1d), ("小计", "Subtotal", 1d) })
            rows.Columns.Add(new DataGridTextColumn { Header = title, Binding = new Binding(binding), Width = new DataGridLength(width, DataGridLengthUnitType.Star), MinWidth = 65 });
        AutomationProperties.SetName(rows, "蓝图材料成本明细"); Grid.SetRow(rows, 3); root.Children.Add(rows);
        var footer = new DockPanel { Margin = new Thickness(0, 10, 0, 0) }; var close = new Button { Content = "关闭", IsCancel = true }; close.Click += (_, _) => Close(); DockPanel.SetDock(close, Dock.Right); footer.Children.Add(close);
        footer.Children.Add(new TextBlock { Text = $"{result.Lines.Count} 类 · 待定价 {result.UnknownTypes.Count} 类\n合计按整单位备料 · 双击项目或按 Enter 定位", TextWrapping = TextWrapping.Wrap, Style = (Style)FindResource("MutedLabel") }); Grid.SetRow(footer, 4); root.Children.Add(footer);
        resource.SelectionChanged += (_, _) => Refresh();
        rows.MouseDoubleClick += (_, e) => { if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(rows, source) is DataGridRow) Locate(); };
        rows.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter) { Locate(); e.Handled = true; } }; Refresh();
        void Refresh()
        {
            int index = Math.Max(0, resource.SelectedIndex);
            rows.ItemsSource = result.Lines.Select(line => new CostRow(line.Type, CastleCatalog.Name(line.Type), line.Quantity, $"每 {line.UnitQuantity} {line.Unit}", line.UnitCosts is null ? "待定价" : line.UnitCosts[index].ToString("N0"), line.Subtotals is null ? "待定价" : line.Subtotals[index].ToString("0.##"))).ToArray();
        }
        void Locate() { if (rows.SelectedItem is CostRow row) { SelectedType = row.Type; DialogResult = true; } }
    }
}
