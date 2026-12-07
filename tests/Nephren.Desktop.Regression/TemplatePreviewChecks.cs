using System.Collections;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Documents;
using Nephren.Core;
using Nephren.Desktop;
using Nephren.Desktop.Workspaces;

internal static partial class DesktopRegression
{
    private sealed class FixtureTemplateSource(string root) : IGameTemplateSource
    {
        public string SourceKey => Path.Combine(root, "fixture game");
        public Func<GameResource, Task<string>>? Reader { get; set; }
        public int Reads { get; private set; }
        public int Invalidations { get; private set; }
        public Task<string> ReadAsync(GameResource resource) { Reads++; return Reader?.Invoke(resource) ?? Task.FromResult(Text(resource)); }
        public void Invalidate(GameResource resource) => Invalidations++;
        public string Text(GameResource resource)
        {
            if (resource is OriginalBehaviorResource behavior)
            {
                var lord = LordDocument.Load(Path.Combine(AppContext.BaseDirectory, "Sample.lordjson"));
                lord.Set(LordSchema.Fields.Single(field => field.Id == "lord_hps_percent"), 100 + behavior.Identity.Id);
                return lord.ToJson();
            }
            var castle = CastleDocument.New();
            int slot = resource is OriginalCastleResource value ? value.Template.Slot : 0;
            castle.InsertSteps(1, [new CastleStep(25, [2020 + slot], false)]);
            return castle.ToJson();
        }
    }
    private static LordIdentity Baldwin => GameLibrary.Lords.Single(identity => identity.Directory == "Baldwin");
    private static FixtureTemplateSource UseTemplateFixture(MainWindow window, string root)
    {
        var source = new FixtureTemplateSource(root);
        window.GetType().GetField("templateSourceOverride", Hidden)!.SetValue(window, source);
        Call(window, "RefreshLibrary"); return source;
    }
    private static void Preview(MainWindow window, GameResource resource, WorkspacePage? page = null) =>
        UiTask(() => (Task)Call(window, "OpenTemplatePreview", resource, page, null)!);
    private static TemplatePreviewSession CurrentPreview(MainWindow window) => (TemplatePreviewSession)Field(window, "activePreview")!;
    private static LordEditor OriginalBehaviorView(MainWindow window) => (LordEditor)Field(Field(window, "TemplatePane")!, "BehaviorView")!;
    private static CastleEditor OriginalCastleView(MainWindow window) => (CastleEditor)Field(Field(window, "TemplatePane")!, "CastleView")!;
    private static int OriginalParameterCount(MainWindow window) => ((ListBox)Field(OriginalBehaviorView(window), "CategoryList")!).Items.Cast<object>()
        .Sum(category => (int)category.GetType().GetProperty("Count")!.GetValue(category)!);
    private static string TreeFingerprint(string directory)
    {
        if (!Directory.Exists(directory)) return "missing";
        string[] rows = Directory.EnumerateFileSystemEntries(directory, "*", SearchOption.AllDirectories).Select(path =>
            Path.GetRelativePath(directory, path) + ":" + (File.Exists(path) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) : "directory")).Order(StringComparer.Ordinal).ToArray();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', rows))));
    }
    private static void NativeExtensionFixture(LordWorkspaceSession session)
    {
        string directory = Directory.CreateDirectory(new LordDeployment(session.DataDirectory).Destination("Baldwin", false)).FullName;
        File.WriteAllText(Path.Combine(directory, "Existing.aivjson"), CastleDocument.New().ToJson());
    }
    private static void Templates04Browsing(MainWindow window, LordWorkspaceSession session, string root)
    {
        var source = UseTemplateFixture(window, root); var manager = (WorkbenchSessionManager)Field(window, "workbench")!;
        var work = manager.Active!; string before = TreeFingerprint(session.DataDirectory); int files = session.Snapshot.Files.Count;
        HpInput(window).Text = "uncommitted template browsing";
        Lords(window).SelectedItem = LordEntry(window, "鲍德温");
        var filesList = (ListBox)Field(window, "LibraryFiles")!;
        void OpenResource(GameResource resource)
        {
            filesList.SelectedItem = filesList.Items.Cast<object>().Single(file => Equals(file.GetType().GetProperty("Resource")!.GetValue(file), resource));
            UiTask(() => (Task)Call(window, "OpenLibraryFile")!);
            Assert(CurrentPreview(window).Resource == resource, "The library file entry opened an editable or unrelated resource.");
        }
        OpenResource(new OriginalBehaviorResource(Baldwin));
        Assert(Field(OriginalBehaviorView(window), "document") is LordDocument { IsReadOnly: true } && OriginalParameterCount(window) > 100,
            "Original behavior did not use the full readonly parameter page.");
        foreach (int slot in new[] { 0, 1 }) OpenResource(new OriginalCastleResource(new(Baldwin.Id, slot)));
        Assert(session.Snapshot.Files.Count == files && TreeFingerprint(session.DataDirectory) == before && manager.Sessions.Count == 1,
            "Browsing templates created editable files, changed the source or replaced the work.");
        Assert(!((Button)Field(window, "SaveButton")!).IsEnabled && work.IsDirty, "Readonly preview enabled saving the source or lost the prior draft.");
        foreach (var key in new[] { System.Windows.Input.Key.S, System.Windows.Input.Key.Z, System.Windows.Input.Key.Y })
            Assert((bool)Call(window, "HandleTemplateKey", key, System.Windows.Input.ModifierKeys.Control)!, "Readonly shortcut escaped into the underlying editable work.");
        foreach (var page in new[] { WorkspacePage.Castle, WorkspacePage.Behavior })
        {
            Call(window, "SelectPage", page); OpenLord(window, "鲍德温");
            Assert(CurrentPreview(window).Resource is OriginalLordResource && CurrentPreview(window).Page == page,
                "Opening an original lord ignored the chosen workspace page.");
        }
        Call(window, "ActivateProject", work, null);
        Assert(HpInput(window).Text == "uncommitted template browsing", "Returning from preview lost raw input.");
    }
    private static void Templates04Copy(MainWindow window, LordWorkspaceSession session, string root)
    {
        UseTemplateFixture(window, root); SeedLibrary(session, "Other"); Call(window, "RefreshLibrary");
        var manager = (WorkbenchSessionManager)Field(window, "workbench")!; var original = manager.Active!;
        HpInput(window).Text = "invalid original"; OpenLord(window, "Other"); var target = manager.Active!;
        HpInput(window).Text = "invalid copy target";
        string before = TreeFingerprint(session.DataDirectory);
        Preview(window, new OriginalBehaviorResource(Baldwin)); var preview = CurrentPreview(window); string text = preview.Behavior!.Json!;
        string copied = (string)Call(window, "CopyTemplateToProject", preview, target, false)!;
        Assert(TreeFingerprint(session.DataDirectory) == before && target.Workspace.Snapshot.Files.Count(file => file.Path.EndsWith(".lordjson")) == 2 &&
            original.Editors.Drafts.Values.Any(value => value.Contains("invalid original")) && target.Editors.Drafts.Values.Any(value => value.Contains("invalid copy target")),
            "Copy published files or applied invalid input in the source or target work.");
        var clone = (LordDocument)target.Workspace.OpenDocument(copied);
        clone.Set(LordSchema.Fields.Single(field => field.Id == "lord_hps_percent"), 188);
        Assert(preview.Behavior.Json == text && LordDocument.Parse(text).Value("lord_hps_percent") == 126, "Editing a copy mutated the source snapshot.");
        Preview(window, new OriginalBehaviorResource(Baldwin));
        Assert(CurrentPreview(window).Behavior!.Json == text, "Returning to original preview showed edited copy data.");
    }
    private static void Templates04Identity(MainWindow window, LordWorkspaceSession session, string root)
    {
        NativeExtensionFixture(session); UseTemplateFixture(window, root);
        OpenLord(window, "鲍德温");
        var entry = Call(window, "OpenLordEntry")!;
        var overview = Field(window, "OverviewPane")!;
        var editor = Field(window, "LordPane")!;
        var profile = Field(editor, "profile")!;
        Assert(Label(entry) == "鲍德温" && ((TextBlock)Field(overview, "NameLabel")!).Text == "鲍德温" &&
            (string)profile.GetType().GetProperty("Name")!.GetValue(profile)! == "鲍德温", "Builtin identity differs across library, overview and profile.");
        string status = ((TextBlock)Field(overview, "Completeness")!).Text;
        Assert(status.Contains("原版默认") && !status.Contains("缺少行为"), "No local override was presented as missing game behavior.");
        Preview(window, new OriginalBehaviorResource(Baldwin));
        var native = ((WorkbenchSessionManager)Field(window, "workbench")!).Active!;
        Call(window, "ActivateProject", native, null);
        Assert(((TextBlock)Field(overview, "Completeness")!).Text.Contains("使用原版默认行为"), "Loaded default status was not reflected in the work overview.");
    }
    private static void Templates04Failure(MainWindow window, LordWorkspaceSession session, string root)
    {
        NativeExtensionFixture(session); var source = UseTemplateFixture(window, root);
        source.Reader = _ => throw new InvalidDataException("fixture reader unavailable");
        string before = TreeFingerprint(session.DataDirectory);
        Preview(window, new OriginalBehaviorResource(Baldwin)); var preview = CurrentPreview(window);
        Assert(preview.Behavior is { State: TemplateLoadState.Failed, Json: null } &&
            Field(OriginalBehaviorView(window), "document") is null, "Read failure became empty default values or stale fields.");
        source.Reader = null;
        UiTask(() => (Task)Call(window, "LoadTemplatePreview", preview, true)!);
        Assert(preview.Behavior!.State == TemplateLoadState.Ready && source.Invalidations > 0 && TreeFingerprint(session.DataDirectory) == before,
            "Retry did not re-read, or it wrote original files.");
        var offline = LordContextResolver.Resolve(new("Baldwin", false, "unused"), false, false);
        var failed = LordContextResolver.Resolve(new("Baldwin", false, "unused"), false, true, TemplateLoadState.Failed);
        Assert(offline.DefaultBehavior == TemplateLoadState.Unavailable && failed.DefaultBehavior == TemplateLoadState.Failed && offline.SourceDescription != failed.SourceDescription,
            "Offline and failed default lookup share an ambiguous missing-data state.");
    }
    private static void Templates04LateResults(MainWindow window, LordWorkspaceSession session, string root)
    {
        var source = UseTemplateFixture(window, root);
        var slow = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new OriginalCastleResource(new(Baldwin.Id, 0)); var second = new OriginalCastleResource(new(Baldwin.Id, 1));
        source.Reader = resource => resource == first ? slow.Task : Task.FromResult(source.Text(resource));
        UiTask(async () =>
        {
            var old = (Task)Call(window, "OpenTemplatePreview", first, null, null)!;
            await (Task)Call(window, "OpenTemplatePreview", second, null, null)!;
            slow.SetResult(source.Text(first)); await old;
        });
        Assert(CurrentPreview(window).Resource == second && CurrentPreview(window).Castle!.Resource == second, "Late first castle replaced the current choice.");
        var closed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var third = new OriginalCastleResource(new(Baldwin.Id, 2));
        source.Reader = _ => closed.Task;
        UiTask(async () =>
        {
            var reading = (Task)Call(window, "OpenTemplatePreview", third, null, null)!;
            Call(window, "CloseTemplatePreview", CurrentPreview(window));
            closed.SetResult(source.Text(third)); await reading;
        });
        Assert(Field(window, "activePreview") is null && ((FrameworkElement)Field(window, "TemplatePane")!).Visibility == Visibility.Collapsed,
            "Closing a pending preview allowed its completion to reopen it.");
    }
    private static void Templates04Tabs(MainWindow window, LordWorkspaceSession session, string root)
    {
        UseTemplateFixture(window, root); var work = ((WorkbenchSessionManager)Field(window, "workbench")!).Active!;
        HpInput(window).Text = "invalid across readonly tabs";
        ((RadioButton)Field(window, "LordTab")!).IsChecked = true;
        Preview(window, new OriginalBehaviorResource(Baldwin)); var first = CurrentPreview(window);
        Preview(window, new OriginalCastleResource(new(Baldwin.Id, 0))); var second = CurrentPreview(window);
        Assert(first.Id != second.Id && ((ItemsControl)Field(window, "ProjectTabs")!).Items.Count == 3, "Independent source references collapsed into one editable tab.");
        Call(window, "CloseTemplatePreview", second);
        Assert(ReferenceEquals(((WorkbenchSessionManager)Field(window, "workbench")!).Active, work) && HpInput(window).Text == "invalid across readonly tabs" &&
            ((FrameworkElement)Field(window, "LordPane")!).Visibility == Visibility.Visible, "Closing a source tab asked to discard or hid the prior editor.");
        Assert(first.Closed == false && session.IsDirty, "Closing one source closed other previews or discarded work input.");
        Preview(window, new OriginalBehaviorResource(Baldwin));
        Call(window, "SetTemplatePage", WorkspacePage.Castle);
        UiTask(() => (Task)Call(window, "LoadTemplatePreview", first, false)!);
        Preview(window, new OriginalBehaviorResource(Baldwin));
        Assert(CurrentPreview(window).Page == WorkspacePage.Behavior, "Explicit behavior opening restored an unrelated castle page.");
        Preview(window, new OriginalCastleResource(new(Baldwin.Id, 0))); var originalCastle = CurrentPreview(window);
        Call(window, "SetTemplatePage", WorkspacePage.Overview);
        var choices = (ListBox)Field(Field(Field(window, "TemplatePane")!, "Overview")!, "Files")!;
        choices.SelectedItem = choices.Items.Cast<object>().First(item => (string)item.GetType().GetProperty("Name")!.GetValue(item)! == "默认城堡 2");
        UiTask(() => (Task)Call(window, "ExecuteTemplateCommand", "castle", null)!);
        Assert(!ReferenceEquals(CurrentPreview(window), originalCastle) && CurrentPreview(window).SelectedCastle.Slot == 1, "Choosing another source retargeted an existing resource tab.");
        Preview(window, new OriginalCastleResource(new(Baldwin.Id, 0)));
        Assert(CurrentPreview(window).SelectedCastle.Slot == 0 && CurrentPreview(window).Castle!.Resource == originalCastle.Resource, "Reopening the original resource showed another castle.");
    }
    private static void Templates04Inherited(MainWindow window, LordWorkspaceSession session, string root)
    {
        NativeExtensionFixture(session); UseTemplateFixture(window, root);
        string before = TreeFingerprint(session.DataDirectory);
        OpenLord(window, "鲍德温");
        ((RadioButton)Field(window, "LordTab")!).IsChecked = true;
        var native = ((WorkbenchSessionManager)Field(window, "workbench")!).Active!;
        Assert(CurrentPreview(window).Resource is OriginalBehaviorResource && native.Workspace.Snapshot.Files.All(file => !file.Path.EndsWith(".lordjson")) &&
            !native.IsDirty && TreeFingerprint(session.DataDirectory) == before, "Viewing inherited behavior materialized a local override.");
    }
    private static void Templates04Extension(MainWindow window, LordWorkspaceSession session, string root)
    {
        UseTemplateFixture(window, root); var manager = (WorkbenchSessionManager)Field(window, "workbench")!;
        string target = new LordDeployment(session.DataDirectory).Destination("Baldwin", false);
        Preview(window, new OriginalBehaviorResource(Baldwin)); var preview = CurrentPreview(window);
        var empty = LordWorkspaceSession.CreateExtension(session.DataDirectory, Baldwin, Path.Combine(root, "native-test"));
        Assert(!Directory.Exists(target) && empty.IsNew && !empty.IsCustom && empty.Snapshot.Files.Count == 0, "Empty extension wrote to the game data directory.");
        var project = manager.Add(empty);
        Call(window, "CopyTemplateToProject", preview, project, false);
        Assert(!Directory.Exists(target) && project.IsDirty && project.Workspace.Snapshot.Files.Count == 1, "Explicit copy installed before saving.");
        Assert((bool)Call(window, "SaveWorkspace")! && Directory.Exists(target) && new LordDeployment(session.DataDirectory).Installed().Any(owner => !owner.IsCustom && owner.Name == "Baldwin"),
            "A valid native extension could not be explicitly saved.");
    }
    private static void Templates04Standalone(MainWindow window, LordWorkspaceSession session, string root)
    {
        UseTemplateFixture(window, root); Call(window, "ReleaseAllWorkspaces");
        var document = LordDocument.Load(Path.Combine(AppContext.BaseDirectory, "Sample.lordjson"));
        Call(window, "SetLord", document, null, null, null, true);
        try
        {
            HpInput(window).Text = "invalid standalone input";
            string before = TreeFingerprint(session.DataDirectory);
            Preview(window, new OriginalBehaviorResource(Baldwin)); var preview = CurrentPreview(window);
            bool asked = false;
            Func<bool> cancel = () => { asked = true; return false; };
            UiTask(() => (Task)Call(window, "ExecuteTemplateCommand", "create-extension", cancel)!);
            Assert(asked && ((WorkbenchSessionManager)Field(window, "workbench")!).Sessions.Count == 0 &&
                ReferenceEquals(Field(window, "lord"), document) && ReferenceEquals(CurrentPreview(window), preview) &&
                HpInput(window).Text == "invalid standalone input" && TreeFingerprint(session.DataDirectory) == before,
                "Cancelling standalone replacement created an extension, wrote files or lost independent input.");
            Call(window, "CloseTemplatePreview", preview);
            Assert(((FrameworkElement)Field(window, "LordPane")!).Visibility == Visibility.Visible && HpInput(window).Text == "invalid standalone input",
                "Readonly browsing changed the independent file editor.");
        }
        finally { Call(window, "SetLord", null, null, null, null, false); }
    }
    private static void Templates04SharedPages(MainWindow window, LordWorkspaceSession session, string root)
    {
        UseTemplateFixture(window, root); var work = ((WorkbenchSessionManager)Field(window, "workbench")!).Active!;
        window.Show(); Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Call(window, "SetReview", true, null);
        HpInput(window).Text = "shared pages keep my draft";
        Directory.CreateDirectory(new LordDeployment(session.DataDirectory).Destination("Rat", false));
        Call(window, "RefreshLibrary"); OpenLord(window, "老鼠");
        Assert(CurrentPreview(window).Resource is OriginalLordResource && ((WorkbenchSessionManager)Field(window, "workbench")!).Sessions.Count == 1,
            "An empty original extension directory opened an empty editable page.");
        Preview(window, new OriginalBehaviorResource(Baldwin));
        var behavior = OriginalBehaviorView(window); var source = (LordDocument)Field(behavior, "document")!;
        Assert(behavior.GetType() == Field(window, "LordPane")!.GetType() && OriginalCastleView(window).GetType() == Field(window, "CastlePane")!.GetType() &&
            Field(Field(window, "TemplatePane")!, "Overview")!.GetType() == Field(window, "OverviewPane")!.GetType(), "Original data uses a separate page implementation.");
        Call(behavior, "Locate", "lord.lord_hps_percent");
        object input = ((IEnumerable)Field(behavior, "inputs")!).Cast<object>().Single(item => ((LordField)item.GetType().GetProperty("Field")!.GetValue(item)!).Id == "lord_hps_percent");
        var box = (TextBox)input.GetType().GetProperty("Control")!.GetValue(input)!;
        Assert(box.IsReadOnly && ((TextBox)Field(behavior, "SearchBox")!).IsReadOnly == false && !((Button)Field(behavior, "SaveConfigButton")!).IsEnabled,
            "Readonly fields remain editable or searching/saving has the wrong permission.");
        box.Text = "188"; behavior.ApplyPending(); Assert(source.Value("lord_hps_percent") == 126 && !source.IsDirty, "Readonly field application modified the source.");
        ((TextBox)Field(behavior, "SearchBox")!).Text = "税";
        Assert(((TextBox)Field(behavior, "SearchBox")!).Text == "税", "Readonly parameter search is disabled.");
        Preview(window, new OriginalCastleResource(new(Baldwin.Id, 0)));
        var castle = OriginalCastleView(window); var blueprint = (CastleDocument)Field(castle, "document")!; string original = blueprint.ToJson();
        var readonlyMap = (CastleCanvas)Field(castle, "Map")!; var hiddenMap = (CastleCanvas)Field(Field(window, "CastlePane")!, "Map")!;
        window.UpdateLayout(); Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Assert(readonlyMap.Focus(), "Readonly canvas cannot receive focus for navigation.");
        var presentation = PresentationSource.FromVisual(window)!;
        readonlyMap.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, presentation, 0, System.Windows.Input.Key.D) { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent });
        Console.WriteLine($"INFO Readonly navigation sourceKeys={((HashSet<System.Windows.Input.Key>)Field(readonlyMap, "panKeys")!).Count}, hiddenKeys={((HashSet<System.Windows.Input.Key>)Field(hiddenMap, "panKeys")!).Count}, focus={readonlyMap.IsKeyboardFocusWithin}");
        Assert(((HashSet<System.Windows.Input.Key>)Field(readonlyMap, "panKeys")!).Count == 1 && ((HashSet<System.Windows.Input.Key>)Field(hiddenMap, "panKeys")!).Count == 0,
            "Readonly canvas navigation was routed to the hidden editable canvas.");
        readonlyMap.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, presentation, 0, System.Windows.Input.Key.D) { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyUpEvent });
        Assert(((FrameworkElement)Field(window, "ReviewPane")!).Visibility == Visibility.Collapsed && !((Button)Field(window, "ReviewToggle")!).IsEnabled,
            "Readonly source displays the hidden editable work's change list.");
        Call(window, "SaveSettings", null, session.DataDirectory, Field(window, "artworkBindings"), null, true);
        Assert(new ConfigurationStore(Path.Combine(root, "settings.json")).Load().Values!["ReviewOpen"]!.GetValue<bool>(),
            "Readonly browsing overwrote the editable workspace's change-panel preference.");
        Call(castle, "SelectSteps", new[] { 1 }, 1, Array.Empty<int>());
        Assert(!((CheckBox)Field(castle, "PauseStep")!).IsEnabled && ((ComboBox)Field(castle, "StatisticsScope")!).IsEnabled && ((Button)Field(castle, "PlayButton")!).IsEnabled,
            "Readonly blueprint disables browsing or re-enables mutation when selection changes.");
        Call(castle, "ExecuteBlueprintAction", "delete");
        Call(castle, "CanvasGesture", null, new CastleGesture(new(20,20), [new(20,20)], System.Windows.Input.ModifierKeys.None, CastleGestureKind.Draw));
        Call(castle, "BuildMapContextMenu", null, false);
        Assert(MenuLabels(((CastleCanvas)Field(castle, "Map")!).ContextMenu).All(label => !label.Contains("删除") && !label.Contains("粘贴")), "Readonly context menu exposes editing commands.");
        Call(castle, "FirstStepClick", null, new RoutedEventArgs());
        ((ComboBox)Field(castle, "StatisticsScope")!).SelectedIndex = 1;
        Assert(blueprint.IsReadOnly && blueprint.ToJson() == original && !blueprint.IsDirty, "Readonly blueprint browsing modified source data.");
        Preview(window, new OriginalBehaviorResource(Baldwin));
        Assert(((TextBox)Field(OriginalBehaviorView(window), "SearchBox")!).Text == "税", "Switching source tabs discarded the shared page's view state.");
        Call(window, "ActivateProject", work, null);
        Assert(HpInput(window).Text == "shared pages keep my draft" && !HpInput(window).IsReadOnly && ((FrameworkElement)Field(window, "WorkspaceInfo")!).Visibility == Visibility.Collapsed &&
            ((FrameworkElement)Field(window, "ReviewPane")!).Visibility == Visibility.Visible,
            "Returning to an editable work lost its input, locked its fields or restored the redundant header.");
    }
    private static void Templates04Layout(MainWindow window, LordWorkspaceSession session, string root)
    {
        UseTemplateFixture(window, root);
        Call(window, "SetWorkspaceInfoCollapsed", false);
        Preview(window, new OriginalBehaviorResource(Baldwin));
        Preview(window, new OriginalCastleResource(new(Baldwin.Id, 1)));
        Preview(window, new OriginalCastleResource(new(Baldwin.Id, 0))); var preview = CurrentPreview(window);
        var content = (FrameworkElement)window.Content;
        string output = Path.Combine(Environment.CurrentDirectory, "artifacts", "templates04", DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff")); Directory.CreateDirectory(output);
        window.Show(); Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        foreach (var size in new[] { new Size(1280, 860), new Size(760, 460) })
        {
            window.Width = size.Width; window.Height = size.Height;
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Call(window, "UpdateCompactLayout", size);
            content.SetValue(TextElement.ForegroundProperty, System.Windows.Application.Current.FindResource("Text"));
            content.Measure(size); content.Arrange(new Rect(new Point(), size)); content.UpdateLayout();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); content.UpdateLayout();
            var viewer = Field(window, "TemplatePane")!;
            var tabs = (ItemsControl)Field(window, "ProjectTabs")!;
            object activeTab = tabs.Items.Cast<object>().Single(item => (bool)item.GetType().GetProperty("Active")!.GetValue(item)!);
            var activeContainer = (FrameworkElement)tabs.ItemContainerGenerator.ContainerFromItem(activeTab);
            var viewport = (ScrollViewer)Field(window, "ProjectTabsViewport")!;
            double tabX = activeContainer.TranslatePoint(new Point(), viewport).X;
            Assert(tabX >= -1 && tabX + activeContainer.ActualWidth <= viewport.ViewportWidth + 1, "Active source tab is outside the scrollable strip at " + size);
            foreach (string name in new[] { "CopyCastle", "CreateExtension" })
            {
                var button = (Button)Field(viewer, name)!; var point = button.TranslatePoint(new Point(), content);
                Assert(button.IsEnabled && point.X >= 0 && point.X + button.ActualWidth <= size.Width && point.Y + button.ActualHeight < size.Height - 20,
                    "Readonly copy commands clipped at " + size);
            }
            var map = (FrameworkElement)Field(OriginalCastleView(window), "Map")!;
            Console.WriteLine($"INFO Readonly layout {size}: map={map.ActualWidth}x{map.ActualHeight}, y={map.TranslatePoint(new Point(), content).Y}, content={content.ActualHeight}");
            Assert(map.ActualHeight >= 65 && map.TranslatePoint(new Point(), content).Y + map.ActualHeight < content.ActualHeight - 20, "Readonly castle viewport clips below the actual client status bar at " + size);
            var image = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32); image.Render(content);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
            using var stream = File.Create(Path.Combine(output, $"preview-{size.Width}x{size.Height}.png")); encoder.Save(stream);
        }
        Call(window, "SaveSettings", null, session.DataDirectory, Field(window, "artworkBindings"), null, true);
        Assert(new ConfigurationStore(Path.Combine(root, "settings.json")).Load().Values!["WorkspaceInfoCollapsed"]!.GetValue<bool>(),
            "Retired workspace header was persisted as visible.");
        Call(window, "CloseTemplatePreview", preview);
        Assert(((FrameworkElement)Field(window, "WorkspaceInfo")!).Visibility == Visibility.Collapsed && ((FrameworkElement)Field(window, "WorkspaceInfoToggle")!).Visibility == Visibility.Collapsed,
            "Leaving preview resurrected the redundant information header.");
        Console.WriteLine("INFO Templates04 visual evidence " + output);
    }
}
