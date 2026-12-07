using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Nephren.Core;
using Nephren.Desktop.Workspaces;

namespace Nephren.Desktop;

internal sealed record TemplateCopyTarget(Guid Id, string Name, bool Busy);

/// <summary>Readonly binding and copy commands around the same pages used by editable works.</summary>
public partial class TemplatePreview : UserControl
{
    internal event EventHandler<string>? Command;
    internal event EventHandler<GameResource>? ResourceRequested;
    private TemplatePreviewSession? preview;
    private string? shownBehavior, shownCastle;
    private CastleTemplate? displayedCastle;
    private string targetSignature = "";
    private bool binding;
    public TemplatePreview()
    {
        InitializeComponent();
        Overview.OriginalResourceRequested += (_, resource) => ResourceRequested?.Invoke(this, resource);
        Overview.Command += (_, command) => { if (command is "profile" or "view-default-behavior") Command?.Invoke(this, "behavior"); };
        BehaviorView.DefaultRequested += (_, _) => Command?.Invoke(this, "behavior");
        CastleView.Message += (_, message) => { ReadStatus.Text = message; ReadStatus.Visibility = Visibility.Visible; };
        SizeChanged += (_, e) => CastleView.UseCompactLayout(e.NewSize.Width < 900 || e.NewSize.Height < 600);
    }
    internal Guid? Target => CopyTarget.SelectedValue is Guid id ? id : null;
    internal CastleTemplate? ChosenCastle => (Overview.SelectedOriginalResource as OriginalCastleResource)?.Template ?? preview?.SelectedCastle;
    internal bool FocusSearch() => preview?.Page == WorkspacePage.Behavior ? BehaviorView.FocusSearch()
        : preview?.Page == WorkspacePage.Castle && CastleView.FocusReadOnlySearch();
    private void CaptureView()
    {
        if (preview is null) return;
        if (shownBehavior is not null) preview.LordView = BehaviorView.CaptureView();
        if (shownCastle is not null && displayedCastle is not null) preview.CastleViews[displayedCastle] = CastleView.CaptureView();
    }
    internal void Show(TemplatePreviewSession session, BitmapSource? portrait, CastleArtwork? artwork, IEnumerable<TemplateCopyTarget> targets)
    {
        bool changed = !ReferenceEquals(preview, session);
        if (changed) { CaptureView(); shownBehavior = shownCastle = null; }
        preview = session;
        Overview.ShowOriginal(session, portrait);
        if (shownBehavior != session.Behavior?.Json || changed)
        {
            shownBehavior = session.Behavior?.Json;
            var document = shownBehavior is null ? null : LordDocument.Parse(shownBehavior);
            if (document is not null) { document.Title = session.Identity.Name; document.MakeReadOnly(); }
            BehaviorView.ShowDocument(document, null, null);
            BehaviorView.SetLordProfile(new(session.Identity.Name, portrait, artwork?.LordPortraitBackground, null));
            if (document is not null && session.LordView is { } view) BehaviorView.RestoreView(view);
        }
        if (shownCastle != session.Castle?.Json || changed)
        {
            if (!changed && shownCastle is not null && displayedCastle is not null) session.CastleViews[displayedCastle] = CastleView.CaptureView();
            shownCastle = session.Castle?.Json; displayedCastle = session.SelectedCastle;
            var document = shownCastle is null ? null : CastleDocument.Parse(shownCastle);
            if (document is not null) { document.Title = session.SelectedCastle.Name; document.MakeReadOnly(); }
            CastleView.SetArtwork(artwork); CastleView.ShowDocument(document);
            CastleView.SetSaveLocation("原版城堡 · 只读", session.Catalog.SourceKey);
            CastleView.SetLordFaction(session.Behavior?.Json is { } behavior ? LordDocument.Parse(behavior).Value("lord_gfx_type") : null);
            if (document is not null && session.CastleViews.TryGetValue(session.SelectedCastle, out var view)) CastleView.RestoreView(view);
        }
        Overview.Visibility = session.Page == WorkspacePage.Overview ? Visibility.Visible : Visibility.Collapsed;
        BehaviorView.Visibility = session.Page == WorkspacePage.Behavior && shownBehavior is not null ? Visibility.Visible : Visibility.Collapsed;
        CastleView.Visibility = session.Page == WorkspacePage.Castle && shownCastle is not null ? Visibility.Visible : Visibility.Collapsed;
        var snapshot = session.Page == WorkspacePage.Castle ? session.Castle : session.Behavior;
        ReadStatus.Text = snapshot?.State == TemplateLoadState.Failed ? "读取失败：" + snapshot.Error
            : snapshot?.State == TemplateLoadState.Loading ? "正在读取原版资料…" : "";
        ReadStatus.Visibility = ReadStatus.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        UpdateTargets(targets);
        CreateExtension.Content = session.Page == WorkspacePage.Castle ? "复制城堡为扩展" : "复制行为为扩展";
        CreateExtension.IsEnabled = snapshot?.State == TemplateLoadState.Ready;
    }
    internal void Clear()
    {
        CaptureView(); preview = null; shownBehavior = shownCastle = null; displayedCastle = null;
        BehaviorView.ShowDocument(null, null, null); BehaviorView.ResetProfile();
        CastleView.ShowDocument(null); CastleView.SetArtwork(null);
        Overview.ShowWorkspace(null, false);
    }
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
    private void TargetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!binding && preview is not null) { preview.CopyTarget = Target; UpdateTargets(CopyTarget.Items.OfType<TemplateCopyTarget>()); }
    }
    private void Action(object sender, RoutedEventArgs e) { if (sender is Button { Tag: string action }) Command?.Invoke(this, action); }
}
