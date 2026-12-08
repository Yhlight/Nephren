using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nephren.Core;

Console.OutputEncoding=Encoding.UTF8;

if(args is ["--editor-history-crash",string editorCrashRoot])
{
    EditorHistoryChecks.CrashWriter(editorCrashRoot);return;
}

if (args is ["--document-crash", string crashPath, string crashPhase])
{
    BlueprintFileSetChecks.Interrupt(crashPath, int.Parse(crashPhase));
    return;
}

if (args is ["--acceptance", string output, .. var acceptanceOptions])
{
    if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Environment acceptance requires Windows.");
    string? baseline = null, package = null;
    for (int index = 0; index < acceptanceOptions.Length; index += 2)
    {
        if (index + 1 >= acceptanceOptions.Length) throw new ArgumentException("Acceptance options require values.");
        switch (acceptanceOptions[index])
        {
            case "--baseline-core": baseline = acceptanceOptions[index + 1]; break;
            case "--package": package = acceptanceOptions[index + 1]; break;
            default: throw new ArgumentException("Unknown acceptance option: " + acceptanceOptions[index]);
        }
    }
    EnvironmentAcceptance.Run(output, baseline, package);
    return;
}

var checks = new (string Name, Action<string> Run)[]
{
    ("P0 editor-aware undo redo and failed checkpoint restore file and input state atomically",EditorHistoryChecks.Atomic),
    ("P0 editor history survives restart complete backup maintenance and rejects mismatched timelines",EditorHistoryChecks.Recovery),
    ("P0 bounded editor history trims redo and retains only the accepted sidecar",EditorHistoryChecks.Bounds),
    ("P0 input-only operations remain undoable and legacy writers preserve opaque editor history",EditorHistoryChecks.LegacyAndNoOp),
    ("P0 file import removal and snapshot replacement undo retain raw editor state",EditorHistoryChecks.FileCommands),
    ("Original lord media replaces complete slots and subtitles while preserving titles with apply and clear undo",OriginalMediaChecks.Apply),
    ("Original lord media validation and pending failures leave all files and drafts unchanged",OriginalMediaChecks.Failure),
    ("Unchanged document checkpoints avoid metadata writes while validating changed pending and corrupt blocks",OriginalMediaChecks.Checkpoint),
    ("Original speech mappings preserve internal identities classic names and explicit missing events",OriginalSpeechChecks.Mapping),
    ("Original speech reuse stages only selected missing slots and preserves custom media with one undo",OriginalSpeechChecks.Staging),
    ("Original speech read failures and forged sources leave the work unchanged",OriginalSpeechChecks.Failure),
    ("Opt-in workflow tracing preserves async owners nested collectors and failed operation timings",OriginalSpeechChecks.Tracing),
    ("Document cache maintenance retains resume raw history and saved roots while collecting verified orphans",DocumentCacheChecks.Retention),
    ("Document cache inspection protects future damaged unknown evidence and unreadable resume state",DocumentCacheChecks.Protection),
    ("Document cache cleanup rechecks new leases references and changed inventories",DocumentCacheChecks.Revalidation),
    ("Standalone document checkpoints preserve history companion baselines and external protection", DocumentSessionChecks.History),
    ("Standalone document recovery protects leases future versions and corrupt blobs", DocumentSessionChecks.Protection),
    ("Standalone document and transient workspace stores keep bounded retained data", DocumentSessionChecks.Bounded),
    ("Recovery04 all open owners protect snapshots and support complete backup and cleanup", Recovery04Checks.OpenOwners),
    ("Recovery04 legacy formats migrate without source changes and roundtrip companion files", Recovery04Checks.LegacyFormats),
    ("Recovery04 external new and renamed target occupation blocks overwrite", Recovery04Checks.TargetConflicts),
    ("Creation siege choices exclude tower engines and preserve legacy IDs", Creation04Checks.Siege),
    ("Creation editable copies preserve blueprint metadata and isolate source documents", Creation04Checks.Copies),
    ("Readonly sources reject edits and saving while explicit copies remain editable", ReadOnlyDocumentChecks.Sources),
    ("Native extension templates stage separately and publish only by explicit commit", NativeExtensionChecks.Staging),
    ("Workspace blueprint Save As preserves paired metadata, opaque evidence and failure atomicity", BlueprintFileSetChecks.WorkspaceCopies),
    ("Standalone blueprint transactions recover interrupted processes and protect external edits", BlueprintFileSetChecks.InterruptionRecovery),
    ("Population capacity follows keep, distinct housing, progress, ranges and selections", PopulationChecks.Capacity),
    ("Behavior presets copy explicit parameters preserve extensions and undo once", BehaviorPresetChecks.Selective),
    ("Behavior batch preview applies rolls back and restores exact bytes", BehaviorPresetChecks.Batch),
    ("Behavior batch interruption recovers before the next writer", BehaviorPresetChecks.Recovery),
    ("Named groups and guides persist, follow splits and copy atomically", BlueprintCreationChecks.Groups),
    ("Array previews validate all copies and commit as one undo step", BlueprintCreationChecks.Arrays),
    ("Reference snapping selects the closest integer-grid edge", BlueprintCreationChecks.Snapping),
    ("Creation metadata rejects stale memberships and preserves extensions and atomic failures", BlueprintCreationChecks.Validation),
    ("Blueprint comparisons classify geometry grouping ordering and metadata without mutation", BlueprintReviewChecks.Comparison),
    ("Blueprint comparison baselines follow successful standalone and workspace saves", BlueprintReviewChecks.Baselines),
    ("Blueprint cost details separate units unknown zero and split-invariant quantities", BlueprintReviewChecks.Costs),
    ("Blueprint partial edits preserve outside cells, identities, pauses and one-step undo", BlueprintPlanningChecks.LocalEditing),
    ("Blueprint annotations bind companions and protect paired standalone saves", BlueprintPlanningChecks.Annotations),
    ("Blueprint alignment and spacing preview atomic integer-grid layouts", BlueprintPlanningChecks.Layout),
    ("Blueprint statistics distinguish unknown, zero, repeated and marker quantities", BlueprintPlanningChecks.Statistics),
    ("Blueprint companions follow workspace file lifecycle, sharing and game output", BlueprintPlanningChecks.Workspace),
    ("Blueprint transient locks atomically protect all layout mutation paths", BlueprintSessionChecks.Guards),
    ("Blueprint lock identities survive reorder, undo and workspace rebinding", BlueprintSessionChecks.Identities),
    ("Blueprint pause batches enforce atomic limits and repair legacy overflow", BlueprintSessionChecks.Pauses),
    ("Blueprint transient locks never enter files, game data or fragments", BlueprintSessionChecks.Serialization),
    ("Static updates share persistent cache, release channels, ETags and API fallback", UpdateFeedChecks.CacheAndFallback),
    ("Update rate limits survive restart, preserve cached releases and honor cancellation", UpdateFeedChecks.RateLimits),
    ("Blueprint batch moves preserve order, metadata, connectivity and pause bounds", BlueprintEditingChecks.Ordering),
    ("Blueprint transforms preserve gates, stair heights, reserved areas and one-step undo", BlueprintEditingChecks.Transforms),
    ("Blueprint fragment library persists, shares and isolates malformed files", BlueprintEditingChecks.Library),
    ("Updates select semantic versions, release channels and trusted assets", UpdateChecks.Versions),
    ("Updates verify downloaded bytes, cancellation and existing-file protection", UpdateChecks.Downloads),
    ("Updates reject corrupt, duplicate, device and traversing package paths", UpdateChecks.Packages),
    ("Update installation preserves extras and rolls back every directory transition", UpdateChecks.Installation),
    ("Updates protect stale plans, nested data and locked installations", UpdateChecks.Conflicts),
    ("Display and update preferences survive configuration backup and restore", UpdateChecks.DisplayPreferences),
    ("Headless workflow saves multiple drafts, media and selection", WorkflowChecks.SaveAndSelection),
    ("Headless leave handles save, discard, cancellation, busy and failure", WorkflowChecks.LeaveAndCancellation),
    ("Headless file selection shares ordering and preserves foreign drafts", WorkflowChecks.FileSelection),
    ("Headless output validates current snapshots and preserves save targets", WorkflowChecks.SnapshotOutputs),
    ("Headless preparation retains raw buffers on checkpoint failure", WorkflowChecks.CheckpointFailure),
    ("Staging failures retain edits and retry one history operation", Preview15Checks.StagingFailures),
    ("Staging retry protects external edits and explicit discard restores baseline", Preview15Checks.StagingConflicts),
    ("Multiple failed documents retry without replaying brush commands", Preview15Checks.MultipleDocuments),
    ("JSON input and output enforce exact UTF-8 capacity", Preview15Checks.Capacity),
    ("Checkpoint metadata failures stay dirty and retry without losing raw input", Preview15Checks.MetadataRetry),
    ("Oversized snapshot output protects previous ZIP and deployment targets", Preview15Checks.OutputCapacity),
    ("Deployment preview and name conflicts", CheckDeployment),
    ("Interrupted deployment recovery and retry", CheckInterruptedDeployment),
    ("Concurrent changes and locked recovery", CheckBlockedRecovery),
    ("ZIP publication rollback, retry and WAV import", CheckBundle),
    ("Document and media text backups", CheckBackups),
    ("One-click blueprint save and custom lord recovery", CheckLordWorkspace),
    ("JSON round-trip and pause boundary", CheckDocuments),
    ("Industry preview and farm rotation", CheckIndustryPreview),
    ("Industry supply chains and read-only analysis", CheckIndustrySupply),
    ("Bundled offline demo", CheckBundledDemo),
    ("Workspace staging, rename and saved undo", WorkspaceChecks.Staging),
    ("Workspace rollback at every directory transition", WorkspaceChecks.Rollback),
    ("Workspace external modification protection", WorkspaceChecks.Conflicts),
    ("Workspace crash recovery and current ZIP", WorkspaceChecks.RecoveryAndSharing),
    ("Workspace removal recovery and castle metadata protection", WorkspaceChecks.RemovalAndMetadata),
    ("Workspace BOM, corrupt blob and restore conflict", WorkspaceChecks.Integrity),
    ("Workspace interrupted journal recovery", WorkspaceChecks.InterruptedJournal),
    ("Workspace replacement and archive", WorkspaceChecks.Replacement),
    ("Workspace cache lease and draft retention", WorkspaceChecks.CacheRetention),
    ("Storage GC preserves baseline, held snapshots and 64 undo steps", Preview8Checks.CacheGc),
    ("Storage cache cleanup protects recovery, unknown and external files", Preview8Checks.CacheProtection),
    ("Shared history keeps complete versions with one media copy", Preview8Checks.SharedHistory),
    ("Legacy history migration is lossless and retryable", Preview8Checks.LegacyHistory),
    ("History deletion validates previews and rolls back failures", Preview8Checks.HistoryDeletion),
    ("Interrupted archive and deletion recovery retain all references", Preview8Checks.InterruptedStorage),
    ("Storage inspection is read-only and locks protect transactions", Preview8Checks.StorageProtection),
    ("Blueprint fragment preserves metadata, order and one-step undo", Preview9Checks.RoundTrip),
    ("Blueprint paste rejects reserved, future, boundary and stale conflicts", Preview9Checks.Collisions),
    ("Blueprint marker allocation preserves existing numbers and limits", Preview9Checks.Markers),
    ("Blueprint paste respects pause capacity and construction connectivity", Preview9Checks.LimitsAndConnectivity),
    ("Blueprint clipboard rejects malformed and unsupported fragments", Preview9Checks.ClipboardValidation),
    ("Blueprint paste stages, saves, recovers and exports through workspace", Preview9Checks.Workspace),
    ("Blueprint paste preview is read-only at 1001 target and 200 copied steps", Preview9Checks.PreviewPerformance),
    ("Offline environment inspection preserves missing directories", Preview10Checks.Offline),
    ("Environment access and moved dependencies expose repair actions", Preview10Checks.EnvironmentFailures),
    ("Game file presence and converter discovery do not overstate compatibility", Preview10Checks.GameCapabilities),
    ("Diagnostic preview redacts paths and excludes raw error payloads", Preview10Checks.Redaction),
    ("Reviewed diagnostic ZIP preserves content and rolls back failed output", Preview10Checks.Export),
    ("Recovery persists bounded undo, redo, raw drafts and saved baseline", Preview11Checks.PersistentHistory),
    ("Complete workspace backup restores exact files, drafts and deduplicated media", Preview11Checks.BackupRoundTrip),
    ("Legacy recovery migrates a copy and protects stale or foreign targets", Preview11Checks.Migration),
    ("Recovery preserves unrecorded files and raw evidence as extra materials", Preview11Checks.ExtraMaterials),
    ("Backup verification rejects corruption, traversal, duplicates and stale previews", Preview11Checks.BackupProtection),
    ("Whole history and deleted-project recovery include unchanged attachments", Preview11Checks.FullHistory),
    ("Recovery inventory protects leases, future formats and persisted undo", Preview11Checks.InventoryProtection),
    ("P1 unchanged settings validate once without rewriting and retain external-change protection", Preview12Checks.UnchangedValidation),
    ("Configuration migration preserves raw legacy bytes and isolates older writers", Preview12Checks.Migration),
    ("Configuration backup restores paths, bindings, preferences and unknown fields", Preview12Checks.RoundTrip),
    ("Corrupt configuration remains protected until explicit recovery or reset", Preview12Checks.CorruptRecovery),
    ("Configuration rejects concurrent writers, locked output and stale restore previews", Preview12Checks.Concurrency),
    ("Configuration protects newer readers, duplicate fields and bounded metadata", Preview12Checks.InvalidAndFuture),
    ("Configuration backups reject damaged evidence, links and failed exports", Preview12Checks.BackupProtection),
    ("Recovery reminder dismissal persists without hiding new or changed work", Preview13Checks.Reminders),
    ("Batch recovery removal skips active and protected entries and reports stale failures", Preview13Checks.BatchRemoval),
    ("Batch workspace backup preserves duplicate names, raw drafts and partial successes", Preview13Checks.BatchBackup),
    ("Deployment temporary sessions do not pollute startup recovery", Preview13Checks.TransientDeployment),
    ("Incremental editing without reading unchanged media", Preview7Checks.Incremental),
    ("Async commit rollback and retry at every transition", Preview7Checks.AsyncRollback),
    ("Atomic media batch and single-step undo", Preview7Checks.Batch),
    ("WAV validation and legacy save/publication policy", Preview7Checks.Audio),
    ("Local log rotation and failed-writer isolation", Preview7Checks.Logs),
    ("Async standalone save and external protection", Preview7Checks.Documents),
    ("Workspace performance at 0, 32 and 128 MiB", Preview7Checks.Benchmark)
};
foreach (var (name, run) in checks)
{
    DirectoryInfo directory = Directory.CreateTempSubdirectory("nephren-regression-");
    try
    {
        run(directory.FullName);
        Console.WriteLine($"PASS {name}");
    }
    finally
    {
        directory.Delete(recursive: true);
    }
}

