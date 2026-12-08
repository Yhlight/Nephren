using System.Windows;
using System.Windows.Controls;

namespace Nephren.Desktop;

/// <summary>Title followed by a wrapping action strip. Compact widths stack both rows.</summary>
public sealed class AdaptiveHeader : Panel
{
    public static readonly DependencyProperty TitleMinimumWidthProperty = DependencyProperty.Register(nameof(TitleMinimumWidth), typeof(double), typeof(AdaptiveHeader),
        new FrameworkPropertyMetadata(160d, FrameworkPropertyMetadataOptions.AffectsMeasure));
    public double TitleMinimumWidth { get => (double)GetValue(TitleMinimumWidthProperty); set => SetValue(TitleMinimumWidthProperty, value); }
    private const double Gap = 8;
    private bool stacked;
    protected override Size MeasureOverride(Size available)
    {
        if (InternalChildren.Count != 2) throw new InvalidOperationException("AdaptiveHeader requires a title and an action strip.");
        var title = InternalChildren[0]; var actions = InternalChildren[1];
        actions.Measure(new Size(double.PositiveInfinity, available.Height));
        double preferred = actions.DesiredSize.Width;
        stacked = double.IsFinite(available.Width) && preferred + Gap + TitleMinimumWidth > available.Width;
        title.Measure(new Size(stacked ? available.Width : Math.Max(0, available.Width - preferred - Gap), available.Height));
        actions.Measure(new Size(stacked ? available.Width : preferred, available.Height));
        return new Size(Math.Min(available.Width, stacked ? Math.Max(title.DesiredSize.Width, actions.DesiredSize.Width) : title.DesiredSize.Width + Gap + actions.DesiredSize.Width),
            stacked ? title.DesiredSize.Height + Gap + actions.DesiredSize.Height : Math.Max(title.DesiredSize.Height, actions.DesiredSize.Height));
    }
    protected override Size ArrangeOverride(Size final)
    {
        var title = InternalChildren[0]; var actions = InternalChildren[1];
        if (stacked)
        {
            title.Arrange(new Rect(0, 0, final.Width, title.DesiredSize.Height));
            actions.Arrange(new Rect(0, title.DesiredSize.Height + Gap, final.Width, actions.DesiredSize.Height));
        }
        else
        {
            double width = Math.Min(final.Width, actions.DesiredSize.Width);
            title.Arrange(new Rect(0, 0, Math.Max(0, final.Width - width - Gap), final.Height));
            actions.Arrange(new Rect(final.Width - width, 0, width, final.Height));
        }
        return final;
    }
}
