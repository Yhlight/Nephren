using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Nephren.Core;

namespace Nephren.Desktop;

public partial class CastleEditor
{
    private static readonly string[] ScopeNames=["全部","建筑","墙与地面","驻军与器械"];
    private void SelectionScopeChanged(object sender,SelectionChangedEventArgs e)
    {
        if(applyingEditorPreferences || SelectionScopeBox is null || SelectionScopeBox.SelectedIndex<0) return;
        StopPlayback();
        editorPreferences=editorPreferences with { SelectionScope=(BlueprintSelectionScope)SelectionScopeBox.SelectedIndex };
        if(document is null) return;
        UpdateSelectionPolicy(); ClearMergeAreas();
        bool previous=suppressFollowSelection; suppressFollowSelection=true;
        try { SelectSteps(selection.Where(index=>Map.AllowsStep(index)).ToArray(),stepIndex,selectedMarkers.Where(index=>Map.AllowsMarker(index)).ToArray()); }
        finally { suppressFollowSelection=previous; }
    }
    private void UpdateSelectionPolicy()
    {
        var stepLocks=document?.LockedSteps ?? new HashSet<int>(); var markerLocks=document?.LockedMarkers ?? new HashSet<int>();
        Map.SetSelectionPolicy(editorPreferences.SelectionScope,stepLocks,markerLocks);
        SelectionStatus.Text=$"{ScopeNames[(int)editorPreferences.SelectionScope]} · {(localCells ? "局部格子" : "整步")} · 已选 {selection.Count} 步 / {partialCells.Values.Sum(cells => cells.Count)} 格 / {selectedMarkers.Count} 标记";
        int locked=stepLocks.Count+markerLocks.Count;
        if(locked>0) SelectionStatus.Text+=$" · 锁定 {locked}";
        SelectionStatus.ToolTip = SelectionStatus.Text;
    }
    private void EditingStateChanged(object? sender,EventArgs e) => UpdateView();
    private string? LockedSelectionProblem(IReadOnlySet<int> chosen,IReadOnlySet<int>? markerIndexes=null)
    {
        if(document is null) return null;
        int count=chosen.Count(document.LockedSteps.Contains)+(markerIndexes?.Count(document.LockedMarkers.Contains) ?? 0);
        return count>0 ? $"选区包含 {count} 个锁定对象，请先解锁。" : null;
    }
    private void SetSelectionLocks(bool locked) { StopPlayback(); document?.SetLayoutLocks(selection,selectedMarkers,locked); }
    private void LockCategory(BlueprintSelectionScope category)
    {
        StopPlayback(); document?.SetLayoutLocks(steps.Select((step,index)=>(step,index)).Where(item=>CastleCanvas.StepScope(item.step.Type)==category).Select(item=>item.index).ToHashSet(),
            category==BlueprintSelectionScope.Markers ? Enumerable.Range(0,markers.Count).ToHashSet() : [],true);
    }
    private void AddSelectionMenu(ContextMenu menu, bool global = false)
    {
        if (global)
        {
            var scope=new MenuItem { Header="选择范围" }; menu.Items.Add(scope);
            for(int index=0;index<ScopeNames.Length;index++)
            {
                int value=index;
                var item=new MenuItem { Header=index==0?"全部（恢复全部）":ScopeNames[index],IsCheckable=true,IsChecked=(int)editorPreferences.SelectionScope==index };
                item.Click+=(_,_)=>SelectionScopeBox.SelectedIndex=value; scope.Items.Add(item);
            }
        }
        if (!global && (selection.Count + selectedMarkers.Count == 0 || partialCells.Count > 0)) return;
        var locks=new MenuItem { Header="布局锁定",ToolTip="保护位置、删除、覆盖和合并，仍可调整施工顺序与暂停。仅本次编辑会话有效，关闭作品后清除；新建或复制的对象不继承锁定。" }; menu.Items.Add(locks);
        void Add(string title,Action action,bool enabled=true)
        { var item=new MenuItem { Header=title,IsEnabled=enabled }; item.Click+=(_,_)=>Run(action); locks.Items.Add(item); }
        if (!global)
        {
            bool anyLocked = selection.Any(index => document!.LockedSteps.Contains(index)) || selectedMarkers.Any(index => document!.LockedMarkers.Contains(index));
            bool anyUnlocked = selection.Any(index => !document!.LockedSteps.Contains(index)) || selectedMarkers.Any(index => !document!.LockedMarkers.Contains(index));
            if (anyUnlocked) Add("锁定所选",()=>SetSelectionLocks(true));
            if (anyLocked) Add("解锁所选",()=>SetSelectionLocks(false));
        }
        else
        {
            for(int index=1;index<ScopeNames.Length;index++)
            {
                var category=(BlueprintSelectionScope)index;
                bool available = category == BlueprintSelectionScope.Markers ? markers.Count > document!.LockedMarkers.Count :
                    steps.Select((step, position) => (step, position)).Any(item => CastleCanvas.StepScope(item.step.Type) == category && !document!.LockedSteps.Contains(item.position));
                if (available) Add($"锁定当前所有{ScopeNames[index]}",()=>LockCategory(category));
            }
            if ((document?.LockedSteps.Count ?? 0)+(document?.LockedMarkers.Count ?? 0)>0) Add("全部解锁",()=>document?.ClearLayoutLocks());
        }
        if (locks.Items.Count == 0) menu.Items.Remove(locks);
    }
    private void ChooseCandidate(IReadOnlyList<CastleTarget> candidates)
    {
        if(document is null || candidates.Count==0) return;
        StopPlayback(); var source=document;
        string Label(CastleTarget target) => target.Marker
            ? $"{(source.LockedMarkers.Contains(target.Index)?"🔒 ":"")}{CastleCatalog.Name(markers[target.Index].Type)} · 标记 {markers[target.Index].Number+1}"
            : $"{(source.LockedSteps.Contains(target.Index)?"🔒 ":"")}{CastleCatalog.Name(steps[target.Index].Type,mosques)} · 第 {target.Index+1} 步";
        var picker=new CastleCandidateWindow(candidates.Select(target=>new CastleCandidateRow(target,Label(target))).ToArray(),Map.SetCandidatePreview) { Owner=Window.GetWindow(this) };
        EventHandler changed=(_,_)=>picker.Close(); source.Changed+=changed;
        source.EditingStateChanged+=changed;
        try { if(picker.ShowDialog()==true && ReferenceEquals(source,document) && picker.Chosen is {} target) SelectCandidate(target,picker.Additive); }
        finally { source.Changed-=changed; source.EditingStateChanged-=changed; Map.SetCandidatePreview(null); }
    }
    private void SelectCandidate(CastleTarget target,bool additive)
    {
        ClearMergeAreas(); var chosen=additive?selection.ToHashSet():[]; var items=additive?selectedMarkers.ToHashSet():new HashSet<int>();
        if(target.Marker) { if(!items.Add(target.Index) && additive) items.Remove(target.Index); }
        else if(!chosen.Add(target.Index) && additive) chosen.Remove(target.Index);
        markerIndex=null; SelectSteps(chosen,target.Marker?stepIndex:target.Index,items);
    }
}

