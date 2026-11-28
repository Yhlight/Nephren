using System.Windows;
using System.Windows.Controls;
using System.IO;
using Nephren.Core;

namespace Nephren.Desktop;

internal sealed class WorkspaceNameWindow : EditorDialog
{
    private readonly TextBox input;
    internal string Value => input.Text.Trim();
    internal WorkspaceNameWindow(string title, string label, string initial, Func<string, string?>? validate = null) : base(title, 460)
    {
        AddTitle(title);
        input = TextField(label, initial);
        var error = AddNote();
        AddActions("确定", () =>
        {
            string? problem = Value.Length == 0 ? "请输入名称。" : validate?.Invoke(Value);
            if (problem is not null) { ShowError(error, problem); return; }
            DialogResult = true;
        });
        Loaded += (_, _) => { input.Focus(); input.SelectAll(); };
        FitToWorkArea();
    }
}

internal sealed record WorkspaceChoice(string Label, object Value);
internal sealed class WorkspaceChoiceWindow : EditorDialog
{
    internal object? Selection { get; private set; }
    internal WorkspaceChoiceWindow(string title, IEnumerable<WorkspaceChoice> choices) : base(title, 590)
    {
        AddTitle(title);
        var list = new ListBox { ItemsSource = choices.ToArray(), DisplayMemberPath = nameof(WorkspaceChoice.Label), MaxHeight = 360, SelectedIndex = 0 };
        System.Windows.Automation.AutomationProperties.SetName(list, title);
        Panel.Children.Add(list);
        AddActions("选择", () =>
        {
            if (list.SelectedItem is WorkspaceChoice choice) { Selection = choice.Value; DialogResult = true; }
        });
        FitToWorkArea();
    }
}

internal sealed class WorkspaceOutputWindow : EditorDialog
{
    private readonly TextBox name;
    internal string TargetName => name.Text.Trim();
    internal bool ReplaceExisting { get; private set; }
    internal string TargetFingerprint { get; private set; } = "";
    internal WorkspaceOutputWindow(LordWorkspaceSnapshot snapshot, string sourceRoot, string dataRoot, string? currentTarget) : base("输出当前作品", 720)
    {
        AddTitle("输出当前作品");
        AddNote().Text = $"来源 · {snapshot.Name}\n工作区 · {sourceRoot}\n内容 · {snapshot.Files.Count} 个文件（包含当前暂存修改）";
        name = TextField("目标自定义领主名称", snapshot.Name);
        var destination = AddNote();
        var replacement = new CheckBox { Content = "替换目标领主的全部内容，并备份旧版本", Margin = new Thickness(0, 10, 0, 8) };
        Panel.Children.Add(replacement);
        var rows = new ListBox { MaxHeight = 260, MinHeight = 100 };
        System.Windows.Automation.AutomationProperties.SetName(rows, "输出文件预览");
        Panel.Children.Add(rows);
        var note = AddNote();
        note.Text = "只写入此处列出的目标。输出到其他领主后，当前作品仍保留原保存位置。";
        var error = AddNote();
        var accept = AddActions("确认输出", () =>
        {
            try
            {
                string path = new LordDeployment(dataRoot).Destination(TargetName, true);
                bool exists = Directory.Exists(path);
                bool same = currentTarget is not null && string.Equals(path, currentTarget, StringComparison.OrdinalIgnoreCase);
                if (File.Exists(path)) throw new IOException("目标位置已存在同名文件。");
                if (exists && !same && replacement.IsChecked != true) throw new IOException("请确认替换已有目标，或选择其他名称。");
                ReplaceExisting = exists && !same;
                DialogResult = true;
            }
            catch (Exception problem) when (problem is InvalidDataException or IOException) { ShowError(error, problem.Message); }
        });
        int previewRevision = 0;
        void Refresh()
        {
            int revision = ++previewRevision;
            accept.IsEnabled = false;
            Dispatcher.BeginInvoke(new Action(async () =>
            {
            if (revision != previewRevision) return;
            try
            {
                var deployment = new LordDeployment(dataRoot);
                string path = deployment.Destination(TargetName, true);
                string requestedName = TargetName;
                bool exists = Directory.Exists(path);
                bool same = currentTarget is not null && string.Equals(path, currentTarget, StringComparison.OrdinalIgnoreCase);
                destination.Text = "目标 · " + path + "\n媒体 · " + deployment.MediaDirectory(TargetName);
                replacement.Visibility = exists && !same ? Visibility.Visible : Visibility.Collapsed;
                var incoming = snapshot.Files.Where(file => same || !file.Path.EndsWith(".data", StringComparison.OrdinalIgnoreCase) && !file.Path.EndsWith(".ldata", StringComparison.OrdinalIgnoreCase)).Select(file => file.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var preview = incoming.Order().Select(file => (exists ? "写入 · " : "新增 · ") + file).ToList();
                if (exists)
                {
                    var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
                    foreach (var (prefix, root) in new[] { ("lord/", path), ("media/", deployment.MediaDirectory(TargetName)) })
                        if (Directory.Exists(root))
                            preview.AddRange(Directory.EnumerateFiles(root, "*", options).Select(file => prefix + Path.GetRelativePath(root, file).Replace('\\', '/'))
                                .Where(file => !incoming.Contains(file)).Select(file => "移除 · " + file));
                }
                rows.ItemsSource = preview;
                error.Text = "正在核对目标内容…";
                string fingerprint = await Task.Run(() => WorkspaceCommitService.TargetFingerprint(dataRoot, requestedName));
                if (revision != previewRevision) return;
                TargetFingerprint = fingerprint;
                error.Text = "";
                accept.IsEnabled = true;
            }
            catch (Exception problem) when (problem is InvalidDataException or IOException or UnauthorizedAccessException)
            { if (revision == previewRevision) { DiagnosticLog.Error("输出预览", problem); ShowError(error, problem.Message); accept.IsEnabled = false; } }
            }));
        }
        Closed += (_, _) => previewRevision++;
        name.TextChanged += (_, _) => { replacement.IsChecked = false; Refresh(); };
        Refresh();
        FitToWorkArea();
    }
}
