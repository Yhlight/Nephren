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
        AddNote().Text = context.PendingSettings ? "检查的是设置窗口中尚未保存的路径；关闭设置时仍需点击保存设置。" : "从第一份作品开始，或检查环境并准备问题反馈。";
        tabs = new TabControl { Height = 470, Margin = new Thickness(0,10,0,0), Background = (System.Windows.Media.Brush)FindResource("Surface"),
            Foreground = (System.Windows.Media.Brush)FindResource("Text"), BorderBrush = (System.Windows.Media.Brush)FindResource("Border") };
        Panel.Children.Add(tabs);
        var start = Tab("开始使用","start");
        Note(start,"1. 开始一份作品","离线示例会创建独立工作副本，可修改、撤销并另存。打开已有文件或领主 ZIP，也可继续之前的作品。");
        var begin = new WrapPanel(); start.Children.Add(begin);
        Button(begin,"从离线示例开始",()=>Choose("sample"),allowStart);
        Button(begin,"打开已有文件 / ZIP…",()=>Choose("open"),allowStart);
        Button(begin,"新建领主…",()=>Choose("new-lord"),allowStart);
        Note(start,"2. 编辑与检查","总览管理行为、蓝图和媒体；Ctrl+S 保存全部。点击“检查”查看错误、提示和定位入口。缺少可选素材与无法部署的结构错误会分别显示。");
        Note(start,"3. 保存、输出与游戏选用","保存全部写入当前作品的保存目录；ZIP 用于分享当前内容，导出不清除未保存状态。输出或部署前核对预览中的来源、名称和目标。游戏会扫描 CustomLords / ExtendedLords 中的配置，自定义素材放在 CustomMedia；在游戏领主设置中选择对应领主和城堡。");
        Note(start,"当前作品输出目录",context.Environment.DataDirectory);
        Button(start,"连接游戏或检查环境",()=>SelectTab("environment"));
        Note(start,"遇到问题","先查看环境检查，再在“反馈与诊断”填写复现步骤、预期结果和实际结果。诊断包保存到本机，由你选择反馈方式。");

        var environment = Tab("环境检查","environment");
        Button(environment,"重新检查环境",RefreshEnvironment);
        environmentSummary = Note(environment,"环境与兼容性","尚未检查。目录检查会短暂创建并自动移除一个临时文件；不会创建作品目录。");
        environmentRows = new StackPanel(); environment.Children.Add(environmentRows);
        environmentInfo = TextArea(environment,120,true,"环境与目录信息");
        Button(environment,"复制脱敏环境信息",CopyEnvironment);

        var help = Tab("帮助与快捷键","help");
        Note(help,"作品与文件","领主库用于浏览，总览标题代表当前编辑作品。浏览另一名领主不会改变当前保存对象。新建、克隆、恢复和导入先进入工作副本，保存全部后生效；离开时可保存、舍弃或取消。");
        Note(help,"常用快捷键","Ctrl+O 打开 · Ctrl+S 保存全部 · Ctrl+Shift+S 另存副本\nCtrl+Z / Ctrl+Y 撤销重做 · Ctrl+0～3 切换工作页\nF2 文件改名 · Delete 移除 · Enter 打开/定位\n蓝图：Shift 框选，Ctrl+Shift 追加，Ctrl+C/Ctrl+V 复制粘贴，Enter 放置，Esc 取消；墙组按完整施工步复制。\n滚轮缩放，中键平移；独立蓝图窗口 F11 全屏。");
        Note(help,"游戏路径或版本改变","游戏安装用于读取模板和素材，作品输出目录用于保存领主。二者应分别选择。环境检查根据模块指纹判断默认行为模板适配，不把安装存在等同于全部功能已验证。未适配版本仍可编辑已有 JSON 与离线示例。");
        Note(help,"恢复与历史","恢复中心汇集未保存工作区、完整历史、删除归档和备份还原；恢复后主动保存才安装到目标目录。设置 → 存储空间可查看缓存、优化旧历史或删除选中历史。格式 2 需要 preview.9 或更新版本；格式 3 需要 preview.11 或更新版本，旧版会跳过较新格式。");
        Note(help,"批量整理与启动提醒","恢复列表可用 Ctrl / Shift 多选或全选，批量备份、移除或忽略提醒。忽略会保留草稿，仍可手动恢复；记录内容变化后重新提醒。也可点击“忽略这些记录并关闭”，下次启动不再提示这些旧记录。选中记录可恢复提醒；恢复作品一次选择一份。");
        Button(help,"打开恢复中心",()=>Choose("recovery"),allowStart);
        Button(help,"配置备份与恢复",()=>Choose("configuration"),allowStart);
        Note(help,"更新与回退","preview.12 使用独立 settings-v1.json，旧 settings.json 只读取迁移并保留。配置备份含目录、偏好和素材绑定；作品及草稿请另做工作区备份。恢复配置后先保存作品，再重启。旧程序不应读取新版本配置文件；版本回退请保留各自的配置与工作区格式。");
        Note(help,"完整备份与迁移","恢复中心可备份当前工作区的完整内容和已记录的撤销/重做。格式 3 的记录需要 preview.11 或更新版本；迁移旧记录会创建新副本并保留源记录。备份先校验再还原，保存全部后才写入作品目录。");
        Note(help,"音频与访问失败","标准 PCM WAV 可直接导入，其他音频格式需要 FFmpeg。无法保存时先检查输出目录、文件是否被占用，以及是否存在外部修改；保留工作副本再处理冲突。环境检查中的临时读写通过不代表每个现有文件都可覆盖。");

        var feedback = Tab("反馈与诊断","feedback");
        Note(feedback,"描述问题","请写明：操作步骤、预期结果、实际结果及是否能重复。可包含你已完成的游戏实测场景。请检查说明中的个人信息。");
        reproduction = TextArea(feedback,80,false,"问题复现说明");
        reproduction.MaxLength = 16000;
        Button(feedback,"生成 / 刷新脱敏预览",GeneratePreview);
        Note(feedback,"导出内容","报告包含环境状态和最近操作摘要（阶段、耗时、异常类型与错误码），默认替换目录及设备身份。日志原始异常消息、堆栈、作品文件和媒体不会打包。你填写或修改的内容仍需自行检查；预览可直接编辑。");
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
        Note(about,"用途与支持范围","《要塞：十字军东征决定版》的 Windows x64 领主行为与城堡蓝图编辑器。可离线使用，自包含包带 .NET 桌面运行时。游戏规则与原生模板适配基线：游戏 V2.8.2 / Steam Build 24816905。用户已反馈核心游戏使用闭环实测通过；该反馈不自动扩大多人与 Extreme 的支持声明。");
        Note(about,"更新与反馈","当前为预览版。GitHub：Yhlight/Nephren；下载选择对应版本的完整 ZIP，更新时保留旧版本目录及配置/作品备份。问题可在 GitHub Issues 使用模板反馈，诊断包需先自行检查。应用不自动上传诊断，也不自动下载或安装更新。");
        Button(about,"GitHub 发布与下载",()=>OpenUrl("https://github.com/Yhlight/Nephren/releases"));
        Button(about,"提交问题",()=>OpenUrl("https://github.com/Yhlight/Nephren/issues/new/choose"));
        Note(about,"第三方组件与日志","运行时和第三方组件许可位于包内 licenses 与 THIRD-PARTY-NOTICES.md。日志在设置文件旁轮转保存。诊断和日志均保存在本机。");
        Button(about,"打开日志目录",()=>OpenFolder(context.LogDirectory));
        status = AddNote();
        var close = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0,12,0,0) };
        Button(close,"关闭",Close); Panel.Children.Add(close);
        SelectTab(section);
        FitToWorkArea(close);
        Loaded += (_,_) => { if (section is "environment" or "feedback") Safe(RefreshEnvironment); };
    }
    private StackPanel Tab(string header, string key)
    {
        var panel = new StackPanel { Margin = new Thickness(10) };
        tabs.Items.Add(new TabItem { Header = header, Tag = key, Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } });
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
