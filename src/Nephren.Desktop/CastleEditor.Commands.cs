using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Nephren.Core;

namespace Nephren.Desktop;

public partial class CastleEditor
{
    private bool CanBlueprintAction(BlueprintAction action, bool selectionContext = true)
    {
        if (IsReadOnly && action.Id is not ("copy" or "focus" or "focus-mode" or "play" or "fit" or "export" or "palette")) return false;
        if (document is null || OperationWindow.IsBusy || HasToolPaletteGesture || Map.IsDragging || orderSelection is not null || HasPlacementDraft || !IsEnabled) return false;
        if (action.Selection && (!selectionContext || selection.Count + selectedMarkers.Count == 0)) return false;
        if (action.Id is "group" or "order" && (partialCells.Count > 0 || action.Id == "order" && selection.Count == 0)) return false;
        return true;
    }
    private void ShowCommandPalette(bool selectionContext = true)
    {
        if (document is null || HasActiveInteraction || OperationWindow.IsBusy) return;
        var dialog = new BlueprintCommandWindow(BlueprintActionCatalog.Actions.Where(action => action.Id != "palette" && CanBlueprintAction(action, selectionContext)).ToArray(), () => editorPreferences.Shortcuts,
            owner => ConfigureBlueprintKeys(owner)) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() == true && dialog.SelectedAction is { } id) Run(() => ExecuteBlueprintAction(id));
    }
    private void ConfigureBlueprintKeys(Window? owner = null)
    {
        var dialog = new BlueprintBindingsWindow(editorPreferences.Shortcuts) { Owner = owner ?? Window.GetWindow(this) };
        if (dialog.ShowDialog() == true) editorPreferences = editorPreferences with { Shortcuts = dialog.Bindings };
    }
    private void ExecuteBlueprintAction(string id)
    {
        var action = BlueprintActionCatalog.Actions.FirstOrDefault(action => action.Id == id);
        if (action is null || !CanBlueprintAction(action)) return;
        if (id.StartsWith("tool.") && int.TryParse(id[5..], out int toolId) && CastleCatalog.Find(toolId) is { } tool)
        { UpdateSelectedTool(new ToolItem(tool, toolSections[tool.Group], artwork, mosques)); RefreshToolList(); Map.Focus(); return; }
        switch (id)
        {
            case "palette": ShowCommandPalette(); break;
            case "bindings": ConfigureBlueprintKeys(); break;
            case "copy": CopySelection(); break;
            case "paste": BeginPaste(); break;
            case "duplicate": BeginPasteFragment(document!.CopySelection(CurrentSelection())); break;
            case "array": BeginArray(); break;
            case "groups": ShowCreationManager(); break;
            case "group": new FragmentNameWindow("创建对象组", "新对象组", name => document!.AddObjectGroup(name, selection, selectedMarkers), "对象组名称") { Owner = Window.GetWindow(this) }.ShowDialog(); break;
            case "delete": DeleteSelectionClick(this, new RoutedEventArgs()); break;
            case "snap": SnapEnabled.IsChecked = !editorPreferences.SnapEnabled; CreationOptionsChanged(this, new RoutedEventArgs()); break;
            case "focus": FocusSelection(); break;
            case "focus-mode": ToggleFocusMode(); break;
            case "play": TogglePlayback(); break;
            case "order": BeginOrderTarget(); break;
            case "search": FocusToolSearch(); break;
            case "fit": Map.Fit(); break;
            case "export": ExportPreviewClick(this, new RoutedEventArgs()); break;
        }
    }
    private bool HandleBlueprintCommandKey(Key key, ModifierKeys modifiers, DependencyObject? source)
    {
        if (source is TextBoxBase or PasswordBox || Keyboard.FocusedElement is TextBoxBase or PasswordBox || ComparisonList.IsKeyboardFocusWithin) return false;
        bool inside = false; for (var node = source; node is not null; node = InputParent(node)) if (ReferenceEquals(node, this)) { inside = true; break; }
        if (!inside && !Map.IsKeyboardFocusWithin) return false;
        var chord = new BlueprintChord(key, modifiers);
        foreach (var action in BlueprintActionCatalog.Actions)
        {
            string binding = BlueprintActionCatalog.Binding(action, editorPreferences.Shortcuts);
            if (binding.Length == 0 || BlueprintActionCatalog.Parse(binding) != chord) continue;
            if (modifiers == ModifierKeys.None && !Map.IsKeyboardFocusWithin) return false;
            if (CanBlueprintAction(action)) { Run(() => ExecuteBlueprintAction(action.Id)); return true; }
        }
        // A remapped original key must not fall through to the legacy command route.
        return editorPreferences.Shortcuts?.Any(pair => BlueprintActionCatalog.Actions.First(action => action.Id == pair.Key) is { Keys.Length: > 0 } action &&
            BlueprintActionCatalog.Parse(action.Keys) == chord && pair.Value != action.Keys) == true;
    }
}

