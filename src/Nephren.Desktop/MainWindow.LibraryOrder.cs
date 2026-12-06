using System.IO;
using Nephren.Core;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace Nephren.Desktop;

public partial class MainWindow
{
    private Dictionary<string,string[]> libraryOrders=new(StringComparer.OrdinalIgnoreCase);
    private const string LibraryDragFormat="Nephren.LibraryEntry.v1";
    private readonly Guid libraryDragToken=Guid.NewGuid();
    private sealed record LibraryDragPayload(Guid Window,string Root,string Key);
    private Point libraryDragStart;
    private LibraryEntry? libraryDragSource;
    private AdornerLayer? libraryDropLayer;
    private LibraryDropAdorner? libraryDropAdorner;
    private long libraryLastScroll;
    private string LibraryOrderScope => Path.TrimEndingDirectorySeparator(deployment.DataDirectory);
    private static string LibraryKey(LordWorkspaceSession current) => current.IsCustom
        ? current.IsNew ? "draft:"+current.Id.ToString("N") : "custom:"+(current.OriginalName ?? current.Name) : "builtin:"+current.Name;
    private string WorkspaceLibraryKey => workspace is { } current ? LibraryKey(current) : "builtin:";
    private string LibraryEntryKey(LibraryEntry entry) => entry.Identity is { } identity ? "builtin:"+identity.Directory
        : entry.Local is { IsCustom:true } local ? workbench.Find(local.Directory) is { } project
            ? LibraryKey(project.Workspace) : "custom:"+local.Name : "archive:"+entry.Archive?.Key;

