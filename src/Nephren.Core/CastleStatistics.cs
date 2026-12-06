using System.Reflection;
using System.Text.Json;

namespace Nephren.Core;

public sealed record CastleCostEntry(int Type, int Structure, long[] Materials, int UnitQuantity = 1, string Unit = "次");
public sealed record CastleCostLine(int Type, int Quantity, int UnitQuantity, string Unit, IReadOnlyList<long>? UnitCosts, IReadOnlyList<decimal>? Subtotals);
public sealed record CastleCostProfile(string Id, string GameVersion, string Source, string AssemblySha256, string[] Resources, CastleCostEntry[] Entries)
{
    private static readonly Lazy<CastleCostProfile> bundled = new(() =>
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Nephren.Core.Data.blueprint-costs.json")!;
        return JsonSerializer.Deserialize<CastleCostProfile>(stream)!;
    });
    public static CastleCostProfile Bundled => bundled.Value;
}
public sealed record CastleStatisticsResult(int Steps, int Buildings, int TileCells, int RepeatedPlacements,
    IReadOnlyDictionary<int, int> Quantities, IReadOnlyDictionary<int, int> MarkerCounts, long[] Materials, IReadOnlyList<int> UnknownTypes, int RemainingSteps)
{
    public IReadOnlyList<CastleCostLine> Lines { get; init; } = [];
    public CastlePopulationResult Population { get; init; } = new(0, 0);
}

/// <summary>Housing capacity, not a prediction of actual population in a match.</summary>
public sealed record CastlePopulationResult(int KeepCapacity, int Houses)
{
    public const int PeoplePerKeep = 10;
    public const int PeoplePerHouse = 8;
    public int HousingCapacity => checked(Houses * PeoplePerHouse);
    public int TotalCapacity => checked(KeepCapacity + HousingCapacity);
}