internal sealed class BlueprintCommandWindow : EditorDialog
{
    internal string? SelectedAction { get; private set; }
    internal readonly TextBox Search;
    internal readonly ListBox Results = new() { MinHeight = 140, MaxHeight = 340 };
    private sealed record Row(string Id, string Label) { public override string ToString() => Label; }
    internal BlueprintCommandWindow(BlueprintAction[] actions, Func<IReadOnlyDictionary<string, string>?> getBindings, Action<Window> settings) : base("蓝图命令", 630)
    {
        AddTitle("搜索蓝图命令"); Search = TextField("搜索操作、建筑或按键"); Panel.Children.Add(Results);
        var configure = new Button { Content = "快捷键设置…", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
        configure.Click += (_, _) => { settings(this); Refresh(); }; Panel.Children.Add(configure);
        AddActions("执行", Execute); Results.MouseDoubleClick += (_, _) => Execute();
        Search.TextChanged += (_, _) => Refresh(); Search.PreviewKeyDown += (_, e) => { if (e.Key == Key.Down && Results.Items.Count > 0) { Results.Focus(); e.Handled = true; } };
        Results.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter) { Execute(); e.Handled = true; } };
        Loaded += (_, _) => Search.Focus(); Refresh(); FitToWorkArea();
        void Refresh()
        {
            var bindings = getBindings();
            string query = Search.Text.Trim(); Results.ItemsSource = actions.Where(action => (action.Name + " " + BlueprintActionCatalog.Binding(action, bindings)).Contains(query, StringComparison.OrdinalIgnoreCase))
                .Select(action => new Row(action.Id, action.Name + (BlueprintActionCatalog.Binding(action, bindings) is { Length: > 0 } keys ? "    " + keys : ""))).ToArray();
            if (Results.Items.Count > 0) Results.SelectedIndex = 0;
        }
        void Execute() { if (Results.SelectedItem is Row row) { SelectedAction = row.Id; DialogResult = true; } }
    }
}

internal sealed class BlueprintBindingsWindow : EditorDialog
{
    internal Dictionary<string, string> Bindings { get; private set; }
    private readonly ComboBox action;
    private readonly TextBox keys;
    internal BlueprintBindingsWindow(IReadOnlyDictionary<string, string>? bindings) : base("蓝图快捷键设置", 570)
    {
        Bindings = bindings?.ToDictionary(pair => pair.Key, pair => pair.Value) ?? [];
        AddTitle("蓝图快捷键");
        action = new ComboBox { ItemsSource = BlueprintActionCatalog.Actions, DisplayMemberPath = "Name", SelectedIndex = 0 }; Panel.Children.Add(action);
        keys = TextField("选中后按下要使用的快捷键"); keys.IsReadOnly = true;
        var error = AddNote(); error.TextWrapping = TextWrapping.Wrap;
        var controls = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) }; Panel.Children.Add(controls);
        Add("绑定此键", () => { var next = new Dictionary<string, string>(Bindings) { [Current.Id] = keys.Text }; BlueprintActionCatalog.Validate(next); Bindings = next; error.Text = "已设置 · 点击保存生效"; });
        Add("取消此绑定", () => { Bindings[Current.Id] = ""; Refresh(); });
        Add("恢复此项默认", () => { Bindings.Remove(Current.Id); Refresh(); });
        Add("恢复全部默认", () => { Bindings.Clear(); Refresh(); });
        action.SelectionChanged += (_, _) => Refresh();
        keys.ToolTip = "在此按下组合键录入；Tab 切换字段，Esc 关闭窗口。";
        keys.PreviewKeyDown += (_, e) => { Key key = e.Key == Key.System ? e.SystemKey : e.Key; if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.Tab or Key.Escape or Key.Enter) return; keys.Text = new BlueprintChord(key, Keyboard.Modifiers).ToString(); e.Handled = true; };
        AddActions("保存", () => { try { BlueprintActionCatalog.Validate(Bindings); DialogResult = true; } catch (InvalidDataException problem) { ShowError(error, problem.Message); } });
        Refresh(); FitToWorkArea();
        void Refresh() { keys.Text = BlueprintActionCatalog.Binding(Current, Bindings); error.Text = "在按键框录入组合后点击“绑定此键”，最后保存设置。"; }
        void Add(string text, Action apply) { var button = new Button { Content = text, Margin = new Thickness(0, 0, 6, 4) }; button.Click += (_, _) => { try { apply(); } catch (InvalidDataException problem) { ShowError(error, problem.Message); } }; controls.Children.Add(button); }
    }
    private BlueprintAction Current => (BlueprintAction)action.SelectedItem;
}
