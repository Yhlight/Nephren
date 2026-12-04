using System.IO;
using System.Windows;
using System.Windows.Controls;
using Nephren.Core;

namespace Nephren.Desktop;

public partial class CastleEditor
{
    private void AddCreationActions(ContextMenu menu, bool selected)
    {
        if (document is null) return;
        ContextActions.Add(menu, "搜索蓝图命令…", (_, _) => ShowCommandPalette(selected), tooltip: "按操作名称搜索当前上下文可用的命令，并查看或修改快捷键。").InputGestureText = BlueprintActionCatalog.Binding(BlueprintActionCatalog.Actions[0], editorPreferences.Shortcuts);
        if (selected)
        {
            var symmetry = document.Guides.Where(line => line.Symmetry).ToArray();
            if (symmetry.Length > 0)
            {
                var mirrors = new MenuItem { Header = "围绕对称轴镜像", IsEnabled = partialCells.Count == 0 && selection.Count + selectedMarkers.Count > 0 }; menu.Items.Add(mirrors);
                foreach (var axis in symmetry)
                {
                    var item = new MenuItem { Header = (axis.Axis == CastleGuideAxis.Vertical ? "垂直轴 X " : "水平轴 Y ") + axis.Coordinate, ToolTip = "移动原选区到轴的另一侧并镜像；Enter 应用，Esc 取消。复制一侧布局时可先复制并放置副本。" };
                    item.Click += (_, _) => Run(() => MirrorAboutGuide(axis)); mirrors.Items.Add(item);
                }
            }
            ContextActions.Add(menu, "阵列复制…", (_, _) => Run(BeginArray), selection.Count + selectedMarkers.Count > 0,
                "指定行列数和间距，预览全部副本后一次应用。原选区保留，Ctrl+Z 撤销整批阵列。");
            var groups = new MenuItem { Header = "对象组", ToolTip = "命名多个独立施工步骤和标记，整体选择、移动、复制或锁定。" }; menu.Items.Add(groups);
            var create = new MenuItem { Header = "将所选对象编组…", IsEnabled = partialCells.Count == 0 && selection.Count + selectedMarkers.Count > 0 };
            create.Click += (_, _) => Run(() => new FragmentNameWindow("创建对象组", "新对象组", name => document.AddObjectGroup(name, selection, selectedMarkers), "对象组名称") { Owner = Window.GetWindow(this) }.ShowDialog());
            groups.Items.Add(create);
            var chosenSteps = selection.Select(document.StepIdentity).ToHashSet(); var chosenMarkers = selectedMarkers.Select(document.MarkerIdentity).ToHashSet();
            foreach (var group in document.ObjectGroups.Where(group => group.Steps.Any(chosenSteps.Contains) || group.Markers.Any(chosenMarkers.Contains)))
            {
                var choose = new MenuItem { Header = "选择整组 · " + group.Name }; choose.Click += (_, _) => SelectObjectGroup(group.Id); groups.Items.Add(choose);
                var protect = new MenuItem { Header = "锁定整组 · " + group.Name }; protect.Click += (_, _) => Run(() => document.SetLayoutLocks(group.Steps.Select(document.FindStep).Where(index => index >= 0).ToHashSet(), group.Markers.Select(document.FindMarker).Where(index => index >= 0).ToHashSet(), true)); groups.Items.Add(protect);
            }
        }
        ContextActions.Add(menu, "管理对象组与参考线…", (_, _) => ShowCreationManager(), tooltip: "选择、改名或解散对象组；添加和移除水平、垂直参考线及对称轴。");
    }
    private void MirrorAboutGuide(CastleGuide guide)
    {
        if (document is null || partialCells.Count > 0 || !ResolveBrushDraft()) return;
        if (LockedSelectionProblem(selection, selectedMarkers) is { } problem) throw new InvalidDataException(problem);
        var fragment = document.CopySelection(selection, selectedMarkers); var raw = fragment.ReadForPreview();
        var bounds = BoundsOf(raw.Steps.SelectMany(step => step.Offsets.SelectMany(offset => CastleCatalog.Footprint(step.Type, CastleCell.FromOffset(offset))).Where(tile => !tile.Reserved).Select(tile => tile.Cell))
            .Concat(raw.Markers.Select(marker => CastleCell.FromOffset(marker.Offset))));
        if (bounds is not { } box) return;
        bool vertical = guide.Axis == CastleGuideAxis.Vertical;
        var changed = fragment.Transform(vertical ? CastleTransform.MirrorHorizontal : CastleTransform.MirrorVertical);
        var transformed = changed.ReadForPreview();
        var changedBox = BoundsOf(transformed.Steps.SelectMany(step => step.Offsets.SelectMany(offset => CastleCatalog.Footprint(step.Type, CastleCell.FromOffset(offset))).Where(tile => !tile.Reserved).Select(tile => tile.Cell))
            .Concat(transformed.Markers.Select(marker => CastleCell.FromOffset(marker.Offset))))!.Value;
        int dx = vertical ? 2 * guide.Coordinate - (box.Right + 1) - changedBox.Left : 0;
        int dy = !vertical ? 2 * guide.Coordinate - (box.Top + 1) - changedBox.Bottom : 0;
        SelectDefaultTool(); transformDraft = new(fragment.ToJson(), changed.ToJson(), selection.Order().ToArray(), selectedMarkers.Order().ToArray(), new(changed.Origin.X + dx, changed.Origin.Y + dy));
        Map.SetPasteMode(true); ShowTransformDraft(); Map.Focus();
    }
    private void SelectObjectGroup(Guid id)
    {
        if (document?.ObjectGroups.FirstOrDefault(group => group.Id == id) is not { } group) return;
        if (!ResolveBrushDraft()) return;
        partialCells.Clear(); var chosen = group.Steps.Select(document.FindStep).Where(index => index >= 0).ToArray();
        bool previous = suppressFollowSelection; suppressFollowSelection = true;
        try { SelectSteps(chosen, chosen.LastOrDefault(stepIndex), group.Markers.Select(document.FindMarker).Where(index => index >= 0)); FocusSelection(); }
        finally { suppressFollowSelection = previous; }
    }
    private void ShowCreationManager()
    {
        if (document is null || !ResolveBrushDraft()) return;
        var dialog = new CastleCreationWindow(document) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() == true && dialog.SelectedGroup is { } id) SelectObjectGroup(id);
    }
    private void BeginArray()
    {
        if (document is null || !ResolveBrushDraft() || selection.Count + selectedMarkers.Count == 0) return;
        StopPlayback();
        var source = document.CopySelection(CurrentSelection()); var fingerprint = document.CaptureComparison().Fingerprint;
        int insert = InsertIndex; CastleFragment? repeated = null;
        var cells = selection.SelectMany(index => steps[index].Offsets.SelectMany(offset => CastleCatalog.Footprint(steps[index].Type, CastleCell.FromOffset(offset))).Where(tile => !tile.Reserved).Select(tile => tile.Cell)).ToArray();
        int width = cells.Length == 0 ? 3 : cells.Max(cell => cell.X) - cells.Min(cell => cell.X) + 2;
        CastlePastePreview Preview(int columns, int rows, int x, int y)
        {
            if (document.CaptureComparison().Fingerprint != fingerprint) throw new InvalidDataException("来源蓝图已变化，请重新开始阵列复制。");
            repeated = source.Repeat(columns, rows, x, y);
            var result = document.PreviewPaste(repeated, insert, repeated.Origin);
            Map.SetStagedPlacement(new("阵列复制", result.Cells, result.CanPaste ? [] : result.Cells, result.Problem, result.Steps, Markers: result.Markers));
            return result;
        }
        try
        {
            var dialog = new CastleArrayWindow(Preview, () =>
            {
                if (repeated is null || document.CaptureComparison().Fingerprint != fingerprint) throw new InvalidDataException("来源蓝图已变化，请重新预览。");
                var placed = document.Paste(repeated, insert, repeated.Origin);
                SelectSteps(Enumerable.Range(placed.FirstStep, placed.StepCount), placed.FirstStep + placed.StepCount - 1, Enumerable.Range(placed.FirstMarker, placed.MarkerCount));
            }, Math.Min(width, 99)) { Owner = Window.GetWindow(this) };
            dialog.ShowDialog();
        }
        finally { Map.SetStagedPlacement(null); }
    }
}