/// <summary>Immutable per-content revision. Range queries use bounded type/resource prefix sums.</summary>
public sealed class CastleStatistics
{
    private readonly Dictionary<Guid, int> stepIndexes;
    private readonly Dictionary<Guid, int> markerIndexes;
    private readonly IReadOnlyList<CastleStep> steps;
    private readonly IReadOnlyList<CastleMarker> markers;
    private readonly Dictionary<int, CastleCostEntry> costs;
    private sealed record QuantityPrefix(int[] Positions, int[] Totals)
    {
        internal int At(int count)
        {
            int index = Array.BinarySearch(Positions, count);
            if (index < 0) index = ~index - 1;
            return index < 0 ? 0 : Totals[index];
        }
    }
    private readonly Dictionary<int, QuantityPrefix> quantities = [];
    private readonly int[] repeats;
    private readonly int[] repeatPrefix;
    private readonly int[] housingPrefix;
    private readonly Dictionary<int, int[]> housingOccurrences;
    private readonly int[] keepPositions;
    public CastleCostProfile Profile { get; }
    public CastleStatistics(CastleDocument document, CastleCostProfile? profile = null)
    {
        steps = document.Steps; markers = document.Markers;
        stepIndexes = Enumerable.Range(0, steps.Count).ToDictionary(document.StepIdentity, index => index);
        markerIndexes = Enumerable.Range(0, markers.Count).ToDictionary(document.MarkerIdentity, index => index);
        Profile = profile ?? CastleCostProfile.Bundled;
        costs = Profile.Entries.ToDictionary(entry => entry.Type);
        if (costs.Values.Any(entry => entry.UnitQuantity <= 0 || entry.Materials.Length != Profile.Resources.Length || entry.Materials.Any(value => value < 0))) throw new InvalidDataException("成本条目的计价单位或材料数据无效。");
        // Store occurrences only: unknown/modded type IDs must not create an N × types allocation.
        foreach (var group in steps.Select((step, index) => (step, index)).GroupBy(item => item.step.Type))
        {
            var rows = group.ToArray(); int total = 0;
            quantities[group.Key] = new(rows.Select(item => item.index + 1).ToArray(), rows.Select(item => total += item.step.Offsets.Count).ToArray());
        }
        repeats = new int[steps.Count]; repeatPrefix = new int[steps.Count + 1];
        housingPrefix = new int[steps.Count + 1];
        housingOccurrences = steps.SelectMany((step, index) => step.Type == 54 ? step.Offsets.Select(offset => (offset, index)) : [])
            .GroupBy(item => item.offset).ToDictionary(group => group.Key, group => group.Select(item => item.index).Distinct().ToArray());
        keepPositions = steps.Select((step, index) => (step, index)).Where(item => item.step.Type == 61 && item.step.Offsets.Count > 0).Select(item => item.index).ToArray();
        var houses = new HashSet<int>();
        var seen = new HashSet<(int, int)>();
        for (int index = 0; index < steps.Count; index++)
        {
            var step = steps[index];
            foreach (int offset in step.Offsets) if (!seen.Add((step.Type, offset))) repeats[index]++;
            repeatPrefix[index + 1] = repeatPrefix[index] + repeats[index];
            if (step.Type == 54) houses.UnionWith(step.Offsets);
            housingPrefix[index + 1] = houses.Count;
        }
    }
    public CastleStatisticsResult Range(int first, int last, bool includeMarkers = false)
    {
        first = Math.Clamp(first, 0, steps.Count); last = (int)Math.Clamp((long)last + 1, first, steps.Count);
        var values = quantities.Select(pair => (pair.Key, Count: pair.Value.At(last) - pair.Value.At(first))).Where(item => item.Count > 0).ToDictionary(item => item.Key, item => item.Count);
        return Result(last - first, values, includeMarkers ? markers.GroupBy(marker => marker.Type).ToDictionary(group => group.Key, group => group.Count()) : [],
            repeatPrefix[last] - repeatPrefix[first], steps.Count - last, Population(first, last));
    }
    public CastleStatisticsResult Selection(CastleSelection selection)
    {
        var values = new Dictionary<int, int>(); int count = 0, repeated = 0;
        var houses = new HashSet<int>(); bool keep = false;
        foreach (Guid id in selection.Steps.Concat(selection.Cells.Keys).Distinct())
        {
            if (!stepIndexes.TryGetValue(id, out int index)) continue;
            var step = steps[index];
            int amount = selection.Steps.Contains(id) ? step.Offsets.Count : step.Offsets.Count(selection.Cells[id].Contains);
            if (amount == 0) continue;
            count++; values[step.Type] = values.GetValueOrDefault(step.Type) + amount;
            if (step.Type == 54) houses.UnionWith(step.Offsets);
            if (step.Type == 61) keep = true;
            if (selection.Steps.Contains(id)) repeated += repeats[index];
            else
            {
                var previous = steps.Take(index).Where(other => other.Type == step.Type).SelectMany(other => other.Offsets).ToHashSet();
                repeated += step.Offsets.Where(selection.Cells[id].Contains).Count(offset => !previous.Add(offset));
            }
        }
        var selectedMarkers = selection.Markers.Where(markerIndexes.ContainsKey).Select(id => markers[markerIndexes[id]]);
        return Result(count, values, selectedMarkers.GroupBy(marker => marker.Type).ToDictionary(group => group.Key, group => group.Count()), repeated, 0, new(keep ? CastlePopulationResult.PeoplePerKeep : 0, houses.Count));
    }
    private CastlePopulationResult Population(int first, int last)
    {
        static bool InRange(int[] positions, int first, int last)
        {
            int index = Array.BinarySearch(positions, first);
            if (index < 0) index = ~index;
            return index < positions.Length && positions[index] < last;
        }
        int houses = first == 0 ? housingPrefix[last] : housingOccurrences.Values.Count(positions => InRange(positions, first, last));
        return new(InRange(keepPositions, first, last) ? CastlePopulationResult.PeoplePerKeep : 0, houses);
    }
    private CastleStatisticsResult Result(int count, Dictionary<int, int> values, Dictionary<int, int> markerCounts, int repeated, int remaining, CastlePopulationResult population)
    {
        var lines = values.Select(pair =>
        {
            bool tile = CastleCatalog.IsTileGroup(pair.Key) || pair.Key is >= 181 and <= 186;
            if (!costs.TryGetValue(pair.Key, out var cost)) return new CastleCostLine(pair.Key, pair.Value, 1, tile ? "格" : "次", null, null);
            var totals = cost.Materials.Select(value => checked((decimal)value * pair.Value / cost.UnitQuantity)).ToArray();
            return new CastleCostLine(pair.Key, pair.Value, cost.UnitQuantity, tile ? "格" : cost.Unit, Array.AsReadOnly(cost.Materials.ToArray()), Array.AsReadOnly(totals));
        }).OrderBy(line => CastleCatalog.Name(line.Type)).ToArray();
        var material = Enumerable.Range(0, Profile.Resources.Length).Select(resource => checked((long)decimal.Ceiling(lines.Sum(line => line.Subtotals?[resource] ?? 0)))).ToArray();
        return new(count, values.Where(pair => !CastleCatalog.IsTileGroup(pair.Key) && pair.Key is not (>= 181 and <= 186)).Sum(pair => pair.Value),
            values.Where(pair => CastleCatalog.IsTileGroup(pair.Key) || pair.Key is >= 181 and <= 186).Sum(pair => pair.Value), repeated,
            values, markerCounts, material, values.Keys.Where(type => !costs.ContainsKey(type)).Order().ToArray(), remaining) { Lines = Array.AsReadOnly(lines), Population = population };
    }
}
