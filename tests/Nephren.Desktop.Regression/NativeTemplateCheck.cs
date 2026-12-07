using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Nephren.Core;
using Nephren.Desktop;
using Nephren.Desktop.Workspaces;

internal static partial class DesktopRegression
{
    private static void NativeTemplateCheck(string outputDirectory)
    {
        string output = Path.GetFullPath(outputDirectory);
        if (Directory.Exists(output) || File.Exists(output)) throw new IOException("Choose a new evidence directory.");
        string install = GameLibrary.FindInstallation(null) ?? throw new DirectoryNotFoundException("No game installation discovered; native template checks were not run.");
        Directory.CreateDirectory(output);
        string root = Directory.CreateTempSubdirectory("nephren-native-templates-").FullName;
        var app = (System.Windows.Application)XamlReader.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestTheme.xaml")).Replace("x:Class=\"Nephren.Desktop.App\"", ""));
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        MainWindow? window = null;
        var passed = new List<string>();
        string userData = GameLibrary.UserDataDirectory();
        var protectedFolders = new[] { "CustomLords", "ExtendedLords", "CustomMedia" };
        var originals = protectedFolders.ToDictionary(name => name, name => TreeFingerprint(Path.Combine(userData, name)));
        string nativeHash = FileHash(GameLibrary.NativeLibrary(install)), managedHash = FileHash(GameLibrary.ManagedAssembly(install));
        try
        {
            var deployment = new LordDeployment(Path.Combine(root, "data"));
            deployment.CreateCustom("Native Draft", LordDocument.Load(Path.Combine(AppContext.BaseDirectory, "Sample.lordjson")), CastleDocument.New());
            string extended = Directory.CreateDirectory(deployment.Destination("Baldwin", false)).FullName;
            File.WriteAllText(Path.Combine(extended, "Existing.aivjson"), CastleDocument.New().ToJson());
            string settings = Path.Combine(root, "settings.json");
            File.WriteAllText(settings, JsonSerializer.Serialize(new { GamePath = install, deployment.DataDirectory, WorkOffline = false, CheckForUpdates = false }));
            window = ConfiguredWindow(settings);
            var session = LordWorkspaceSession.Open(deployment.DataDirectory, deployment.Installed().Single(item => item.Name == "Native Draft"), Path.Combine(root, "workspaces"));
            Call(window, "AdoptWorkspace", session, true);
            var manager = (WorkbenchSessionManager)Field(window, "workbench")!; var originalWork = manager.Active!;
            HpInput(window).Text = "native-invalid-input";
            string fixtureBefore = TreeFingerprint(deployment.DataDirectory);
            OpenLord(window, "鲍德温"); var nativeWork = manager.Active!;
            var overview = Field(window, "OverviewPane")!;
            var libraryPortrait = LordEntry(window, "鲍德温").GetType().GetProperty("Portrait")!.GetValue(LordEntry(window, "鲍德温"));
            Assert(libraryPortrait is BitmapSource && ReferenceEquals(libraryPortrait, ((Image)Field(overview, "Portrait")!).Source), "Installed portrait differs between library and overview or failed to load.");
            Assert(((TextBlock)Field(overview, "NameLabel")!).Text == "鲍德温" && Label(Call(window, "OpenLordEntry")!) == "鲍德温", "Installed identity differs across views.");
            passed.Add("Installed library, overview and profile share Baldwin identity and portrait");

            Preview(window, new OriginalBehaviorResource(Baldwin)); var behavior = CurrentPreview(window);
            Assert(behavior.Behavior is { State: TemplateLoadState.Ready, Json: not null }, "Native default behavior did not load: " + behavior.Behavior?.Error);
            var originalProfile = Field(OriginalBehaviorView(window), "profile")!;
            Assert(OriginalParameterCount(window) > 100 && Field(OriginalBehaviorView(window), "document") is LordDocument { IsReadOnly: true } &&
                ReferenceEquals(libraryPortrait, originalProfile.GetType().GetProperty("Portrait")!.GetValue(originalProfile)), "Native default fields or portrait unavailable in the shared parameter page.");
            passed.Add("Verified native default table loads real Baldwin parameters in readonly view");
            RenderNative(window, "behavior", new(1280, 860));
            var castleHashes = new Dictionary<int, string>();
            for (int slot = 0; slot < 2; slot++)
            {
                Preview(window, new OriginalCastleResource(new(Baldwin.Id, slot))); var current = CurrentPreview(window);
                Assert(current.Castle is { State: TemplateLoadState.Ready, Json: not null }, "Native castle did not load: " + current.Castle?.Error);
                var document = CastleDocument.Parse(current.Castle!.Json!);
                Assert(document.Steps.Count > 0, "Native castle view was empty.");
                castleHashes[slot] = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(current.Castle.Json!)));
            }
            Assert(castleHashes[0] != castleHashes[1], "Two distinct native castle choices reused the same content.");
            passed.Add("Two real Baldwin castle templates load distinctly without creating editable files");
            RenderNative(window, "castle", new(1280, 860)); RenderNative(window, "castle-compact", new(760, 460));
            Assert(nativeWork.Workspace.Snapshot.Files.Count == 1 && !nativeWork.IsDirty && fixtureBefore == TreeFingerprint(deployment.DataDirectory), "Native browsing staged or published implicit files.");
            passed.Add("Behavior and castle browsing preserve fixture game files and clean native extension");

            Call(window, "ActivateProject", originalWork, null);
            Assert(HpInput(window).Text == "native-invalid-input", "Native browsing lost the prior invalid field.");
            passed.Add("Original invalid custom-work input survives actual installed-template browsing");
            string raw = behavior.Behavior!.Json!;
            string copy = (string)Call(window, "CopyTemplateToProject", behavior, nativeWork, false)!;
            Assert(nativeWork.IsDirty && fixtureBefore == TreeFingerprint(deployment.DataDirectory) &&
                LordDocument.Load(copy).ToJson() == LordDocument.Parse(raw).ToJson(), "Explicit native copy changed content or published before saving.");
            Assert(behavior.Behavior.Json == raw && originalWork.Editors.Drafts.Values.Any(value => value.Contains("native-invalid-input")), "Copy mutated the source or unrelated raw input.");
            passed.Add("Explicit native behavior copy is exact, staged and preserves other work drafts");

            Preview(window,new OriginalBehaviorResource(Baldwin));
            OpenCreation(window);
            var creation=Creation(window);
            Assert(((Image)Field(creation,"ReferencePortrait")!).Source is not null && ((LordDocument)Field(creation,"readyBehavior")!).ToJson()==LordDocument.Parse(raw).ToJson(),
                "Creation did not use the current original lord's real portrait and behavior.");
            var castleChoices=(ComboBox)Field(creation,"Castle")!;
            var initial=(CastleDocument)Field(creation,"readyCastle")!;
            castleChoices.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            UiTask(async()=>
            {
                castleChoices.SelectedItem=castleChoices.Items.Cast<object>().First(item=>item.GetType().GetProperty("Template")!.GetValue(item) is CastleTemplate template && template.Slot==1 && !template.Community && !template.Historical);
                await (Task)Field(creation,"Pending")!;
            });
            Assert(initial.ToJson()!=((CastleDocument)Field(creation,"readyCastle")!).ToJson(),"Creation castle switch reused the old preview.");
            ((TextBox)Field(creation,"LordName")!).Text="Native Created";
            UiTask(()=>(Task)Call(creation,"SetAvatarPath",CreationPng(root,"chosen-portrait.png",200),true)!);
            RenderNative(window,"creation",new(1280,860));
            Call(creation,"OpenPreview",true);var popup=CreationPreview(window);ReviewLayout(popup);
            Assert(ReferenceEquals(ShownCastle(popup),Field(creation,"readyCastle")) && ReferenceEquals(Field(Field(popup,"Map")!,"artwork"),Field(creation,"artwork")),"Native popup changed the snapshot or duplicated the artwork cache.");
            var previewContent=(FrameworkElement)popup.Content;
            SaveVisual(previewContent,(int)previewContent.ActualWidth,(int)previewContent.ActualHeight,Path.Combine(output,"creation-fullscreen.png"));
            Call(popup,"HandleViewKey",System.Windows.Input.Key.Escape,System.Windows.Input.ModifierKeys.None);
            popup.Close();
            Assert(((TextBox)Field(creation,"LordName")!).Text=="Native Created","Native preview changed the form.");
            passed.Add("Independent fullscreen creation preview shares the actual source and artwork, then returns without losing the form");
            passed.Add("Creation shows actual template portrait, exact behavior, distinct castles and chosen output portrait");
            UiTask(()=>(Task)Call(creation,"Submit")!);
            Assert(manager.Active!.Workspace.Name=="Native Created" && manager.Active.Workspace.IsNew && fixtureBefore==TreeFingerprint(deployment.DataDirectory) &&
                originalWork.Editors.Drafts.Values.Any(value=>value.Contains("native-invalid-input")),"Native creation installed early or lost the original invalid draft.");
            passed.Add("Actual-template creation stages an independent custom work without installing or changing other drafts");
            var speechLibrary=new OriginalSpeechLibrary(install);var speechPlans=Enumerable.Range(1,29).Select(speechLibrary.Plan).ToArray();
            Assert(speechPlans.All(plan=>plan.Available==(plan.Lord<=4 ? 15 : 32)),"Installed original speech event mapping differs from the verified identity catalog.");
            var mediaPlans=Enumerable.Range(1,29).Select(id=>new OriginalLordMediaLibrary(speechLibrary).Plan(id)).ToArray();
            Assert(mediaPlans.All(plan=>plan.Subtitles.Count==30 && plan.Videos==(plan.Speech.Lord<=4 ? 0 : 4)),"Actual media catalog is incomplete.");
            var speech=speechLibrary.Plan(26);var speechHashes=speech.Clips.Where(clip=>clip.Available).ToDictionary(clip=>clip.Path!,clip=>FileHash(clip.Path!));
            var originalMediaHashes=mediaPlans[25].Expressions.Where(clip=>clip.Available).ToDictionary(clip=>clip.Path!,clip=>FileHash(clip.Path!));
            string originalTextPath=Path.Combine(install,"Assets/Text/crusader.txt");originalMediaHashes[originalTextPath]=FileHash(originalTextPath);
            ((RadioButton)Field(window,"LordTab")!).IsChecked=true;Call(Field(window,"LordPane")!,"OpenMedia");
            var media=Media09Pane(window);((ComboBox)Field(media,"OriginalLord")!).SelectedValue=26;Media09Await(media);
            Call(media,"ApplyOriginal",new Func<string,bool>(_=>true));
            var voiceWork=manager.Active!.Workspace;
            Assert(voiceWork.Snapshot.Files.Count(file=>file.Path.StartsWith("media/") && file.Path.EndsWith(".wav"))==32 && fixtureBefore==TreeFingerprint(deployment.DataDirectory),
                "Actual original speech copy did not remain staged or omitted expected events.");
            Assert(speech.Clips.All(clip=>File.ReadAllBytes(voiceWork.Resolve("media/"+clip.Slot)).SequenceEqual(speechLibrary.Read(clip))) && speechHashes.All(pair=>FileHash(pair.Key)==pair.Value),
                "Original speech copy changed source bytes or mismatched event files.");
            Assert(CustomLordMedia.Video.All(slot=>File.ReadAllBytes(voiceWork.Resolve("media/"+slot)).SequenceEqual(File.ReadAllBytes(mediaPlans[25].Expressions.Single(clip=>clip.Slot==slot).Path!))) && CustomLordMedia.Subtitles.All(tag=>CustomLordMedia.GetText(File.ReadAllText(voiceWork.Resolve("media/text.txt")),tag)==mediaPlans[25].Subtitles[tag]),"Actual expressions/subtitles did not match their original source.");
            Assert(originalMediaHashes.All(pair=>FileHash(pair.Key)==pair.Value),"Original video or subtitle sources changed during apply.");
            passed.Add("All 29 original media catalogs and byte-exact Baldwin expressions/subtitles apply without source writes");
            passed.Add("All 29 installed English voice identities map explicitly, with 15 classic or 32 later events; 32 Baldwin clips stage byte-exact without source writes");

            foreach (var name in protectedFolders) Assert(originals[name] == TreeFingerprint(Path.Combine(userData, name)), "Actual game user content changed during readonly checks: " + name);
            Assert(nativeHash == FileHash(GameLibrary.NativeLibrary(install)) && managedHash == FileHash(GameLibrary.ManagedAssembly(install)), "Installed game binaries changed during template reads.");
            passed.Add("Actual CustomLords, ExtendedLords, CustomMedia and reader binaries retain exact hashes");
            var result = new { schemaVersion = 1, status = "passed", createdUtc = DateTime.UtcNow, gameDirectory = install,
                nativeSha256 = nativeHash, managedSha256 = managedHash, protectedUserData = originals,
                sourceBehaviorSha256 = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(raw))), castleHashes, checks = passed,
                originalMedia=mediaPlans.Select(plan=>new{plan.Speech.Lord,plan.Videos,plan.Locale,subtitles=plan.Subtitles.Count}),originalSpeech=speechPlans.Select(plan=>new{plan.Lord,plan.Available}),speechHashes,originalMediaHashes,syntheticUserData = true, actualGameUserDataWritten = false, gamePlayAcceptance = "not performed" };
            File.WriteAllText(Path.Combine(output, "native-templates.json"), JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
            foreach (string check in passed) Console.WriteLine("PASS " + check);
            Console.WriteLine("INFO Native template evidence " + output);
        }
        finally
        {
            if (window is not null) { Call(window, "ReleaseAllWorkspaces"); window.Close(); }
            app.Shutdown();
            string full = Path.GetFullPath(root), prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(full).StartsWith("nephren-native-templates-", StringComparison.Ordinal)) throw new IOException("Unsafe fixture cleanup.");
            Directory.Delete(full, true);
        }
        static string FileHash(string path) { using var file = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(file)); }
        void RenderNative(MainWindow main, string name, Size size)
        {
            main.Width = size.Width; main.Height = size.Height;
            if (!main.IsVisible) main.Show();
            main.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var content = (FrameworkElement)main.Content;
            content.SetValue(TextElement.ForegroundProperty, app.FindResource("Text"));
            Call(main, "UpdateCompactLayout", size);
            content.Measure(size); content.Arrange(new Rect(new Point(), size)); content.UpdateLayout();
            main.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            content.UpdateLayout();
            if (name.StartsWith("castle", StringComparison.Ordinal)) Call(OriginalCastleView(main), "FitClick", null, new RoutedEventArgs());
            var viewer = Field(main, "TemplatePane")!;
            var map = (FrameworkElement)Field(OriginalCastleView(main), "Map")!;
            Console.WriteLine("INFO Native shared page layout " + name + " map=" + map.ActualWidth + "x" + map.ActualHeight + " fields=" + OriginalParameterCount(main));
            var picture = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
            picture.Render(content); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(picture));
            using var stream = File.Create(Path.Combine(output, name + ".png")); encoder.Save(stream);
        }
    }
}
