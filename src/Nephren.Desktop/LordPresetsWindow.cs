using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Microsoft.Win32;
using Nephren.Core;

namespace Nephren.Desktop;

internal sealed class PresetFieldRow : INotifyPropertyChanged
{
    private bool use;
    public bool Use { get => use; set { use = value; PropertyChanged?.Invoke(this, new(nameof(Use))); } }
    public required string Id { get; init; }
    public required string Category { get; init; }
    public required string Label { get; init; }
    public required string Before { get; init; }
    public required string After { get; init; }
    public event PropertyChangedEventHandler? PropertyChanged;
}
internal static class PresetGrid
{
    internal static DataGridTemplateColumn SelectColumn()
    {
        var box = new FrameworkElementFactory(typeof(CheckBox)); box.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, new Binding("Use") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }); box.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center); box.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        return new DataGridTemplateColumn { Header = "应用", Width = 45, CellTemplate = new DataTemplate { VisualTree = box } };
    }
    internal static void Style(DataGrid grid)
    {
        object Resource(string key) => Application.Current.FindResource(key);
        grid.Resources[SystemColors.WindowBrushKey] = Resource("Surface"); grid.Resources[SystemColors.ControlBrushKey] = Resource("Surface");
        grid.Background = grid.RowBackground = (Brush)Resource("Surface"); grid.Foreground = (Brush)Resource("Text"); grid.AlternatingRowBackground = (Brush)Resource("Raised"); grid.BorderBrush = grid.HorizontalGridLinesBrush = (Brush)Resource("Border"); grid.GridLinesVisibility = DataGridGridLinesVisibility.Horizontal; grid.HeadersVisibility = DataGridHeadersVisibility.Column;
        var headers = new Style(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader)); headers.Setters.Add(new Setter(Control.BackgroundProperty, Resource("Raised"))); headers.Setters.Add(new Setter(Control.ForegroundProperty, Resource("Text"))); headers.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(6))); grid.ColumnHeaderStyle = headers;
        var row = new Style(typeof(DataGridRow)); row.Setters.Add(new Setter(Control.BackgroundProperty, Resource("Surface"))); row.Setters.Add(new Setter(Control.ForegroundProperty, Resource("Text"))); grid.RowStyle = row;
        var cell = new Style(typeof(DataGridCell)); cell.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent)); cell.Setters.Add(new Setter(Control.ForegroundProperty, Resource("Text"))); cell.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0))); grid.CellStyle = cell;
        foreach (var column in grid.Columns.OfType<DataGridTextColumn>())
        {
            var text = new Style(typeof(TextBlock)); text.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis)); text.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, column.Binding)); text.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(4))); column.ElementStyle = text;
        }
    }
    internal static DataGrid Create(bool before)
    {
        var grid = new DataGrid { AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false, MaxHeight = 340, MinHeight = 130, SelectionMode = DataGridSelectionMode.Single, EnableRowVirtualization = true, HeadersVisibility = DataGridHeadersVisibility.Column, Margin = new(0, 8, 0, 8) };
        grid.Columns.Add(SelectColumn());
        grid.Columns.Add(new DataGridTextColumn { Header = "分类", Binding = new Binding("Category"), IsReadOnly = true, Width = 105 });
        grid.Columns.Add(new DataGridTextColumn { Header = "参数", Binding = new Binding("Label"), IsReadOnly = true, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        if (before) grid.Columns.Add(new DataGridTextColumn { Header = "当前值", Binding = new Binding("Before"), IsReadOnly = true, Width = 120 });
        grid.Columns.Add(new DataGridTextColumn { Header = before ? "预设值" : "值", Binding = new Binding("After"), IsReadOnly = true, Width = 120 });
        Style(grid); return grid;
    }
}
internal sealed class LordPresetCaptureWindow : EditorDialog
{
    internal LordBehaviorPreset? Preset { get; private set; }
    internal LordPresetCaptureWindow(LordDocument document) : base("保存行为预设", 800)
    {
        ((Border)Content).Background = (Brush)FindResource("Background");
        AddTitle("选择保存的参数"); var name = TextField("预设名称", "新行为预设");
        var raw = System.Text.Json.Nodes.JsonNode.Parse(document.ToJson())!["lord"]!;
        var rows = LordSchema.Fields.Select(field => new PresetFieldRow { Id = field.Id, Category = LordOptionGroups.CategoryOf(field), Label = field.Label, Before = "", After = LordBehaviorPreset.Display(raw[field.Id]), Use = false }).ToArray();
        var category = new ComboBox { ItemsSource = LordOptionGroups.Categories, SelectedItem = "经济与市场" }; Panel.Children.Add(category);
        category.Background = (Brush)FindResource("Raised"); category.Foreground = (Brush)FindResource("Text"); category.BorderBrush = (Brush)FindResource("Border");
        var grid = PresetGrid.Create(false); Panel.Children.Add(grid); var controls = new WrapPanel(); Panel.Children.Add(controls);
        Add("选中此分类", true); Add("取消此分类", false);
        var error = AddNote(); var save = AddActions("保存预设", () => { try { grid.CommitEdit(); Preset = LordBehaviorPreset.Capture(name.Text, document, rows.Where(row => row.Use).Select(row => row.Id)); DialogResult = true; } catch (InvalidDataException problem) { ShowError(error, problem.Message); } });
        FeatureGuide.AttachHelp(this, save, "behavior-presets", "behavior");
        category.SelectionChanged += (_, _) => Refresh(); Refresh(); FitToWorkArea();
        void Refresh() => grid.ItemsSource = rows.Where(row => row.Category == category.SelectedItem?.ToString()).ToArray();
        void Add(string text, bool selected) { var button = new Button { Content = text, Margin = new(0, 0, 7, 0) }; button.Click += (_, _) => { foreach (var row in rows.Where(row => row.Category == category.SelectedItem?.ToString())) row.Use = selected; }; controls.Children.Add(button); }
    }
}
internal sealed class LordPresetsWindow : EditorDialog
{
    private readonly ListBox presets = new() { DisplayMemberPath = "Name", MaxHeight = 120, MinHeight = 70 };
    private readonly DataGrid grid = PresetGrid.Create(true);
    private readonly LordPresetLibrary library;
    private readonly LordDocument? document;
    private readonly TextBlock status;
    private PresetFieldRow[] fields = [];
    internal LordPresetsWindow(LordPresetLibrary library, LordDocument? document, Action<LordBehaviorPreset?>? batch) : base("行为预设", 820)
    {
        this.library = library; this.document = document; AddTitle("行为预设");
        ((Border)Content).Background = (Brush)FindResource("Background"); presets.Background = (Brush)FindResource("Surface"); presets.Foreground = (Brush)FindResource("Text");
        var buttons = new WrapPanel(); Panel.Children.Add(buttons);
        Add("从当前行为创建…", Capture, document is not null); Add("导入预设…", Import, true); Add("批量记录…", () => batch?.Invoke(null), batch is not null);
        Panel.Children.Add(presets); Panel.Children.Add(grid); status = AddNote();
        presets.ContextMenu = new ContextMenu(); presets.ContextMenuOpening += (_, e) =>
        {
            var menu = presets.ContextMenu; menu.Items.Clear(); if (presets.SelectedItem is not LordPresetItem item) { e.Handled = true; return; }
            ContextActions.Add(menu, "预设改名…", (_, _) => Run(() => { new FragmentNameWindow("预设改名", item.Name, name => library.Rename(item, name), "预设名称") { Owner = this }.ShowDialog(); Reload(item.Id); }));
            ContextActions.Add(menu, "导出预设…", (_, _) => Run(() => { var picker = new SaveFileDialog { Filter = "行为预设|*" + LordPresetLibrary.Extension, FileName = item.Name + LordPresetLibrary.Extension }; if (picker.ShowDialog(this) == true) library.Export(item, picker.FileName, true); }));
            ContextActions.Add(menu, "删除预设", (_, _) => Run(() => { library.Delete(item); Reload(); }));
        };
        var apply = AddActions("应用所选参数", () => Run(() => { var preset = Chosen(); if (document is null) return; preset.Apply(document); Refresh(preset.Fields.ToHashSet()); }), "关闭"); apply.IsEnabled = document is not null;
        FeatureGuide.AttachHelp(this, apply, "behavior-presets", "behavior");
        var applyBatch = new Button { Content = "批量应用…", IsEnabled = batch is not null, HorizontalAlignment = HorizontalAlignment.Left, ToolTip = "选择其他领主的行为文件，逐项查看差异后应用。" }; Panel.Children.Insert(Panel.Children.Count - 1, applyBatch);
        applyBatch.Click += (_, _) => Run(() => batch?.Invoke(Chosen()));
        presets.SelectionChanged += (_, _) => Refresh(); Reload(); FitToWorkArea();
        void Add(string label, Action action, bool enabled) { var button = new Button { Content = label, IsEnabled = enabled, Margin = new(0, 0, 7, 7) }; button.Click += (_, _) => Run(action); buttons.Children.Add(button); }
        void Capture() { var dialog = new LordPresetCaptureWindow(document!) { Owner = this }; if (dialog.ShowDialog() == true) Reload(library.Add(dialog.Preset!).Id); }
        void Import() { var picker = new OpenFileDialog { Filter = "行为预设|*" + LordPresetLibrary.Extension }; if (picker.ShowDialog(this) == true) Reload(library.Import(picker.FileName).Id); }
    }
    private LordBehaviorPreset Chosen()
    {
        grid.CommitEdit(); if (presets.SelectedItem is not LordPresetItem item) throw new InvalidDataException("请先选择预设。"); return item.Preset.Select(fields.Where(field => field.Use).Select(field => field.Id));
    }
    private void Reload(Guid? id = null) { presets.ItemsSource = library.List(); presets.SelectedItem = presets.Items.Cast<LordPresetItem>().FirstOrDefault(item => item.Id == id) ?? presets.Items.Cast<LordPresetItem>().FirstOrDefault(); Refresh(); }
    private void Refresh(IReadOnlySet<string>? selected = null)
    {
        if (presets.SelectedItem is not LordPresetItem item) { grid.ItemsSource = null; status.Text = library.ReadProblems.Count > 0 ? string.Join("\n", library.ReadProblems) : "从当前行为选择参数，创建第一份预设。"; return; }
        var values = System.Text.Json.Nodes.JsonNode.Parse(item.Preset.ToJson())!["values"]!.AsObject(); var current = document is null ? null : System.Text.Json.Nodes.JsonNode.Parse(document.ToJson())!["lord"];
        fields = values.Select(pair => { var field = LordSchema.Fields.Single(field => field.Id == pair.Key); return new PresetFieldRow { Id = pair.Key, Category = LordOptionGroups.CategoryOf(field), Label = field.Label, Use = selected?.Contains(pair.Key) ?? true, Before = LordBehaviorPreset.Display(current?[pair.Key]), After = LordBehaviorPreset.Display(pair.Value) }; }).ToArray(); grid.ItemsSource = fields;
        status.Text = document is null ? $"{fields.Length} 个参数 · 选择参数后批量应用" : $"{fields.Length} 个参数 · 当前行为有 {item.Preset.Preview(document).Count} 项差异";
    }
    private void Run(Action action) { try { action(); } catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException) { ShowError(status, error.Message); } }
}
