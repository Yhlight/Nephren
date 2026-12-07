using System.Windows;
using System.Windows.Controls;
using Nephren.Core;

namespace Nephren.Desktop;

public partial class CastleEditor
{
    internal bool IsReadOnly => document?.IsReadOnly == true;
    internal bool FocusReadOnlySearch()
    {
        timelinePane.SetExpanded(true); TimelineSearch.Focus(); TimelineSearch.SelectAll(); return true;
    }
    private void BuildReadOnlyContext(ContextMenu menu)
    {
        menu.Items.Clear();
        ContextActions.Add(menu, "适应画布", (_, _) => Map.Fit());
        if (selection.Count + selectedMarkers.Count > 0)
        {
            ContextActions.Add(menu, "定位所选对象", (_, _) => FocusSelection());
            ContextActions.Add(menu, "复制选区", CopySelectionClick);
        }
    }
}
