using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Nephren.Core;
using Nephren.Desktop.Workspaces;

namespace Nephren.Desktop;

internal sealed record TemplateCopyTarget(Guid Id, string Name, bool Busy);
internal sealed record TemplateFieldRow(string Group, string Name, string Id, string Value, string Meaning);

public partial class TemplatePreview : UserControl
{
    internal event EventHandler<string>? Command;
    private TemplatePreviewSession? preview;
    private IReadOnlyList<TemplateFieldRow> rows = [];
    private string? shownBehavior, shownCastle;
    private string targetSignature = "";
    private bool binding;
    private long viewRevision;
    private CastleDocument? castleDocument;
    public TemplatePreview()
    {
        InitializeComponent(); Map.MinimumZoom = 0.5;
        Map.SetDisplayOptions(new(1, 1, false));
        Map.SetLayers(true, true, true, false, false);
        SizeChanged += (_, e) =>
        {
            bool compact = e.NewSize.Height < 330;
            PortraitFrame.Width = PortraitFrame.Height = compact ? 40 : 72;
            LordName.FontSize = compact ? 18 : 23;
            Origin.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            if (CastleView.Visibility == Visibility.Visible)
                Dispatcher.BeginInvoke(() => Map.Fit(), DispatcherPriority.Loaded);
        };
    }
    internal Guid? Target => CopyTarget.SelectedValue is Guid id ? id : null;
    internal CastleTemplate? ChosenCastle => CastleChoices.SelectedItem as CastleTemplate;

