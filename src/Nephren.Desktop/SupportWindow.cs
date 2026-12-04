using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Nephren.Core;

namespace Nephren.Desktop;

internal sealed record SupportContext(string Version, EnvironmentRequest Environment, string SettingsPath,
    string LogDirectory, string ApplicationDirectory, bool PendingSettings = false);

internal sealed class SupportWindow : EditorDialog
{
    private readonly SupportContext context;
    private readonly TabControl tabs;
    private readonly StackPanel environmentRows;
    private readonly TextBlock environmentSummary;
    private readonly TextBlock status;
    private readonly TextBox reproduction;
    private readonly TextBox preview;
    private readonly CheckBox reviewed;
    private readonly Button export;
    private readonly TextBox environmentInfo;
    private EnvironmentReport? report;
    private DiagnosticRedactor? redactor;
    internal string? Command { get; private set; }
    internal Action<string> CopyText = Clipboard.SetText;
    private bool freshPreview;

    internal SupportWindow(SupportContext context, string section = "start", bool allowStart = true) : base("Nephren 帮助与环境",790)
    {
        this.context = context;
        ((Border)Content).Background = (System.Windows.Media.Brush)FindResource("Background");
        AddTitle("帮助与环境");
        tabs = new TabControl { Height = 470, Margin = new Thickness(0,10,0,0), Background = (System.Windows.Media.Brush)FindResource("Surface"),
            Foreground = (System.Windows.Media.Brush)FindResource("Text"), BorderBrush = (System.Windows.Media.Brush)FindResource("Border") };
        Panel.Children.Add(tabs);
        var start = Tab("开始使用","start");
        Note(start,"1. 开始一份作品","从离线示例、新建领主或已有文件开始。");
        var begin = new WrapPanel(); start.Children.Add(begin);
        Button(begin,"从离线示例开始",()=>Choose("sample"),allowStart);
        Button(begin,"打开已有文件 / ZIP…",()=>Choose("open"),allowStart);
        Button(begin,"新建领主…",()=>Choose("new-lord"),allowStart);
        Note(start,"2. 编辑与检查","总览管理行为、蓝图和媒体；Ctrl+S 保存全部。“检查”可定位文件问题。");
        Note(start,"3. 输出与游戏选用","在“部署 / 输出”中选择目标，或导出 ZIP 分享作品。在游戏领主设置中选择对应领主和城堡。");
        Note(start,"当前作品输出目录",context.Environment.DataDirectory);
        Button(start,"连接游戏或检查环境",()=>SelectTab("environment"));
        Button(start,"查看高级功能说明",()=>SelectTab("features"));
        Note(start,"遇到问题","在“反馈与诊断”填写复现步骤与实际结果，可附诊断报告。");

        var environment = Tab("环境检查","environment");
        if (context.PendingSettings) AddNote(environment).Text = "使用设置窗口中当前填写的路径。";
        Button(environment,"重新检查环境",RefreshEnvironment);
        environmentSummary = Note(environment,"环境与兼容性","点击重新检查，查看游戏、转码和目录状态。");
        environmentRows = new StackPanel(); environment.Children.Add(environmentRows);
        environmentInfo = TextArea(environment,120,true,"环境与目录信息");
        Button(environment,"复制脱敏环境信息",CopyEnvironment);

        var help = Tab("帮助与快捷键","help");
        Note(help,"作品与文件","双击或按 Enter 打开领主；拖拽调整领主顺序。");
        Button(help,"按页面查看快捷键 · Shift+F1",()=>ShortcutReference.Show(this,"all"));
        Button(help,"查看高级功能说明",()=>SelectTab("features"));
        Note(help,"选择与锁定","在绘图工具上方切换全部、建筑、墙与地面或驻军与器械。右键“选择此处对象”查看重叠项，Ctrl 增减选择。“布局锁定”保护位置和删除，仍可调整施工顺序与暂停；关闭作品后清除锁定。");
        Note(help,"施工步骤","时间轴可搜索、筛选和跳转。Ctrl+M 固定源选区，再点击目标插到之后；Shift 点击插到之前，Esc 取消。可关闭“预览跟随选择”保持预览阶段；新内容插入位置单独显示。");
        Note(help,"施工审阅","P 播放 / 暂停，右键播放按钮选择速度或跳转暂停点。默认遇暂停点停下，再次播放从下一步继续。播放只改变预览，保留选区和插入位置。多选施工步骤后可批量设置或取消暂停。");
        Note(help,"旋转与片段","右键选区可复制、旋转、镜像或保存为片段。Enter 确认预览、Esc 取消；顶部“片段库”可插入和分享已保存内容。");
        Note(help,"右键与连续放置","绘制工具下右键退出建造；Ctrl+V 粘贴预览中右键打开操作菜单。开启“连续放置副本”后可逐份放置，Esc 结束；结束后 Ctrl+Z 逐份撤销。");
        Note(help,"行为预设","属性与行为顶部“行为预设…”可保存勾选的参数、导入导出及预览应用。应用进入当前作品，保存全部写回；预设窗口中按 F1 查看详细步骤。");
        Note(help,"跨领主批量应用","在预设窗口选择参数后点击“批量应用…”，勾选目标文件并预览差异，再点击“应用所示更改”写入。需要恢复时进入“批量记录…”，预览并恢复原文件。");
        Note(help,"工具快取","工具支持名称、类型编号和常见别名搜索。工具右键加入常用，画布建筑右键“使用此工具”继续绘制同类建筑。");
        Note(help,"蓝图显示","施工步号直接显示在画布上，密集时自动避让。右侧“显示设置”可切换步号、调整驻军与器械图标和悬浮提示大小。");
        Note(help,"备份与恢复","恢复中心可恢复草稿、历史版本和作品备份。配置备份保存目录与界面偏好，恢复后重启生效。");
        Button(help,"打开恢复中心",()=>Choose("recovery"),allowStart);
        Button(help,"配置备份与恢复",()=>Choose("configuration"),allowStart);
        Note(help,"音频导入","PCM WAV 可直接导入；其他音频格式需要 FFmpeg。");

        tabs.Items.Add(new TabItem { Header = "功能说明", Tag = "features", Content = new FeatureGuideView { Margin = new Thickness(10) } });

        var feedback = Tab("反馈与诊断","feedback");
        Note(feedback,"描述问题","填写操作步骤、预期结果与实际结果。");
        reproduction = TextArea(feedback,80,false,"问题复现说明");
        reproduction.MaxLength = 16000;
        Button(feedback,"生成 / 刷新脱敏预览",GeneratePreview);
        Note(feedback,"导出内容","报告包含环境与最近操作摘要。预览中隐藏用户目录和设备名称，可编辑后导出。");
        preview = TextArea(feedback,180,false,"诊断报告预览");
        preview.MaxLength = 1024*1024;
        reviewed = new CheckBox { Content = "我已检查预览内容，准备导出", Margin = new Thickness(0,8,0,4) };
        feedback.Children.Add(reviewed);
        export = Button(feedback,"导出诊断 ZIP…",ExportReport,false);
        Button(feedback,"复制预览文本",CopyPreview);
        reproduction.TextChanged += (_,_) => { freshPreview = false; reviewed.IsChecked = false; export.IsEnabled = false; };
        preview.TextChanged += (_,_) => { reviewed.IsChecked = false; export.IsEnabled = false; };
        reviewed.Checked += (_,_) => export.IsEnabled = freshPreview;
        reviewed.Unchecked += (_,_) => export.IsEnabled = false;

        var about = Tab("关于","about");
        Note(about,"Nephren",context.Version);
        Note(about,"用途与支持范围","《要塞：十字军东征决定版》的 Windows x64 领主行为与城堡蓝图编辑器，支持离线使用。原生模板适配：游戏 V2.8.2 / Steam Build 24816905。");
        Note(about,"更新与反馈","底栏“软件更新”可检查、下载并安装新版，也可在 GitHub Releases 下载完整 ZIP。使用 Issues 模板反馈问题。");
        Button(about,"GitHub 发布与下载",()=>OpenUrl("https://github.com/Yhlight/Nephren/releases"));
        Button(about,"提交问题",()=>OpenUrl("https://github.com/Yhlight/Nephren/issues/new/choose"));
        Note(about,"第三方组件与日志","运行时和第三方组件许可位于包内 licenses 与 THIRD-PARTY-NOTICES.md。日志在设置文件旁轮转保存。");
        Button(about,"打开日志目录",()=>OpenFolder(context.LogDirectory));
        status = AddNote();
        tabs.SelectionChanged += (_,e) => { if (ReferenceEquals(e.OriginalSource,tabs)) status.Text = ""; };
        var close = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0,12,0,0) };
        Button(close,"关闭",Close); Panel.Children.Add(close);
        SelectTab(section);
        FitToWorkArea(close);
        Loaded += (_,_) => { if (section is "environment" or "feedback") Safe(RefreshEnvironment); };
    }
    private StackPanel Tab(string header, string key)
    {
        var panel = new StackPanel { Margin = new Thickness(10) };
        tabs.Items.Add(new TabItem { Header = header, Tag = key, Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(0), BorderThickness = new Thickness(0), Focusable = false } });
        return panel;
    }
    private TextBlock Note(StackPanel panel, string title, string text)
    {
        panel.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0,9,0,2), TextWrapping = TextWrapping.Wrap });
        var note = AddNote(panel); note.Text = text; return note;
    }
    private Button Button(System.Windows.Controls.Panel panel, string text, Action action, bool enabled = true)
    {
        var button = new Button { Content = text, IsEnabled = enabled, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0,6,8,2) };
        button.Click += (_,_) => Safe(action); panel.Children.Add(button); return button;
    }
    private static TextBox TextArea(StackPanel panel, double height, bool readOnly, string label)
    {
        var box = new TextBox { Height = height, IsReadOnly = readOnly, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0,7,0,0), Padding = new Thickness(7),
            Background = (System.Windows.Media.Brush)Application.Current.FindResource("Raised"), Foreground = (System.Windows.Media.Brush)Application.Current.FindResource("Text"),
            BorderBrush = (System.Windows.Media.Brush)Application.Current.FindResource("Border"), CaretBrush = (System.Windows.Media.Brush)Application.Current.FindResource("Accent") };
        System.Windows.Automation.AutomationProperties.SetName(box,label); panel.Children.Add(box); return box;
    }
    private void SelectTab(string key) => tabs.SelectedItem = tabs.Items.Cast<TabItem>().First(item => Equals(item.Tag,key));
    private void Choose(string command) { Command = command; DialogResult = true; }
    private void Safe(Action action)
    {
        try { action(); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or ExternalException or System.ComponentModel.Win32Exception)
        { DiagnosticLog.Error("帮助与环境",error); ShowError(status,error.Message); }
    }
    private EnvironmentReport RefreshEnvironmentReport() => OperationWindow.Run(this,"检查使用环境",progress => Task.Run(()=>EnvironmentDiagnostics.Inspect(context.Environment,progress)));
    private void RefreshEnvironment()
    {
        report = RefreshEnvironmentReport();
        var roots = new Dictionary<string,string>(report.Paths) { ["应用目录"] = context.ApplicationDirectory, ["日志目录"] = context.LogDirectory,
            ["用户目录"] = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ["设置文件"] = context.SettingsPath };
        redactor = new DiagnosticRedactor(roots,Environment.UserName,Environment.MachineName);
        freshPreview = false; reviewed.IsChecked = false;
        environmentSummary.Text = $"{report.Checks.Count(check=>check.State == EnvironmentCheckState.Problem)} 项需处理 · 游戏文件版本 {report.GameVersion} · Steam Build {report.SteamBuild}\n默认行为模板：{report.NativeTemplates}。检查时间 {report.CheckedUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}";
        environmentRows.Children.Clear();
        foreach (var check in report.Checks)
        {
            var row = new StackPanel { Margin = new Thickness(0,6,0,4) };
            string state = check.State switch { EnvironmentCheckState.Good=>"通过",EnvironmentCheckState.Problem=>"需处理",_=>"提示" };
            Note(row,$"{state} · {check.Label}",check.Detail);
            if (check.Remedy is { } remedy)
            {
                if (remedy is "settings-location" or "cache-location") Button(row,"打开所在目录",()=>OpenFolder(remedy == "settings-location" ? context.Environment.SettingsDirectory : context.Environment.CacheDirectory));
                else Button(row,remedy switch { "game"=>"选择游戏目录…","converter"=>"选择 FFmpeg…",_=>"选择作品目录…" },()=>Choose("settings:"+remedy));
            }
            environmentRows.Children.Add(row);
        }
        environmentInfo.Text = $"Nephren {context.Version}\n{report.OperatingSystem} · {report.Architecture} · {report.Runtime}\n" + string.Join("\n",report.Paths.Select(pair=>pair.Key+"："+pair.Value));
        status.Text = "环境检查完成。";
    }
    private void CopyEnvironment()
    {
        if (report is null) RefreshEnvironment();
        CopyText(redactor!.Redact(environmentInfo.Text+"\n"+environmentSummary.Text)); status.Text = "已复制脱敏环境信息。";
    }
    private void GeneratePreview()
    {
        if (report is null) RefreshEnvironment();
        string description = reproduction.Text;
        preview.Text = OperationWindow.Run(this,"准备诊断预览",_=>Task.Run(()=>SupportDiagnostics.Preview(context.Version,report!,context.LogDirectory,description,redactor!)));
        freshPreview = true; reviewed.IsChecked = false; status.Text = "请检查并按需编辑预览，确认后可导出。";
    }
    private void ExportReport()
    {
        if (!freshPreview || reviewed.IsChecked != true || redactor is null) return;
        var picker = new SaveFileDialog { Title = "导出诊断包", Filter = "诊断 ZIP|*.zip", FileName = "Nephren-diagnostic-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".zip" };
        if (WorkspaceMessageBox.ShowDialog(picker,this) != true) return;
        SaveReport(picker.FileName);
    }
    private void CopyPreview()
    {
        if (freshPreview && redactor is not null) { CopyText(redactor.Redact(preview.Text)); status.Text = "已复制脱敏预览。"; }
        else status.Text = "请先生成诊断预览。";
    }
    private void SaveReport(string path)
    {
        if (!freshPreview || reviewed.IsChecked != true || redactor is null) throw new InvalidOperationException("请先生成并检查诊断预览。");
        string text = preview.Text;
        OperationWindow.Run(this,"导出诊断包",_=>Task.Run(()=>SupportDiagnostics.Export(path,text,context.Version,redactor)));
        status.Text = "已导出到 "+path+"，可自行选择反馈方式。";
    }
    private void OpenFolder(string directory)
    {
        string? existing = Path.GetFullPath(directory);
        while (existing is not null && !Directory.Exists(existing)) existing = Path.GetDirectoryName(existing);
        if (existing is null) throw new DirectoryNotFoundException("找不到可打开的目录。");
        Process.Start(new ProcessStartInfo(existing) { UseShellExecute = true });
        status.Text = string.Equals(existing,Path.GetFullPath(directory),StringComparison.OrdinalIgnoreCase) ? "已打开目录。" : "目标目录尚未创建，已打开上级目录："+existing;
    }
    private static void OpenUrl(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute=true });
}
