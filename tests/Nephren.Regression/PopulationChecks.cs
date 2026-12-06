using Nephren.Core;

internal static class PopulationChecks
{
    private static void Assert(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    internal static void Capacity(string root)
    {
        var doc = CastleDocument.Create(100,
            [new(61, [8050], false), new(54, [5040], false), new(25, [3030], false), new(54, [5040], false), new(54, [5050], false)], []);
        string before = doc.ToJson(); var stats = new CastleStatistics(doc);
        Assert(stats.Range(0, -1).Population.TotalCapacity == 0, "Empty progress invented housing.");
        Assert(stats.Range(0, 0).Population.TotalCapacity == 10, "Keep did not provide ten housing spaces.");
        Assert(stats.Range(0, 1).Population.TotalCapacity == 18 && stats.Range(0, 3).Population.TotalCapacity == 18, "Repeated hovel placements increased population capacity.");
        var all = stats.Range(0, int.MaxValue);
        Assert(all.Population.Houses == 2 && all.Population.HousingCapacity == 16 && all.Population.TotalCapacity == 26 && all.Quantities[54] == 3, "Population deduplication changed construction counts.");
        Assert(stats.Range(1, 4).Population.TotalCapacity == 16 && stats.Range(2, 2).Population.TotalCapacity == 0 && stats.Range(3, 4).Population.Houses == 2, "Stage capacity included a keep outside its range or omitted a repeated anchor in range.");
        var selected = doc.CaptureSelection(new HashSet<int> { 1, 3 }, new Dictionary<int, IReadOnlySet<int>>(), new HashSet<int>());
        Assert(stats.Selection(selected).Population.TotalCapacity == 8, "Selection duplicated housing or included the base keep.");
        var withKeep = doc.CaptureSelection(new HashSet<int> { 0, 1, 4 }, new Dictionary<int, IReadOnlySet<int>>(), new HashSet<int>());
        Assert(stats.Selection(withKeep).Population.TotalCapacity == 26 && doc.ToJson() == before && !doc.IsDirty, "Selection capacity mutated content or omitted the keep.");
        var duplicateKeep = new CastleStatistics(CastleDocument.Create(100, [new(61, [8050], false), new(61, [8050], false)], []));
        Assert(duplicateKeep.Range(0, 1).Population.TotalCapacity == 10, "Duplicate keep added a second starting capacity.");
        var unknown = new CastleStatistics(CastleDocument.Create(100, [new(9999, [3030], false)], []));
        Assert(unknown.Range(0, 0).Population.TotalCapacity == 0, "Unknown structures were guessed to provide housing.");
    }
}
