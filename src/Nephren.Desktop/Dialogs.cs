using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Nephren.Core;

namespace Nephren.Desktop;

internal abstract class EditorDialog : Window
{
    private Panel? actionStrip;
    protected StackPanel Panel { get; } = new();

    protected EditorDialog(string title, double width)
    {
        Title = title;
        Width = width;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Style = (Style)Application.Current.FindResource(typeof(Window));
        Content = new Border { Child = Panel, Padding = new Thickness(20) };
    }

    public new bool? ShowDialog()
    {
        using var peers = WorkspaceMessageBox.BlockPeers(this);
        return base.ShowDialog();
    }

    protected void AddTitle(string text) => Panel.Children.Add(new TextBlock
    {
        Text = text,
        Style = (Style)FindResource("Heading"),
        Margin = new Thickness(0, 0, 0, 11), TextWrapping = TextWrapping.Wrap
    });

    protected TextBox TextField(string label, string? value = null, Action<TextBox>? browse = null)
    {
        var input = new TextBox { Text = value ?? "", Padding = new Thickness(7, 5, 7, 5), MinHeight = 30 };
        System.Windows.Automation.AutomationProperties.SetName(input, label);
        var group = new DockPanel { Margin = new Thickness(0, 4, 0, 7) };
        if (browse is not null)
        {
            var button = new Button { Content = "浏览…", Margin = new Thickness(6, 0, 0, 0) };
            button.Click += (_, _) => browse(input);
            DockPanel.SetDock(button, Dock.Right);
            group.Children.Add(button);
        }
        group.Children.Add(input);
        AddLabel(label);
        Panel.Children.Add(group);
        return input;
    }

    protected void AddLabel(string text) => Panel.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 1) });

    protected TextBlock AddNote(Panel? container = null)
    {
        var note = new TextBlock { Style = (Style)FindResource("MutedLabel"), Margin = new Thickness(0, 6, 0, 0) };
        (container ?? Panel).Children.Add(note);
        return note;
    }

    protected Button AddActions(string text, Action accept, string cancelText = "取消", Panel? container = null)
    {
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        actions.Children.Add(new Button { Content = cancelText, IsCancel = true, Margin = new Thickness(0, 0, 8, 0) });
        var button = new Button { Content = text, IsDefault = true, Style = (Style)FindResource("PrimaryButton") };
        button.Click += (_, _) => accept();
        actions.Children.Add(button);
        (container ?? Panel).Children.Add(actions);
        if (container is null)
            actionStrip = actions;
        return button;
    }

    protected void FitToWorkArea(UIElement? footer = null)
    {
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        MaxHeight = SystemParameters.WorkArea.Height;
        var contents = new DockPanel();
        footer ??= actionStrip;
        if (footer is not null)
        {
            Panel.Children.Remove(footer);
            DockPanel.SetDock(footer, Dock.Bottom);
            contents.Children.Add(footer);
        }
        var border = (Border)Content;
        border.Child = null;
        contents.Children.Add(new ScrollViewer { Content = Panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(0), BorderThickness = new Thickness(0), Focusable = false, FocusVisualStyle = null });
        border.Child = contents;
    }

    protected void ShowError(TextBlock error, string message)
    {
        error.Style = (Style)FindResource("ErrorLabel");
        error.Text = message;
    }

    protected void MakeAvatar(TextBox field, TextBlock error, string? gameDirectory)
    {
        try { AvatarMakerWindow.Export(this, field, gameDirectory); }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException or FormatException)
        {
            ShowError(error, problem.Message);
        }
    }

    protected void BrowseFolder(TextBox box, string title)
    {
        var picker = new OpenFolderDialog { Title = title };
        if (Directory.Exists(box.Text))
            picker.InitialDirectory = box.Text;
        if (picker.ShowDialog(this) == true)
            box.Text = picker.FolderName;
    }
}

internal sealed class RestoreLordWindow : EditorDialog
{
    private sealed record ArchiveChoice(ArchivedCustomLord Entry)
    {
        public string Label => $"{Entry.Name}   ·   {Entry.DeletedAtUtc.ToLocalTime():g}";
    }

