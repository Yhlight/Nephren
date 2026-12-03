using System.Windows;
using Nephren.Core;

namespace Nephren.Desktop;

internal readonly record struct CastleHit(CastleCell Cell, int Step = -1, int Marker = -1);
internal readonly record struct CastleTarget(int Index, bool Marker);

public sealed partial class CastleCanvas
{
    private readonly Dictionary<CastleCell,List<MarkerHoverTarget>> hitSteps=[];
    private CastleCell[][] stepHitCells=[];
    private BlueprintSelectionScope selectionScope;
    private IReadOnlySet<int> lockedSteps=new HashSet<int>(), lockedMarkers=new HashSet<int>();
    private CastleTarget? candidatePreview;
    internal static BlueprintSelectionScope StepScope(int type) => CastleCatalog.Find(type)?.Kind is CastleToolKind.Tiles or CastleToolKind.Stairs || type is >=181 and <=186
        ? BlueprintSelectionScope.Ground : BlueprintSelectionScope.Buildings;
    internal void SetSelectionPolicy(BlueprintSelectionScope scope, IReadOnlySet<int> stepLocks, IReadOnlySet<int> markerLocks)
    {
        if(selectionScope==scope && lockedSteps.SetEquals(stepLocks) && lockedMarkers.SetEquals(markerLocks)) return;
        selectionScope=scope; lockedSteps=stepLocks; lockedMarkers=markerLocks; ClearMarkerHover(); InvalidateVisual();
    }
    internal bool AllowsStep(int index, bool includeLocked=false) => (selectionScope==BlueprintSelectionScope.All || selectionScope==StepScope(steps[index].Type)) && (includeLocked || !lockedSteps.Contains(index));
    internal bool AllowsMarker(int index, bool includeLocked=false) => (selectionScope is BlueprintSelectionScope.All or BlueprintSelectionScope.Markers) && (includeLocked || !lockedMarkers.Contains(index));
    private void BuildHitIndex(IReadOnlyList<CastleStep> values)
    {
        hitSteps.Clear();
        stepHitCells=new CastleCell[values.Count][];
        for(int index=0;index<values.Count;index++)
        {
            var cells=new Dictionary<CastleCell,MarkerHoverTarget>();
            foreach(int offset in values[index].Offsets.Where(offset=>offset is >=0 and <=9999))
            {
                var anchor=CastleCell.FromOffset(offset);
                foreach(var tile in CastleCatalog.Footprint(values[index].Type,anchor).Where(tile=>!tile.Reserved)) cells[tile.Cell]=new(values[index].Type,anchor,index);
            }
            stepHitCells[index]=cells.Keys.ToArray();
            foreach(var (cell,target) in cells)
            {
                if(!hitSteps.TryGetValue(cell,out var list)) hitSteps[cell]=list=[];
                list.Add(target);
            }
        }
    }
    internal IEnumerable<CastleTarget> CandidatesAt(Point point, bool includeLocked=true)
    {
        CastleCell cell=CellAt(point);
        if(!cell.IsInterior) yield break;
        if(showMarkers)
        {
            if(selectedMarker is int active && active>=0 && active<markers.Count && AllowsMarker(active,includeLocked) && MarkerContains(markers[active],point)) yield return new(active,true);
            for(int index=markers.Count-1;index>=0;index--)
                if(index!=selectedMarker && markers[index].Offset is >=0 and <=9999 && AllowsMarker(index,includeLocked) && MarkerContains(markers[index],point)) yield return new(index,true);
        }
        if(!hitSteps.TryGetValue(cell,out var indexes)) yield break;
        for(int slot=indexes.Count-1;slot>=0;slot--)
            if(indexes[slot].Step<=stepIndex && AllowsStep(indexes[slot].Step,includeLocked)) yield return new(indexes[slot].Step,false);
        if(showFuture)
            foreach(var entry in indexes) if(entry.Step>stepIndex && AllowsStep(entry.Step,includeLocked)) yield return new(entry.Step,false);
    }
    internal CastleHit HitTestSelection(Point point, bool includeLocked=false)
    {
        CastleCell cell=CellAt(point);
        foreach(var value in CandidatesAt(point,includeLocked)) return value.Marker ? new(cell,Marker:value.Index) : new(cell,Step:value.Index);
        return new(cell);
    }
    internal CastleHit SelectionHitCell(CastleCell cell)
    {
        var bounds=CellRect(cell); return HitTestSelection(new(bounds.X+bounds.Width/2,bounds.Y+bounds.Height/2));
    }
    internal string? SelectionBlockReason(CastleCell cell)
    {
        var rect = CellRect(cell); var point = new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
        var targets = new List<CastleTarget>();
        if (showMarkers) for (int index = 0; index < markers.Count; index++) if (MarkerContains(markers[index], point)) targets.Add(new(index, true));
        if (hitSteps.TryGetValue(cell, out var entries)) targets.AddRange(entries.Where(entry => entry.Step <= stepIndex || showFuture).Select(entry => new CastleTarget(entry.Step, false)));
        if (targets.Count == 0) return null;
        bool Allows(CastleTarget target, bool locked) => target.Marker ? AllowsMarker(target.Index, locked) : AllowsStep(target.Index, locked);
        if (targets.Any(target => Allows(target, false))) return null;
        return targets.Any(target => Allows(target, true)) ? "此处对象已锁定。右键可在“布局锁定”中解锁。" : "此处对象不在当前选择范围内。右键“选择范围 → 全部”可恢复选择。";
    }
    private int HoverStepAt(CastleCell cell)
    {
        if(!hitSteps.TryGetValue(cell,out var entries)) return -1;
        for(int slot=entries.Count-1;slot>=0;slot--) if(entries[slot].Step<=stepIndex && AllowsStep(entries[slot].Step)) return entries[slot].Step;
        if(showFuture) foreach(var entry in entries) if(entry.Step>stepIndex && AllowsStep(entry.Step)) return entry.Step;
        return -1;
    }
    internal void SetCandidatePreview(CastleTarget? target) { candidatePreview=target; InvalidateVisual(); }
    private void DrawEditingIndicators(System.Windows.Media.DrawingContext drawing)
    {
        if(candidatePreview is {} target)
        {
            if(target.Marker && target.Index<markers.Count) drawing.DrawRoundedRectangle(null,SelectionOutline,MarkerBounds(markers[target.Index]),3,3);
            else if(!target.Marker && target.Index<steps.Count)
                foreach(var cell in steps[target.Index].Offsets.SelectMany(offset=>CastleCatalog.Footprint(steps[target.Index].Type,CastleCell.FromOffset(offset))).Where(tile=>!tile.Reserved).Select(tile=>tile.Cell))
                    drawing.DrawRectangle(null,SelectionOutline,CellRect(cell));
        }
        if(cellSize<8) return;
        var viewport=new Rect(RenderSize);
        foreach(int index in lockedSteps)
            if(index<steps.Count && (showFuture || index<=stepIndex))
                foreach(int offset in steps[index].Offsets.Where(value=>value is >=0 and <=9999)) Badge(CellRect(CastleCell.FromOffset(offset)));
        if(showMarkers) foreach(int index in lockedMarkers) if(index<markers.Count) Badge(MarkerBounds(markers[index]));
        void Badge(Rect bounds)
        {
            var rect=new Rect(bounds.Right-9,bounds.Top,9,10); if(!rect.IntersectsWith(viewport)) return;
            drawing.DrawRoundedRectangle(Outside,null,rect,2,2);
            drawing.DrawRoundedRectangle(null,CursorOutline,new Rect(rect.X+2,rect.Y+1,5,5),2,2);
            drawing.DrawRectangle(Selected,null,new Rect(rect.X+1,rect.Y+5,7,4));
        }
    }
    internal CastleHit HitTestContent(Point point)
    {
        CastleCell cell = CellAt(point);
        if (!cell.IsInterior) return new(cell);
        int marker = -1;
        if (showMarkers)
        {
            bool Contains(int index) => markers[index].Offset is >= 0 and <= 9999 && MarkerContains(markers[index], point);
            // The active marker is painted last; all other markers use list order.
            if (selectedMarker is int active && active < markers.Count && Contains(active)) marker = active;
            else
                for (int index = markers.Count - 1; index >= 0; index--)
                    if (Contains(index)) { marker = index; break; }
        }
        return new(cell, hoverBuildings.TryGetValue(cell, out var building) ? building.Step : -1, marker);
    }

    internal CastleHit HitTestCell(CastleCell cell)
    {
        Rect bounds = CellRect(cell);
        return HitTestContent(new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2));
    }

    private bool MarkerContains(CastleMarker marker, Point point)
    {
        Rect bounds = MarkerBounds(marker);
        if (!bounds.Contains(point)) return false;
        if (showArtwork && cellSize >= 8 && artwork?.Get(CastleToolKind.Marker, marker.Type) is not null) return true;
        double x = (point.X - bounds.X - bounds.Width / 2) / (bounds.Width / 2);
        double y = (point.Y - bounds.Y - bounds.Height / 2) / (bounds.Height / 2);
        return x * x + y * y <= 1;
    }
}
