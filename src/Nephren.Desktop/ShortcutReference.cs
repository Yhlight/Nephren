using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Nephren.Desktop;

internal sealed record ShortcutPage(string Id, string Title);
internal sealed record ShortcutEntry(string Page, string Group, string Keys, string Action, string Context);

internal static class ShortcutReference
{
    internal static IReadOnlyList<ShortcutPage> Pages { get; } = [
        new("all", "全部页面"), new("common", "通用操作"), new("library", "领主库与文件"), new("overview", "总览"),
        new("behavior", "属性与行为"), new("blueprint", "城堡蓝图"), new("assets", "原版素材"), new("avatar", "头像编辑"), new("recovery", "恢复中心")];
    internal static IReadOnlyList<ShortcutEntry> Entries { get; } = [
        new("common", "窗口与页面", "F1", "打开帮助", "主窗口或独立蓝图窗口。"),
        new("common", "窗口与页面", "Shift+F1", "查看当前页面快捷键", "主窗口、独立蓝图窗口、头像编辑或恢复中心。"),
        new("common", "窗口与页面", "Ctrl+0 / 1 / 2 / 3", "切换工作页面", "主窗口：总览 / 属性与行为 / 城堡蓝图 / 原版素材。"),
        new("common", "作品与文件", "Ctrl+O", "打开文件", "主窗口或独立蓝图窗口。"),
        new("common", "作品与文件", "Ctrl+W", "关闭当前标签", "主窗口：关闭当前作品、独立文件、原版查看或创建页；未保存修改按所属标签确认。"),
        new("common", "作品与文件", "Ctrl+S", "保存当前作品", "主窗口保存当前作品；独立窗口保存所属作品或独立蓝图。工作区的“保存所有”逐份保存已打开作品。"),
        new("common", "作品与文件", "Ctrl+Shift+S", "另存副本", "另存当前行为或蓝图文件。"),
        new("common", "作品与文件", "Ctrl+N", "新建内容", "蓝图页新建蓝图；行为页为当前作品新增行为，未打开作品时新建领主。"),
        new("common", "历史与输入", "Ctrl+Z / Ctrl+Y", "撤销 / 重做", "编辑器内操作作品历史；文本框内操作该文本框的输入历史。"),
        new("common", "历史与输入", "Ctrl+A / C / V", "全选 / 复制 / 粘贴文本", "焦点在文本输入框内时。"),
        new("library", "领主列表", "Enter / 双击", "打开所选领主", "焦点在领主列表；已删除模式下恢复所选领主。"),
        new("library", "领主列表", "Delete", "删除自定义领主", "焦点在领主列表，已选中自定义领主。"),
        new("library", "文件列表", "Enter / 双击", "打开所选文件", "焦点在左侧文件与模板列表。"),
        new("library", "文件列表", "F2 / Delete", "重命名 / 移除所选文件", "焦点在左侧文件列表。"),
        new("library", "查找", "Ctrl+F", "搜索领主", "主窗口中，当前页面没有专用搜索时。"),
        new("library", "行为预设", "领主库右键 → 行为预设与批量应用…", "打开行为预设与批量记录", "选择预设参数后批量应用，或通过批量记录预览恢复。"),
        new("overview", "行为与城堡", "Enter / 双击", "打开所选行为或蓝图", "焦点在总览的文件列表。"),
        new("overview", "行为与城堡", "F2", "重命名所选文件", "焦点在总览的文件列表。"),
        new("overview", "行为与城堡", "Delete", "移除所选文件", "焦点在总览的文件列表。"),
        new("overview", "查找", "Ctrl+F", "搜索领主", "展开左侧领主库并聚焦搜索框。"),
        new("behavior", "参数编辑", "Ctrl+F", "搜索行为字段", "按中文、英文或字段名查找。"),
        new("behavior", "参数编辑", "Enter", "应用当前参数输入", "焦点在参数或媒体的文本框、滑块、已收起的下拉框内。"),
        new("behavior", "行为预设", "行为预设… → 从当前行为创建…", "保存选定参数为预设", "按分类勾选要保存的参数；预设列表右键可改名、导出和删除。"),
        new("behavior", "行为预设", "行为预设… → 应用所选参数", "应用行为预设", "对照当前值和预设值后应用勾选项；关闭窗口后 Ctrl+Z 撤销，保存全部写回作品。"),
        new("behavior", "批量应用", "行为预设… → 批量应用…", "跨领主应用预设参数", "勾选目标行为文件并预览差异，再应用所示更改；自动保留批量备份。"),
        new("behavior", "批量应用", "批量记录… → 预览撤销所选批量记录", "恢复批量应用前的行为", "核对后应用所示更改，还原记录中的完整原文件。"),
        new("behavior", "预设窗口帮助", "F1 / Shift+F1", "查看当前功能说明 / 操作参考", "行为预设、保存行为预设和批量应用窗口。"),
        new("blueprint", "选择", "单击", "选择对象所属的施工步骤", "默认选择完整步骤；开启“局部墙格”后只选墙组的点击格子。选择范围和锁定决定哪些对象可选。"),
        new("blueprint", "选择", "拖动空白或未选对象", "框选对象", "使用“选择”工具；拖动已选对象则移动整个选区。"),
        new("blueprint", "选择", "Shift+拖动", "强制框选", "使用“选择”工具，可从已选对象上开始框选。"),
        new("blueprint", "选择", "Ctrl+单击", "追加或取消选中对象", "使用“选择”工具，再次单击已选对象可取消选中。"),
        new("blueprint", "选择", "Ctrl+Shift+拖动", "追加框选区域", "保留原选区，再加入新的区域。"),
        new("blueprint", "选择", "右键 → 选择此处对象", "选择重叠对象", "悬停列表预览描边；Enter 或单击确认，Ctrl 增减选择，Esc 取消。"),
        new("blueprint", "视角", "WASD / 方向键", "平移视角", "焦点不在文本框或列表等输入控件时；按住 Shift 加速。"),
        new("blueprint", "视角", "中键拖动 / 空格+左键拖动", "临时平移画布", "空格操作需要画布焦点。"),
        new("blueprint", "视角", "滚轮", "缩放画布", "以鼠标指向的位置缩放。"),
        new("blueprint", "视角", "F", "聚焦所选对象", "焦点在画布；保留当前缩放。"),
        new("blueprint", "视角", "Shift+单击“适应画布”", "显示整个可编辑区域", "显示原版蓝图的完整可编辑网格。"),
        new("blueprint", "视角", "Tab", "进入 / 退出专注画布", "焦点在画布；临时收起工具、属性和时间轴。"),
        new("blueprint", "工具与编辑", "Ctrl+F", "搜索绘图工具", "搜索名称、类型编号或常见别名。"),
        new("blueprint", "工具栏布局", "拖动工具分类标题", "浮动或吸附工具栏", "拖入画布浮动，靠近画布左右边缘吸附，拖回工具列表归位。右键标题可直接选择位置。"),
        new("blueprint", "工具栏布局", "Esc / 右键绘图工具按钮", "取消布局拖动 / 恢复默认布局", "拖动中按 Esc 取消；右键顶部绘图工具按钮，选择恢复默认工具布局。"),
        new("blueprint", "工具与编辑", "Ctrl+C / Ctrl+V", "复制 / 粘贴选区", "复制当前模式选中的步骤、局部墙格和标记；文本框内仍为复制粘贴文本。"),
        new("blueprint", "工具与编辑", "右键（绘制工具）", "取消建造并返回选择工具", "使用建筑、墙体、驻军等绘制工具时。"),
        new("blueprint", "工具与编辑", "右键（粘贴或变换预览）", "打开当前预览的操作菜单", "保留预览，可确认、取消或变换；排序预览也使用自身菜单。"),
        new("blueprint", "工具与编辑", "粘贴预览右键 → 连续放置副本", "连续放置同一选区", "单击或 Enter 放下一份，继续选择落点；Esc 结束后，Ctrl+Z 逐份撤销。"),
        new("blueprint", "工具与编辑", "勾选“局部墙格”后 Shift+拖动", "选择墙组中的部分格子", "先使用“选择”工具；在高亮选区内右键拆分，拖动选区移动，Delete 删除；Enter 应用、Esc 取消。时间轴仍整步选择。"),
        new("blueprint", "工具与编辑", "Alt+拖动", "临时测量格距", "选择工具空闲时，按住 Alt 和鼠标左键拖动；拖动期间显示横纵格数及直线距离，松开结束。"),
        new("blueprint", "工具与编辑", "画布右键 → 布局与局部编辑", "拆分、对齐和等距排列", "关闭“局部墙格”，用 Ctrl+单击选中至少两个完整步骤后对齐；等距需要至少三个对象并固定两端。在画布选区内右键操作，Enter 应用、Esc 取消。"),
        new("blueprint", "施工阶段", "右键 → 施工阶段与书签", "创建阶段、添加书签和阶段图导出", "连续步骤可设为阶段；时间轴阶段标题可折叠，属性“阶段”页可筛选、改名和跳转。"),
        new("blueprint", "工具与编辑", "Alt+方向键", "微调选区或预览位置", "每次移动一格；粘贴或变换预览时调整待放置位置。"),
        new("blueprint", "工具与编辑", "Delete", "删除选区", "焦点在画布；有绘制或放置草稿时取消草稿。"),
        new("blueprint", "工具与编辑", "Enter / Esc", "确认 / 取消放置预览", "粘贴、旋转、镜像及需要确认的绘制操作。"),
        new("blueprint", "工具与编辑", "Esc", "取消当前操作", "依次取消播放、排序目标、画布手势或草稿；之后退出专注模式或清空画布选择。"),
        new("blueprint", "工具与编辑", "Shift+单击放置", "用建筑替换墙体", "使用建筑工具；检查建筑占地和预留区域。"),
        new("blueprint", "工具与编辑", "Shift+框选 → 右键快捷合并", "仅合并局部城墙", "勾选“仅合并框选内的格子”；框外格子保留原步骤。"),
        new("blueprint", "施工时间轴", "Shift+单击", "连续选择一段施工步骤", "先选起点，再按住 Shift 单击终点。"),
        new("blueprint", "施工时间轴", "Ctrl+单击", "追加或取消选中步骤", "焦点在施工时间轴。"),
        new("blueprint", "施工时间轴", "Ctrl+A", "选中全部可见步骤", "焦点在施工时间轴；只选择当前搜索与筛选显示的步骤。"),
        new("blueprint", "施工时间轴", "拖动所选步骤", "调整施工顺序", "时间轴内拖动，保持选中步骤之间的先后顺序。"),
        new("blueprint", "施工时间轴", "Enter / 双击", "在画布定位所选步骤", "焦点在施工时间轴；选中该步骤并聚焦其实际占地。"),
        new("blueprint", "施工时间轴", "输入步号后 Enter", "跳转施工步号", "焦点在时间轴的“步号”输入框。"),
        new("blueprint", "施工排序", "Ctrl+M", "点选目标调整施工顺序", "先选源步骤，再点击目标，插到目标之后。"),
        new("blueprint", "施工排序", "Shift+单击目标", "插到目标步骤之前", "已进入 Ctrl+M 的目标选择模式。"),
        new("blueprint", "施工排序", "Enter / Esc", "确认 / 取消目标排序", "存在有效目标预览时可按 Enter 确认。"),
        new("blueprint", "施工审阅", "P", "播放 / 暂停施工预览", "焦点在画布；默认遇暂停点停止。"),
        new("blueprint", "施工审阅", "右键播放按钮", "调整播放与暂停点跳转", "选择 1/2/4/8 步每秒，或跳转上一个、下一个暂停点。"),
        new("blueprint", "导出与窗口", "Ctrl+Shift+E", "导出蓝图预览图", "导出完整蓝图或当前画面为 PNG。"),
        new("blueprint", "导出与窗口", "F11", "进入 / 退出全屏", "独立蓝图窗口。"),
        new("blueprint", "导出与窗口", "Esc", "退出全屏", "独立蓝图窗口；先取消当前编辑操作，无活动操作时退出全屏。"),
        new("blueprint", "导出与窗口", "Ctrl+Shift+D", "停靠回主窗口", "独立蓝图窗口。"),
        new("assets", "查找", "Ctrl+F", "搜索原版素材", "聚焦素材搜索框。"),
        new("avatar", "视角", "滚轮 / + / −", "缩放画布", "正在放置图片时改为缩放待放置图片；Ctrl+滚轮只缩放画布。"),
        new("avatar", "视角", "中键拖动 / 空格+左键拖动", "平移头像画布", "焦点在头像画布。"),
        new("avatar", "视角", "F", "适应画布", "焦点在头像画布。"),
        new("avatar", "图片放置", "方向键", "微调待放置图片", "正在放置图片，焦点在头像画布；每次移动一像素。"),
        new("avatar", "图片放置", "Enter / Esc", "确认 / 取消图片放置", "正在放置图片，下拉框已收起。"),
        new("avatar", "像素编辑", "Ctrl+Z / Ctrl+Y", "撤销 / 重做像素编辑", "没有待放置图片，且焦点不在颜色文本框。"),
        new("avatar", "帮助", "Shift+F1", "查看头像编辑快捷键", "打开此页面的快捷键。"),
        new("recovery", "恢复记录", "Ctrl+单击", "追加或取消选中记录", "工作区与备份列表。"),
        new("recovery", "恢复记录", "Shift+单击", "连续选择一段记录", "先选起点，再按住 Shift 单击终点。"),
        new("recovery", "恢复记录", "Ctrl+A", "选中全部记录", "焦点在工作区与备份列表。"),
        new("recovery", "恢复记录", "右键记录", "备份、移除或设置启动提醒", "操作作用于右键选中的一条或多条记录。"),
        new("recovery", "帮助", "Shift+F1", "查看恢复中心快捷键", "打开此页面的快捷键。")];

