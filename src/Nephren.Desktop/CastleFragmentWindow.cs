using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Nephren.Core;

namespace Nephren.Desktop;

internal sealed class FragmentNameWindow : EditorDialog
{
    internal FragmentNameWindow(string title, string name, Action<string> save, string label = "片段名称") : base(title, 390)
    {
        AddTitle(title); var input = TextField(label, name); var error = AddNote();
        AddActions("保存", () =>
        {
            try { save(input.Text); DialogResult = true; }
            catch (Exception problem) when (problem is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException) { ShowError(error, problem.Message); }
        });
        Loaded += (_, _) => { input.Focus(); input.SelectAll(); };
    }
}

internal sealed class CastleFragmentWindow : EditorDialog
{
    private sealed class Row(CastleLibraryItem item, Func<CastleLibraryItem, ImageSource> render)
    {
        public CastleLibraryItem Item { get; } = item;
        public string Name => Item.Name;
        public string Summary => $"{Item.Fragment.StepCount} 步 · {Item.Fragment.MarkerCount} 个标记";
        private ImageSource? thumbnail;
        public ImageSource Thumbnail => thumbnail ??= render(Item);
    }
    private readonly CastleFragmentLibrary library;
    private readonly CastleArtwork? artwork;
    private readonly TextBox search = new() { MinHeight = 30 };
    private readonly ListBox list = new() { Height = 285, Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBlock status;
    internal CastleLibraryItem? Chosen { get; private set; }
    internal CastleFragmentWindow(CastleFragmentLibrary library, CastleArtwork? artwork) : base("Nephren 蓝图片段库", 620)
    {
        this.library = library; this.artwork = artwork;
        ((Border)Content).Background = (Brush)FindResource("Background");
        search.Background = (Brush)FindResource("Raised"); search.Foreground = (Brush)FindResource("Text"); search.BorderBrush = (Brush)FindResource("Border");
        list.Background = (Brush)FindResource("Surface"); list.Foreground = (Brush)FindResource("Text"); list.BorderBrush = (Brush)FindResource("Border");
        AddTitle("蓝图片段库");
        System.Windows.Automation.AutomationProperties.SetName(search, "搜索蓝图片段"); search.ToolTip = "搜索片段名称";
        AddLabel("搜索片段"); Panel.Children.Add(search); Panel.Children.Add(list);
        var root = new FrameworkElementFactory(typeof(DockPanel));
        var image = new FrameworkElementFactory(typeof(Image)); image.SetValue(FrameworkElement.WidthProperty, 82d); image.SetValue(FrameworkElement.HeightProperty, 60d);
        image.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 10, 0)); image.SetBinding(Image.SourceProperty, new Binding(nameof(Row.Thumbnail))); root.AppendChild(image);
        var text = new FrameworkElementFactory(typeof(StackPanel)); text.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        foreach (string property in new[] { nameof(Row.Name), nameof(Row.Summary) })
        { var label = new FrameworkElementFactory(typeof(TextBlock)); label.SetBinding(TextBlock.TextProperty, new Binding(property)); text.AppendChild(label); }
        root.AppendChild(text); list.ItemTemplate = new DataTemplate { VisualTree = root };
        VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
        var actions = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) }; Panel.Children.Add(actions);
        void Button(string title, Action action) { var button = new Button { Content = title, Margin = new Thickness(0, 0, 7, 5) }; button.Click += (_, _) => Try(action); actions.Children.Add(button); }
        Button("导入片段…", Import); Button("导出所选…", Export); Button("改名…", Rename); Button("删除", Delete);
        status = AddNote();
        AddActions("插入所选片段", () => { if (list.SelectedItem is Row selected) { Chosen = selected.Item; DialogResult = true; } }, "关闭");
        search.TextChanged += (_, _) => Refresh(); list.MouseDoubleClick += (_, _) => { if (list.SelectedItem is Row selected) { Chosen = selected.Item; DialogResult = true; } };
        Refresh(); FitToWorkArea();
    }
    private void Try(Action action)
    {
        try { action(); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException) { ShowError(status, error.Message); }
    }
    private void Refresh()
    {
        Try(() =>
        {
            var id = (list.SelectedItem as Row)?.Item.Id;
            var rows = library.List().Where(item => item.Name.Contains(search.Text.Trim(), StringComparison.OrdinalIgnoreCase)).Select(item => new Row(item, Render)).ToArray();
            list.ItemsSource = rows; list.SelectedItem = rows.FirstOrDefault(row => row.Item.Id == id) ?? rows.FirstOrDefault();
            status.Text = rows.Length == 0 ? "暂无匹配片段。可在蓝图中选择后保存。" : $"{rows.Length} 个片段";
            if (library.ReadProblems.Count > 0) status.Text += $" · {library.ReadProblems.Count} 个文件无法读取";
        });
    }
    private ImageSource Render(CastleLibraryItem item)
    {
        var document = CastleDocument.Parse(item.Fragment.ToJson()); var canvas = new CastleCanvas();
        canvas.SetArtwork(artwork); canvas.SetLayers(artwork is not null, false, true, false, false);
        canvas.SetDisplayOptions(new(1, 1, false));
        canvas.Show(document.Steps, document.Markers, document.Steps.Count - 1, true, true, new HashSet<int>(), null);
        return canvas.CreateThumbnail(new Size(164, 120));
    }
    private void Import()
    {
        var picker = new OpenFileDialog { Filter = "蓝图片段|*" + CastleFragmentLibrary.Extension };
        if (picker.ShowDialog(this) == true) { library.Import(picker.FileName); Refresh(); }
    }
    private void Export()
    {
        if (list.SelectedItem is not Row row) return;
        var picker = new SaveFileDialog { Filter = "蓝图片段|*" + CastleFragmentLibrary.Extension, DefaultExt = CastleFragmentLibrary.Extension,
            FileName = string.Concat(row.Name.Select(character => Path.GetInvalidFileNameChars().Contains(character) ? '_' : character)) };
        if (picker.ShowDialog(this) == true) library.Export(row.Item, picker.FileName, overwrite: true);
    }
    private void Rename()
    {
        if (list.SelectedItem is not Row row) return;
        var dialog = new FragmentNameWindow("片段改名", row.Name, name => library.Rename(row.Item, name)) { Owner = this };
        if (dialog.ShowDialog() == true) Refresh();
    }
    private void Delete()
    {
        if (list.SelectedItem is not Row row) return;
        if (WorkspaceMessageBox.Show(this, $"删除片段“{row.Name}”？", "删除蓝图片段", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        library.Delete(row.Item); Refresh();
    }
}