internal sealed class CastleArrayWindow : EditorDialog
{
    internal readonly TextBox ColumnsField, RowsField, SpacingXField, SpacingYField;
    internal readonly Button ApplyButton;
    internal CastleArrayWindow(Func<int, int, int, int, CastlePastePreview> preview, Action apply, int spacing) : base("阵列复制", 470)
    {
        AddTitle("阵列复制");
        AddNote().Text = "行列数包含原选区位置；向右、向下按间距生成副本，原选区保留。";
        ColumnsField = TextField("列数（含原选区）", "3"); RowsField = TextField("行数（含原选区）", "1");
        SpacingXField = TextField("横向间距（格）", spacing.ToString()); SpacingYField = TextField("纵向间距（格，正数向下）", spacing.ToString());
        var report = AddNote(); report.TextWrapping = TextWrapping.Wrap;
        bool valid = false;
        ApplyButton = AddActions("应用阵列", () =>
        {
            Refresh(); if (!valid) return;
            try { apply(); DialogResult = true; } catch (Exception error) when (error is InvalidDataException or IOException) { ShowError(report, error.Message); }
        });
        foreach (var input in new[] { ColumnsField, RowsField, SpacingXField, SpacingYField }) input.TextChanged += (_, _) => Refresh();
        Refresh(); FitToWorkArea();
        void Refresh()
        {
            valid = false;
            try
            {
                if (!int.TryParse(ColumnsField.Text, out int columns) || !int.TryParse(RowsField.Text, out int rows) || !int.TryParse(SpacingXField.Text, out int x) || !int.TryParse(SpacingYField.Text, out int y)) throw new InvalidDataException("请输入整数行列数和间距。");
                var result = preview(columns, rows, x, y); valid = result.CanPaste;
                report.Text = result.Problem ?? $"新增 {result.Steps.Count} 个施工步骤、{result.Markers.Count} 个标记 · 整批一次撤销";
            }
            catch (Exception error) when (error is InvalidDataException or ArgumentException) { report.Text = error.Message; }
            report.Foreground = (System.Windows.Media.Brush)FindResource(valid ? "Muted" : "Error"); if (ApplyButton is { } button) button.IsEnabled = valid;
        }
    }
}