    internal void Show(TemplatePreviewSession session, BitmapSource? portrait, CastleArtwork? artwork, IEnumerable<TemplateCopyTarget> targets)
    {
        bool changed = !ReferenceEquals(preview, session);
        preview = session;
        LordName.Text = session.Identity.Name;
        Portrait.Source = portrait;
        Origin.Text = "来源 · " + session.Catalog.SourceKey;
        Origin.ToolTip = session.Catalog.SourceKey;
        Map.SetArtwork(artwork);
        if (changed)
        {
            shownBehavior = shownCastle = null; Search.Clear();
            CastleChoices.ItemsSource = GameLibrary.Templates(session.Identity).ToArray();
            CastleChoices.SelectedItem = session.SelectedCastle;
        }
        Overview.Visibility = session.Page == WorkspacePage.Overview ? Visibility.Visible : Visibility.Collapsed;
        BehaviorView.Visibility = session.Page == WorkspacePage.Behavior ? Visibility.Visible : Visibility.Collapsed;
        CastleView.Visibility = session.Page == WorkspacePage.Castle ? Visibility.Visible : Visibility.Collapsed;
        if (shownBehavior != session.Behavior?.Json || changed)
        {
            shownBehavior = session.Behavior?.Json;
            rows = shownBehavior is null ? [] : Fields(shownBehavior);
            Filter();
        }
        if (shownCastle != session.Castle?.Json || changed)
        {
            shownCastle = session.Castle?.Json;
            castleDocument = shownCastle is null ? null : CastleDocument.Parse(shownCastle);
            DrawCastle();
            CastleName.Text = session.SelectedCastle.Name + (castleDocument is null ? "" : $" · {castleDocument.Steps.Count} 个施工步骤");
            long revision = ++viewRevision;
            Dispatcher.BeginInvoke(() => { if (revision == viewRevision) Map.Fit(); }, DispatcherPriority.Loaded);
        }
        ReadStatus.Text = session.Page switch
        {
            WorkspacePage.Behavior => Describe(session.Behavior, "游戏默认行为"),
            WorkspacePage.Castle => Describe(session.Castle, session.SelectedCastle.Name),
            _ => Describe(session.Behavior, "游戏默认行为") + "\n" + Describe(session.Castle, session.SelectedCastle.Name)
        };
        UpdateTargets(targets);
        CreateExtension.Content = session.Page == WorkspacePage.Castle ? "新建扩展并复制城堡" : "新建扩展并复制行为";
        CreateExtension.IsEnabled = (session.Page == WorkspacePage.Castle ? session.Castle : session.Behavior)?.State == TemplateLoadState.Ready;
    }
    internal void Clear()
    {
        preview = null; shownBehavior = shownCastle = null; rows = []; castleDocument = null;
        BehaviorFields.ItemsSource = null; Portrait.Source = null; DrawCastle(); viewRevision++;
    }
    private void DrawCastle()
    {
        var steps = castleDocument?.Steps ?? [];
        Map.Show(steps, castleDocument?.Markers ?? [], steps.Count - 1, true, ShowMarkers.IsChecked == true, new HashSet<int>(), null);
    }
    private void MarkersChanged(object sender, RoutedEventArgs e) { if (Map is not null) DrawCastle(); }
    internal void UpdateTargets(IEnumerable<TemplateCopyTarget> values)
    {
        var targets = values.ToArray();
        string signature = string.Join('|', targets.Select(target => $"{target.Id}:{target.Name}:{target.Busy}"));
        if (preview is not null && !targets.Any(target => target.Id == preview.CopyTarget)) preview.CopyTarget = null;
        if (signature != targetSignature || !Equals(CopyTarget.SelectedValue, preview?.CopyTarget))
        {
            binding = true;
            try { CopyTarget.ItemsSource = targets; CopyTarget.SelectedValue = preview?.CopyTarget; }
            finally { binding = false; }
            targetSignature = signature;
        }
        bool available = targets.Any(target => target.Id == Target && !target.Busy);
        CopyBehavior.IsEnabled = available && preview?.Behavior?.State == TemplateLoadState.Ready;
        CopyCastle.IsEnabled = available && preview?.Castle?.State == TemplateLoadState.Ready;
    }
    private static string Describe(TemplateSnapshot? snapshot, string label) => label + " · " + (snapshot?.State switch
    {
        TemplateLoadState.Ready => "只读，尚未复制到作品",
        TemplateLoadState.Failed => "读取失败：" + snapshot.Error,
        TemplateLoadState.Unavailable => "未连接游戏，不能读取",
        TemplateLoadState.Loading => "正在读取…",
        _ => "尚未读取"
    });
    private static IReadOnlyList<TemplateFieldRow> Fields(string text)
    {
        using var json = JsonDocument.Parse(text);
        var lord = json.RootElement.GetProperty("lord");
        var result = new List<TemplateFieldRow>();
        foreach (var field in LordSchema.Fields)
        {
            bool present = lord.TryGetProperty(field.Id, out var value);
            if (field.Length > 0 && present && value.ValueKind == JsonValueKind.Array)
                for (int index = 0; index < value.GetArrayLength(); index++) Add(value[index], $"{field.Label} [{index}]", $"{field.Id}[{index}]");
            else if (present) Add(value, field.Label, field.Id);
            else result.Add(new(field.Group, field.Label, field.Id, "未提供", field.Description));
            void Add(JsonElement raw, string name, string id)
            {
                string meaning = field.Description;
                if (field.Options is { } key && LordSchema.Options.TryGetValue(key, out var options) && raw.ValueKind == JsonValueKind.Number && raw.TryGetInt32(out int number))
                    meaning = (options.FirstOrDefault(option => option.Value == number)?.Label ?? "未识别编号") + " · " + meaning;
                result.Add(new(field.Group, name, id, raw.GetRawText(), meaning));
            }
        }
        foreach (var extra in lord.EnumerateObject().Where(property => !LordSchema.Fields.Any(field => field.Id == property.Name)))
            result.Add(new("额外字段", extra.Name, extra.Name, extra.Value.GetRawText(), "保留原始数据"));
        return result;
    }
    private void Filter()
    {
        if (BehaviorFields is null) return;
        string query = Search.Text.Trim();
        BehaviorFields.ItemsSource = rows.Where(row => query.Length == 0 || (row.Group + row.Name + row.Id + row.Value + row.Meaning).Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
    }
    private void SearchChanged(object sender, TextChangedEventArgs e) => Filter();
    private void TargetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!binding && preview is not null) { preview.CopyTarget = Target; UpdateTargets(CopyTarget.Items.OfType<TemplateCopyTarget>()); }
    }
    private void Action(object sender, RoutedEventArgs e) { if (sender is Button { Tag: string action }) Command?.Invoke(this, action); }
    private void CastleDoubleClick(object sender, MouseButtonEventArgs e) => Command?.Invoke(this, "castle");
    private void FitClick(object sender, RoutedEventArgs e) => Map.Fit();
    private void ZoomIn(object sender, RoutedEventArgs e) => Map.ZoomBy(1.2);
    private void ZoomOut(object sender, RoutedEventArgs e) => Map.ZoomBy(1 / 1.2);
}