    public string? RestoredDirectory { get; private set; }

    public RestoreLordWindow(LordDeployment deployment, IReadOnlyList<ArchivedCustomLord> archived) : base("已删除的领主", 460)
    {
        AddTitle("已删除的领主");
        var list = new ListBox
        {
            ItemsSource = archived.Select(entry => new ArchiveChoice(entry)).ToArray(),
            DisplayMemberPath = nameof(ArchiveChoice.Label),
            SelectedIndex = 0,
            MaxHeight = 250
        };
        System.Windows.Automation.AutomationProperties.SetName(list, "已删除的领主");
        Panel.Children.Add(list);
        var error = AddNote();
        var restore = AddActions("恢复领主", () =>
        {
            if (list.SelectedItem is not ArchiveChoice item)
                return;
            try
            {
                RestoredDirectory = deployment.RestoreCustomLord(item.Entry);
                DialogResult = true;
            }
            catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                ShowError(error, problem.Message);
            }
        });
        list.SelectionChanged += (_, _) =>
        {
            restore.IsEnabled = list.SelectedItem is not null;
            error.Text = "";
        };
        FitToWorkArea();
        Loaded += (_, _) => list.Focus();
    }
}

internal sealed class CloneWindow : EditorDialog
{
    private readonly TextBox name;

    public CloneWindow(string source) : base("克隆自定义领主", 430)
    {
        AddTitle("克隆领主");
        AddNote().Text = $"来源 · {source}";
        name = TextField("新领主名称", source + " 副本");
        var error = AddNote();
        AddActions("创建领主", () =>
        {
            if (LordName.Length == 0)
                ShowError(error, "请输入新领主名称。");
            else
                DialogResult = true;
        });
    }

    public string LordName => name.Text.Trim();
}

internal sealed class SettingsWindow : EditorDialog
{
    internal Action<Window>? UpdatesRequested { get; set; }
    private readonly CheckBox autoUpdates = new() { Content = "启动时检查更新", IsChecked = true, Margin = new Thickness(0, 5, 0, 5) };
    private readonly CheckBox prereleaseUpdates = new() { Content = "接收候选版与预览版", IsChecked = true, Margin = new Thickness(0, 0, 0, 5) };
    public bool CheckForUpdates => autoUpdates.IsChecked == true;
    public bool IncludePrereleaseUpdates => prereleaseUpdates.IsChecked == true;
    internal void SetUpdatePreferences(bool check, bool prerelease) { autoUpdates.IsChecked = check; prereleaseUpdates.IsChecked = prerelease; }
    internal Action<Window>? ConfigurationRequested { get; set; }
    internal Action<Window>? RecoveryRequested { get; set; }
    private readonly Button saveSettings;
    private readonly TextBlock configurationNote;
    internal void SetConfigurationStatus(string message,bool canSave)
    { configurationNote.Text=message; saveSettings.IsEnabled=canSave; }
    internal Action<Window>? SupportRequested { get; set; }
    internal void FocusSection(string? section)
    {
        void FocusField()
        {
            var input = section switch { "game"=>game,"data"=>data,"converter"=>converter,_=>null };
            if (input is not null) { input.BringIntoView(); input.Focus(); input.SelectAll(); }
        }
        if (IsLoaded) FocusField(); else Loaded += (_,_) => FocusField();
    }
    private readonly TextBox game;
    private readonly TextBox data;
    private readonly TextBox converter;
    private readonly CheckBox offline;
    private readonly TextBlock error;
    private readonly string? initialGamePath;
    private readonly string? initialFfmpegPath;

    public string? GamePath => string.IsNullOrWhiteSpace(game.Text) ? null : game.Text.Trim();
    public string DataDirectory => data.Text.Trim();
    public string? FfmpegPath => string.IsNullOrWhiteSpace(converter.Text) ? null : converter.Text.Trim();
    public bool WorkOffline => offline.IsChecked == true;

