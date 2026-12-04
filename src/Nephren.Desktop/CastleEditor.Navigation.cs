using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Nephren.Desktop;

public partial class CastleEditor
{
    internal bool TryHandleNavigationKey(Key key, ModifierKeys modifiers, DependencyObject? source)
    {
        if (HasToolPaletteGesture || document is null || !IsVisible || !Map.IsVisible || modifiers is not (ModifierKeys.None or ModifierKeys.Shift) ||
            key is not (Key.W or Key.A or Key.S or Key.D or Key.Left or Key.Right or Key.Up or Key.Down) ||
            NavigationInputBlocked(source ?? Keyboard.FocusedElement as DependencyObject, true)) return false;
        if (!Map.IsKeyboardFocusWithin && !Map.Focus()) return false;
        return Map.BeginKeyboardPan(key, modifiers);
    }
    private void MapMouseEntered(object sender, MouseEventArgs e)
    {
        if (HasToolPaletteGesture || Window.GetWindow(this)?.IsActive != true) return;
        for (var current = Keyboard.FocusedElement as DependencyObject; current is not null; current = InputParent(current))
            if (current is TextBoxBase or PasswordBox or MenuBase or MenuItem || current is ComboBox { IsDropDownOpen: true } or ComboBox { IsEditable: true } ||
                current is RangeBase { IsMouseCaptureWithin: true }) return;
        Map.Focus();
    }
    private static bool NavigationInputBlocked(DependencyObject? source, bool protectLists)
    {
        for (var current = source; current is not null;)
        {
            if (current is TextBoxBase or PasswordBox or ComboBox or RangeBase or MenuBase or MenuItem || protectLists && current is ListBox or TreeView) return true;
            current = InputParent(current);
        }
        return false;
    }
    private static DependencyObject? InputParent(DependencyObject current) => current is ComboBoxItem item ? ItemsControl.ItemsControlFromItemContainer(item) :
        current is Visual ? VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current);
}