for (int index = 0; index < args.Length; index += 2)
{
    if (index + 1 < args.Length && args[index] == "--baseline")
    {
        string root = Directory.CreateTempSubdirectory("nephren-baseline-").FullName;
        try { Preview7Checks.BenchmarkAssembly(root, args[index + 1]); Preview9Checks.PreviousRecoveryFormat(root, args[index + 1]); Preview11Checks.PreviousReader(root,args[index + 1]); }
        finally { Directory.Delete(root, true); }
        continue;
    }
    if (index + 1 >= args.Length || args[index] is not ("--castles" or "--legacy"))
        throw new ArgumentException("Use --castles <aivjson directory> or --legacy <aiv directory>.");
    bool legacy = args[index] == "--legacy";
    string extension = legacy ? ".aiv" : ".aivjson";
    string[] paths = Directory.GetFiles(args[index + 1], "*" + extension, SearchOption.AllDirectories);
    Assert(paths.Length != 0, $"No {extension} samples were found.");
    foreach (string path in paths)
    {
        var castle = legacy ? LegacyCastleImport.Load(path) : CastleDocument.Load(path);
        var roundTrip = CastleDocument.Parse(castle.ToJson());
        Assert(castle.ToGameData().SequenceEqual(roundTrip.ToGameData()), $"Game data changed for {path}");
    }
    Console.WriteLine($"PASS {paths.Length} {extension} samples");
}

