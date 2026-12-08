using System.Runtime.CompilerServices;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Nephren.Desktop;

/// <summary>Shared pages keep browsing controls active while their source document is readonly.</summary>
public static class ReadOnlyInteraction
{
    public static readonly DependencyProperty IsReadOnlyProperty = DependencyProperty.RegisterAttached("IsReadOnly", typeof(bool), typeof(ReadOnlyInteraction),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits, Changed));
    public static readonly DependencyProperty AllowProperty = DependencyProperty.RegisterAttached("Allow", typeof(bool), typeof(ReadOnlyInteraction),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits, Changed));
    public static bool GetIsReadOnly(DependencyObject value) => (bool)value.GetValue(IsReadOnlyProperty);
    public static void SetIsReadOnly(DependencyObject value, bool state) => value.SetValue(IsReadOnlyProperty, state);
    public static bool GetAllow(DependencyObject value) => (bool)value.GetValue(AllowProperty);
    public static void SetAllow(DependencyObject value, bool state) => value.SetValue(AllowProperty, state);
    private sealed record State(bool Enabled, bool TextReadOnly);
    private static readonly ConditionalWeakTable<Control, State> states = new();
    private static void Changed(DependencyObject value, DependencyPropertyChangedEventArgs e)
    {
        if (value is not Control control || control is not (ButtonBase or TextBox or ComboBox or Slider)) return;
        bool restrict = GetIsReadOnly(control) && !GetAllow(control) && !IsChrome(control);
        if (restrict)
        {
            if (!states.TryGetValue(control, out _))
            {
                states.Add(control, new(control.IsEnabled, control is TextBox text && text.IsReadOnly));
                control.IsEnabledChanged += EnabledChanged;
                if (control is TextBox)
                {
                    control.Loaded += TextLoaded; control.Unloaded += TextUnloaded;
                    if (control.IsLoaded) TextLoaded(control, new RoutedEventArgs());
                }
            }
            Clamp(control);
        }
        else if (states.TryGetValue(control, out var previous))
        {
            states.Remove(control); control.IsEnabledChanged -= EnabledChanged;
            if (control is TextBox)
            {
                control.Loaded -= TextLoaded; control.Unloaded -= TextUnloaded; TextUnloaded(control, new RoutedEventArgs());
            }
            if (control is TextBox text) text.IsReadOnly = previous.TextReadOnly;
            else control.SetCurrentValue(UIElement.IsEnabledProperty, previous.Enabled);
        }
    }
    private static bool IsChrome(Control control)
    {
        // Scrollbars and expander headers are view navigation, including template-created parts.
        if (control.TemplatedParent is Expander or ScrollBar or ScrollViewer) return true;
        for (DependencyObject? node = control; node is Visual; node = VisualTreeHelper.GetParent(node))
            if (node is ScrollBar) return true;
        return false;
    }
    private static void EnabledChanged(object sender, DependencyPropertyChangedEventArgs e) { if (sender is Control control && states.TryGetValue(control, out _)) Clamp(control); }
    private static void TextReadOnlyChanged(object? sender, EventArgs e) { if (sender is TextBox text && states.TryGetValue(text, out _) && !text.IsReadOnly) Clamp(text); }
    private static void TextLoaded(object sender, RoutedEventArgs e)
    {
        var text=(TextBox)sender; if(!states.TryGetValue(text,out _)) return; TextUnloaded(text,e);
        DependencyPropertyDescriptor.FromProperty(TextBoxBase.IsReadOnlyProperty, typeof(TextBox)).AddValueChanged(text, TextReadOnlyChanged);
        Clamp(text);
    }
    private static void TextUnloaded(object sender, RoutedEventArgs e) =>
        DependencyPropertyDescriptor.FromProperty(TextBoxBase.IsReadOnlyProperty, typeof(TextBox)).RemoveValueChanged(sender, TextReadOnlyChanged);
    private static void Clamp(Control control)
    {
        if (control is TextBox text) text.IsReadOnly = true;
        else if (control.IsEnabled) control.SetCurrentValue(UIElement.IsEnabledProperty, false);
    }
}