    private List<LibraryEntry> ArrangeLibrary(List<LibraryEntry> entries)
    {
        var defaults=entries.Where(entry=>entry.Local?.IsCustom == true).OrderBy(entry=>entry.Label,StringComparer.CurrentCultureIgnoreCase)
            .Concat(entries.Where(entry=>entry.Local?.IsCustom != true)).ToArray();
        var order=libraryOrders.GetValueOrDefault(LibraryOrderScope)?.ToList() ?? [];
        foreach(var entry in defaults)
        {
            string key=LibraryEntryKey(entry);
            if(order.Contains(key,StringComparer.OrdinalIgnoreCase)) continue;
            bool custom=entry.Local?.IsCustom == true;
            int anchor=order.FindLastIndex(item=>custom ? item.StartsWith("custom:",StringComparison.OrdinalIgnoreCase) || item.StartsWith("draft:",StringComparison.OrdinalIgnoreCase)
                : item.StartsWith("builtin:",StringComparison.OrdinalIgnoreCase));
            order.Insert(anchor < 0 ? order.Count : anchor+1,key);
        }
        libraryOrders[LibraryOrderScope]=order.ToArray();
        var ranks=order.Select((key,index)=>(key,index)).ToDictionary(item=>item.key,item=>item.index,StringComparer.OrdinalIgnoreCase);
        return entries.OrderBy(entry=>ranks[LibraryEntryKey(entry)]).ToList();
    }
    private void RenameLibraryOrder(string previousKey, string? nextKey = null)
    {
        string currentKey=nextKey ?? WorkspaceLibraryKey;
        if(string.Equals(previousKey,currentKey,StringComparison.OrdinalIgnoreCase) || !libraryOrders.TryGetValue(LibraryOrderScope,out var order)) return;
        libraryOrders[LibraryOrderScope]=order.Where(key=>!string.Equals(key,currentKey,StringComparison.OrdinalIgnoreCase))
            .Select(key=>string.Equals(key,previousKey,StringComparison.OrdinalIgnoreCase) ? currentKey : key).ToArray();
    }
    private bool MoveLibraryEntry(string sourceKey,string targetKey,bool after)
    {
        if(recoveryMode || loading || OperationWindow.IsBusy || WorkspaceMessageBox.IsShowing || string.Equals(sourceKey,targetKey,StringComparison.OrdinalIgnoreCase)) return false;
        if(!library.Any(entry=>string.Equals(LibraryEntryKey(entry),sourceKey,StringComparison.OrdinalIgnoreCase)) ||
            !library.Any(entry=>string.Equals(LibraryEntryKey(entry),targetKey,StringComparison.OrdinalIgnoreCase))) return false;
        RequireConfigurationWritable();
        library=ArrangeLibrary(library);
        var before=libraryOrders[LibraryOrderScope]; var next=before.ToList();
        next.RemoveAll(key=>string.Equals(key,sourceKey,StringComparison.OrdinalIgnoreCase));
        int index=next.FindIndex(key=>string.Equals(key,targetKey,StringComparison.OrdinalIgnoreCase));
        next.Insert(index+(after ? 1 : 0),sourceKey);
        if(next.SequenceEqual(before,StringComparer.OrdinalIgnoreCase)) return false;
        libraryOrders[LibraryOrderScope]=next.ToArray();
        try { SaveSettings(configuredGamePath,deployment.DataDirectory,artworkBindings,ffmpegPath,workOffline); }
        catch { libraryOrders[LibraryOrderScope]=before; throw; }
        library=ArrangeLibrary(library); FilterLibrary();
        if(LibraryList.SelectedItem is { } selected) LibraryList.ScrollIntoView(selected);
        Status.Text="已调整领主顺序"; return true;
    }
    private DataObject CreateLibraryDragData(LibraryEntry entry) => new(LibraryDragFormat,JsonSerializer.Serialize(new LibraryDragPayload(libraryDragToken,LibraryOrderScope,LibraryEntryKey(entry))));
    private LibraryDragPayload? LibraryDragSource(IDataObject data)
    {
        if(recoveryMode || loading || OperationWindow.IsBusy || WorkspaceMessageBox.IsShowing || !configurationState.CanWrite || configurationRestartRequired) return null;
        try
        {
            return data.GetDataPresent(LibraryDragFormat) && data.GetData(LibraryDragFormat) is string { Length: <= 16384 } raw && JsonSerializer.Deserialize<LibraryDragPayload>(raw) is { } payload &&
                payload.Window == libraryDragToken && string.Equals(payload.Root,LibraryOrderScope,StringComparison.OrdinalIgnoreCase) &&
                library.Any(entry=>LibraryEntryKey(entry).Equals(payload.Key,StringComparison.OrdinalIgnoreCase)) ? payload : null;
        }
        catch(Exception error) when(error is JsonException or System.Runtime.InteropServices.ExternalException) { return null; }
    }
    private void LibraryDragMouseDown(object sender,MouseButtonEventArgs e)
    {
        libraryDragSource=null;
        if(e.ChangedButton != MouseButton.Left || e.ClickCount != 1 || recoveryMode) return;
        libraryDragStart=e.GetPosition(LibraryList);
        if(e.OriginalSource is DependencyObject node && ItemsControl.ContainerFromElement(LibraryList,node) is ListBoxItem { Content:LibraryEntry entry }) libraryDragSource=entry;
    }
    private void LibraryDragMouseMove(object sender,MouseEventArgs e)
    {
        if(e.LeftButton != MouseButtonState.Pressed || libraryDragSource is not { } entry) return;
        Vector distance=e.GetPosition(LibraryList)-libraryDragStart;
        if(Math.Abs(distance.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(distance.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        libraryDragSource=null;
        var data=CreateLibraryDragData(entry); if(LibraryDragSource(data) is null) return;
        try { DragDrop.DoDragDrop(LibraryList,data,DragDropEffects.Move); }
        finally { ClearLibraryDropMark(); }
    }
    private (ListBoxItem Row,LibraryEntry Entry,bool After)? LibraryDropTarget(DragEventArgs e)
    {
        if(e.OriginalSource is DependencyObject node)
        {
            for(DependencyObject? part=node;part is not null && part != LibraryList;part=part is Visual ? VisualTreeHelper.GetParent(part) : LogicalTreeHelper.GetParent(part))
                if(part is ScrollBar) return null;
            if(ItemsControl.ContainerFromElement(LibraryList,node) is ListBoxItem { Content:LibraryEntry entry } row) return (row,entry,e.GetPosition(row).Y >= row.ActualHeight/2);
        }
        Point point=e.GetPosition(LibraryList);
        if(point.X < 0 || point.X > LibraryList.ActualWidth || point.Y < 0 || point.Y > LibraryList.ActualHeight) return null;
        var rows=LibraryList.Items.Cast<LibraryEntry>().Select(entry=>(Entry:entry,Row:LibraryList.ItemContainerGenerator.ContainerFromItem(entry) as ListBoxItem))
            .Where(item=>item.Row is { ActualHeight: > 0 }).Select(item=>(item.Entry,Row:item.Row!,Y:item.Row!.TranslatePoint(new Point(),LibraryList).Y))
            .Where(item=>item.Y+item.Row.ActualHeight > 0 && item.Y < LibraryList.ActualHeight).OrderBy(item=>item.Y).ToArray();
        if(rows.Length == 0) return null;
        var target=point.Y < rows[0].Y ? rows[0] : rows[^1]; return (target.Row,target.Entry,point.Y >= target.Y+target.Row.ActualHeight/2);
    }
    private void LibraryDragOver(object sender,DragEventArgs e)
    {
        if(!e.Data.GetDataPresent(LibraryDragFormat)) return;
        e.Handled=true; e.Effects=DragDropEffects.None;
        if(LibraryDragSource(e.Data) is not { } payload) { ClearLibraryDropMark(); return; }
        Point point=e.GetPosition(LibraryList);
        if(Environment.TickCount64-libraryLastScroll >= 100 && FindLibraryScroll(LibraryList) is { } scroll)
        {
            if(point.Y < 26) { scroll.LineUp(); libraryLastScroll=Environment.TickCount64; }
            else if(point.Y > LibraryList.ActualHeight-26) { scroll.LineDown(); libraryLastScroll=Environment.TickCount64; }
        }
        if(LibraryDropTarget(e) is not { } target || LibraryEntryKey(target.Entry).Equals(payload.Key,StringComparison.OrdinalIgnoreCase)) { ClearLibraryDropMark(); return; }
        e.Effects=DragDropEffects.Move;
        if(libraryDropAdorner?.AdornedElement != target.Row || libraryDropAdorner.After != target.After)
        {
            ClearLibraryDropMark(); libraryDropLayer=AdornerLayer.GetAdornerLayer(target.Row);
            if(libraryDropLayer is not null)
            { libraryDropAdorner=new LibraryDropAdorner(target.Row,target.After,(Brush)FindResource("Accent")); libraryDropLayer.Add(libraryDropAdorner); }
        }
    }
    private void LibraryDragLeave(object sender,DragEventArgs e)
    {
        Point point=e.GetPosition(LibraryList);
        if(point.X < 0 || point.X > LibraryList.ActualWidth || point.Y < 0 || point.Y > LibraryList.ActualHeight) ClearLibraryDropMark();
    }
    private void LibraryDrop(object sender,DragEventArgs e)
    {
        if(!e.Data.GetDataPresent(LibraryDragFormat)) return;
        e.Handled=true; e.Effects=DragDropEffects.None;
        try
        {
            if(LibraryDragSource(e.Data) is { } payload && LibraryDropTarget(e) is { } target)
                Run(()=> { if(MoveLibraryEntry(payload.Key,LibraryEntryKey(target.Entry),target.After)) e.Effects=DragDropEffects.Move; });
        }
        finally { libraryDragSource=null; ClearLibraryDropMark(); }
    }
    private void ClearLibraryDropMark()
    { if(libraryDropAdorner is not null) libraryDropLayer?.Remove(libraryDropAdorner); libraryDropAdorner=null; libraryDropLayer=null; }
    private static ScrollViewer? FindLibraryScroll(DependencyObject parent)
    {
        for(int index=0;index<VisualTreeHelper.GetChildrenCount(parent);index++)
        { var child=VisualTreeHelper.GetChild(parent,index); if(child is ScrollViewer scroll) return scroll; if(FindLibraryScroll(child) is { } found) return found; }
        return null;
    }
    private sealed class LibraryDropAdorner:Adorner
    {
        private readonly Brush brush;
        internal bool After { get; }
        internal LibraryDropAdorner(UIElement element,bool after,Brush brush):base(element)
        { After=after; this.brush=brush; IsHitTestVisible=false; }
        protected override void OnRender(DrawingContext context)
        {
            double y=After ? AdornedElement.RenderSize.Height-1 : 1;
            context.DrawLine(new Pen(brush,2),new Point(0,y),new Point(AdornedElement.RenderSize.Width,y));
        }
    }
}