static void CheckDeployment(string root)
{
    var deployment = new LordDeployment(Path.Combine(root, "data"));
    string avatar = Path.Combine(root, "avatar.png");
    File.WriteAllBytes(avatar, TransparentAvatar());
    var request = new DeploymentRequest("Sample", true, SampleLord(), CastleDocument.New(), "Round 1", avatar);
    var plan = deployment.PreviewDeployment(request);
    Assert(!Directory.Exists(deployment.DataDirectory), "Preview wrote to the data directory.");
    Assert(plan.Files.Count == 3 && plan.Files.All(file => !file.IsOccupied), "Unexpected preview files.");
    Assert(plan.Files[0].Source.Contains("当前工作副本") && plan.Files[2].Source.EndsWith(avatar), "Missing source details.");
    Expect<InvalidDataException>(() => deployment.Deploy(request with { Castle = null }));
    Assert(!Directory.Exists(plan.Destination), "The incomplete custom lord was written.");

    string destination = deployment.Deploy(request);
    Assert(destination == plan.Destination && plan.Files.All(file => File.Exists(file.Target)), "Published files differ from the preview.");
    Expect<IOException>(() => deployment.Deploy(request with { Castle = null, FileName = "Round 2" }));
    Assert(!File.Exists(Path.Combine(destination, "Round 2.lordjson")), "Avatar collision left a new behavior file.");
    Assert(deployment.PreviewDeployment(request).Files.All(file => file.IsOccupied), "Same-name files are missing from the preview.");
    Assert(deployment.Deploy(request with { Castle = null, Avatar = null, FileName = "Round 2" }) == destination, "Existing castle did not satisfy the custom lord requirement.");
}