    public SettingsWindow(string? gameDirectory, string dataDirectory, string? ffmpegPath = null, bool workOffline = false, Action<Window>? manageStorage = null)
        : base("Nephren 设置", 600)
    {
        AddTitle("设置");
        initialGamePath = gameDirectory;
        initialFfmpegPath = ffmpegPath;
        error = new TextBlock();
        offline = new CheckBox { Content = "离线工作", IsChecked = workOffline,
            ToolTip = "暂停读取游戏模板及素材。仍可打开文件、制作头像和导出领主。" };
        Panel.Children.Add(offline);
        game = TextField("游戏安装目录", gameDirectory, input => BrowseFolder(input, "选择十字军东征决定版目录"));
        var gameNote = AddNote();
        gameNote.Text = "可留空，由 Nephren 尝试查找 Steam 安装。安装目录用于读取默认模板和原版素材。";
        var discover = new Button { Content = "查找 Steam 安装", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 5, 0, 6) };
        discover.Click += (_, _) =>
        {
            if (GameLibrary.FindInstallation() is { } found)
            {
                game.Text = found;
                offline.IsChecked = false;
                error.Text = "";
            }
            else
                ShowError(error, "未找到 Steam 安装。可以手动选择游戏目录，或继续离线工作。");
        };
        Panel.Children.Add(discover);
        data = TextField("游戏用户数据目录", dataDirectory, input => BrowseFolder(input, "选择游戏数据目录"));
        AddNote().Text = "输出、导入的领主和媒体保存在这个目录。可使用游戏数据目录，也可指定工作目录。";
        converter = TextField("FFmpeg 转码程序（可选）", ffmpegPath, input =>
        {
            var picker = new OpenFileDialog { Title = "选择 ffmpeg.exe", Filter = "FFmpeg 程序|ffmpeg.exe", CheckFileExists = true };
            if (picker.ShowDialog(this) == true)
                input.Text = picker.FileName;
        });
        AddNote().Text = "标准 PCM WAV 可直接导入。其他 WAV 编码或 MP3 等格式需要 ffmpeg.exe，留空会查找系统 PATH。";
        var logs = new Button { Content = "打开日志目录", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 5) };
        logs.Click += (_, _) =>
        {
            try
            {
                if (DiagnosticLog.Sink is not { } sink) return;
                Directory.CreateDirectory(sink.DirectoryPath);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(sink.DirectoryPath) { UseShellExecute = true });
            }
            catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            { DiagnosticLog.Error("打开日志目录", problem); ShowError(error, problem.Message); }
        };
        Panel.Children.Add(logs);
        var environment = new Button { Content = "检查环境与排障…", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0,5,0,5) };
        environment.Click += (_,_) => SupportRequested?.Invoke(this);
        Panel.Children.Add(environment);
        var configuration=new Button { Content="配置备份与恢复…",HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,5,0,5) };
        configuration.Click+=(_,_)=>ConfigurationRequested?.Invoke(this); Panel.Children.Add(configuration);
        var recovery = new Button { Content="恢复中心…", HorizontalAlignment=HorizontalAlignment.Left, Margin=new Thickness(0,5,0,5) };
        recovery.Click += (_,_) => RecoveryRequested?.Invoke(this); Panel.Children.Add(recovery);
        AddLabel("软件更新"); Panel.Children.Add(autoUpdates); Panel.Children.Add(prereleaseUpdates);
        AddNote().Text = "离线工作时暂停自动检查，仍可手动检查更新。";
        var updates = new Button { Content = "检查更新…", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 5, 0, 5) };
        updates.Click += (_, _) => UpdatesRequested?.Invoke(this); Panel.Children.Add(updates);
        configurationNote=AddNote();
        if (manageStorage is not null)
        {
            var storage = new Button { Content = "存储空间…", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 5, 0, 5) };
            storage.Click += (_, _) => manageStorage(this);
            Panel.Children.Add(storage);
        }
        error.Style = (Style)FindResource("MutedLabel");
        error.Margin = new Thickness(0, 6, 0, 0);
        Panel.Children.Add(error);
        saveSettings=AddActions("保存设置", Accept);
        FitToWorkArea();
    }

    private void Accept()
    {
        if (!WorkOffline && GamePath is { } path &&
            !string.Equals(path, initialGamePath, StringComparison.OrdinalIgnoreCase) && !GameLibrary.IsInstallation(path))
            ShowError(error, "所选目录缺少游戏文件。请选择游戏安装根目录，或勾选「离线工作」。");
        else if (!Path.IsPathFullyQualified(DataDirectory) || File.Exists(DataDirectory))
            ShowError(error, "游戏用户数据目录需要一个有效的绝对路径。");
        else if (FfmpegPath is { } converterPath &&
            !string.Equals(converterPath, initialFfmpegPath, StringComparison.OrdinalIgnoreCase) && !VoiceImport.IsFfmpegPath(converterPath))
            ShowError(error, "请选择可访问的 ffmpeg.exe，或清空此项以使用系统 PATH。");
        else
            DialogResult = true;
    }
}