internal sealed record CastleCandidateRow(CastleTarget Target,string Label);
internal sealed class CastleCandidateWindow : Window
{
    internal CastleTarget? Chosen { get; private set; }
    internal bool Additive { get; private set; }
    internal CastleCandidateWindow(IReadOnlyList<CastleCandidateRow> rows,Action<CastleTarget?> preview)
    {
        Title="选择此处对象"; Width=380; Height=Math.Min(390,110+rows.Count*34); MinHeight=150;
        WindowStartupLocation=WindowStartupLocation.CenterOwner; ShowInTaskbar=false;
        var root=new DockPanel { Margin=new Thickness(12) }; Content=root;
        var note=new TextBlock { Text=$"{rows.Count} 个对象 · Enter 选择 · Ctrl 增减选择",Margin=new Thickness(0,0,0,8) }; DockPanel.SetDock(note,Dock.Top); root.Children.Add(note);
        var list=new ListBox { ItemsSource=rows,DisplayMemberPath="Label" }; root.Children.Add(list);
        VirtualizingPanel.SetIsVirtualizing(list,true); VirtualizingPanel.SetVirtualizationMode(list,VirtualizationMode.Recycling); ScrollViewer.SetCanContentScroll(list,true);
        list.SelectionChanged+=(_,_)=>preview((list.SelectedItem as CastleCandidateRow)?.Target);
        list.MouseMove+=(_,e)=> { if(e.OriginalSource is DependencyObject node && ItemsControl.ContainerFromElement(list,node) is ListBoxItem {Content:CastleCandidateRow row}) { if(!ReferenceEquals(list.SelectedItem,row)) list.SelectedItem=row; } };
        void Choose() { if(list.SelectedItem is not CastleCandidateRow row) return; Chosen=row.Target; Additive=Keyboard.Modifiers.HasFlag(ModifierKeys.Control); DialogResult=true; }
        list.PreviewMouseLeftButtonUp+=(_,e)=> { if(e.OriginalSource is DependencyObject node && ItemsControl.ContainerFromElement(list,node) is ListBoxItem) { Choose(); e.Handled=true; } };
        PreviewKeyDown+=(_,e)=> { if(e.Key==Key.Enter) { Choose(); e.Handled=true; } else if(e.Key==Key.Escape) { DialogResult=false; e.Handled=true; } };
        Loaded+=(_,_)=> { list.SelectedIndex=0; list.Focus(); };
        Closed+=(_,_)=>preview(null);
    }
}
