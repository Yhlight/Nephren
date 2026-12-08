using System.Collections;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Nephren.Core;
using Nephren.Desktop;

internal static partial class DesktopRegression
{
    private const BindingFlags Hidden = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    private static object? Field(object target, string name) => target.GetType().GetField(name, Hidden) is { } field
        ? field.GetValue(target) : target.GetType().GetProperty(name, Hidden)!.GetValue(target);
    private static object? Call(object target, string name, params object?[] arguments)
    {
        try { return target.GetType().GetMethod(name, Hidden)!.Invoke(target, arguments); }
        catch (TargetInvocationException error) when (error.InnerException is not null) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException).Throw(); throw; }
    }
    private static void Assert(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

    [STAThread]
    public static void Main(string[] args)
    {
        Console.OutputEncoding=System.Text.Encoding.UTF8;
        if(args is ["--measure-workbench",string performanceOutput]) { MeasureWorkbench(performanceOutput);return; }
        if(args is ["--measure-workbench-probe",string probeDirectory]) { MeasureWorkbench(probeDirectory,skipSoak:true);return; }
        if(args is ["--measure-workbench-case",string caseOutput,string fileCount]) { MeasureWorkbenchCase(caseOutput,int.Parse(fileCount));return; }
        if(args is ["--measure-workbench-case",string probeOutput,string probeCount,"--skip-soak"]) { MeasureWorkbenchCase(probeOutput,int.Parse(probeCount),skipSoak:true);return; }
        if (args is ["--workbench-crash", string crashRoot]) { Recovery04CrashWriter(crashRoot); return; }
        if(args is ["--documents-resume-crash",string resumeRoot]) { Documents06ResumeWriter(resumeRoot); return; }
        if (args is ["--package", string directory, string commit, string version, .. var packageOptions])
        {
            string? scenario = null, evidence = null, failStage = null; int repeat = 1;
            for (int index = 0; index < packageOptions.Length; index += 2)
            {
                if (index + 1 >= packageOptions.Length) throw new ArgumentException("Package options require values.");
                switch (packageOptions[index])
                {
                    case "--scenario": scenario = packageOptions[index + 1]; break;
                    case "--repeat": repeat = int.Parse(packageOptions[index + 1]); break;
                    case "--evidence": evidence = packageOptions[index + 1]; break;
                    case "--fail-stage": failStage = packageOptions[index + 1]; break;
                    default: throw new ArgumentException("Unknown package option: " + packageOptions[index]);
                }
            }
            PackageSmoke.Run(directory, commit, version, scenario, repeat, evidence, failStage);
            return;
        }
        if (args is ["--native-templates", string nativeOutput])
        {
            NativeTemplateCheck(nativeOutput);
            return;
        }
        if (args is ["--workspace-baseline", string baselineReport])
        {
            RunWorkspaceBaseline(baselineReport);
            return;
        }
        string? filter=args is ["--filter",string query] ? query : null;
        if (args.Length != 0 && filter is null) throw new ArgumentException("Use --package <directory> <commit> <version>, --native-templates <output>, --workspace-baseline <report>, --filter <name>, or no arguments for all checks.");
        string theme = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestTheme.xaml")).Replace("x:Class=\"Nephren.Desktop.App\"", "");
        var app = (Application)XamlReader.Parse(theme);
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        int selectedChecks=0;
        foreach (var test in new (string Name, Action<MainWindow, LordWorkspaceSession, string> Run)[]
                 { ("P1 shared headers wrap across pages and scaled windows while readonly text stays selectable",Polish12Layout),
                   ("P1 unchanged inactive inputs reuse durable checkpoints while changed failed and forced checkpoints verify storage",Polish12Checkpoint),
                   ("P1 library activation reuses scans and portraits and preserves explicit refresh and source conflict checks",Polish12Library),
                   ("P1 media commands isolate owners reject reentry and changed or closed targets and retry atomically",Polish12Media),
                   ("Documents06 standalone tabs isolate invalid buffers saves duplicates and closing",Documents06Isolation),
                   ("P0 editor history whole-media undo redo retains raw subtitles later fields hidden drafts and backup",Editor11Apply),
                   ("P0 editor history speech clear undo redo survives invalid input and owner switching",Editor11Clear),
                   ("P0 editor history merges only changed entries and protects unreadable input",Editor11Merge),
                   ("P0 editor history failed undo retains bound editors and retries once with later input",Editor11Failure),
                   ("P0 editor history background undo retains inactive owner inputs without changing its peer",Editor11Background),
                   ("Media10 whole-lord apply confirms scope replaces pending subtitles and undoes staged media",Media10Apply),
                   ("Media10 clear speech cancels removes only audio and saves with one undo",Media10Clear),
                   ("Media09 originals audition without copying and apply or reuse one event with undo and explicit save",Media09Reuse),
                   ("Media09 voice source view and staged writes stay with the owning work",Media09Ownership),
                   ("Media09 failed original decoding stays atomic and retry restores availability",Media09Failure),
                   ("Media09 speech cards and original controls fit wide compact and scaled workspaces",Media09Layout),
                   ("Lifecycle08 creation failure and racing target retain leases and unrelated drafts",Lifecycle08Creation),
                   ("Lifecycle08 recovery decisions preserve unreadable evidence without installing or activating",Lifecycle08Recovery),
                   ("Lifecycle08 partial resume isolates rejected raw input and releases its lease unchanged",Lifecycle08Resume),
                   ("Lifecycle08 storage previews independent caches and protects active raw drafts",Lifecycle08Storage),
                   ("Preview07 popup reuse return cancel and staging preserve forms and sources",Preview07Lifecycle),
                   ("Preview07 late failure and retry follow only the current creation castle",Preview07Async),
                   ("Preview07 fullscreen modal compact layout and exit retain the owning form",Preview07Presentation),
                   ("Workbench07 typed navigation returns to the correct readonly or editable context",Workbench07Navigation),
                   ("Workbench07 close decisions and mixed batch failures cancellation retain ownership",Workbench07Commands),
                   ("Documents06 save all and external conflicts stay bound to each document",Documents06SaveAll),
                   ("Documents06 detached windows retain independent file ownership",Documents06Detached),
                   ("Documents06 killed process resumes mixed projects documents brushes and history",Documents06Resume),
                   ("Documents06 UI state protects future writers and partial file opening",Documents06StateProtection),
                   ("Documents06 normal exit restores readonly context and external tabs without reinstalling",Documents06NormalResume),
                   ("Templates04 browsing behavior and castles retains invalid work drafts without source writes", Templates04Browsing),
                   ("Creation04 draft tabs preserve form portraits existing input and cancel without installation",Creation04Cancel),
                   ("Creation04 creates independent staged work and preserves avatar and blueprint metadata",Creation04Staging),
                   ("Creation04 late and failed reads never replace current previews or install files",Creation04Late),
                   ("Creation04 siege menus preserve labelled legacy values without offering tower engines",Creation04Siege),
                   ("Creation04 portraits castle preview and creation controls fit normal and compact workspaces",Creation04Layout),
                   ("Templates04 explicit copy targets a work and never mutates the original snapshot", Templates04Copy),
                   ("Templates04 built-in identity and default availability agree across views", Templates04Identity),
                   ("Templates04 failures are distinct from missing behavior and retry reads again", Templates04Failure),
                   ("Templates04 late and closed reads cannot replace the current preview", Templates04LateResults),
                   ("Templates04 source tabs navigate and close without saving unrelated work", Templates04Tabs),
                   ("Templates04 inherited default behavior opens readonly without creating a document", Templates04Inherited),
                   ("Templates04 native extension copies stay staged until explicit saving", Templates04Extension),
                   ("Templates04 cancelling standalone replacement retains independent file drafts", Templates04Standalone),
                   ("Templates04 original and editable works share pages with complete readonly boundaries", Templates04SharedPages),
                   ("Templates04 readonly layouts and workspace information preferences remain usable", Templates04Layout),
                   ("Recovery04 killed process restores two independent works with raw inputs and undo redo", Recovery04Crash),
                   ("Recovery04 inventory backup and storage include every open work", Recovery04OpenInventory),
                   ("Recovery04 inactive external conflicts preserve drafts and independent peer saving", Recovery04External),
                   ("Recovery04 failed close repeated reopening and renamed recovery retain ownership", Recovery04Lifecycle),
                   ("Workspace04 manager separates activation ownership duplicate paths and closing", Workspace04Manager),
                   ("Workspace04 switching preserves invalid fields brush drafts views and independent saves", Workspace04Switching),
                   ("Workspace04 initial opening honors both requested pages", Workspace04Navigation),
                   ("Workspace04 background saving stays bound to A while B remains editable", Workspace04Background),
                   ("Workspace04 save all preserves failed drafts continues peers and does not activate them", Workspace04SaveAll),
                   ("Workspace04 save all retains inactive media and cancellation stops unstarted works", Workspace04MediaAndCancellation),
                   ("Workspace04 detached save undo and docking retain ownership across works", Workspace04Detached),
                   ("Workspace04 detached files remain pinned within the same work", Workspace04DetachedFiles),
                   ("Workspace04 duplicate opening rename and clean close preserve other work", Workspace04RenameClose),
                   ("Workspace04 close and exit cancellation preserve all owners and discard only one", Workspace04CloseCancellation),
                   ("Workspace04 failed checkpoint retains memory across switching and retries durably", Workspace04CheckpointFailure),
                   ("Workspace04 project tabs retain reachable commands in normal and compact layouts", Workspace04Layout),
                   ("Population statistics follow progress selection stages and detached windows", PopulationStatistics),
                   ("Tool palettes drag dock float filter and cancel without changing blueprint history", ToolPaletteInteractions),
                   ("Tool palettes retain reachable layouts across resize DPI focus and detached hosts", ToolPaletteLayout),
                   ("Tool palettes resize by total pointer movement with fixed origins in both hosts", ToolPaletteResizeTracking),
                   ("Tool palettes keep return and collapse buttons reachable at small sizes in both hosts", ToolPaletteReturnAtSmallSizes),
                   ("Retired horizontal arrangement migrates preferences and preserves stage metadata", RetiredArrangement),
                   ("Construction right click cancels tools and drafts in both hosts", ConstructionRightCancel),
                   ("Behavior preset UI reviews applies undoes and batches other lords", BehaviorPresetUi),
                   ("Cold loading formats only visible badges and retains exact metrics", ColdNumberMetrics),
                   ("Creation arrays and object groups preview save and undo as one operation", CreationArraysAndGroups),
                   ("Creation guides snap mirror and reuse geometry", CreationGuidesAndSymmetry),
                   ("Creation command bindings preserve scope text input and detached routing", CreationCommands),
                   ("Blueprint review palette fits narrow panes and four DPI scales in both hosts", BlueprintReviewLayout),
                   ("Blueprint review comparison preserves editing state and follows save undo and metadata", BlueprintReviewComparison),
                   ("Blueprint review cost details retain fractional unknown and zero prices in compact layouts", BlueprintReviewCostDetails),
                   ("Blueprint review grouped playback keeps the cursor visible with bounded realized rows", BlueprintReviewTimelineFollow),
                   ("Context scope canvas separates objects empty space markers local cells and drafts", ContextScopeCanvas),
                   ("Context scope lists distinguish steps markers stages bookmarks and blank rows", ContextScopeLists),
                   ("Context scope file and lord menus reject stale targets and limit file recovery", ContextScopeFiles),
                   ("Feature guide searches examples filters categories and fits compact windows", FeatureGuideInteraction),
                   ("Blueprint inspector tabs keep fixed positions across selection resize and detach", BlueprintInspectorTabPositions),
                   ("Preview9 local cell gestures preview, recover, detach and undo atomically", BlueprintLocalEditing),
                   ("Preview9 stage filters and bookmarks preserve selection and editing anchors", BlueprintStageInteraction),
                   ("Preview9 stage PNGs isolate cumulative content and compact panels remain reachable", BlueprintStageImages),
                   ("Media workspace without active behavior", MediaOnly), ("All edits stage then save together", SaveAll),
                   ("Multiple files retain pending input", MultipleFiles), ("Invalid input survives category changes", InvalidInput),
                   ("New blueprints and refresh synchronize", BlueprintRefresh), ("Rename and undo synchronize bindings", RenameAndUndo),
                   ("Pending edits enable unified undo", PendingUndo), ("Comparison survives snapshots and file switching", Comparison),
                   ("Raw input survives crash recovery", CrashDraft), ("Brush drafts survive switching and reject collisions", BrushDraft),
                   ("Compact workspace keeps primary commands reachable", CompactLayout), ("Asset restoration retains pending fields and titles", RestoreWithDrafts),
                   ("Refresh synchronizes external files and protects drafts", ExternalRefresh),
                   ("Recovery browsing preserves the active workspace", RecoveryBrowsing),
                   ("Recovery uses inline naming and stages the result", InlineRecovery),
                   ("Workspace information stays retired and paths remain available in overview", RetiredWorkspaceHeader),
                   ("Detached blueprint preserves editor state and docks back", DetachedBlueprint),
                   ("Detached commands share workspace save and history", DetachedCommands),
                   ("Detached standalone undo targets the blueprint", DetachedStandalone),
                   ("Workspace confirmation blocks peer editing and closing", ModalPeers),
                   ("Deleted mode keeps aligned controls, spacing and active input", RecoveryCheckbox),
                   ("File context menu exposes and dispatches complete actions", FileContextMenu),
                   ("Custom ground and schematic preview preserve document data", GroundPreview),
                   ("Background save keeps workspace navigation responsive and locks owning editors", BackgroundSave),
                   ("Background failure restores peers and records diagnostics", BackgroundFailure),
                   ("Standard, missing and failed audio conversion preserve source", AudioConversion),
                   ("Standalone background save updates on its owning thread", StandaloneSave),
                   ("Storage settings and cache cleanup retain editor drafts", StorageDrafts),
                   ("Storage history selection and verified file recovery", StorageHistory),
                   ("Blueprint rectangle copy and cross-file paste save as one operation", BlueprintCopyFlow),
                   ("Blueprint collision and paste drafts survive switching and restart", BlueprintPasteDraft),
                   ("Blueprint menus and clipboard failures preserve data and text input", BlueprintCopyMenus),
                   ("Detached blueprint paste confirms, cancels and shares undo", BlueprintPasteDetached),
                   ("Blueprint paste preview and toolbar fit compact layouts", BlueprintPasteLayout),
                   ("Offline starter creates a separate editable project and preserves samples", StarterWorkspace),
                   ("Environment and reviewed diagnostics preserve editor drafts", PublicDiagnosticDrafts),
                   ("Settings diagnosis returns to the relevant repair field", SettingsEnvironmentRepair),
                   ("Public help routes and detached ownership preserve the workspace", PublicHelpRouting),
                   ("Public help tabs and report preview fit compact layouts", PublicHelpLayout),
                   ("Recovery browsing and complete backup preserve field and brush drafts", RecoveryBackupDrafts),
                   ("Backup preview rejects stale targets and stages a restore request", RecoveryBackupPreview),
                   ("Historical document restore refreshes cached files and preserves unrelated inputs", RecoveryHistoricalDocument),
                   ("Imported backups bind raw drafts and preserve unreadable editor buffers", RecoveryImportedDrafts),
                   ("Recovery routes, peer restoration and compact controls remain reachable", RecoveryRoutingLayout),
                   ("Typed configuration migration preserves old files and unknown binding values", ConfigurationMigration),
                   ("Corrupt and future configurations remain visible and protected on exit", ConfigurationProtection),
                   ("Configuration backup and preview preserve raw field and blueprint drafts", ConfigurationDrafts),
                   ("Configuration recovery waits for restart and leaves project saving available", ConfigurationRestore),
                   ("Configuration routes and compact recovery controls remain reachable", ConfigurationLayout),
                   ("Recovery multi-selection dismisses and restores reminders without losing drafts", RecoveryMultiSelect),
                   ("Recovery batch backup and removal preserve active and protected records", RecoveryBatchActions),
                   ("Ignoring existing startup records prevents repeated recovery popups", RecoveryIgnoreOnStartup),
                   ("Compact behavior header retains save and comparison information in tooltips", CompactBehaviorHeader),
                   ("Library opening and dirty refresh retain stable positions and identity", LibraryStableOpening),
                   ("Library moves persist through filters and restart without publishing drafts", LibraryMovePersistence),
                   ("Library position survives rename, save and undo", LibraryRenameOrder),
                   ("Library order backup and output-directory scopes remain independent", LibraryOrderScopes),
                   ("Library opens the first blueprint and remembers valid previous choices", LibraryBlueprintDefault),
                   ("Library routed drag/drop rejects foreign data and rolls back failed persistence", LibraryDragRouting),
                   ("Staging UI retains failed edits, cancels leaving and retries current data", StagingUiRetry),
                   ("Staging detached brush retry saves once without replay", StagingBrushRetry),
                   ("Staging recovery backup retries on the UI thread and saves current data", StagingBackupRetry),
                   ("Capacity rejection preserves raw UI input and unknown data", CapacityUiDraft),
                   ("Recovery spacing visual audit", SpacingVisualAudit),
                   ("Recovery context menus respect clicked rows, multi-selection and protected records", RecoveryContextMenus),
                   ("Behavior sections and every array stay expanded while titles retain their toggle", ExpandedBehaviorFields),
                   ("RC3 portrait brush entries share artwork and dispatch avatar editing", Rc3AvatarBrush),
                   ("RC3 configuration columns, automatic details and empty state stay usable", Rc3ConfigurationList),
                   ("RC3 settings recovery owns its dialog and preserves pending inputs", Rc3SettingsRecovery),
                   ("RC3 recovery targets and shortcut help use concise actionable text", Rc3RecoveryAndHelp),
                   ("Blueprint display shows true hover indices and ignores retired tint settings", BlueprintOrderRendering),
                   ("Blueprint display scales markers and distinguishes occupied ground", BlueprintMarkerScaleAndFootprints),
                   ("Blueprint display navigation and preferences preserve raw document input", BlueprintNavigationAndPreferences),
                   ("Blueprint display controls remain reachable in compact layouts", BlueprintHoverScaleLayout),
                   ("Update UI rejects damaged downloads and stages verified packages without losing drafts", UpdateUiDownload),
                   ("Update UI preserves channel choices and provides reachable settings routes", UpdateUiChannels),
                   ("Blueprint keyboard routes pan without middle-click focus and never nudge implicitly", BlueprintKeyboardFocusRoutes),
                   ("Blueprint keyboard routes work immediately in the detached window", BlueprintDetachedKeyboardRoutes),
                   ("Blueprint rendering keeps construction steps in hover tips without tint work", BlueprintLightweightRendering),
                   ("Blueprint batch sorting and filtered timeline use original step indices", BlueprintTimelineEditing),
                   ("Blueprint transform previews recover, confirm and undo in both windows", BlueprintTransformEditing),
                   ("Blueprint fragment library renders, searches and inserts shared fragments", BlueprintFragmentEditing),
                   ("Blueprint step numbers avoid clutter, preserve artwork and meet render budget", BlueprintStepNumberBudget),
                   ("Updates show translated rate limits and retain verified cached releases", UpdateRateLimitUi),
                   ("Blueprint compact context actions preserve selection and explain insertion", BlueprintContextPolish),
                   ("Blueprint retained scenes reuse hover and pan frames without stale pixels", BlueprintSceneCaching),
                   ("Blueprint pointer transactions default to marquee and reject cell-edge jitter",BlueprintPointerTransactions),
                   ("Blueprint target insertion preserves independent construction anchors",BlueprintTargetInsertion),
                   ("Blueprint quick tools and editor preferences preserve document content",BlueprintQuickToolsPreferences),
                   ("Blueprint stable step layers avoid hover layout rebuilds and match snapshots",BlueprintStableStepLayers),
                   ("Blueprint revision Ctrl drag retains the complete selected group",BlueprintRevisionControlDrag),
                   ("Blueprint revision scaled marker hits agree with painted stacking",BlueprintRevisionScaledHit),
                   ("Blueprint revision focus centers solid occupied bounds without zoom",BlueprintRevisionFocusBounds),
                   ("Blueprint revision target sorting requires a completed click",BlueprintRevisionTargetClicks),
                   ("Blueprint revision Escape cancels drafts before leaving focus mode",BlueprintRevisionEscapePriority),
                   ("Blueprint revision timeline click collapses selection after the drag threshold",BlueprintRevisionTimelineClick),
                   ("Blueprint revision file opening retains tool search and favorite scope",BlueprintRevisionToolScope),
                   ("Blueprint revision stair subtypes and unknown types retain canvas interaction",BlueprintRevisionFallbackTypes),
                   ("Blueprint session selection scopes and locks follow visible paint order",BlueprintSelectionScopes),
                   ("Blueprint session overlap chooser previews and cancels without editing",BlueprintCandidateReview),
                   ("Blueprint session locks survive workspace history and prevent keyboard deletion",BlueprintLockWorkspace),
                   ("Blueprint session playback and pause jumps preserve editing state",BlueprintPlaybackIsolation),
                   ("Blueprint session playback lifecycle and preferences remain independent",BlueprintPlaybackLifecycle),
                   ("Blueprint session batch pauses handle mixed markers and preserve raw input",BlueprintBatchPauses),
                   ("Blueprint session incremental review matches fresh pixels and frozen thumbnails",BlueprintIncrementalReview),
                   ("Blueprint session compact selection controls retain a usable drawing palette",BlueprintCompactSelectionPalette),
                   ("Preview8 PNG export isolates the editor and respects scope and construction progress",BlueprintPreviewExportIsolation),
                   ("Preview8 PNG files preserve pixels and survive locked destination retries",BlueprintPreviewExportFiles),
                   ("Preview8 shortcut pages search and follow main and detached window context",PreviewShortcutPages),
                   ("Preview8 image export and shortcut lookup fit compact windows",PreviewExportShortcutLayout) })
        {
            if(filter is not null && !test.Name.Contains(filter,StringComparison.OrdinalIgnoreCase)) continue;
            selectedChecks++;
            string root = Directory.CreateTempSubdirectory("nephren-desktop-regression-").FullName;
            MainWindow? window = null;
            try
            {
                var deployment = new LordDeployment(Path.Combine(root, "data"));
                var sample = LordDocument.Load(Path.Combine(AppContext.BaseDirectory, "Sample.lordjson"));
                deployment.CreateCustom("Test Lord", sample, CastleDocument.New());
                deployment.SaveMediaText("Test Lord", "NICKNAME1 = \"Original\"\nTAUNT1 = \"Original subtitle\"\n");
                string settings = Path.Combine(root, "settings.json");
                File.WriteAllText(settings, JsonSerializer.Serialize(new { DataDirectory = deployment.DataDirectory, WorkOffline = true, CheckForUpdates = false }));
                window = (MainWindow)Activator.CreateInstance(typeof(MainWindow), Hidden, null, new object?[] { null, settings }, null)!;
                var session = LordWorkspaceSession.Open(deployment.DataDirectory, deployment.Installed().Single(), Path.Combine(root, "workspaces"));
                Call(window, "AdoptWorkspace", session, true);
                test.Run(window, session, root);
                session.Discard();
                Call(window, "ReleaseAllWorkspaces");
                window.Close();
                window = null;
                Console.WriteLine("PASS " + test.Name);
            }
            finally
            {
                if (window is not null)
                {
                    if (Field(window, "workspace") is LordWorkspaceSession session) session.Discard();
                    Call(window, "ReleaseAllWorkspaces");
                    window.Close();
                }
                // Only the absolute, newly created fixture directory is removed.
                if (Path.GetFileName(root).StartsWith("nephren-desktop-regression-", StringComparison.Ordinal)) Directory.Delete(root, true);
            }
        }
        Assert(selectedChecks > 0,"No desktop checks matched the filter.");
        app.Shutdown();
    }

    private static TextBox HpInput(MainWindow window)
    {
        var editor = Field(window, "LordPane")!;
        Call(editor, "Locate", "lord.lord_hps_percent");
        foreach (object input in (IEnumerable)Field(editor, "inputs")!)
        {
            var field = (LordField)input.GetType().GetProperty("Field")!.GetValue(input)!;
            if (field.Id == "lord_hps_percent") return (TextBox)input.GetType().GetProperty("Control")!.GetValue(input)!;
        }
        throw new InvalidOperationException("HP input missing");
    }

    private static void MediaOnly(MainWindow window, LordWorkspaceSession session, string root)
    {
        string second = session.AddDocument(LordDocument.Load(Path.Combine(AppContext.BaseDirectory, "Sample.lordjson")), "Other");
        Call(window, "SetLord", null, null, null, null, false);
        Call(window, "UpdateLordProfile");
        var editor = Field(window, "LordPane")!;
        Call(editor, "OpenMedia");
        Assert(((TextBlock)Field(editor, "CategoryTitle")!).Text == "语音与媒体", "Media depended on selecting a behavior.");
        Assert(((FrameworkElement)Field(editor, "MediaPane")!).Visibility == Visibility.Visible, "Media panel unavailable.");
        Assert(File.Exists(second), "Second behavior missing");
    }

    private static void SaveAll(MainWindow window, LordWorkspaceSession session, string root)
    {
        HpInput(window).Text = "150";
        var editor = Field(window, "LordPane")!;
        object titles = Field(editor, "titles")!;
        object primary = titles.GetType().GetProperty("Primary")!.GetValue(titles)!;
        primary.GetType().GetProperty("Text")!.SetValue(primary, "Staged title");
        Assert(((TextBlock)Field(window, "WorkspaceTitle")!).Text.Contains('●'), "Pending title/input did not mark the workspace dirty.");
        string original = Path.Combine(session.TargetDirectory, "行为配置.lordjson");
        Assert(LordDocument.Load(original).Value("lord_hps_percent") == 100, "Typing changed source data.");
        Assert((bool)Call(window, "SaveWorkspace")!, "Save All canceled unexpectedly.");
        Assert(LordDocument.Load(original).Value("lord_hps_percent") == 150, "Save All missed pending fields.");
        Assert(new LordDeployment(session.DataDirectory).ReadMediaText(session.Name).Contains("Staged title"), "Save All missed pending title.");
        Assert(!session.IsDirty, "Saved workspace stayed dirty.");
    }

    private static void MultipleFiles(MainWindow window, LordWorkspaceSession session, string root)
    {
        string first = Path.Combine(session.Owner.Directory, "行为配置.lordjson");
        string second = session.AddDocument(LordDocument.Load(Path.Combine(AppContext.BaseDirectory, "Sample.lordjson")), "Other");
        HpInput(window).Text = "130";
        Call(window, "OpenWorkspaceFile", second);
        HpInput(window).Text = "170";
        Call(window, "OpenWorkspaceFile", first);
        Assert(HpInput(window).Text == "130", "Switching files discarded pending fields.");
        Assert((bool)Call(window, "SaveWorkspace")!, "Save All failed.");
        Assert(LordDocument.Load(Path.Combine(session.TargetDirectory, "行为配置.lordjson")).Value("lord_hps_percent") == 130 &&
            LordDocument.Load(Path.Combine(session.TargetDirectory, "Other.lordjson")).Value("lord_hps_percent") == 170, "Save All missed a non-active file.");
    }

    private static void InvalidInput(MainWindow window, LordWorkspaceSession session, string root)
    {
        HpInput(window).Text = "invalid";
        var editor = Field(window, "LordPane")!;
        var categories = (ListBox)Field(editor, "CategoryList")!;
        categories.SelectedIndex = 2;
        Assert(HpInput(window).Text == "invalid", "Category navigation lost invalid input.");
        Call(editor, "OpenMedia");
        Assert(((FrameworkElement)Field(editor, "MediaPane")!).Visibility == Visibility.Visible, "Invalid behavior input blocked unrelated media management.");
        try { Call(window, "SaveWorkspace"); throw new InvalidOperationException("Invalid input was saved."); }
        catch (FormatException) { }
        Assert(LordDocument.Load(Path.Combine(session.TargetDirectory, "行为配置.lordjson")).Value("lord_hps_percent") == 100, "Invalid input changed source data.");
    }

    private static void BlueprintRefresh(MainWindow window, LordWorkspaceSession session, string root)
    {
        Call(window, "NewCastleClick", null, EventArgs.Empty);
        string draft = Path.Combine(session.Owner.Directory, "新蓝图.aivjson");
        Assert(File.Exists(draft) && !File.Exists(Path.Combine(session.TargetDirectory, "新蓝图.aivjson")), "New blueprint was not staged.");
        var files = (ListBox)Field(window, "LibraryFiles")!;
        Assert(files.Items.Cast<object>().Any(file => file.ToString()!.Contains("新蓝图")), "New blueprint missing from the live file list.");
        Call(window, "SaveWorkspace");
        Call(window, "RefreshLibrary");
        Assert(File.Exists(Path.Combine(session.TargetDirectory, "新蓝图.aivjson")) && files.Items.Cast<object>().Any(file => file.ToString()!.Contains("新蓝图")), "Save or refresh lost the blueprint list entry.");
    }

    private static void RenameAndUndo(MainWindow window, LordWorkspaceSession session, string root)
    {
        string path = Path.Combine(session.Owner.Directory, "行为配置.lordjson");
        session.RenameFile(path, "Renamed");
        Assert(((LordDocument)Field(window, "lord")!).FilePath!.EndsWith("Renamed.lordjson"), "File rename did not rebind the active editor.");
        session.Rename("Renamed Lord");
        Assert(((TextBlock)Field(window, "WorkspaceTitle")!).Text.Contains("Renamed Lord"), "Lord rename did not update the title.");
        Call(window, "Undo");
        Assert(session.Name == "Test Lord" && Directory.Exists(session.TargetDirectory), "Undo mutated the original lord directory.");
        Call(window, "RedoWorkspace");
        Assert(session.Name == "Renamed Lord", "Workspace redo failed.");
    }

    private static void PendingUndo(MainWindow window, LordWorkspaceSession session, string root)
    {
        HpInput(window).Text = "145";
        Assert(((Button)Field(window, "UndoButton")!).IsEnabled, "Pending input left Undo disabled.");
        Call(window, "Undo");
        Assert(HpInput(window).Text == "100" && !session.IsDirty, "Undo did not return to the saved value.");
        Call(window, "RedoWorkspace");
        Assert(HpInput(window).Text == "145" && session.IsDirty, "Redo lost the applied pending value.");
    }

    private static void Comparison(MainWindow window, LordWorkspaceSession session, string root)
    {
        string first = session.Resolve("lord/行为配置.lordjson");
        string second = session.AddDocument(LordDocument.Load(first), "Other");
        HpInput(window).Text = "160";
        Call(window, "PrepareWorkspaceSnapshot");
        var editor = Field(window, "LordPane")!;
        Assert(((LordDocument)Field(editor, "comparison")!).Value("lord_hps_percent") == 100, "Preparing a snapshot replaced the comparison baseline.");
        Call(window, "OpenWorkspaceFile", second);
        Call(window, "OpenWorkspaceFile", first);
        Assert(((LordDocument)Field(editor, "comparison")!).Value("lord_hps_percent") == 100, "File switching reset the comparison baseline.");
        Call(window, "SaveWorkspace");
        Assert(((LordDocument)Field(editor, "comparison")!).Value("lord_hps_percent") == 160, "Save did not advance the saved comparison baseline.");
    }

    private static void CrashDraft(MainWindow window, LordWorkspaceSession session, string root)
    {
        HpInput(window).Text = "invalid pending";
        Call(window, "StoreEditorDrafts");
        string cache = session.CacheDirectory;
        Call(window, "ReleaseWorkspace");
        var restored = LordWorkspaceSession.Recover(cache);
        Call(window, "AdoptWorkspace", restored, true);
        Assert(HpInput(window).Text == "invalid pending", "Recovery dropped raw input.");
        Assert(LordDocument.Load(Path.Combine(restored.TargetDirectory, "行为配置.lordjson")).Value("lord_hps_percent") == 100, "Restoring a draft installed it automatically.");
        restored.Discard();
    }

    private static void BrushDraft(MainWindow window, LordWorkspaceSession session, string root)
    {
        var editor = Field(window, "CastlePane")!;
        string first = session.Resolve("lord/城堡蓝图.aivjson");
        string other = session.AddDocument(CastleDocument.New(), "Other castle");
        Call(editor, "RestoreDraft", """{"Brush":{"Type":25,"Steps":[{"Type":25,"Offsets":[2020,2021],"Pause":false}]},"Index":0,"Delay":null}""");
        Call(window, "OpenWorkspaceFile", other);
        Call(window, "OpenWorkspaceFile", first);
        Assert((bool)editor.GetType().GetProperty("HasBrushDraft", Hidden)!.GetValue(editor)!, "File switch lost the staged brush.");
        Call(editor, "CommitBrushDraft");
        Assert(((CastleDocument)Field(window, "castle")!).Steps.Count == 2, "Brush did not commit into the current document.");
        Call(window, "Undo");
        Assert(((CastleDocument)Field(window, "castle")!).Steps.Count == 1, "Workspace undo missed the brush commit.");
        Call(editor, "RestoreDraft", """{"Brush":{"Type":25,"Steps":[{"Type":25,"Offsets":[5544],"Pause":false}]},"Index":0,"Delay":null}""");
        try { Call(editor, "CommitBrushDraft"); throw new InvalidOperationException("Colliding brush committed."); }
        catch (InvalidDataException) { }
        Assert((bool)editor.GetType().GetProperty("HasBrushDraft", Hidden)!.GetValue(editor)!, "Failed brush commit lost the draft.");
        Call(editor, "CancelWorkspaceDraft");
    }

    private static void CompactLayout(MainWindow window, LordWorkspaceSession session, string root)
    {
        window.Width = 760;
        window.Height = 520;
        var content = (FrameworkElement)window.Content;
        content.Measure(new Size(760, 520));
        content.Arrange(new Rect(0, 0, 760, 520));
        content.UpdateLayout();
        foreach (string name in new[] { "OpenButton", "SaveButton", "SaveAsButton", "DeployButton", "UndoButton", "RedoButton", "ReviewToggle" })
        {
            var control = (FrameworkElement)Field(window, name)!;
            Point point = control.TranslatePoint(new Point(0, 0), content);
            Assert(control.ActualWidth > 0 && point.X >= 0 && point.X + control.ActualWidth <= 760, $"{name} is clipped in compact layout ({point.X}, {control.ActualWidth}).");
        }
    }

    private static void RestoreWithDrafts(MainWindow window, LordWorkspaceSession session, string root)
    {
        HpInput(window).Text = "140";
        var editor = Field(window, "LordPane")!;
        object primary = Field(editor, "titles")!.GetType().GetProperty("Primary")!.GetValue(Field(editor, "titles"))!;
        primary.GetType().GetProperty("Text")!.SetValue(primary, "Pending title");
        session.RestoreFile(session.Baseline.Single(file => file.Path == "media/text.txt").Id);
        Assert(HpInput(window).Text == "140", "Restoring an asset discarded pending fields.");
        Call(window, "SaveWorkspace");
        Assert(new LordDeployment(session.DataDirectory).ReadMediaText(session.Name).Contains("Pending title"), "Restoring an asset discarded pending titles.");
    }

    private static void ExternalRefresh(MainWindow window, LordWorkspaceSession session, string root)
    {
        string external = Path.Combine(session.TargetDirectory, "external.aivjson");
        File.Copy(Path.Combine(session.TargetDirectory, "城堡蓝图.aivjson"), external);
        Call(window, "RefreshWorkspaceLibrary");
        var refreshed = (LordWorkspaceSession)Field(window, "workspace")!;
        Assert(refreshed.Snapshot.Files.Any(file => file.Path == "lord/external.aivjson"), "Clean refresh did not load the external file.");
        HpInput(window).Text = "155";
        File.Delete(external);
        Call(window, "RefreshWorkspaceLibrary");
        Assert(ReferenceEquals(refreshed, Field(window, "workspace")) && HpInput(window).Text == "155", "Refresh replaced pending input with external data.");
        Assert(((TextBlock)Field(window, "Status")!).Text.Contains("外部更改"), "External conflict was not explained.");
        refreshed.Discard();
    }

    private static void SeedArchive(LordWorkspaceSession session, string name)
    {
        var deployment = new LordDeployment(session.DataDirectory);
        deployment.CreateCustom(name, LordDocument.Load(Path.Combine(AppContext.BaseDirectory, "Sample.lordjson")), CastleDocument.New());
        deployment.SaveMediaText(name, "NICKNAME1 = \"Archived title\"\n");
        deployment.ArchiveCustomLord(name);
    }

    private static void RecoveryBrowsing(MainWindow window, LordWorkspaceSession session, string root)
    {
        SeedArchive(session, "Archived Lord");
        var search = (TextBox)Field(window, "LibrarySearch")!;
        search.Text = "Test";
        HpInput(window).Text = "invalid pending";
        object document = Field(window, "lord")!;
        Call(window, "SetRecoveryMode", true);
        Assert(ReferenceEquals(document, Field(window, "lord")) && HpInput(window).Text == "invalid pending", "Recovery browsing replaced the active editor or its input.");
        var list = (ListBox)Field(window, "LibraryList")!;
        Assert(list.Items.Count == 1 && list.Items[0].ToString()!.Contains("Archived Lord"), "Deleted lords did not appear in the library list.");
        search.Text = "No match";
        Assert(list.Items.Count == 0 && !((Button)Field(window, "RestoreSelectedLordButton")!).IsEnabled, "An empty recovery filter left a restore target enabled.");
        Call(window, "SetRecoveryMode", false);
        Assert(search.Text == "Test" && HpInput(window).Text == "invalid pending", "Returning from recovery lost normal search or pending input.");
        Assert(ReferenceEquals(session, Field(window, "workspace")), "Browsing recovery changed the current workspace.");
    }

    private static void InlineRecovery(MainWindow window, LordWorkspaceSession session, string root)
    {
        SeedArchive(session, "Old Lord");
        var deployment = new LordDeployment(session.DataDirectory);
        deployment.CreateCustom("Old Lord", LordDocument.Load(Path.Combine(AppContext.BaseDirectory, "Sample.lordjson")), CastleDocument.New());
        Call(window, "SetRecoveryMode", true);
        var name = (TextBox)Field(window, "RecoveryName")!;
        Assert(!((Button)Field(window, "RestoreSelectedLordButton")!).IsEnabled && ((TextBlock)Field(window, "RecoveryError")!).Text.Contains("同名"), "Recovery did not explain a conflicting name inline.");
        name.Text = "Restored Copy";
        Call(window, "RefreshLibrary");
        Assert(name.Text == "Restored Copy", "Refreshing recovery reset the edited target name.");
        Call(window, "RestoreSelectedLord");
        var restored = (LordWorkspaceSession)Field(window, "workspace")!;
        Assert(restored.Name == "Restored Copy" && restored.IsNew && !(bool)Field(window, "recoveryMode")!, "Recovery did not open the selected record as a new workspace.");
        Assert(!Directory.Exists(restored.TargetDirectory) && Directory.Exists(deployment.Destination("Old Lord", true)), "Recovery installed early or replaced the conflicting lord.");
        Call(window, "SaveWorkspace");
        Assert(deployment.ReadMediaText("Restored Copy").Contains("Archived title"), "Recovery lost archived media text.");
        Assert(deployment.ArchivedCustomLords().Count == 1, "Staged recovery destroyed the archive record.");
    }

    private static void RetiredWorkspaceHeader(MainWindow window, LordWorkspaceSession session, string root)
    {
        ((RadioButton)Field(window, "CastleTab")!).IsChecked = true;
        var content = (FrameworkElement)window.Content;
        void Layout()
        {
            content.Measure(new Size(1200, 760));
            content.Arrange(new Rect(0, 0, 1200, 760));
            content.UpdateLayout();
        }
        Layout();
        double before = ((FrameworkElement)Field(window, "CastleDock")!).ActualHeight;
        Call(window, "SetWorkspaceInfoCollapsed", true);
        Layout();
        Assert(((FrameworkElement)Field(window, "CastleDock")!).ActualHeight == before && ((FrameworkElement)Field(window, "WorkspaceInfo")!).Visibility == Visibility.Collapsed &&
            ((FrameworkElement)Field(window, "WorkspaceInfoToggle")!).Visibility == Visibility.Collapsed, "The retired header or toggle still consumes editor space.");
        Assert(((TextBlock)Field(Field(window, "OverviewPane")!, "Destination")!).Text.Contains(session.TargetDirectory), "Removing the header lost the overview's save path.");
        Call(window, "SaveSettings", null, session.DataDirectory, Field(window, "artworkBindings"), null, true);
        string copiedSettings=Path.Combine(root,"settings-reopened.json");
        File.Copy(Path.Combine(root,"settings.json"),copiedSettings);
        var previousStore = new ConfigurationStore(copiedSettings);
        previousStore.Save(previousStore.Load(), new System.Text.Json.Nodes.JsonObject { ["WorkspaceInfoCollapsed"] = false });
        var reopened = (MainWindow)Activator.CreateInstance(typeof(MainWindow), Hidden, null, new object?[] { null, copiedSettings }, null)!;
        try { Assert(((FrameworkElement)Field(reopened, "WorkspaceInfo")!).Visibility == Visibility.Collapsed && ((FrameworkElement)Field(reopened, "WorkspaceInfoToggle")!).Visibility == Visibility.Collapsed,
            "An old visible-header preference resurrected the retired information bar."); }
        finally { reopened.Close(); }
        Call(window, "SetWorkspaceInfoCollapsed", false);
    }

    private static void DetachedBlueprint(MainWindow window, LordWorkspaceSession session, string root)
    {
        var editor = (CastleEditor)Field(window, "CastlePane")!;
        Call(editor, "RestoreDraft", """{"Brush":{"Type":25,"Steps":[{"Type":25,"Offsets":[2020,2021],"Pause":false}]},"Index":0,"Delay":"110"}""");
        string draft = (string)Call(editor, "CaptureDraft")!;
        object document = Field(window, "castle")!;
        Call(window, "DetachCastle", false);
        var detached = (Window)Field(window, "blueprintWindow")!;
        Assert(detached.Owner is null && detached.ShowInTaskbar, "Detached editor is still owned by the main window.");
        Assert(ReferenceEquals(((ContentControl)Field(detached, "EditorHost")!).Content, editor), "Detaching created a second editor.");
        ((RadioButton)Field(window, "LordTab")!).IsChecked = true;
        Assert(editor.Visibility == Visibility.Visible && (string)Call(editor, "CaptureDraft")! == draft, "Changing main tabs hid the detached editor or lost its draft.");
        Call(detached, "SetFullscreen", true);
        Assert(detached.WindowStyle == WindowStyle.None && detached.WindowState == WindowState.Maximized, "Fullscreen did not remove window chrome.");
        Call(detached, "SetFullscreen", false);
        Assert(detached.WindowStyle != WindowStyle.None, "Leaving fullscreen did not restore window chrome.");
        detached.Close();
        Assert(Field(window, "blueprintWindow") is null && ReferenceEquals(document, Field(window, "castle")), "Closing the detached window closed or replaced the document.");
        Assert(((Grid)Field(window, "CastleDock")!).Children.Contains(editor) && (string)Call(editor, "CaptureDraft")! == draft, "Docking lost the editor or pending draft.");
        Call(editor, "CancelWorkspaceDraft");
    }

    private static void BlueprintCommand(MainWindow window, string name)
    {
        Type type = typeof(MainWindow).Assembly.GetType("Nephren.Desktop.BlueprintCommand")!;
        Call(window, "ExecuteBlueprintCommand", Enum.Parse(type, name));
    }

    private static void DetachedCommands(MainWindow window, LordWorkspaceSession session, string root)
    {
        Call(window, "DetachCastle", false);
        var detachedContent = (FrameworkElement)((Window)Field(window, "blueprintWindow")!).Content;
        detachedContent.Measure(new Size(1200, 800));
        detachedContent.Arrange(new Rect(0, 0, 1200, 800));
        detachedContent.UpdateLayout();
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        ((RadioButton)Field(window, "LordTab")!).IsChecked = true;
        HpInput(window).Text = "150";
        var editor = Field(window, "CastlePane")!;
        var map = (CastleCanvas)Field(editor, "Map")!;
        ((CastleDocument)Field(window, "castle")!).InsertSteps(1, [new(25, [2020], false)]);
        Call(editor, "Navigate", 0);
        var palette = (ListBox)Field(editor, "ToolList")!;
        palette.SelectedItem = palette.Items.Cast<object>().First(item => item.GetType().GetProperty("Tool")!.GetValue(item) is CastleTool { Kind: CastleToolKind.Tiles });
        int? selectedTool = map.Tool?.Id;
        int[] selection = ((IEnumerable<int>)Field(editor, "selection")!).Order().ToArray();
        map.ZoomBy(1.4);
        double zoom = map.Zoom;
        ((TextBox)Field(editor, "PauseDelay")!).Text = "140";
        BlueprintCommand(window, "Save");
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Assert(map.Zoom == zoom, "Saving from the detached window reset canvas zoom.");
        Assert(map.Tool?.Id == selectedTool && ((IEnumerable<int>)Field(editor, "selection")!).Order().SequenceEqual(selection), "Saving from the detached window reset tool or selection.");
        Assert(LordDocument.Load(Path.Combine(session.TargetDirectory, "行为配置.lordjson")).Value("lord_hps_percent") == 150 && CastleDocument.Load(Path.Combine(session.TargetDirectory, "城堡蓝图.aivjson")).PauseDelay == 140, "Detached Save did not commit the shared workspace.");
        BlueprintCommand(window, "Undo");
        Assert(((CastleDocument)Field(window, "castle")!).PauseDelay == 100 && session.IsDirty, "Detached Undo missed the workspace history.");
        BlueprintCommand(window, "Redo");
        Assert(((CastleDocument)Field(window, "castle")!).PauseDelay == 140 && !session.IsDirty, "Detached Redo did not return to the save point.");
        ((Window)Field(window, "blueprintWindow")!).Close();
    }

    private static void DetachedStandalone(MainWindow window, LordWorkspaceSession session, string root)
    {
        Call(window, "ReleaseWorkspace");
        var behavior = LordDocument.Load(Path.Combine(AppContext.BaseDirectory, "Sample.lordjson"));
        behavior.Set(LordSchema.Fields.Single(field => field.Id == "lord_hps_percent"), 190);
        var blueprint = CastleDocument.New();
        Call(window, "SetLord", behavior, null, null, null, true);
        Call(window, "SetCastle", blueprint, null, false, null);
        Call(window, "DetachCastle", false);
        ((TextBox)Field(Field(window, "CastlePane")!, "PauseDelay")!).Text = "120";
        BlueprintCommand(window, "Undo");
        Assert(blueprint.PauseDelay == 100 && behavior.Value("lord_hps_percent") == 190, "Detached standalone Undo targeted the main behavior tab.");
        ((Window)Field(window, "blueprintWindow")!).Close();
        // Clear unsaved standalone fixtures so cleanup never opens a confirmation.
        Call(window, "SetLord", null, null, null, null, false);
        Call(window, "SetCastle", null, null, false, null);
    }

    private static void ModalPeers(MainWindow window, LordWorkspaceSession session, string root)
    {
        Call(window, "DetachCastle", false);
        var detached = (Window)Field(window, "blueprintWindow")!;
        Type type = typeof(MainWindow).Assembly.GetType("Nephren.Desktop.WorkspaceMessageBox")!;
        var scope = (IDisposable)type.GetMethod("BlockPeers", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [detached])!;
        try
        {
            Assert(!window.IsEnabled && detached.IsEnabled, "A confirmation in the detached window left the main editor interactive.");
            var cancel = new System.ComponentModel.CancelEventArgs();
            Call(window, "WindowClosing", window, cancel);
            Assert(cancel.Cancel && ReferenceEquals(detached, Field(window, "blueprintWindow")), "A peer could close the workspace during confirmation.");
        }
        finally { scope.Dispose(); }
        Assert(window.IsEnabled && detached.IsEnabled, "Confirmation did not restore peer input.");
        detached.Close();
    }

    private static void RecoveryCheckbox(MainWindow window, LordWorkspaceSession session, string root)
    {
        var check = (CheckBox)Field(window, "RecoveryModeToggle")!;
        var content = (FrameworkElement)window.Content;
        foreach (int libraryWidth in new[] { 228, 286 })
        {
            ((ColumnDefinition)Field(window, "LibraryColumn")!).Width = new GridLength(libraryWidth);
            void Layout()
            {
                content.Measure(new Size(1200, 760));
                content.Arrange(new Rect(0, 0, 1200, 760));
                content.UpdateLayout();
            }
            Rect Bounds(string name)
            {
                var item = (FrameworkElement)Field(window, name)!;
                return new Rect(item.TranslatePoint(new Point(), content), item.RenderSize);
            }
            Layout();
            var before = new[] { "LibraryHeader", "LibraryModeActions", "LibrarySearch", "LibraryScope", "LibraryCount", "LibraryList" }
                .ToDictionary(name => name, Bounds);
            double titleCenter = Bounds("LibraryHeading").Top + Bounds("LibraryHeading").Height / 2;
            foreach (string name in new[] { "RecoveryModeToggle", "LibraryRefreshButton" })
            {
                Rect item = Bounds(name);
                Assert(Math.Abs(item.Top + item.Height / 2 - titleCenter) <= 1, name + " is not vertically aligned with the library title.");
                Assert(item.Right <= Bounds("LibraryHeader").Right + 1, name + " is clipped in the narrow library.");
            }
            check.IsChecked = true;
            Layout();
            foreach (var pair in before)
            {
                Rect after = Bounds(pair.Key);
                Assert(Math.Abs(after.Top - pair.Value.Top) <= 1 && Math.Abs(after.Height - pair.Value.Height) <= 1,
                    pair.Key + " moved or changed height when entering recovery mode.");
            }
            check.IsChecked = false;
            Layout();
            Assert(Math.Abs(Bounds("LibrarySearch").Top - before["LibrarySearch"].Top) <= 1, "Returning to the library shifted the search row.");
        }
        HpInput(window).Text = "invalid pending";
        check.IsChecked = true;
        Assert((bool)Field(window, "recoveryMode")! && check.Content.ToString() == "已删除", "Checking Deleted did not enter recovery mode with a stable label.");
        check.IsChecked = false;
        Assert(!(bool)Field(window, "recoveryMode")! && HpInput(window).Text == "invalid pending", "Unchecking Deleted changed the active input.");
        Call(window, "SetRecoveryMode", true);
        Assert(check.IsChecked == true, "Opening recovery through a command did not check Deleted.");
        typeof(MainWindow).GetField("loading", Hidden)!.SetValue(window, true);
        try { check.IsChecked = false; Assert(check.IsChecked == true && (bool)Field(window, "recoveryMode")!, "A busy window desynchronized the recovery checkbox."); }
        finally { typeof(MainWindow).GetField("loading", Hidden)!.SetValue(window, false); }
        Call(window, "SetRecoveryMode", false);
        Assert(check.IsChecked == false, "Leaving recovery through a command left Deleted checked.");
    }

    private static List<(string Command, string Path)>? capturedFileCommands;
    private static void CaptureFileCommand(object? sender, object action)
    {
        capturedFileCommands!.Add(((string)action.GetType().GetProperty("Command")!.GetValue(action)!,
            (string)action.GetType().GetProperty("Path")!.GetValue(action)!));
    }

    private static void FileContextMenu(MainWindow window, LordWorkspaceSession session, string root)
    {
        var overview = new WorkspaceOverview();
        var fileEvent = typeof(WorkspaceOverview).GetEvent("FileCommand", Hidden)!;
        Delegate handler = Delegate.CreateDelegate(fileEvent.EventHandlerType!, typeof(DesktopRegression).GetMethod(nameof(CaptureFileCommand), BindingFlags.Static | BindingFlags.NonPublic)!);
        fileEvent.GetAddMethod(true)!.Invoke(overview, [handler]);
        capturedFileCommands = [];
        try
        {
            Call(overview, "ShowWorkspace", session, false, null, null);
            var files = (ListBox)Field(overview, "Files")!;
            foreach (object file in files.Items)
            {
                files.SelectedItem = file;
                string path = (string)file.GetType().GetProperty("Path")!.GetValue(file)!;
                Assert((bool)Call(overview, "BuildFileContextMenu")!, "Selected file has no context menu.");
                var commands = files.ContextMenu.Items.OfType<MenuItem>().ToDictionary(item => (string)item.Tag);
                foreach (string command in new[] { "open", "copy", "rename", "save-as", "delete", "recover", "open-directory", "copy-path" })
                {
                    Assert(commands.ContainsKey(command) && commands[command].IsEnabled, "Missing file action: " + command);
                    commands[command].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    Assert(capturedFileCommands.Last() == (command, path), "A file action used a different target: " + command);
                }
                Assert(commands.ContainsKey("open-detached") == path.EndsWith(".aivjson"), "Independent window command has the wrong file scope.");
            }
            files.SelectedIndex = -1;
            Assert(!(bool)Call(overview, "BuildFileContextMenu")! && files.ContextMenu.Items.Count == 0, "Empty selection retained stale file actions.");
            using var draft = LordWorkspaceSession.Create(session.DataDirectory, "Unsaved Menu", LordDocument.Load(Path.Combine(AppContext.BaseDirectory, "Sample.lordjson")), CastleDocument.New(), cacheRoot: Path.Combine(root, "menu-cache"));
            Call(overview, "ShowWorkspace", draft, false, null, null);
            Call(overview, "BuildFileContextMenu");
            Assert(!files.ContextMenu.Items.OfType<MenuItem>().Single(item => (string)item.Tag == "open-directory").IsEnabled, "A new draft offered to open a nonexistent save directory.");
        }
        finally { fileEvent.GetRemoveMethod(true)!.Invoke(overview, [handler]); capturedFileCommands = null; }
    }

    private static void GroundPreview(MainWindow window, LordWorkspaceSession session, string root)
    {
        var document = (CastleDocument)Field(window, "castle")!;
        string original = document.ToJson();
        Type type = typeof(MainWindow).Assembly.GetType("Nephren.Desktop.CastleArtwork")!;
        object artwork = Activator.CreateInstance(type, [Path.Combine(root, "missing-game")])!;
        var picture = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgra32, null,
            new byte[] { 30, 180, 30, 255, 30, 180, 30, 255, 30, 180, 30, 255, 30, 180, 30, 255 }, 8);
        picture.Freeze();
        type.GetMethod("SetOverride")!.Invoke(artwork, [-1, picture]);
        byte[] Pixel(bool enabled)
        {
            // Each frame is rendered independently; the parent test window is never shown.
            var map = new CastleCanvas();
            Call(map, "SetArtwork", artwork);
            Call(map, "SetLayers", enabled, false, false, false, false);
            map.Show(document.Steps, document.Markers, document.Steps.Count - 1, false, false, new HashSet<int>(), null);
            map.Measure(new Size(320, 240)); map.Arrange(new Rect(0, 0, 320, 240)); map.UpdateLayout();
            var image = new RenderTargetBitmap(320, 240, 96, 96, PixelFormats.Pbgra32); image.Render(map);
            byte[] pixels = new byte[4]; image.CopyPixels(new Int32Rect(8, 8, 1, 1), pixels, 4, 0); return pixels;
        }
        var custom = Pixel(true);
        Assert(custom[1] > custom[0] + 40, "Custom ground binding no longer appears in the canvas.");
        var schematic = Pixel(false);
        Assert(Math.Abs(schematic[1] - schematic[0]) < 5, "Disabling original artwork left the ground texture visible.");
        type.GetMethod("SetOverride")!.Invoke(artwork, [-1, null]);
        var missing = Pixel(true);
        Assert(Math.Abs(missing[1] - missing[0]) < 5, "The default canvas did not use schematic ground after removing the custom binding.");
        Assert(document.ToJson() == original && !session.IsDirty, "Changing ground preview modified the blueprint or workspace.");
    }
}