internal sealed class DeploymentWindow : EditorDialog
{
    private readonly LordDeployment deployment;
    private readonly LordDocument? lord;
    private readonly CastleDocument? castle;
    private readonly ComboBox targetMode;
    private readonly ComboBox builtIn;
    private readonly TextBox customName;
    private readonly TextBox filename;
    private readonly TextBox avatar;
    private readonly TextBlock target;
    private readonly StackPanel writeList;
    private readonly TextBlock avatarError;
    private readonly TextBlock error;
    private readonly Image preview;
    private readonly CheckBox includeLord;
    private readonly CheckBox includeCastle;
    private readonly Button createAvatar;
    private bool initialized;
    public string? Destination { get; private set; }

    public DeploymentWindow(LordDeployment deployment, LordDocument? lord, CastleDocument? castle, LordIdentity? identity, LocalLord? local,
        string? gameDirectory = null)
        : base(gameDirectory is null ? "输出领主文件" : "部署到游戏", 595)
    {
        this.deployment = deployment;
        this.lord = lord;
        this.castle = castle;
        AddTitle(gameDirectory is null ? "输出领主文件" : "部署到游戏");
        if (gameDirectory is null)
            AddNote().Text = "文件将写入设置中的数据目录，可在安装游戏后使用，也可复制到另一台电脑的游戏数据目录。";
        AddLabel("部署类型");
        targetMode = new ComboBox { ItemsSource = new[] { "扩展内置领主", "自定义领主" }, SelectedIndex = local?.IsCustom == true ? 1 : 0,
            MinHeight = 29, Margin = new Thickness(0, 4, 0, 7) };
        Panel.Children.Add(targetMode);
        AddLabel("扩展领主");
        builtIn = new ComboBox { ItemsSource = GameLibrary.LordsInSelectionOrder, DisplayMemberPath = nameof(LordIdentity.Name),
            SelectedItem = identity ?? GameLibrary.LordsInSelectionOrder[0], MinHeight = 29, Margin = new Thickness(0, 4, 0, 7) };
        Panel.Children.Add(builtIn);
        customName = TextField("自定义领主名称", local?.IsCustom == true ? local.Name : "");
        filename = TextField("配置和蓝图的文件名", (lord?.Title ?? castle?.Title ?? "Nephren").Replace(" · ", " ", StringComparison.Ordinal));
        includeLord = new CheckBox { Content = lord is null ? "行为配置" : $"行为配置 · {lord.Title}", IsEnabled = lord is not null,
            IsChecked = lord is not null, Margin = new Thickness(0, 4, 0, 4) };
        includeCastle = new CheckBox { Content = castle is null ? "城堡蓝图" : $"城堡蓝图 · {castle.Title}", IsEnabled = castle is not null,
            IsChecked = castle is not null, Margin = new Thickness(0, 4, 0, 4) };
        Panel.Children.Add(includeLord);
        Panel.Children.Add(includeCastle);
        avatar = TextField("领主头像（144 × 144 PNG，可选）", browse: BrowseAvatar);
        preview = new Image { Width = 60, Height = 60, HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed };
        Panel.Children.Add(preview);
        createAvatar = new Button { Content = "快捷制作头像…", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
        Panel.Children.Add(createAvatar);
        avatarError = AddNote();
        AddLabel("写入清单");
        target = AddNote();
        writeList = new StackPanel { Margin = new Thickness(0, 3, 0, 5) };
        Panel.Children.Add(writeList);
        error = AddNote();
        createAvatar.Click += (_, _) => MakeAvatar(avatar, avatarError, gameDirectory);
        AddActions(gameDirectory is null ? "输出文件" : "部署", Accept);
        targetMode.SelectionChanged += (_, _) => UpdateDestination();
        builtIn.SelectionChanged += (_, _) => UpdatePlan();
        customName.TextChanged += (_, _) => UpdatePlan();
        filename.TextChanged += (_, _) => UpdatePlan();
        includeLord.Checked += (_, _) => UpdatePlan();
        includeLord.Unchecked += (_, _) => UpdatePlan();
        includeCastle.Checked += (_, _) => UpdatePlan();
        includeCastle.Unchecked += (_, _) => UpdatePlan();
        avatar.TextChanged += (_, _) =>
        {
            UpdateAvatar();
            UpdatePlan();
        };
        Activated += (_, _) => UpdatePlan();
        initialized = true;
        UpdateDestination();
        FitToWorkArea();
    }

    private bool IsCustom => targetMode.SelectedIndex == 1;

    private string NameValue => IsCustom ? customName.Text.Trim() : ((LordIdentity)builtIn.SelectedItem).Directory;

    private DeploymentRequest Request() => new(NameValue, IsCustom, includeLord.IsChecked == true ? lord : null,
        includeCastle.IsChecked == true ? castle : null, filename.Text.Trim(),
        IsCustom && !string.IsNullOrWhiteSpace(avatar.Text) ? avatar.Text.Trim() : null);

    private void UpdateDestination()
    {
        if (!initialized)
            return;
        builtIn.IsEnabled = !IsCustom;
        customName.IsEnabled = avatar.IsEnabled = createAvatar.IsEnabled = IsCustom;
        ((DockPanel)avatar.Parent).IsEnabled = IsCustom;
        UpdateAvatar();
        UpdatePlan();
    }

    private void UpdatePlan()
    {
        if (!initialized)
            return;
        error.Text = "";
        writeList.Children.Clear();
        if (IsCustom && NameValue.Length == 0)
        {
            target.Text = "输入领主名称以查看目标目录和文件。";
            return;
        }
        try
        {
            DeploymentPreview plan = deployment.PreviewDeployment(Request());
            target.Text = $"目标目录\n{plan.Destination}";
            if (plan.HasPendingPublication)
                AddNote(writeList).Text = "有上次中断的写入。这次写入前会先恢复，再重新检查目标。";
            if (plan.Obstruction is { } obstruction)
                ShowError(AddNote(writeList), $"目录位置被文件占用 · {obstruction}");
            foreach (var file in plan.Files)
            {
                string line = $"{Path.GetFileName(file.Target)} · {(file.IsOccupied ? "已存在" : "新增")}";
                AddLabelToPlan(line, file.IsOccupied);
                AddNote(writeList).Text = file.Source;
            }
            if (plan.Files.Any(file => file.IsOccupied) && !plan.HasPendingPublication)
                AddNote(writeList).Text = "请更改文件名。若要编辑已有配置或蓝图，请打开原文件后保存。";
        }
        catch (Exception exception) when (exception is InvalidDataException or ArgumentException or NotSupportedException or IOException)
        {
            target.Text = exception.Message;
        }
    }

    private void AddLabelToPlan(string line, bool conflict)
    {
        var label = new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        if (conflict)
            label.Foreground = (Brush)FindResource("Error");
        writeList.Children.Add(label);
    }

    private void BrowseAvatar(TextBox box)
    {
        var picker = new OpenFileDialog { Title = "选择领主头像", Filter = "PNG 图像|*.png" };
        if (picker.ShowDialog(this) == true)
            box.Text = picker.FileName;
    }

    private void UpdateAvatar()
    {
        preview.Source = null;
        preview.Visibility = Visibility.Collapsed;
        avatarError.Text = "";
        if (!IsCustom || string.IsNullOrWhiteSpace(avatar.Text))
            return;
        try
        {
            using var data = new MemoryStream(LordDeployment.ReadAvatar(avatar.Text.Trim()));
            preview.Source = BitmapFrame.Create(data, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            preview.Visibility = Visibility.Visible;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException or FormatException)
        {
            ShowError(avatarError, exception.Message);
        }
    }

    private void Accept()
    {
        try
        {
            DeploymentRequest request = Request();
            if (request.Avatar is { } avatarPath)
            {
                using var data = new MemoryStream(LordDeployment.ReadAvatar(avatarPath));
                _ = BitmapFrame.Create(data, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            }
            var detached = request with { Lord = request.Lord is null ? null : LordDocument.Parse(request.Lord.ToJson()),
                Castle = request.Castle is null ? null : CastleDocument.Parse(request.Castle.ToJson()) };
            Destination = OperationWindow.Run(this, "输出领主", _ => Task.Run(() => deployment.Deploy(detached)));
            DialogResult = true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException or FormatException)
        {
            UpdatePlan();
            ShowError(error, exception.Message);
        }
    }
}

internal sealed class ValidationWindow : EditorDialog
{
    public string? SelectedPath { get; private set; }

    public ValidationWindow(IReadOnlyList<(string Source, DocumentIssue Issue)> issues, LordDocument? lord, CastleDocument? castle,
        IndustryReport? industry) : base("文件检查", 640)
    {
        AddTitle("文件检查");
        AddSource("领主配置（AIC）", lord);
        AddSource("城堡蓝图（AIV）", castle);
        var results = new StackPanel { Margin = new Thickness(9, 4, 9, 8) };
        int errors = issues.Count(item => item.Issue.Severity == DocumentSeverity.Error);
        AddNote(results).Text = issues.Count == 0 ? "当前文件通过检查。" : $"{errors} 个错误 · {issues.Count - errors} 条提示 · 双击或按 Enter 定位";
        if (issues.Count > 0)
        {
            var list = new ListBox
            {
                MaxHeight = 345, Margin = new Thickness(0, 8, 0, 0), Background = (Brush)FindResource("Surface"),
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            System.Windows.Automation.AutomationProperties.SetName(list, "检查结果");
            foreach (var item in issues.OrderByDescending(item => item.Issue.Severity))
            {
                var row = new StackPanel();
                row.Children.Add(new TextBlock { Text = item.Issue.Message, TextWrapping = TextWrapping.Wrap,
                    Foreground = (Brush)FindResource(item.Issue.Severity == DocumentSeverity.Error ? "Error" : "Warning") });
                row.Children.Add(new TextBlock
                {
                    Text = $"{item.Source} · {IssueLocation(item.Issue.Path)}", ToolTip = item.Issue.Path,
                    Style = (Style)FindResource("MutedLabel")
                });
                list.Items.Add(new ListBoxItem { Content = row, Tag = item.Issue });
            }
            results.Children.Add(list);
            list.MouseDoubleClick += (_, e) =>
            {
                if (e.OriginalSource is DependencyObject element && ItemsControl.ContainerFromElement(list, element) is ListBoxItem item)
                    Locate(item);
            };
            list.KeyDown += (_, e) =>
            {
                if (e.Key == System.Windows.Input.Key.Enter && list.SelectedItem is ListBoxItem item)
                {
                    Locate(item);
                    e.Handled = true;
                }
            };
        }

        if (industry is not null)
        {
            var tabs = new TabControl { Margin = new Thickness(0, 12, 0, 0), Background = (Brush)FindResource("Surface") };
            tabs.Items.Add(new TabItem { Header = "检查结果", Content = results });
            tabs.Items.Add(new TabItem { Header = "产业预览", Content = IndustryPanel(industry) });
            tabs.SelectedIndex = issues.Count == 0 ? 1 : 0;
            Panel.Children.Add(tabs);
        }
        else
        {
            Panel.Children.Add(results);
            AddNote().Text = "打开领主配置后可查看产业预览。";
        }
        var close = new Button { Content = "关闭", IsDefault = true, IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 13, 0, 0) };
        close.Click += (_, _) => Close();
        Panel.Children.Add(close);
        FitToWorkArea(close);
    }

    private void Locate(ListBoxItem item)
    {
        if (item.Tag is DocumentIssue issue)
            Locate(issue.Path);
    }

    private void Locate(string path)
    {
        SelectedPath = path;
        DialogResult = true;
    }

    private static string IssueLocation(string path)
    {
        int left = path.IndexOf('['), right = path.IndexOf(']');
        string name = left >= 0 ? path[..left] : path;
        int? index = left >= 0 && right > left && int.TryParse(path.AsSpan(left + 1, right - left - 1), out int value) && value >= 0
            ? value : null;
        if (name.StartsWith("lord.", StringComparison.Ordinal) && LordSchema.Fields.FirstOrDefault(field => field.Id == name[5..]) is { } field)
            return index is int slot && slot < field.Length ? $"{field.Label} · {LordSchema.SlotLabel(field, slot)}" : field.Label;
        if (index is not int number)
            return path;
        return name switch
        {
            "tools" when CastleCatalog.Find(number) is { } tool => $"绘图工具 · {tool.Group} · {tool.Name}",
            "frames" => $"施工步骤 {number + 1}",
            "miscItems" => $"蓝图标记 {number + 1}",
            _ => path
        };
    }

    private void AddSource(string label, GameDocument? document)
    {
        var source = AddNote();
        string draft = document is not null && (document.IsDirty || document.FilePath is null) ? "（当前工作副本）" : "";
        source.Text = $"{label} · {document?.Title ?? "未打开"}{draft}";
        source.ToolTip = document?.FilePath;
    }

    private StackPanel IndustryPanel(IndustryReport industry)
    {
        var panel = new StackPanel { Margin = new Thickness(9, 4, 9, 8) };
        AddNote(panel).Text = "满足人口与数量条件后，建造还需要资源、工人和合适的位置。";
        foreach (var preview in industry.Previews)
        {
            var heading = new TextBlock { Margin = new Thickness(0, 9, 0, 0), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
            var link = new Hyperlink(new Run(preview.Name)) { ToolTip = "定位到领主配置字段", Foreground = (Brush)FindResource("Accent") };
            link.Click += (_, _) => Locate(preview.Path);
            heading.Inlines.Add(link);
            heading.Inlines.Add(new Run($"　{preview.Summary}"));
            panel.Children.Add(heading);
            AddNote(panel).Text = preview.Detail;
            if (preview.HopsDetail is { } hops)
            {
                var details = new TextBlock { Text = hops, Style = (Style)FindResource("MutedLabel"), Margin = new Thickness(8, 3, 0, 4) };
                panel.Children.Add(details);
            }
        }
        return panel;
    }
}

internal sealed class TranslateWindow : EditorDialog
{
    public int Dx { get; private set; }
    public int Dy { get; private set; }

    public TranslateWindow() : base("平移城堡", 330)
    {
        AddTitle("平移整座城堡");
        TextBox x = TextField("横向格数（正数向右）", "0");
        TextBox y = TextField("纵向格数（正数向上）", "0");
        var error = AddNote();
        AddActions("平移", () =>
        {
            if (!int.TryParse(x.Text, out int dx) || !int.TryParse(y.Text, out int dy) || dx is < -98 or > 98 || dy is < -98 or > 98)
            {
                ShowError(error, "请输入 -98 到 98 之间的格数。");
                return;
            }
            Dx = dx;
            Dy = dy;
            DialogResult = true;
        });
    }
}
