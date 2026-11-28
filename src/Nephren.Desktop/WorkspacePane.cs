using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Nephren.Desktop;

internal sealed class WorkspacePane
{
    private readonly Button toggle;
    private readonly FrameworkElement content;
    private readonly GridSplitter splitter;
    private string caption;
    private readonly Action<bool> resize;
    private bool? expandedBeforeCompact;

    public WorkspacePane(Button toggle, FrameworkElement content, GridSplitter splitter, string caption,
        ColumnDefinition column, ColumnDefinition divider) : this(toggle, content, splitter, caption, ResizeColumn(column, divider)) { }

    public WorkspacePane(Button toggle, FrameworkElement content, GridSplitter splitter, string caption,
        RowDefinition row, RowDefinition divider) : this(toggle, content, splitter, caption, ResizeRow(row, divider)) { }

    private static Action<bool> ResizeColumn(ColumnDefinition column, ColumnDefinition divider)
    {
        GridLength width = column.Width, gap = divider.Width;
        double minimum = column.MinWidth;
        return open =>
        {
            if (!open)
                width = column.Width;
            column.MinWidth = open ? minimum : 0;
            column.Width = open ? width : new GridLength(0);
            divider.Width = open ? gap : new GridLength(0);
        };
    }

    private static Action<bool> ResizeRow(RowDefinition row, RowDefinition divider)
    {
        GridLength height = row.Height, gap = divider.Height;
        double minimum = row.MinHeight;
        return open =>
        {
            if (!open)
                height = row.Height;
            row.MinHeight = open ? minimum : 0;
            row.Height = open ? height : new GridLength(0);
            divider.Height = open ? gap : new GridLength(0);
        };
    }

    private WorkspacePane(Button toggle, FrameworkElement content, GridSplitter splitter, string caption, Action<bool> resize)
    {
        this.toggle = toggle;
        this.content = content;
        this.splitter = splitter;
        this.caption = caption;
        this.resize = resize;
        toggle.Click += (_, _) => SetExpanded(!IsExpanded);
        UpdateLabel();
    }

    public bool IsExpanded => content.Visibility != Visibility.Collapsed;
    public void SetCaption(string value) { caption = value; UpdateLabel(); }

    public void UseCompactLayout(bool compact)
    {
        if (compact && expandedBeforeCompact is null)
        {
            expandedBeforeCompact = IsExpanded;
            SetExpanded(false);
        }
        else if (!compact && expandedBeforeCompact is bool expanded)
        {
            expandedBeforeCompact = null;
            SetExpanded(expanded);
        }
    }

    public void SetExpanded(bool open)
    {
        if (IsExpanded == open)
            return;
        resize(open);
        content.Visibility = splitter.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        UpdateLabel();
    }

    private void UpdateLabel()
    {
        toggle.Content = IsExpanded ? $"− {caption}" : $"+ {caption}";
        string description = IsExpanded ? $"收起{caption}" : $"展开{caption}";
        toggle.ToolTip = description;
        AutomationProperties.SetName(toggle, description);
    }
}
