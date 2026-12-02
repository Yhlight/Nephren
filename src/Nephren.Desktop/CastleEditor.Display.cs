using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Nephren.Core;

namespace Nephren.Desktop;

public partial class CastleEditor
{
    private bool applyingDisplayOptions;
    internal BlueprintDisplayOptions DisplayOptions => new(ConstructionOrder.IsChecked == true, Scale(MarkerScale), Scale(HoverScale));
    private static double Scale(ComboBox box) => box.SelectedItem is ComboBoxItem { Tag: string value } ? double.Parse(value, CultureInfo.InvariantCulture) : 1;
    internal void SetDisplayOptions(BlueprintDisplayOptions options)
    {
        options.Validate(); applyingDisplayOptions = true;
        try
        {
            ConstructionOrder.IsChecked = options.ConstructionOrder;
            Select(MarkerScale, options.MarkerScale); Select(HoverScale, options.HoverScale); Map.SetDisplayOptions(options);
        }
        finally { applyingDisplayOptions = false; }
        static void Select(ComboBox box, double scale) => box.SelectedItem = box.Items.OfType<ComboBoxItem>().MinBy(item => Math.Abs(double.Parse((string)item.Tag, CultureInfo.InvariantCulture) - scale));
    }
    private void DisplayScaleChanged(object sender, SelectionChangedEventArgs e) => RefreshDisplayOptions();
    private void DisplayOptionsChanged(object sender, RoutedEventArgs e) => RefreshDisplayOptions();
    private void RefreshDisplayOptions()
    {
        if (applyingDisplayOptions || Map is null || MarkerScale is null || HoverScale is null || ConstructionOrder is null) return;
        Map.SetDisplayOptions(DisplayOptions);
    }
}
