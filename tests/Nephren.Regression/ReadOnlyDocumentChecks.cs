using Nephren.Core;

internal static class ReadOnlyDocumentChecks
{
    internal static void Sources(string root)
    {
        var lord = LordDocument.Load(Path.Combine(AppContext.BaseDirectory, "Samples/IndustryDemo.lordjson"));
        string original = lord.ToJson(); lord.MakeReadOnly();
        Reject(() => lord.Set(LordSchema.Fields.Single(field => field.Id == "lord_hps_percent"), 188));
        string target = Path.Combine(root, "original.lordjson");
        Reject(() => lord.Save(target)); Reject(() => lord.SaveAsync(target).GetAwaiter().GetResult());
        lord.Undo(); lord.Redo();
        if (lord.ToJson() != original || lord.IsDirty || lord.CanUndo || lord.CanRedo || File.Exists(target)) throw new InvalidOperationException("Readonly lord changed or wrote a file.");
        var castle = CastleDocument.New(); castle.MakeReadOnly(); string blueprint = castle.ToJson();
        Reject(() => castle.InsertSteps(1, [new CastleStep(25, [2020], false)]));
        Reject(() => castle.SetPauseDelay(300)); Reject(() => castle.Save(Path.Combine(root, "original.aivjson")));
        if (castle.ToJson() != blueprint || castle.IsDirty) throw new InvalidOperationException("Readonly blueprint changed.");
        var copy = LordDocument.Parse(original); copy.Set(LordSchema.Fields.Single(field => field.Id == "lord_hps_percent"), 188); copy.Save(target);
        if (copy.IsReadOnly || LordDocument.Load(target).Value("lord_hps_percent") != 188 || lord.ToJson() != original) throw new InvalidOperationException("Explicit copy inherited source restrictions or changed its source.");
        static void Reject(Action action) { try { action(); } catch (InvalidDataException) { return; } throw new InvalidOperationException("Readonly mutation or save was accepted."); }
    }
}
