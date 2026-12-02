using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nephren.Core;

internal static class UpdateChecks
{
    private static void Assert(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static void Reject(Action action)
    {
        try { action(); } catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException) { return; }
        throw new InvalidOperationException("Unsafe update accepted.");
    }
    internal static void Versions(string root)
    {
        string[] ordered = ["0.2.0-preview.9", "0.2.0-preview.10", "0.2.0-rc.1", "0.2.0-rc.3", "0.2.0", "0.3.0-preview.1", "0.3.0"];
        for (int index = 1; index < ordered.Length; index++) Assert(ReleaseVersion.Parse(ordered[index]).CompareTo(ReleaseVersion.Parse(ordered[index - 1])) > 0, "Semantic version ordering is incorrect.");
        Assert(ReleaseVersion.Parse("v0.3.0+build123").CompareTo(ReleaseVersion.Parse("0.3.0")) == 0, "Build metadata affects precedence.");
        Reject(() => ReleaseVersion.Parse("0.3.0-preview.01")); Reject(() => ReleaseVersion.Parse("0.3/evil"));
        var stable = Release("0.2.0", false); var candidate = Release("0.3.0-preview.1", true);
        UpdateRelease? Select(params JsonObject[] releases) => GitHubUpdates.SelectRelease(Encoding.UTF8.GetBytes(new JsonArray(releases.Select(item => item.DeepClone()).ToArray()).ToJsonString()), "0.2.0-rc.3", false);
        Assert(Select(candidate, stable)?.Version == "0.2.0", "Stable channel selected a preview.");
        Assert(GitHubUpdates.SelectRelease(Encoding.UTF8.GetBytes(new JsonArray(candidate.DeepClone(), stable.DeepClone()).ToJsonString()), "0.2.0-rc.3", true)?.Version == "0.3.0-preview.1", "Preview channel omitted a valid update.");
        Assert(Select(Release("0.2.0-rc.2", true)) is null, "Updater offered a downgrade.");
        var wrong = Release("0.4.0", false); wrong["assets"]![0]!["name"] = "Nephren-0.4.0-win-x64-acceptance.zip";
        Assert(Select(wrong) is null, "Updater selected an acceptance kit.");
        wrong = Release("0.4.0", false); wrong["assets"]![0]!["browser_download_url"] = "https://example.com/Nephren.zip";
        Assert(Select(wrong) is null, "Updater accepted another download host.");
        wrong = Release("0.4.0", false); wrong["assets"]![0]!["digest"] = "sha256:bad";
        Assert(Select(wrong) is null, "Updater accepted an unverified download.");
        wrong = Release("0.4.0", false); wrong["draft"] = true;
        Assert(Select(wrong) is null, "Updater selected a draft release.");
    }
    internal static void Downloads(string root)
    {
        byte[] data = "verified update fixture"u8.ToArray();
        using var client = new HttpClient(new FixtureHandler(data)); var service = new GitHubUpdates(client);
        var release = new UpdateRelease("0.3.0", "", new Uri(GitHubUpdates.ReleasesPage), new Uri(GitHubUpdates.ReleasesPage + "/download/v0.3.0/Nephren-0.3.0-win-x64.zip"), Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)), data.Length);
        string target = Path.Combine(root, "download.zip"); service.DownloadAsync(release, target).GetAwaiter().GetResult();
        Assert(File.ReadAllBytes(target).SequenceEqual(data), "Download bytes changed.");
        Reject(() => service.DownloadAsync(release, target).GetAwaiter().GetResult()); Assert(File.ReadAllBytes(target).SequenceEqual(data), "Existing download was replaced.");
        string corrupt = Path.Combine(root, "corrupt.zip"); Reject(() => service.DownloadAsync(release with { Sha256 = new string('0', 64) }, corrupt).GetAwaiter().GetResult());
        Assert(!File.Exists(corrupt), "Checksum failure retained a downloadable package.");
        string shortFile = Path.Combine(root, "short.zip"); Reject(() => service.DownloadAsync(release with { Bytes = data.Length + 1 }, shortFile).GetAwaiter().GetResult());
        Assert(!File.Exists(shortFile), "Truncated download retained a package.");
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        try { service.DownloadAsync(release, Path.Combine(root, "canceled.zip"), cancellation: canceled.Token).GetAwaiter().GetResult(); throw new InvalidOperationException("Cancellation ignored."); } catch (OperationCanceledException) { }
    }
    internal static void Packages(string root)
    {
        string source = Package(root, "source", "0.3.0"); string zip = Path.Combine(root, "valid.zip"); ZipFile.CreateFromDirectory(source, zip);
        string extracted = Path.Combine(root, "extracted"); UpdatePackage.Extract(zip, extracted, "0.3.0");
        Assert(UpdatePackage.Verify(extracted, "0.3.0").Count == 5, "Valid package omitted files.");
        Reject(() => UpdatePackage.Verify(extracted, "0.4.0"));
        File.WriteAllText(Path.Combine(extracted, "Nephren.dll"), "tampered"); Reject(() => UpdatePackage.Verify(extracted, "0.3.0"));
        foreach (string unsafePath in new[] { "../outside.txt", "C:/outside", "sub\\outside", "NUL", "sub/CON.txt", "sub/file.", "sub/file " }) Reject(() => UpdatePackage.FilePath(root, unsafePath));
        string evil = Path.Combine(root, "evil.zip");
        using (var archive = ZipFile.Open(evil, ZipArchiveMode.Create)) { using var writer = new StreamWriter(archive.CreateEntry("../escape.txt").Open()); writer.Write("escape"); }
        Reject(() => UpdatePackage.Extract(evil, Path.Combine(root, "evil-extracted"), "0.3.0")); Assert(!File.Exists(Path.Combine(root, "escape.txt")), "Extraction escaped its directory.");
        string duplicate = Path.Combine(root, "duplicate.zip");
        using (var archive = ZipFile.Open(duplicate, ZipArchiveMode.Create)) { archive.CreateEntry("one.txt"); archive.CreateEntry("ONE.txt"); }
        Reject(() => UpdatePackage.Extract(duplicate, Path.Combine(root, "duplicate-extracted"), "0.3.0"));
        string old = Package(root, "old-protocol", "0.3.0", false); Reject(() => UpdatePackage.Verify(old, "0.3.0")); UpdatePackage.Verify(old, "0.3.0", false);
    }
    internal static void Installation(string root)
    {
        foreach (string fault in new[] { "prepared", "previous-moved", "installed", "none" })
        {
            string caseRoot = Directory.CreateDirectory(Path.Combine(root, fault)).FullName;
            string installed = Package(caseRoot, "installed", "0.2.0-rc.3", false), staging = Package(caseRoot, "staging", "0.3.0");
            File.WriteAllText(Path.Combine(installed, "my-note.txt"), "preserve unknown file");
            var plan = UpdateInstaller.CreatePlan(installed, staging, "0.3.0", 0, 0, Path.Combine(caseRoot, "settings.json"));
            string oldHash = UpdatePackage.Hash(Path.Combine(installed, "Nephren.dll"));
            if (fault != "none")
            {
                Reject(() => UpdateInstaller.Apply(plan, stage => { if (stage == fault) throw new IOException("Injected transition failure"); }));
                Assert(UpdatePackage.Hash(Path.Combine(installed, "Nephren.dll")) == oldHash && File.ReadAllText(Path.Combine(installed, "my-note.txt")) == "preserve unknown file", "Failed update lost original files or extras.");
            }
            else
            {
                UpdateInstaller.Apply(plan); UpdatePackage.Verify(installed, "0.3.0", allowExtraFiles: true);
                Assert(File.ReadAllText(Path.Combine(installed, "my-note.txt")) == "preserve unknown file" && Directory.Exists(plan.BackupDirectory), "Installation omitted custom files or previous version.");
                UpdateInstaller.RollBack(plan);
                Assert(UpdatePackage.Hash(Path.Combine(installed, "Nephren.dll")) == oldHash, "Explicit rollback failed.");
            }
        }
    }
    internal static void Conflicts(string root)
    {
        string installed = Package(root, "installed", "0.2.0-rc.3", false), staging = Package(root, "staging", "0.3.0");
        var plan = UpdateInstaller.CreatePlan(installed, staging, "0.3.0", 0, 0, Path.Combine(root, "settings.json"));
        Reject(() => UpdateInstaller.Apply(plan with { StagingDirectory = installed }));
        Reject(() => UpdateInstaller.Apply(plan with { SettingsPath = Path.Combine(installed, "my-settings.json") }));
        Reject(() => UpdateInstaller.Apply(plan with { BackupDirectory = root }));
        string manifest = Path.Combine(installed, "SHA256SUMS.txt"), original = File.ReadAllText(manifest); File.AppendAllText(manifest, "changed");
        Reject(() => UpdateInstaller.Apply(plan)); File.WriteAllText(manifest, original);
        using (var locked = new FileStream(Path.Combine(installed, "Nephren.dll"), FileMode.Open, FileAccess.Read, FileShare.Read)) Reject(() => UpdateInstaller.Apply(plan));
        Assert(Directory.Exists(installed) && !Directory.Exists(plan.BackupDirectory), "Locked target was partially installed.");
        string raceRoot = Directory.CreateDirectory(Path.Combine(root, "race")).FullName;
        string raceInstalled = Package(raceRoot, "installed", "0.2.0-rc.3", false), raceStaging = Package(raceRoot, "staging", "0.3.0");
        string note = Path.Combine(raceInstalled, "extra-note.txt"); File.WriteAllText(note, "before");
        var racePlan = UpdateInstaller.CreatePlan(raceInstalled, raceStaging, "0.3.0", 0, 0, Path.Combine(raceRoot, "settings.json"));
        Reject(() => UpdateInstaller.Apply(racePlan, stage => { if (stage == "prepared") File.WriteAllText(note, "external change"); }));
        Assert(File.ReadAllText(note) == "external change" && !Directory.Exists(racePlan.BackupDirectory), "A concurrent extra-file change was replaced.");
    }
    internal static void DisplayPreferences(string root)
    {
        new BlueprintDisplayOptions(true, 3, 2).Validate();
        Reject(() => new BlueprintDisplayOptions(false, double.NaN, 1).Validate());
        Reject(() => new BlueprintDisplayOptions(false, 4, 1).Validate());
        Reject(() => new BlueprintDisplayOptions(false, 1, 0.5).Validate());
        var store = new ConfigurationStore(Path.Combine(root, "settings.json"));
        var values = JsonSerializer.SerializeToNode(new { BlueprintDisplay = new BlueprintDisplayOptions(true, 1.5, 2), CheckForUpdates = false, IncludePrereleaseUpdates = false })!.AsObject();
        store.Save(store.Load(), values); string backup = Path.Combine(root, "display.nephren-settings"); store.Export(store.Load(), backup);
        store.Save(store.Load(), new JsonObject { ["CheckForUpdates"] = true });
        store.Restore(store.Load(), store.InspectBackup(backup));
        Assert(store.Load().Values!["BlueprintDisplay"]!["ConstructionOrder"]!.GetValue<bool>() && !store.Load().Values!["CheckForUpdates"]!.GetValue<bool>(), "Configuration backup lost display or update preferences.");
    }
    private static string Package(string root, string name, string version, bool protocol = true)
    {
        string path = Directory.CreateDirectory(Path.Combine(root, name)).FullName;
        foreach (string file in new[] { "Nephren.exe", "Nephren.dll", "Nephren.Core.dll", "data.txt" }) File.WriteAllText(Path.Combine(path, file), version + " fixture " + file);
        File.WriteAllText(Path.Combine(path, "build-info.json"), JsonSerializer.Serialize(new { version, source = new { dirty = false }, build = new { runtimeIdentifier = "win-x64", selfContained = true }, distribution = new { updateProtocol = protocol ? 1 : 0 } }));
        File.WriteAllLines(Path.Combine(path, "SHA256SUMS.txt"), Directory.GetFiles(path).Order().Select(file => UpdatePackage.Hash(file) + "  " + Path.GetFileName(file)));
        return path;
    }
    private static JsonObject Release(string version, bool prerelease) => new()
    {
        ["tag_name"] = "v" + version, ["draft"] = false, ["prerelease"] = prerelease, ["body"] = "release fixture",
        ["assets"] = new JsonArray(new JsonObject { ["name"] = $"Nephren-{version}-win-x64.zip", ["state"] = "uploaded", ["size"] = 100,
            ["digest"] = "sha256:" + new string('A', 64), ["browser_download_url"] = $"{GitHubUpdates.ReleasesPage}/download/v{version}/Nephren-{version}-win-x64.zip" })
    };
    private sealed class FixtureHandler(byte[] bytes) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        { cancellationToken.ThrowIfCancellationRequested(); return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }); }
    }
}