static void CheckLordWorkspace(string root)
{
    var deployment = new LordDeployment(root);
    string avatar = Path.Combine(root, "source.png");
    File.WriteAllBytes(avatar, TransparentAvatar());
    string directory = deployment.CreateCustom("验收领主", SampleLord(), CastleDocument.New(), avatar);
    var owner = deployment.Installed().Single();
    var blueprint = NewDraft();
    string original = deployment.SaveNewBlueprint(owner, blueprint);
    string another = deployment.SaveNewBlueprint(owner, NewDraft());
    Assert(Path.GetFileName(original) == "新蓝图.aivjson" && Path.GetFileName(another) == "新蓝图 2.aivjson" &&
        blueprint.FilePath == original && owner.Files(".aivjson").Count() == 3, "New blueprints did not retain the original and each other.");

    string media = deployment.MediaDirectory(owner.Name);
    Directory.CreateDirectory(media);
    File.WriteAllText(Path.Combine(media, "text.txt"), "测试字幕");
    File.WriteAllText(Path.Combine(directory, "notes.txt"), "附加文件");
    deployment.ArchiveCustomLord(owner.Name);
    var archived = deployment.ArchivedCustomLords().Single();
    Assert(archived.Name == owner.Name && !Directory.Exists(media) && deployment.Installed().Count == 0,
        "The archived lord or its media stayed live.");
    Expect<DirectoryNotFoundException>(() => deployment.SaveNewBlueprint(owner, NewDraft()));

    Directory.CreateDirectory(media);
    string collision = Path.Combine(media, "test.txt");
    File.WriteAllText(collision, "keep");
    Expect<IOException>(() => deployment.RestoreCustomLord(archived));
    Assert(File.ReadAllText(collision) == "keep" && deployment.ArchivedCustomLords().Count == 1, "A conflict lost live or archived data.");
    File.Delete(collision);
    Directory.Delete(media);

    // Model interruption after moving the archived media back and before moving the lord.
    string archiveRoot = Path.Combine(root, ".nephren-trash", archived.Key);
    Directory.Move(Path.Combine(archiveRoot, "CustomMedia", owner.Name), media);
    Assert(deployment.RestoreCustomLord(archived) == directory && deployment.ArchivedCustomLords().Count == 0,
        "Lord restoration could not finish after interruption.");
    Assert(File.ReadAllText(Path.Combine(media, "text.txt")) == "测试字幕" &&
        File.ReadAllText(Path.Combine(directory, "notes.txt")) == "附加文件" &&
        File.ReadAllBytes(Path.Combine(directory, "Avatar.png")).SequenceEqual(TransparentAvatar()) &&
        File.Exists(original) && File.Exists(another), "Restore did not preserve the full lord and media directories.");

    static CastleDocument NewDraft()
    {
        var draft = CastleDocument.New();
        draft.Title = "新蓝图";
        return draft;
    }
}

