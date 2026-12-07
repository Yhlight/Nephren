using Nephren.Core;

internal static class NativeExtensionChecks
{
    internal static void Staging(string root)
    {
        string data = Path.Combine(root, "data");
        var identity = GameLibrary.Lords.Single(lord => lord.Directory == "Baldwin");
        using var session = LordWorkspaceSession.CreateExtension(data, identity, Path.Combine(root, "cache"));
        Check(session.IsNew && !session.IsCustom && session.Snapshot.Files.Count == 0 && !Directory.Exists(data), "Creating an empty extension wrote to target data.");
        var original = LordDocument.Load(Path.Combine(AppContext.BaseDirectory, "Samples/IndustryDemo.lordjson"));
        string text = original.ToJson();
        string copy = session.AddDocument(LordDocument.Parse(text), "Default");
        Check(!Directory.Exists(data) && LordDocument.Load(copy).ToJson() == text, "Staging template data modified source content or installed it early.");
        new WorkspaceCommitService().Commit(session);
        var installed = new LordDeployment(data).Installed().Single();
        Check(!installed.IsCustom && installed.Name == identity.Directory && installed.Files(".lordjson").Count() == 1 &&
            !Directory.Exists(Path.Combine(data, "CustomLords")), "Native extension publishing used the wrong owner kind or required an unnecessary castle.");
        try { using var wrong = LordWorkspaceSession.CreateExtension(data, new(999, "Unrecognized", "Unknown"), Path.Combine(root, "cache")); throw new InvalidOperationException("Invalid identity accepted."); }
        catch (InvalidDataException) { }
        static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    }
}