internal sealed class CastleCreationWindow : EditorDialog
{
    internal Guid? SelectedGroup { get; private set; }
    internal readonly ListBox GroupList = new() { DisplayMemberPath = "Name", MinHeight = 100, MaxHeight = 190 };
    internal readonly ListBox GuideList = new() { MinHeight = 75, MaxHeight = 150 };
    private sealed record GuideRow(Guid Id, string Label) { public override string ToString() => Label; }
    internal CastleCreationWindow(CastleDocument document) : base("对象组与参考线", 570)
    {
        AddTitle("对象组与参考线"); AddLabel("对象组"); Panel.Children.Add(GroupList);
        var actions = new WrapPanel { Margin = new Thickness(0, 6, 0, 9) }; Panel.Children.Add(actions);
        void Button(Panel target, string text, Action action)
        {
            var button = new Button { Content = text, Margin = new Thickness(0, 0, 6, 4) }; target.Children.Add(button);
            button.Click += (_, _) => { try { action(); Refresh(); } catch (InvalidDataException error) { WorkspaceMessageBox.Show(this, error.Message, "对象组与参考线", MessageBoxButton.OK, MessageBoxImage.Information, MessageBoxResult.OK); } };
        }
        Button(actions, "选择整组", () => { if (GroupList.SelectedItem is CastleObjectGroup group) { SelectedGroup = group.Id; DialogResult = true; } });
        Button(actions, "改名…", () => { if (GroupList.SelectedItem is CastleObjectGroup group) new FragmentNameWindow("对象组改名", group.Name, name => document.RenameObjectGroup(group.Id, name), "对象组名称") { Owner = this }.ShowDialog(); });
        Button(actions, "解散组", () => { if (GroupList.SelectedItem is CastleObjectGroup group) document.RemoveObjectGroup(group.Id); });
        Button(actions, "解锁整组", () => { if (GroupList.SelectedItem is CastleObjectGroup group) document.SetLayoutLocks(group.Steps.Select(document.FindStep).Where(index => index >= 0).ToHashSet(), group.Markers.Select(document.FindMarker).Where(index => index >= 0).ToHashSet(), false); });
        AddLabel("参考线与对称轴"); Panel.Children.Add(GuideList);
        var axis = new ComboBox { ItemsSource = new[] { "垂直线（X）", "水平线（Y）" }, SelectedIndex = 0, Margin = new Thickness(0, 6, 0, 4) }; Panel.Children.Add(axis);
        var coordinate = TextField("坐标（1–99）", "50"); var symmetry = new CheckBox { Content = "作为对称轴", Margin = new Thickness(0, 2, 0, 6) }; Panel.Children.Add(symmetry);
        var lines = new WrapPanel(); Panel.Children.Add(lines);
        Button(lines, "添加参考线", () => { if (!int.TryParse(coordinate.Text, out int value)) throw new InvalidDataException("请输入 1–99 的整数坐标。"); document.AddGuide((CastleGuideAxis)axis.SelectedIndex, value, symmetry.IsChecked == true); });
        Button(lines, "移除所选线", () => { if (GuideList.SelectedItem is GuideRow line) document.RemoveGuide(line.Id); });
        var close = new Button { Content = "关闭", IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) }; close.Click += (_, _) => Close(); Panel.Children.Add(close);
        GroupList.MouseDoubleClick += (_, _) => { if (GroupList.SelectedItem is CastleObjectGroup group) { SelectedGroup = group.Id; DialogResult = true; } };
        Refresh(); FitToWorkArea(close);
        void Refresh()
        {
            var selected = (GroupList.SelectedItem as CastleObjectGroup)?.Id; GroupList.ItemsSource = document.ObjectGroups.ToArray(); GroupList.SelectedItem = document.ObjectGroups.FirstOrDefault(group => group.Id == selected);
            GuideList.ItemsSource = document.Guides.Select(line => new GuideRow(line.Id, $"{(line.Axis == CastleGuideAxis.Vertical ? "X" : "Y")} = {line.Coordinate}" + (line.Symmetry ? " · 对称轴" : ""))).ToArray();
        }
    }
}
