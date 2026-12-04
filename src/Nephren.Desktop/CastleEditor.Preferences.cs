using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Nephren.Core;

namespace Nephren.Desktop;

public partial class CastleEditor
{
    private BlueprintEditorPreferences editorPreferences=new();
    private bool applyingEditorPreferences, focusMode;
    private (bool Tools,bool Inspector,bool Timeline) focusPanes;
    internal event EventHandler<bool>? FocusModeChanged;
    internal BlueprintEditorPreferences EditorPreferences => editorPreferences with
    {
        ToolsWidth=ToolsPane.ActualWidth>=150 ? ToolsPane.ActualWidth : editorPreferences.ToolsWidth,
        InspectorWidth=InspectorPane.ActualWidth>=154 ? InspectorPane.ActualWidth : editorPreferences.InspectorWidth,
        TimelineHeight=TimelinePane.ActualHeight>=128 ? TimelinePane.ActualHeight : editorPreferences.TimelineHeight,
        InspectorTab=Math.Max(0,InspectorTabs.SelectedIndex),ToolPage=Math.Max(0,ToolPage.SelectedIndex)
    };
    internal void SetEditorPreferences(BlueprintEditorPreferences value)
    {
        value.Validate(); CancelToolPaletteGesture(); applyingEditorPreferences=true;
        try
        {
            editorPreferences=value with { Favorites=value.Favorites?.Distinct().ToArray(),Recent=value.Recent?.Distinct().Take(8).ToArray(),Shortcuts=BlueprintActionCatalog.CurrentBindings(value.Shortcuts),ToolPalettes=value.ToolPalettes?.ToArray() };
            ToolsColumn.Width=new GridLength(Math.Max(150,value.ToolsWidth)); InspectorColumn.Width=new GridLength(Math.Max(154,value.InspectorWidth));
            TimelineHeight.Height=new GridLength(Math.Max(128,value.TimelineHeight));
            FollowSelection.IsChecked=value.FollowSelection; InspectorTabs.SelectedIndex=value.InspectorTab; ToolPage.SelectedIndex=value.ToolPage;
            SelectionScopeBox.SelectedIndex=(int)value.SelectionScope; RefreshToolList();
            ShowReferenceGuides.IsChecked=value.ShowGuides; SnapEnabled.IsChecked=value.SnapEnabled; SnapBuildings.IsChecked=value.SnapToBuildings;
        }
        finally { applyingEditorPreferences=false; }
    }
    private void FollowSelectionChanged(object sender,RoutedEventArgs e)
    {
        if(applyingEditorPreferences || Map is null) return;
        editorPreferences=editorPreferences with { FollowSelection=FollowSelection.IsChecked==true };
        if(editorPreferences.FollowSelection) { previewIndex=insertionAnchor=stepIndex; if(document is not null) UpdateDetails(); }
    }
    private void InspectorTabChanged(object sender,SelectionChangedEventArgs e)
    { if(InspectorTabs is not null && ReferenceEquals(e.OriginalSource,InspectorTabs) && !applyingEditorPreferences) editorPreferences=editorPreferences with { InspectorTab=Math.Max(0,InspectorTabs.SelectedIndex) }; }
    internal void ToggleFocusMode()
    {
        if(!focusMode)
        {
            editorPreferences=EditorPreferences; focusPanes=(toolsPane.IsExpanded,inspectorPane.IsExpanded,timelinePane.IsExpanded);
            toolsPane.SetExpanded(false); inspectorPane.SetExpanded(false); timelinePane.SetExpanded(false);
        }
        else { toolsPane.SetExpanded(focusPanes.Tools); inspectorPane.SetExpanded(focusPanes.Inspector); timelinePane.SetExpanded(focusPanes.Timeline); }
        focusMode=!focusMode; LayoutToolPalettes(); FocusModeChanged?.Invoke(this,focusMode);
    }
    internal void FocusToolSearch() { if(focusMode) ToggleFocusMode(); toolsPane.SetExpanded(true); UpdateLayout(); if(compactToolFilters) ToolFiltersPopup.IsOpen=true; ToolSearch.Focus(); ToolSearch.SelectAll(); }
    private void ToolFiltersChanged(object sender,RoutedEventArgs e) { if(Map is not null && ToolList is not null && ToolSearch is not null && ToolPage is not null && !applyingEditorPreferences) RefreshToolList(); }
    private static readonly Dictionary<string,string> toolAliases=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase) { ["tower"]="塔",["wall"]="墙",["gate"]="门",["keep"]="主堡",["moat"]="护城河",["城墙"]="墙",["门楼"]="门",["壕沟"]="护城河",["弓兵"]="弓箭手" };
    private bool MatchesTool(ToolItem item)
    {
        int page=ToolPage?.SelectedIndex ?? 0;
        if(page==1 && !(editorPreferences.Favorites ?? []).Contains(item.Tool.Id) || page==2 && !(editorPreferences.Recent ?? []).Contains(item.Tool.Id)) return false;
        string query=ToolSearch?.Text.Trim() ?? "";

        query=toolAliases.GetValueOrDefault(query,query);
        return query.Length==0 || item.Name.Contains(query,StringComparison.OrdinalIgnoreCase) || item.Tool.Name.Contains(query,StringComparison.OrdinalIgnoreCase) || item.Tool.Group.Contains(query,StringComparison.OrdinalIgnoreCase) || item.Tool.Id.ToString().Contains(query,StringComparison.Ordinal);
    }
    private void RememberTool(ToolItem? item)
    {
        if(item is null || applyingEditorPreferences || item.Tool.Kind is CastleToolKind.Select or CastleToolKind.Delete or CastleToolKind.DeleteMarker or CastleToolKind.FloodDelete) return;
        editorPreferences=editorPreferences with { Recent=new[]{item.Tool.Id}.Concat(editorPreferences.Recent ?? []).Distinct().Take(8).ToArray() };
    }
    private void InitializeToolMenu()
    {
        AttachToolMenu(ToolList);
    }
    private void AttachToolMenu(ListBox list)
    {
        ContextActions.AttachListMenu(list,(menu,row)=>
        {
            if(!row || list.SelectedItem is not ToolItem item) return;
            bool pinned=(editorPreferences.Favorites ?? []).Contains(item.Tool.Id);
            ContextActions.Add(menu,pinned?"取消收藏":"收藏此工具",(_,_)=>
            {
                var ids=(editorPreferences.Favorites ?? []).ToList(); if(pinned) ids.Remove(item.Tool.Id); else ids.Add(item.Tool.Id);
                editorPreferences=editorPreferences with { Favorites=ids.ToArray() }; RefreshToolList();
            });
            var positions=new MenuItem { Header="工具栏位置 · "+item.Category.Title };
            PopulateToolPalettePositions(positions,item.Category.Title); menu.Items.Add(positions);
        });
    }
    private void SampleTool(int index)
    {
        if(index<0 || index>=steps.Count || !ResolveBrushDraft()) return;
        int id=steps[index].Type is >=181 and <=186 ? 36 : steps[index].Type;
        if(CastleCatalog.Find(id) is null) return;
        if(RevealTool(id) is {} tool) { UpdateSelectedTool(tool); RememberTool(tool); SyncToolSelections(); }
    }
    private ToolItem? RevealTool(int id)
    {
        ToolSearch.Text=""; ToolPage.SelectedIndex=0; RefreshToolList();
        foreach (var list in ToolLists())
            if(list.Items.OfType<ToolItem>().FirstOrDefault(item=>item.Tool.Id==id) is {} tool)
            {
                tool.Category.IsExpanded=true;
                var placement=ToolPalettePlacement(tool.Category.Title);
                if(placement.Dock==BlueprintToolDock.Toolbox) toolsPane.SetExpanded(true);
                else if(placement.Collapsed) SetToolPalettePlacement(placement with { Collapsed=false });
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() => { list.BringIntoView(); list.ScrollIntoView(tool); }));
                return tool;
            }
        return null;
    }
}
