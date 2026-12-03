using System.Text.Json.Nodes;

namespace Nephren.Core;

public sealed record CastlePauseBatchPreview(bool CanApply, int ChangedSteps, string? Problem);

public sealed partial class CastleDocument
{
    public CastlePauseBatchPreview PreviewSetPauses(IReadOnlySet<int> selected, bool pause)
    {
        try { var plan = PlanPauses(RequireArray(Root,"frames"), selected, pause); return new(true,plan.Count,null); }
        catch (InvalidDataException error) { return new(false,0,error.Message); }
    }
    public void SetPauses(IReadOnlySet<int> selected, bool pause) => EditFrames(frames =>
    {
        foreach (int index in PlanPauses(frames,selected,pause)) frames[index]!["shouldPause"] = pause;
    });
    private static List<int> PlanPauses(JsonArray frames, IReadOnlySet<int> selected, bool pause)
    {
        if (selected.Count == 0 || selected.Any(index => index < 0 || index >= frames.Count || frames[index] is not JsonObject))
            throw new InvalidDataException("请选择有效的施工步骤。");
        var changed = selected.Where(index => Boolean(frames[index]!["shouldPause"]) != pause).ToList();
        if (pause && changed.Count > 0)
        {
            if (CountPauses(frames).Count + changed.Count > MaxPauses) throw new InvalidDataException(TooManyPauses);
            if (changed.Any(index => index >= LastPausableStep)) throw new InvalidDataException(PauseTooLate);
        }
        return changed;
    }
}
