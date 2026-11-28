namespace Nephren.Core;

public static class CastleGeometry
{
    public static IReadOnlyList<CastleStep> PlanTileStroke(CastleTool tool, IReadOnlyList<CastleCell> cells, Func<CastleCell, bool> isOccupied)
    {
        if ((tool.Kind is not (CastleToolKind.Tiles or CastleToolKind.Stairs) && tool.Id != 98) || cells.Count == 0 || !cells[0].IsInterior)
            return [];

        bool IsOpen(CastleCell cell) => cell.IsInterior && !isOccupied(cell);
        if (tool.Id is 98 or 99 or (>= 106 and <= 109))
            return PaintTiles(tool, cells, IsOpen);

        CastleCell start = cells[0];
        if (!IsOpen(start))
            return [];
        CastleCell last = cells[^1];
        CastleCell end = new(Math.Clamp(last.X, CastleCell.First, CastleCell.Last), Math.Clamp(last.Y, CastleCell.First, CastleCell.Last));
        bool stairs = tool.Kind == CastleToolKind.Stairs;
        var path = FindPath(start, end, cell => IsOpen(cell) || (stairs && cell == end), diagonal: true);
        if (path.Count == 0)
            return [];

        if (stairs)
            return path.Take(5).TakeWhile(IsOpen).Select((cell, index) => new CastleStep(185 - index, [cell.Offset], false)).ToArray();
        return [new CastleStep(tool.Id, path.Select(cell => cell.Offset).ToArray(), false)];
    }

    private static IReadOnlyList<CastleStep> PaintTiles(CastleTool tool, IReadOnlyList<CastleCell> cells, Func<CastleCell, bool> isOpen)
    {
        var offsets = new List<int>();
        var used = new HashSet<int>();
        CastleCell previous = cells[0];
        foreach (CastleCell current in cells)
        {
            foreach (CastleCell cell in Segment(previous, current))
                for (int x = 0; x < tool.Size; x++)
                    for (int y = 0; y < tool.Size; y++)
                    {
                        CastleCell tile = new(cell.X + x, cell.Y - y);
                        if (isOpen(tile) && used.Add(tile.Offset))
                            offsets.Add(tile.Offset);
                    }
            previous = current;
        }
        if (tool.Id == 98)
            return offsets.Select(offset => new CastleStep(tool.Id, [offset], false)).ToArray();
        return offsets.Count > 0 ? [new CastleStep(CastleCatalog.BrushType(tool.Id), offsets, false)] : [];
    }

    public static IEnumerable<CastleCell> Neighbors(CastleCell cell, bool diagonal)
    {
        yield return new CastleCell(cell.X + 1, cell.Y);
        yield return new CastleCell(cell.X - 1, cell.Y);
        yield return new CastleCell(cell.X, cell.Y + 1);
        yield return new CastleCell(cell.X, cell.Y - 1);
        if (diagonal)
        {
            yield return new CastleCell(cell.X + 1, cell.Y + 1);
            yield return new CastleCell(cell.X - 1, cell.Y + 1);
            yield return new CastleCell(cell.X + 1, cell.Y - 1);
            yield return new CastleCell(cell.X - 1, cell.Y - 1);
        }
    }

    public static IReadOnlyList<CastleCell> FindPath(CastleCell start, CastleCell end, Func<CastleCell, bool> canUse, bool diagonal)
    {
        if (!canUse(start) || !canUse(end))
            return [];
        var open = new PriorityQueue<CastleCell, (int Total, int Left)>();
        var from = new Dictionary<CastleCell, CastleCell>();
        var distance = new Dictionary<CastleCell, int> { [start] = 0 };
        var closed = new HashSet<CastleCell>();
        open.Enqueue(start, (Remaining(start), Remaining(start)));

        while (open.TryDequeue(out CastleCell cell, out _))
        {
            if (!closed.Add(cell))
                continue;
            if (cell == end)
            {
                var path = new List<CastleCell> { end };
                while (from.TryGetValue(path[^1], out CastleCell parent))
                    path.Add(parent);
                path.Reverse();
                return path;
            }

            foreach (CastleCell next in Neighbors(cell, diagonal))
            {
                if (!next.IsInterior || closed.Contains(next) || !canUse(next))
                    continue;
                int cost = distance[cell] + (next.X == cell.X || next.Y == cell.Y ? 10 : 14);
                if (distance.TryGetValue(next, out int oldCost) && cost >= oldCost)
                    continue;
                distance[next] = cost;
                from[next] = cell;
                int left = Remaining(next);
                open.Enqueue(next, (cost + left, left));
            }
        }
        return [];

        int Remaining(CastleCell cell)
        {
            int x = Math.Abs(end.X - cell.X), y = Math.Abs(end.Y - cell.Y);
            return diagonal ? Math.Min(x, y) * 14 + Math.Abs(x - y) * 10 : (x + y) * 10;
        }
    }

    public static IEnumerable<CastleCell> Segment(CastleCell start, CastleCell end)
    {
        int x = start.X, y = start.Y;
        int dx = Math.Abs(end.X - x), sx = x < end.X ? 1 : -1;
        int dy = -Math.Abs(end.Y - y), sy = y < end.Y ? 1 : -1;
        int error = dx + dy;
        while (true)
        {
            yield return new CastleCell(x, y);
            if (x == end.X && y == end.Y)
                yield break;
            int twice = error * 2;
            if (twice >= dy) { error += dy; x += sx; }
            if (twice <= dx) { error += dx; y += sy; }
        }
    }
}
