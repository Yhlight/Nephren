using Nephren.Core;

internal static class Creation04Checks
{
    internal static void Siege(string root)
    {
        if (LordSchema.Options["siegeMachines"].Any(option => option.Value is 41 or 61) || !LordSchema.Options["siegeMachines"].Any(option => option.Value == 77))
            throw new InvalidOperationException("Main siege choices still include tower engines or removed a valid mobile engine.");
        var document = LordDocument.Load(Path.Combine(AppContext.BaseDirectory,"Samples/IndustryDemo.lordjson"));
        var field = LordSchema.Fields.Single(item => item.Id == "siege_machines");
        document.SetValues(field,[(0,41),(1,61)]); string original = document.ToJson();
        string path = Path.Combine(root,"legacy.lordjson"); document.Save(path);
        var reopened = LordDocument.Load(path);
        if (reopened.Value("siege_machines",0) != 41 || reopened.Value("siege_machines",1) != 61 ||
            reopened.Validate().Count(issue => issue.Path.StartsWith("lord.siege_machines[") && issue.Severity == DocumentSeverity.Warning) != 2 ||
            reopened.ToJson() != original) throw new InvalidOperationException("Legacy tower values changed or lack a scoped diagnostic.");
        if (CastleCatalog.Find(61)?.Name is not { } keep || !keep.Contains("主堡") || !LordSchema.Options["troops"].Any(option => option.Value == 41))
            throw new InvalidOperationException("Siege filtering changed another ID catalog.");
    }
    internal static void Copies(string root)
    {
        var source = CastleDocument.New(); source.InsertSteps(1,[new CastleStep(25,[2020],false)]);
        source.AddStage("来源阶段",0,1); string original = source.ToJson();
        source.MakeReadOnly(); var copy = (CastleDocument)source.CreateEditableCopy();
        if (copy.IsReadOnly || copy.Stages.Count != 1 || copy.Stages[0].Name != "来源阶段") throw new InvalidOperationException("Creation clone lost blueprint metadata or stayed readonly.");
        copy.InsertSteps(2,[new CastleStep(25,[3030],false)]); string path = Path.Combine(root,"copy.aivjson"); copy.Save(path);
        if (source.ToJson() != original || source.Steps.Count != 2 || CastleDocument.Load(path).Stages.Count != 1) throw new InvalidOperationException("Editing a creation copy changed its source or lost companion metadata.");
    }
}