static void CheckInterruptedDeployment(string root)
{
    var deployment = new LordDeployment(root);
    string destination = deployment.Destination("Rat", custom: false);
    Directory.CreateDirectory(destination);
    string preserved = Path.Combine(destination, "original.lordjson");
    File.WriteAllText(preserved, SampleLord().ToJson());
    byte[] interrupted = Encoding.UTF8.GetBytes(SampleLord(3).ToJson());
    string behavior = Path.Combine(destination, "plan.lordjson");
    File.WriteAllBytes(behavior, interrupted);
    StageInterruptedWrite(root, interrupted);

    var request = new DeploymentRequest("Rat", false, SampleLord(7), CastleDocument.New(), "plan");
    Assert(deployment.PreviewDeployment(request).HasPendingPublication, "The preview missed a pending publication.");
    using (File.Open(Path.Combine(root, ".nephren-publish.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        Expect<IOException>(() => deployment.Deploy(request));
    Assert(File.ReadAllBytes(behavior).AsSpan().SequenceEqual(interrupted), "A concurrent attempt changed the pending write.");

    new LordDeployment(root).Deploy(request);
    Assert(File.Exists(preserved) && LordDocument.Load(behavior).Value("min_tax") == 7, "Retry failed or changed existing configuration.");
    Assert(File.Exists(Path.Combine(destination, "plan.aivjson")), "Retry left part of the deployment missing.");
    Assert(!deployment.PreviewDeployment(request).HasPendingPublication, "A completed retry left a pending record.");
}

static void CheckBlockedRecovery(string root)
{
    var deployment = new LordDeployment(root);
    string destination = deployment.Destination("Rat", custom: false);
    Directory.CreateDirectory(destination);
    string behavior = Path.Combine(destination, "plan.lordjson");
    byte[] interrupted = Encoding.UTF8.GetBytes(SampleLord(3).ToJson());
    File.WriteAllBytes(behavior, interrupted);
    StageInterruptedWrite(root, interrupted);

    var request = new DeploymentRequest("Rat", false, SampleLord(7), CastleDocument.New(), "plan");
    using (File.Open(behavior, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
    {
        var error = Expect<IOException>(() => deployment.Deploy(request));
        Assert(error.Message.Contains("无法恢复") && deployment.PreviewDeployment(request).HasPendingPublication,
            "A failed recovery should keep its record and explain how to retry.");
    }

    File.WriteAllText(behavior, SampleLord(9).ToJson());
    Expect<IOException>(() => deployment.Deploy(request));
    Assert(LordDocument.Load(behavior).Value("min_tax") == 9, "Recovery erased an external edit.");
    Assert(!File.Exists(Path.Combine(destination, "plan.aivjson")), "Conflict left a partial write.");
    deployment.Deploy(request with { FileName = "other" });
}

static void CheckBundle(string root)
{
    var source = new LordDeployment(Path.Combine(root, "source"));
    source.CreateCustom("Sample", SampleLord(), CastleDocument.New());
    string waveDirectory = Directory.CreateDirectory(Path.Combine(root, "wav")).FullName;
    string wave = Path.Combine(waveDirectory, "TAUNT1.wav");
    // One silent PCM sample at 44.1 kHz.
    File.WriteAllBytes(wave, Convert.FromHexString("524946462600000057415645666d7420100000000100010044ac0000885801000200100064617461020000000000"));
    Assert(source.ImportSpeechFolder("Sample", waveDirectory) == (1, 0), "Batch WAV import missed the matching slot.");
    Assert(source.ImportSpeechFolder("Sample", waveDirectory) == (0, 1), "A second import replaced the existing WAV.");
    // Model an interruption after the new media folder was moved, before committing the journal.
    CreatePublicationJournal(source.DataDirectory, "CustomMedia/Sample", true, new() { ["TAUNT1.wav"] = File.ReadAllBytes(wave) });
    Assert(source.ImportSpeechFolder("Sample", waveDirectory) == (1, 0), "Retry skipped a WAV that recovery needed to remove first.");
    string archive = Path.Combine(root, "sample.zip");
    source.ExportZip("Sample", archive);

    var target = new LordDeployment(Path.Combine(root, "target"));
    Directory.CreateDirectory(target.DataDirectory);
    string obstruction = Path.Combine(target.DataDirectory, "CustomLords");
    File.WriteAllText(obstruction, "existing file");
    Expect<IOException>(() => target.ImportZip(archive));
    Assert(File.ReadAllText(obstruction) == "existing file", "ZIP import replaced an obstruction.");
    Assert(!Directory.Exists(target.MediaDirectory("Sample")), "Failed ZIP import left published media behind.");
    File.Delete(obstruction);
    string installed = target.ImportZip(archive);
    Assert(Directory.GetFiles(installed).Length == 2, "ZIP retry missed behavior or castle data.");
    Assert(File.ReadAllBytes(Path.Combine(target.MediaDirectory("Sample"), "TAUNT1.wav")).SequenceEqual(File.ReadAllBytes(wave)),
        "ZIP retry changed the audio data.");
}

static void CheckBackups(string root)
{
    var deployment = new LordDeployment(root);
    string directory = deployment.CreateCustom("Sample", SampleLord(3), CastleDocument.New());
    string behavior = Directory.GetFiles(directory, "*.lordjson").Single();
    var lord = LordDocument.Load(behavior);
    lord.Set(LordSchema.Fields.Single(field => field.Id == "min_tax"), 5);
    deployment.SaveDocument(lord, behavior);
    string backup = Path.Combine(root, ".nephren-backups", "CustomLords", "Sample", Path.GetFileName(behavior));
    Assert(LordDocument.Load(backup).Value("min_tax") == 3, "Behavior backup does not contain the previous version.");
    lord.Set(LordSchema.Fields.Single(field => field.Id == "min_tax"), 6);
    File.WriteAllText(behavior, SampleLord(9).ToJson());
    Expect<IOException>(() => deployment.SaveDocument(lord, behavior));
    Assert(lord.IsDirty && LordDocument.Load(behavior).Value("min_tax") == 9, "External behavior changes or in-memory edits were lost.");

    deployment.SaveMediaText("Sample", "NICKNAME1 = \"Original\"\n");
    string original = deployment.ReadMediaText("Sample");
    string edited = CustomLordMedia.SetText(original, "TAUNT1", "Updated");
    deployment.SaveMediaText("Sample", edited, original);
    backup = Path.Combine(root, ".nephren-backups", "CustomMedia", "Sample", "text.txt");
    Assert(File.ReadAllText(backup) == original, "Media text backup does not contain the original data.");
    Expect<IOException>(() => deployment.SaveMediaText("Sample", original, original));
    Assert(deployment.ReadMediaText("Sample") == edited, "An outdated media edit replaced newer text.");
}

static void CheckDocuments(string root)
{
    var lord = SampleLord();
    lord.Set(LordSchema.Fields.Single(field => field.Id == "min_tax"), 5);
    lord.Save(Path.Combine(root, "draft.lordjson"));
    Assert(JsonNode.Parse(LordDocument.Load(lord.FilePath!).ToJson())?["lord"]?["future_field"]?.GetValue<string>() == "keep me",
        "Editing a known field removed an unknown field.");

    var steps = new[] { new CastleStep(61, [5544], false) }.Concat(Enumerable.Range(0, 50)
        .Select(index => new CastleStep(25, [110 + index], index < CastleDocument.MaxPauses)));
    var castle = CastleDocument.Create(100, steps, []);
    Assert(castle.ToGameData().SequenceEqual(CastleDocument.Parse(castle.ToJson()).ToGameData()), "Castle game data changed after reopening it.");
    Expect<InvalidDataException>(() => castle.SetPause(castle.Steps.Count - 1, true));
}

static void CheckIndustryPreview(string root)
{
    var lord = SampleLord();
    SetLordValues(lord, ("extract_stone_ratio", 25, null), ("max_quarries", 0, null),
        ("extract_iron_ratio", 6, null), ("max_mines", 2, null), ("extract_pitch_ratio", 0, null),
        ("max_farms", 17, null), ("people_to_farm_ratio", 4, null), ("farm_types", 32, 0), ("farm_types", 30, 2));
    SetLordValues(lord, ("extract_wood_ratio", 10, null), ("max_woodcutters", 0, null));
    string original = lord.ToJson();
    var report = IndustryAnalysis.Analyze(lord);
    Assert(report.Previews[0].Summary.Contains("10") && report.Previews[0].Detail.Contains("地图木材") && report.Previews[0].Detail.Contains("上限 0"), "Wood preview omitted its first-build exception or map constraint.");
    Assert(lord.ToJson() == original, "Industry preview mutated input data.");
    Assert(report.Previews.Count == 5, "The AIC-only report should cover all five industries.");
    Assert(report.Previews[1].Summary.Contains("16") && report.Previews[1].Detail.Contains("上限 0"), "Quarry first-build exception was lost.");
    Assert(report.Previews[2].Summary.Contains("6") && report.Previews[2].Detail.Contains("上限 2"), "Iron preview omitted the cap or threshold.");
    Assert(report.Previews[3].Summary == "已停建", "An explicit zero should disable pitch extraction.");
    Assert(report.Previews[4].Summary == "循环 · 苹果园" && report.Issues.Single().Path == "lord.farm_types[1]", "The farm rotation did not wrap at the first empty slot.");
    Assert(report.Previews[4].Detail.Contains("三类合计") && report.Previews[4].HopsDetail?.Contains("5 座") == true, "Hops should have a separate, rounded-up threshold.");

    SetLordValues(lord, ("farm_types", 0, 0));
    report = IndustryAnalysis.Analyze(lord);
    Assert(report.Previews[4].Summary.Contains("已停建") && report.Issues.Single().Path == "lord.farm_types[0]", "Empty first slot should stop the rotation.");
    SetLordValues(lord, ("farm_types", 31, 0), ("farm_types", 0, 2), ("max_farms", 0, null));
    report = IndustryAnalysis.Analyze(lord);
    Assert(report.Previews[4].Summary == "循环 · 啤酒花农场" && report.Previews[4].HopsDetail?.Contains("3 座") == true &&
        report.Previews[4].HopsDetail?.Contains("单种啤酒花时仍可能") == true, "Hops-only plans should retain the cycle and threshold exception.");
    SetLordValues(lord, ("farm_types", 999, 0), ("farm_types", 30, 1));
    report = IndustryAnalysis.Analyze(lord, CastleDocument.New());
    Assert(report.Previews[4].Summary.Contains("未知类型") && report.Issues.Count == 0, "Unknown farm values should not activate unverified supply advice.");
}

static void CheckIndustrySupply(string root)
{
    var lord = SampleLord();
    SetLordValues(lord, ("farm_types", 30, 0), ("farm_types", 31, 1), ("extract_pitch_ratio", 0, null),
        ("sell_all", 7, 2), ("sell_all", 6, 4), ("sell_all", 9, 6), ("sell_all", 10, 8), ("sell_all", 3, 9), ("sell_all", 14, 10));
    var keep = new CastleStep(61, [5544], false);
    var pitch = new CastleStep(99, [7373], false);
    var incomplete = CastleDocument.Create(100, [keep, pitch], []);
    var paths = IndustryAnalysis.Analyze(lord, incomplete).Issues.Select(issue => issue.Path).ToHashSet();
    Assert(paths.SetEquals(["tools[74]", "tools[75]", "tools[76]", "tools[92]", "frames[1]", "lord.sell_all[2]"]),
        "Missing processing buildings, pitch supply, or conditional sale hints did not point to the correct place.");

    var complete = CastleDocument.Create(100, [keep, pitch, new(74, [1121], false), new(75, [1131], false),
        new(76, [1141], false), new(92, [1151], false), new(84, [1161], false)], []);
    paths = IndustryAnalysis.Analyze(lord, complete).Issues.Select(issue => issue.Path).ToHashSet();
    Assert(paths.SetEquals(["frames[1]", "lord.sell_all[2]", "lord.sell_all[4]", "lord.sell_all[6]", "lord.sell_all[8]", "lord.sell_all[9]", "lord.sell_all[10]"]),
        "Complete processing chains should still flag actual supply conflicts at the matching sale slots.");

    SetLordValues(lord, ("extract_pitch_ratio", 12, null), ("sell_all", 0, 2), ("sell_all", 0, 4), ("sell_all", 0, 6),
        ("sell_all", 0, 8), ("sell_all", 0, 9), ("sell_all", 0, 10));
    string behaviorPath = Path.Combine(root, "plan.lordjson"), castlePath = Path.Combine(root, "plan.aivjson");
    lord.Save(behaviorPath);
    complete.Save(castlePath);
    byte[] savedLord = File.ReadAllBytes(behaviorPath), savedCastle = File.ReadAllBytes(castlePath);
    Assert(IndustryAnalysis.Analyze(lord, complete).Issues.Count == 0, "A complete supply chain should have no industry warnings.");
    SetLordValues(lord, ("farm_types", 32, 0));
    Assert(IndustryAnalysis.Analyze(lord, complete).Issues.Single().Path == "lord.farm_types[0]", "The report did not reflect the current draft crop mix.");
    Assert(lord.IsDirty && savedLord.SequenceEqual(File.ReadAllBytes(behaviorPath)) && savedCastle.SequenceEqual(File.ReadAllBytes(castlePath)),
        "Industry analysis should leave the open document and files intact.");
}

static void SetLordValues(LordDocument lord, params (string Field, int Value, int? Slot)[] edits) =>
    lord.SetEdits(edits.Select(edit => (LordSchema.Fields.Single(field => field.Id == edit.Field), edit.Slot, (int?)edit.Value)));

static void CheckBundledDemo(string root)
{
    string samples = Path.Combine(AppContext.BaseDirectory, "Samples");
    var lord = LordDocument.Load(Path.Combine(samples, "IndustryDemo.lordjson"));
    var castle = CastleDocument.Load(Path.Combine(samples, "IndustryDemo.aivjson"));
    Assert(lord.Validate().Concat(castle.Validate()).All(issue => issue.Severity != DocumentSeverity.Error), "The bundled demo should open and export offline.");
    var warnings = IndustryAnalysis.Analyze(lord, castle).Issues.Select(issue => issue.Path).ToHashSet();
    Assert(warnings.IsSupersetOf(["lord.farm_types[1]", "tools[75]", "frames[1]", "lord.sell_all[0]"]),
        "The bundled demo should show the documented farm, bakery and pitch warnings.");
    var deployment = new LordDeployment(root);
    string installed = deployment.Deploy(new DeploymentRequest("Industry Demo", true, lord, castle, "IndustryDemo"));
    Assert(Directory.GetFiles(installed).Length == 2, "The bundled demo did not export both files.");
}

static LordDocument SampleLord(int tax = 0)
{
    var fields = new JsonObject { ["min_tax"] = tax, ["future_field"] = "keep me" };
    foreach (var field in LordSchema.Fields.Where(field => field.Length > 0))
        fields[field.Id] = new JsonArray(Enumerable.Range(0, field.Length).Select(_ => (JsonNode?)JsonValue.Create(0)).ToArray());
    return LordDocument.Parse(new JsonObject { ["lord"] = fields }.ToJsonString());
}

static void StageInterruptedWrite(string root, byte[] behavior)
{
    // Model stopping immediately after the first rename into an existing destination.
    byte[] castle = Encoding.UTF8.GetBytes(CastleDocument.New().ToJson());
    string pending = CreatePublicationJournal(root, "ExtendedLords/Rat", false, new() { ["plan.lordjson"] = behavior, ["plan.aivjson"] = castle });
    string staged = Directory.CreateDirectory(Path.Combine(pending, "0")).FullName;
    File.WriteAllBytes(Path.Combine(staged, "plan.aivjson"), castle);
}

static string CreatePublicationJournal(string root, string relativePath, bool isNew, Dictionary<string, byte[]> files)
{
    string pending = Directory.CreateDirectory(Path.Combine(root, ".nephren-pending")).FullName;
    File.WriteAllText(Path.Combine(pending, "nephren"), "");
    var journal = new[] { new
    {
        RelativePath = relativePath,
        IsNew = isNew,
        Hashes = files.ToDictionary(file => file.Key, file => Convert.ToHexString(SHA256.HashData(file.Value)))
    } };
    File.WriteAllText(Path.Combine(pending, "publication.json"), JsonSerializer.Serialize(journal));
    return pending;
}

static byte[] TransparentAvatar() => Convert.FromBase64String(
    "iVBORw0KGgoAAAANSUhEUgAAAJAAAACQCAYAAADnRuK4AAAAZ0lEQVR42u3BMQEAAADCoPVP7WkJoAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA4AZEnwABe4vReQAAAABJRU5ErkJggg==");

static void Assert(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

static T Expect<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T error) { return error; }
    throw new InvalidOperationException($"Expected {typeof(T).Name}.");
}
