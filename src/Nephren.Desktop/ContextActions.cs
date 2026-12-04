using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Nephren.Desktop;

internal static class ContextActions
{
    private static readonly DependencyProperty RowContextProperty = DependencyProperty.RegisterAttached(
        "RowContext", typeof(bool), typeof(ContextActions), new PropertyMetadata(false));

    public static bool HasRowContext(ListBox list, ContextMenuEventArgs? e) => list.SelectedItems.Count > 0 &&
        (e is null || e.CursorLeft < 0 && e.CursorTop < 0 || (bool)list.GetValue(RowContextProperty));

    public static MenuItem Add(ContextMenu menu, string label, RoutedEventHandler handler, bool enabled = true, string? tooltip = null)
    {
        var item = new MenuItem { Header = label, IsEnabled = enabled, ToolTip = tooltip };
        ToolTipService.SetShowOnDisabled(item, true);
        item.Click += handler;
        menu.Items.Add(item);
        return item;
    }

    public static void FileMenu(ContextMenu menu, Action<string> execute, bool blueprint, bool savedDirectoryExists)
    {
        menu.Items.Clear();
        Item("打开", "open", "Enter");
        if (blueprint) Item("在独立窗口中打开", "open-detached");
        menu.Items.Add(new Separator());
        Item("复制文件", "copy");
        Item("重命名…", "rename", "F2");
        Item("另存副本…", "save-as");
        menu.Items.Add(new Separator());
        Item("移除文件…", "delete", "Delete");
        Item("恢复此文件的旧版本…", "recover");
        menu.Items.Add(new Separator());
        Item("打开保存目录", "open-directory", enabled: savedDirectoryExists);
        Item("复制保存路径", "copy-path");

        void Item(string label, string command, string? gesture = null, bool enabled = true)
        {
            var item = new MenuItem { Header = label, Tag = command, InputGestureText = gesture ?? "", IsEnabled = enabled };
            if (command == "recover") item.ToolTip = "只列出此文件的旧版本；当前名称存在时可另存恢复副本。";
            if (!enabled) { item.ToolTip = "保存目录尚不存在，保存全部后可打开。"; ToolTipService.SetShowOnDisabled(item, true); }
            item.Click += (_, _) => execute(command);
            menu.Items.Add(item);
        }
    }

    public static void SelectRow(ListBox list, MouseButtonEventArgs e)
    {
        var row = e.OriginalSource is DependencyObject source ? ItemsControl.ContainerFromElement(list, source) as ListBoxItem : null;
        list.SetValue(RowContextProperty, row is not null);
        if (row is { IsSelected: false })
            list.SelectedItem = row.Content;
    }

    public static void AttachListMenu(ListBox list, Action<ContextMenu, bool> populate)
    {
        list.ContextMenu = new ContextMenu();
        bool rowUnderPointer = false;
        list.PreviewMouseRightButtonDown += (_, e) =>
        {
            rowUnderPointer = e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(list, source) is ListBoxItem;
            if (rowUnderPointer) SelectRow(list, e);
        };
        list.ContextMenuOpening += (_, e) =>
        {
            if (OperationWindow.IsBusy || !WorkspaceMessageBox.CanInteractWith(Window.GetWindow(list))) { e.Handled = true; return; }
            bool keyboard = e.CursorLeft < 0 && e.CursorTop < 0;
            list.ContextMenu.Items.Clear();
            populate(list.ContextMenu, (keyboard || rowUnderPointer) && list.SelectedItems.Count > 0);
            if (list.ContextMenu.Items.Count == 0) e.Handled = true;
        };
    }

    public static void FromButton(ContextMenu menu, Button button, string command)
    {
        var item = new MenuItem { Header = button.Content, Tag = command, IsEnabled = button.IsEnabled, ToolTip = button.ToolTip };
        ToolTipService.SetShowOnDisabled(item, true);
        item.Click += (_, _) => { if (button.IsEnabled && !OperationWindow.IsBusy && WorkspaceMessageBox.CanInteractWith(Window.GetWindow(button))) button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); };
        menu.Items.Add(item);
    }

    public static void OpenBelow(ContextMenu menu, FrameworkElement target)
    {
        menu.PlacementTarget = target;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }
}