    internal static IEnumerable<ShortcutEntry> Query(string page, string search)
    {
        bool common = page is "library" or "overview" or "behavior" or "blueprint" or "assets";
        string[] words = search.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return Entries.Where(entry => (page == "all" || entry.Page == page || common && entry.Page == "common") &&
            words.All(word => $"{entry.Keys} {entry.Action} {entry.Context} {entry.Group} {Pages.Single(item => item.Id == entry.Page).Title}".Contains(word, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(entry => common && entry.Page != page ? 1 : 0);
    }
    internal static void Show(Window? owner, string page)
    {
        if (OperationWindow.IsBusy) return;
        IReadOnlyDictionary<string, string>? bindings = null;
        for (var current = owner; current is not null; current = current.Owner)
        {
            if (current is MainWindow main) { bindings = main.CurrentBlueprintShortcuts; break; }
            if (current is BlueprintWindow blueprint) { bindings = blueprint.BlueprintShortcuts; break; }
        }
        var dialog = new ShortcutWindow(page, bindings);
        if (owner?.IsVisible == true) dialog.Owner = owner;
        dialog.ShowDialog();
    }
    internal static IEnumerable<ShortcutEntry> EffectiveQuery(string page, string search, IReadOnlyDictionary<string, string>? bindings)
    {
        var actions = BlueprintActionCatalog.Actions.Where(action => !action.Id.StartsWith("tool.") || BlueprintActionCatalog.Binding(action, bindings).Length > 0).ToArray();
        var replaced = actions.Where(action => action.Keys.Length > 0).Select(action => action.Keys).ToHashSet();
        var entries = Entries.Where(entry => entry.Page != "blueprint" || !replaced.Contains(entry.Keys) && entry.Keys != "Ctrl+C / Ctrl+V")
            .Concat(actions.Select(action => new ShortcutEntry("blueprint", "蓝图命令与键位", BlueprintActionCatalog.Binding(action, bindings) is { Length: > 0 } value ? value : "未绑定 · 命令搜索", action.Name,
                "画布空闲时；在命令搜索的“快捷键设置”中修改。")));
        bool common = page is "library" or "overview" or "behavior" or "blueprint" or "assets";
        string[] words = search.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return entries.Where(entry => (page == "all" || entry.Page == page || common && entry.Page == "common") &&
            words.All(word => $"{entry.Keys} {entry.Action} {entry.Context} {entry.Group}".Contains(word, StringComparison.OrdinalIgnoreCase))).OrderBy(entry => common && entry.Page != page ? 1 : 0);
    }
    internal static void BindHelp(Window window, string page) => window.PreviewKeyDown += (_, e) =>
    {
        if (e.Key != Key.F1 || Keyboard.Modifiers != ModifierKeys.Shift) return;
        e.Handled = true; Show(window, page);
    };
}

internal sealed class ShortcutWindow : EditorDialog
{
    private readonly ComboBox page;
    private readonly TextBox search;
    private readonly ScrollViewer scroll;
    private readonly StackPanel rows = new();
    private readonly TextBlock count = new();
    private readonly IReadOnlyDictionary<string, string>? bindings;

    internal ShortcutWindow(string currentPage) : this(currentPage, null) { }
    internal ShortcutWindow(string currentPage, IReadOnlyDictionary<string, string>? bindings) : base("快捷键", 800)
    {
        this.bindings = bindings;
        SizeToContent = SizeToContent.Manual; ResizeMode = ResizeMode.CanResize;
        Width = Math.Min(800, SystemParameters.WorkArea.Width); Height = Math.Min(700, SystemParameters.WorkArea.Height);
        MinWidth = Math.Min(540, Width); MinHeight = Math.Min(360, Height);
        var layout = new Grid();
        foreach (var height in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto }) layout.RowDefinitions.Add(new RowDefinition { Height = height });
        ((Border)Content).Background = (Brush)FindResource("Background");
        ((Border)Content).Child = layout;
        var title = new TextBlock { Text = "快捷键", Style = (Style)FindResource("Heading"), Margin = new Thickness(0, 0, 0, 12) }; layout.Children.Add(title);
        var filters = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        filters.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); filters.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        filters.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) }); filters.ColumnDefinitions.Add(new ColumnDefinition());
        filters.Children.Add(new TextBlock { Text = "页面", Margin = new Thickness(0, 0, 0, 4) });
        var searchLabel = new TextBlock { Text = "搜索操作或按键", Margin = new Thickness(0, 0, 0, 4) }; Grid.SetColumn(searchLabel, 1); filters.Children.Add(searchLabel);
        page = new ComboBox { ItemsSource = ShortcutReference.Pages, DisplayMemberPath = nameof(ShortcutPage.Title), SelectedItem = ShortcutReference.Pages.FirstOrDefault(item => item.Id == currentPage) ?? ShortcutReference.Pages[0], Margin = new Thickness(0, 0, 10, 0), ToolTip = "选择页面；当前工作页同时列出通用操作。" };
        page.Background = (Brush)FindResource("Raised"); page.Foreground = (Brush)FindResource("Text"); page.BorderBrush = (Brush)FindResource("Border");
        System.Windows.Automation.AutomationProperties.SetName(page, "快捷键页面"); Grid.SetRow(page, 1); filters.Children.Add(page);
        search = new TextBox { Padding = new Thickness(8, 5, 8, 5), ToolTip = "搜索当前范围内的操作、按键或用途；Ctrl+F 聚焦搜索。" };
        search.Background = (Brush)FindResource("Raised"); search.Foreground = (Brush)FindResource("Text"); search.BorderBrush = (Brush)FindResource("Border"); search.CaretBrush = (Brush)FindResource("Text");
        System.Windows.Automation.AutomationProperties.SetName(search, "快捷键搜索"); Grid.SetRow(search, 1); Grid.SetColumn(search, 1); filters.Children.Add(search);
        Grid.SetRow(filters, 1); layout.Children.Add(filters);
        scroll = new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetRow(scroll, 2); layout.Children.Add(scroll);
        var footer = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        count.VerticalAlignment = VerticalAlignment.Center; count.Style = (Style)FindResource("MutedLabel");
        var close = new Button { Content = "关闭", IsCancel = true, MinWidth = 64, HorizontalAlignment = HorizontalAlignment.Right };
        close.Click += (_, _) => Close(); DockPanel.SetDock(close, Dock.Right); footer.Children.Add(close); footer.Children.Add(count);
        Grid.SetRow(footer, 3); layout.Children.Add(footer);
        page.SelectionChanged += (_, _) => Refresh(); search.TextChanged += (_, _) => Refresh();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { search.Focus(); search.SelectAll(); e.Handled = true; } };
        Loaded += (_, _) => search.Focus(); Refresh();
    }
    private void Refresh()
    {
        rows.Children.Clear();
        var entries = ShortcutReference.EffectiveQuery(((ShortcutPage)page.SelectedItem).Id, search.Text, bindings).ToArray();
        foreach (var group in entries.GroupBy(entry => (entry.Page, entry.Group)))
        {
            rows.Children.Add(new TextBlock { Text = ShortcutReference.Pages.Single(item => item.Id == group.Key.Page).Title + " · " + group.Key.Group,
                FontWeight = FontWeights.SemiBold, FontSize = 15, Foreground = (Brush)FindResource("Accent"), Margin = new Thickness(0, 9, 0, 6) });
            foreach (var entry in group)
            {
                var row = new Grid { Margin = new Thickness(0, 0, 8, 9) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) }); row.ColumnDefinitions.Add(new ColumnDefinition());
                row.Children.Add(new Border { Background = (Brush)FindResource("Raised"), CornerRadius = new CornerRadius(4), Padding = new Thickness(7, 5, 7, 5),
                    Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Top,
                    Child = new TextBlock { Text = entry.Keys, TextWrapping = TextWrapping.Wrap } });
                var action = new StackPanel(); action.Children.Add(new TextBlock { Text = entry.Action, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
                action.Children.Add(new TextBlock { Text = entry.Context, Style = (Style)FindResource("MutedLabel"), Margin = new Thickness(0, 3, 0, 0) });
                Grid.SetColumn(action, 1); row.Children.Add(action); rows.Children.Add(row);
            }
        }
        count.Text = entries.Length == 0 ? "没有匹配的快捷键" : $"{entries.Length} 项";
        scroll.ScrollToTop();
    }
}
