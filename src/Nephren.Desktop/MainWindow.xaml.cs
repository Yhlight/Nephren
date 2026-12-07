using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Nephren.Core;
using Nephren.Desktop.Workspaces;

namespace Nephren.Desktop;

public partial class MainWindow : Window
{
    private const string FileFilter = "游戏 AI 文件与领主 ZIP|*.lordjson;*.aivjson;*.aiv;*.zip|领主行为|*.lordjson|城堡蓝图|*.aivjson|旧版城堡|*.aiv|领主 ZIP|*.zip";
    private const string OpenFilesHelp = "一次可打开一份领主行为、一份蓝图，或单独导入一份领主 ZIP。";
    private readonly string settingsPath;
    private string? startupPath;
    private string? gamePath;
    private string? configuredGamePath;
    private string? ffmpegPath;
    private bool workOffline;
    private GameTemplates? templates;
    private IReadOnlyList<string>? defaultLords;
    private LordDeployment deployment;
    private LordDocument? lord;
    private LordIdentity? openedDefaultLord;
    private CastleDocument? castle;
    private CastleTemplate? openedCastleTemplate;
    private (LordDeployment Deployment, LocalLord Owner)? castleDraftTarget;
    private List<LibraryEntry> library = [];
    private GameAssetCatalog? gameAssets;
    private CastleArtwork? castleArtwork;
    private Dictionary<int, GameAssetRef> artworkBindings;
    private readonly WorkspacePane libraryPane;
    private readonly WorkspacePane filesPane;
    private bool loading;
    private bool initialized;

    private sealed record Settings(string? GamePath, string? DataDirectory, Dictionary<int, GameAssetRef>? ArtworkBindings = null,
        string? FfmpegPath = null, bool WorkOffline = false, double? WindowWidth = null, double? WindowHeight = null,
        double? LibraryWidth = null, double? FilesHeight = null, bool ReviewOpen = false, Dictionary<string, string[]>? LastFiles = null,
        bool WorkspaceInfoCollapsed = false,Dictionary<string,string[]>? LibraryOrders = null,
        BlueprintDisplayOptions? BlueprintDisplay = null, bool CheckForUpdates = true, bool? IncludePrereleaseUpdates = null, BlueprintEditorPreferences? BlueprintEditor = null);
    private sealed record LibraryEntry(string Label, string Note, LordIdentity? Identity, LocalLord? Local,
        BitmapSource? Portrait, BitmapSource? PortraitBackground = null, ArchivedCustomLord? Archive = null)
    {
        public string Initial => StringInfo.GetNextTextElement(Label);
    }
    private sealed record LibraryFile(string Label, string Note, LibraryResource Resource)
    {
        public string? Path => (Resource as LocalDocumentResource)?.Path;
    }

    public MainWindow(string? startupPath) : this(startupPath,DefaultConfigurationPath,LegacyConfigurationPath) { }

    internal MainWindow(string? startupPath,string settingsPath) : this(startupPath,settingsPath,null) { }
    private MainWindow(string? startupPath, string settingsPath,string? legacySettingsPath)
    {
        this.startupPath = startupPath;
        this.settingsPath = settingsPath;
        workbench = new(workspaceCommit);
        configurationStore=new ConfigurationStore(settingsPath,legacySettingsPath,ValidateSettingsValues);
        DiagnosticLog.Initialize(settingsPath);
        var settings = LoadSettings();
        configuredGamePath = settings.GamePath;
        ffmpegPath = settings.FfmpegPath;
        workOffline = settings.WorkOffline;
        checkForUpdates = settings.CheckForUpdates; includePrereleaseUpdates = settings.IncludePrereleaseUpdates ?? ReleaseVersion.Parse(ApplicationVersion).Prerelease.Length > 0;
        gamePath = workOffline ? null : GameLibrary.FindInstallation(configuredGamePath);
        string? data = settings.DataDirectory;
        deployment = new LordDeployment(data is not null && Path.IsPathFullyQualified(data) && !File.Exists(data)
            ? data : GameLibrary.UserDataDirectory());
        artworkBindings = settings.ArtworkBindings ?? [];
        workspaceSelections = settings.LastFiles ?? [];
        libraryOrders = new(settings.LibraryOrders ?? [],StringComparer.OrdinalIgnoreCase);
        InitializeComponent();
        TemplatePane.Command += TemplateCommand;
        TemplatePane.ResourceRequested += async (_, resource) => await RunPreviewAsync(() => OpenTemplatePreview(resource));
        CastlePane.SetDisplayOptions(settings.BlueprintDisplay ?? new());
        CastlePane.SetEditorPreferences(settings.BlueprintEditor ?? new());
        CastlePane.SetFragmentLibrary(new CastleFragmentLibrary(Path.Combine(Path.GetDirectoryName(settingsPath)!, "blueprint-fragments")));
        LordPane.PresetsRequested += (_, _) => Run(ShowBehaviorPresets);
        LibraryList.ContextMenu = new ContextMenu();
        LibraryFiles.ContextMenu = new ContextMenu();
        libraryPane = new WorkspacePane(LibraryToggle, LibraryPane, LibrarySplitter, "领主库", LibraryColumn, LibrarySplitterColumn);
        filesPane = new WorkspacePane(LibraryFilesToggle, LibraryFilesPane, LibraryFilesSplitter, "文件与模板", LibraryFilesHeight, LibraryFilesDivider);
        if (settings.WindowWidth is >= 760) Width = settings.WindowWidth.Value;
        if (settings.WindowHeight is >= 460) Height = settings.WindowHeight.Value;
        if (settings.LibraryWidth is >= 228) LibraryColumn.Width = new GridLength(settings.LibraryWidth.Value);
        if (settings.FilesHeight is >= 100) LibraryFilesHeight.Height = new GridLength(settings.FilesHeight.Value);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        SizeChanged += (_, e) => UpdateCompactLayout(e.NewSize);
        initialized = true;
        InitializeWorkspace();
        InitializeBlueprintWindow();
        SetWorkspaceInfoCollapsed(settings.WorkspaceInfoCollapsed);
        OverviewTab.IsChecked = true;
        if (settings.ReviewOpen) SetReview(true);
        ConfigureGameAssets();
        LordPane.ConfigureVoiceConverter(ffmpegPath);
        AssetsPane.BindingChanged += ArtworkBindingChanged;
        UpdateGameStatus();
        UpdateConfigurationStatus();
        UpdateCompactLayout(new Size(Width, Height));
        Loaded += Start;
        Closed += (_, _) => updateLifetime.Cancel();
    }

    private async void Start(object sender, RoutedEventArgs e)
    {
        Run(RefreshLibrary);
        UpdateState();
        if (startupPath is null)
        {
            try { await TryRecoverWorkspace(); }
            catch (Exception error) { ShowError(error); }
        }
        await OpenStartupFile();
        await RestoreArtworkAsync();
        await CheckStartupUpdate();
    }

    private async Task OpenStartupFile()
    {
        if (string.IsNullOrWhiteSpace(startupPath))
            return;
        string path = startupPath;
        startupPath = null;
        await RunAsync(() => OpenPaths([path]));
    }

    private void ConfigureGameAssets()
    {
        ClearTemplatePreviews();
        gameAssets = gamePath is null ? null : new GameAssetCatalog(gamePath);
        castleArtwork = gamePath is null ? null : new CastleArtwork(gamePath);
        SetCastleArtwork(castleArtwork);
        AssetsPane.SetCatalog(gameAssets);
        AssetsPane.SetBindings(artworkBindings);
    }

    private async Task RestoreArtworkAsync()
    {
        if (gameAssets is not { } catalog || castleArtwork is not { } artwork || artworkBindings.Count == 0)
            return;
        var bindings = artworkBindings.ToArray();
        var resolved = await Task.Run(() => bindings.Select(binding =>
        {
            try { return (binding.Key, binding.Value, Picture: catalog.ReadPicture(binding.Value, 512)); }
            catch (Exception) { return (binding.Key, binding.Value, Picture: (BitmapSource?)null); }
        }).ToArray());
        if (!ReferenceEquals(artwork, castleArtwork))
            return;

        int missing = 0;
        foreach (var (id, source, picture) in resolved)
        {
            if (artworkBindings.GetValueOrDefault(id) != source)
                continue;
            artwork.SetOverride(id, picture);
            if (picture is null)
                missing++;
        }
        SetCastleArtwork(artwork);
        if (missing > 0)
            Status.Text = $"有 {missing} 项画布素材需要在原版素材库重新选择。";
    }

    private void ArtworkBindingChanged(object? sender, AssetBindingChange change) => Run(() =>
    {
        RequireConfigurationWritable();
        if (castleArtwork is not { } artwork)
            return;
        var updated = new Dictionary<int, GameAssetRef>(artworkBindings);
        if (change.Source is { } source)
            updated[change.ToolId] = source;
        else
            updated.Remove(change.ToolId);
        SaveSettings(configuredGamePath, deployment.DataDirectory, updated, ffmpegPath, workOffline);
        artworkBindings = updated;
        artwork.SetOverride(change.ToolId, change.Picture);
        SetCastleArtwork(artwork);
        AssetsPane.SetBindings(updated);
        Status.Text = change.Source is null ? "已恢复默认素材" : $"已应用 {change.Source.Name}";
    });

    private void RefreshLibrary()
    {
        var locals = deployment.Installed();
        var extensions = locals.Where(local => !local.IsCustom).ToLookup(local => local.Name, StringComparer.OrdinalIgnoreCase);
        library = GameLibrary.LordsInSelectionOrder
            .Where(identity => TemplatesAvailable || extensions.Contains(identity.Directory))
            .Select(identity => new LibraryEntry(identity.Name, identity.Directory, identity, extensions[identity.Directory].FirstOrDefault(),
                castleArtwork?.LordPortrait(identity), castleArtwork?.LordPortraitBackground))
            .Concat(locals.Where(local => local.IsCustom).Select(local => new LibraryEntry(local.Name, "自定义", null, local,
                CastleArtwork.CustomLordPortrait(local)))).ToList();
        foreach (var project in workbench.Sessions)
        {
            var opened = project.Workspace;
            if (opened.IsCustom)
            {
                int index=library.FindIndex(entry=>entry.Local?.IsCustom == true && (string.Equals(entry.Local.Name,opened.OriginalName,StringComparison.OrdinalIgnoreCase) || SamePath(entry.Local.Directory,opened.Owner.Directory)));
                var current=new LibraryEntry(opened.Name,project.IsDirty ? "未保存" : "自定义",null,opened.Owner,CastleArtwork.CustomLordPortrait(opened.Owner));
                if(index >= 0) library[index]=current; else library.Add(current);
            }
            else library = library.Select(entry => entry.Identity?.Directory == opened.Name ? entry with { Local = opened.Owner } : entry).ToList();
        }
        library=ArrangeLibrary(library);
        if (recoveryMode) RefreshRecoveryEntries();
        FilterLibrary();
        UpdateLordProfile();
        UpdateGameStatus();
        UpdateState();
    }

    private void FilterLibrary()
    {
        if (recoveryMode) { FilterRecoveryEntries(); return; }
        string search = LibrarySearch.Text.Trim();
        var selected = LibraryList.SelectedItem as LibraryEntry;
        var selectedFile = LibraryFiles.SelectedItem as LibraryFile;
        var filtered = library.Where(entry => LibraryScope.SelectedIndex switch
            {
                1 => entry.Local?.IsCustom == true,
                2 => entry.Identity is not null,
                _ => true
            })
            .Where(entry => entry.Label.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                entry.Note.Contains(search, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        LibraryCount.Text = filtered.Length == 0
            ? library.Count == 0 ? "暂无领主，可打开本地文件" : "没有匹配的领主"
            : $"{filtered.Length} 位领主";
        LibraryList.ItemsSource = filtered;
        LibraryList.SelectedItem = filtered.FirstOrDefault(entry => selected is not null && string.Equals(LibraryEntryKey(entry),LibraryEntryKey(selected),StringComparison.OrdinalIgnoreCase))
            ?? filtered.FirstOrDefault();
        LibrarySelectionChanged(LibraryList, null!);
        if (selectedFile is not null && LibraryList.SelectedItem is LibraryEntry restored &&
            selected is not null && string.Equals(LibraryEntryKey(restored),LibraryEntryKey(selected),StringComparison.OrdinalIgnoreCase) &&
            LibraryFiles.Items.OfType<LibraryFile>().FirstOrDefault(file => file == selectedFile) is { } matching)
            LibraryFiles.SelectedItem = matching;
    }

    private void LibrarySearchChanged(object sender, TextChangedEventArgs e)
    {
        if (initialized)
            Run(FilterLibrary);
    }

    private void LibraryScopeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (initialized)
            Run(FilterLibrary);
    }

    private void LibrarySelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!initialized)
            return;
        if (recoveryMode) { ShowRecoverySelection(); return; }
        try
        {
            if (LibraryList.SelectedItem is not LibraryEntry selected)
            {
                LibraryFiles.ItemsSource = null;
                LibraryFileOwner.Text = "文件与模板";
                return;
            }
            var selectedFile = LibraryFiles.SelectedItem as LibraryFile;
            List<LibraryFile> files = [];
            if (selected.Local is { } local)
            {
                files.AddRange(local.Files(".lordjson").Select(path => new LibraryFile(Path.GetFileNameWithoutExtension(path), "行为", new LocalDocumentResource(path))));
                files.AddRange(local.Files(".aivjson").Select(path => new LibraryFile(Path.GetFileNameWithoutExtension(path), "蓝图", new LocalDocumentResource(path))));
            }
            if (TemplatesAvailable && selected.Identity is { } identity)
            {
                files.Add(new LibraryFile("游戏默认行为", "原版 · 只读", new OriginalBehaviorResource(identity)));
                files.AddRange(GameLibrary.Templates(identity).Select(template => new LibraryFile(template.Name, "原版 · 只读", new OriginalCastleResource(template))));
            }
            LibraryFiles.ItemsSource = files;
            LibraryFileOwner.Text = selected.Label;
            LibraryFiles.SelectedItem = files.FirstOrDefault(file => file == selectedFile) ?? files.FirstOrDefault();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowError(error);
        }
    }

    private async void LibraryLordDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.OriginalSource is DependencyObject origin &&
            ItemsControl.ContainerFromElement(LibraryList, origin) is ListBoxItem { Content: LibraryEntry entry })
        {
            e.Handled = true;
            if (recoveryMode) { Run(RestoreSelectedLord); return; }
            await OpenLibraryLord(entry);
        }
    }

    private async void LibraryLordKeyDown(object sender, KeyEventArgs e)
    {
        if (LibraryList.SelectedItem is not LibraryEntry entry)
            return;
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            if (recoveryMode) { Run(RestoreSelectedLord); return; }
            await OpenLibraryLord(entry);
        }
        else if (!recoveryMode && e.Key == Key.Delete && Keyboard.Modifiers == ModifierKeys.None && entry.Local?.IsCustom == true)
        {
            e.Handled = true;
            DeleteLordClick(sender, e);
        }
    }

    private async Task OpenLibraryLord(LibraryEntry entry)
    {
        var page = CurrentPage;
        if (entry.Identity is { } identity && (entry.Local is null || !entry.Local.Files(".lordjson").Any() && !entry.Local.Files(".aivjson").Any()))
        { await RunPreviewAsync(() => OpenTemplatePreview(new OriginalLordResource(identity), page)); return; }
        await RunAsync(() => OpenLordFiles(entry));
        if (page == WorkspacePage.Behavior && entry.Identity is { } original && workbench.Active is { } project &&
            entry.Local is { } local && project.Matches(local.Directory) && project.Editors.Lord is null && TemplatesAvailable)
            await RunPreviewAsync(() => OpenTemplatePreview(new OriginalBehaviorResource(original), WorkspacePage.Behavior, project.Id));
    }

    private async Task OpenLordFiles(LibraryEntry entry, LibraryFile? behavior = null)
    {
        var requestedPage = CurrentPage;
        if (behavior?.Resource is GameResource source)
        { await OpenTemplatePreview(source); return; }
        if (entry.Local is { } local)
        {
            if (workspace is null && (!ConfirmDiscard(lord) || !ConfirmDiscard(castle))) return;
            if (workbench.Find(local.Directory) is { } opened)
                ActivateProject(opened, requestedPage);
            else
            {
                var session = await Task.Run(() => LordWorkspaceSession.Open(deployment.DataDirectory, local, WorkspaceCacheRoot));
                var project = RegisterWorkspace(session);
                ActivateProject(project, requestedPage);
            }
            if (behavior?.Path is { } path)
                OpenWorkspaceFile(workspace!.Resolve("lord/" + Path.GetFileName(path)));
            Status.Text = "当前作品 · " + (CurrentLordContext()?.Name ?? workspace!.Name);
            return;
        }
        if (entry.Identity is not { } builtIn) return;
        await OpenTemplatePreview(new OriginalLordResource(builtIn), requestedPage);
    }

    private static bool SamePath(string? first, string? second) => string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

    private async void LibraryFileDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject origin && ItemsControl.ContainerFromElement(LibraryFiles, origin) is ListBoxItem)
            await OpenLibraryFile();
    }

    private async void LibraryFileOpenClick(object sender, RoutedEventArgs e) => await OpenLibraryFile();

    private void LibraryFileSelected(object sender, SelectionChangedEventArgs e) =>
        OpenLibraryFileButton.IsEnabled = LibraryFiles.SelectedItem is LibraryFile;

    private async void LibraryFileKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.F2 or Key.Delete && LibraryFiles.SelectedItem is LibraryFile selected)
        {
            e.Handled = true;
            await RunAsync(() => ExecuteLibraryFileCommand(e.Key == Key.F2 ? "rename" : "delete", selected));
            return;
        }
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await OpenLibraryFile();
        }
    }

    private Task OpenLibraryFile()
    {
        if (LibraryFiles.SelectedItem is not LibraryFile file) return Task.CompletedTask;
        if (file.Resource is GameResource source) return RunPreviewAsync(() => OpenTemplatePreview(source));
        return RunAsync(async () =>
        {
            if (SelectedEntry is { } entry && file.Path is { } path && IsLordPath(path)) await OpenLordFiles(entry, file);
            else if (file.Path is not null) await OpenFile(file.Path);
        });
    }

    private Task<CastleDocument> ReadCastle(CastleTemplate template)
    {
        string install = gamePath ?? throw new InvalidDataException("请先选择游戏目录。");
        return Task.Run(() =>
        {
            templates ??= new GameTemplates(install);
            return templates.Castle(template);
        });
    }

    private async Task<CastleDocument> ReadNamedCastle(CastleTemplate template)
    {
        var loaded = await ReadCastle(template);
        loaded.Title = $"{GameLibrary.Lords[template.Lord - 1].Name} · {template.Name}";
        return loaded;
    }

    private async Task OpenDefaultLord(LordIdentity identity)
    {
        await OpenTemplatePreview(new OriginalBehaviorResource(identity), WorkspacePage.Behavior);
    }

    private async Task<(LordDocument Document, LordDocument Baseline)> ReadDefaultLord(LordIdentity identity)
    {
        var data = await GetDefaultLords();
        var document = LordDocument.Parse(data[identity.Id - 1]);
        document.Title = $"{identity.Name} · 游戏默认";
        return (document, LordDocument.Parse(data[identity.Id - 1]));
    }

    private async Task<IReadOnlyList<string>> GetDefaultLords()
    {
        if (defaultLords is not null)
            return defaultLords;
        string install = gamePath ?? throw new InvalidDataException("请先选择游戏目录，或打开已有的 .lordjson 配置。");
        Status.Text = "正在从游戏读取默认行为…";
        UpdateGameStatus();
        var result = await App.ReadGameLords(install);
        if (result.Count != GameLibrary.Lords.Count)
            throw new InvalidDataException("游戏模板数量与当前领主库不匹配。");
        return defaultLords = result;
    }

    private async void OpenClick(object sender, RoutedEventArgs e) => await RunAsync(OpenDialog);
    private Task OpenDialog()
    {
        var dialog = new OpenFileDialog { Filter = FileFilter, CheckFileExists = true, Multiselect = true, Title = "打开游戏 AI 文件" };
        return WorkspaceMessageBox.ShowDialog(dialog, DialogOwner) == true ? OpenPaths(dialog.FileNames) : Task.CompletedTask;
    }

    private Task OpenFile(string path) => OpenPaths([path]);

    private static bool CanOpenPaths(IReadOnlyList<string> paths) => paths.Count switch
    {
        1 => Path.GetExtension(paths[0]).ToLowerInvariant() is ".lordjson" or ".aivjson" or ".aiv" or ".zip",
        2 => paths.Count(IsLordPath) == 1 && paths.Count(path => Path.GetExtension(path).ToLowerInvariant() is ".aivjson" or ".aiv") == 1,
        _ => false
    };

    private static bool IsLordPath(string path) => Path.GetExtension(path).Equals(".lordjson", StringComparison.OrdinalIgnoreCase);

    private async Task OpenPaths(IReadOnlyList<string> paths)
    {
        if (!CanOpenPaths(paths))
            throw new InvalidDataException(OpenFilesHelp);
        if (paths.Count == 1 && Path.GetExtension(paths[0]).Equals(".zip", StringComparison.OrdinalIgnoreCase))
        {
            await ImportLordBundle(paths[0]);
            return;
        }

        if (workspace is not null && paths.All(workspace.Owns))
        {
            foreach (string path in paths) OpenWorkspaceFile(path);
            return;
        }
        var owners = deployment.Installed().Where(local => paths.All(path => SamePath(Path.GetDirectoryName(Path.GetFullPath(path)), local.Directory)) &&
            paths.All(path => Path.GetExtension(path).ToLowerInvariant() is ".lordjson" or ".aivjson")).ToArray();
        if (owners.Length == 1)
        {
            var owner = owners[0];
            var entry = library.FirstOrDefault(entry => entry.Local is { } candidate && candidate.Name == owner.Name && candidate.IsCustom == owner.IsCustom)
                ?? new LibraryEntry(owner.Name, "本地领主", null, owner, null);
            await OpenLordFiles(entry);
            if (workspace is not null && (workspace.OriginalName == owner.Name || workspace.Name == owner.Name))
                foreach (string path in paths) OpenWorkspaceFile(workspace.Resolve("lord/" + Path.GetFileName(path)));
            return;
        }
        if (workspace is not null)
        {
            if (!ConfirmWorkspaceLeave()) return;
            ReleaseWorkspace();
        }

        string? behavior = paths.FirstOrDefault(IsLordPath);
        string? blueprint = paths.FirstOrDefault(path => !IsLordPath(path));
        if ((behavior is not null && !ConfirmDiscard(lord)) || (blueprint is not null && !ConfirmDiscard(castle)))
            return;
        bool legacy = string.Equals(Path.GetExtension(blueprint), ".aiv", StringComparison.OrdinalIgnoreCase);
        var loaded = await Task.Run(() => (
            Lord: behavior is null ? null : LordDocument.Load(behavior),
            Castle: blueprint is null ? null : legacy ? LegacyCastleImport.Load(blueprint) : CastleDocument.Load(blueprint)));
        if (loaded.Castle is { } castleDocument)
        {
            SetCastle(castleDocument);
            if (legacy && loaded.Lord is null)
                Status.Text = $"已导入 {castleDocument.Title}。另存为 .aivjson 即可在游戏中使用。";
        }
        if (loaded.Lord is { } lordDocument)
            SetLord(lordDocument, null);
    }

    private void WindowDragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
            return;
        e.Effects = !loading && e.Data.GetData(DataFormats.FileDrop) is string[] paths && CanOpenPaths(paths)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private async void WindowDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths)
            return;
        e.Handled = true;
        await RunAsync(() => OpenPaths(paths));
    }

    private async void DefaultLordClick(object? sender, EventArgs e) => await RunPreviewAsync(() => OpenDefaultLord(
        (LibraryList.SelectedItem as LibraryEntry)?.Identity ?? GameLibrary.Lords[0]));

    private void NewCastleClick(object? sender, EventArgs e) => Run(() =>
    {
        if (ReferenceEquals(sender, detachedEditor) && detachedProject is { } pinnedOwner && !ReferenceEquals(pinnedOwner, workbench.Active))
        { ExecuteOwnedBlueprintCommand(pinnedOwner, BlueprintCommand.New); return; }
        if (workbench.Active?.IsBusy == true) return;
        if (workspace is not null)
        {
            StoreEditorDrafts();
            OpenWorkspaceFile(workspace.AddDocument(CastleDocument.New(), "新蓝图"));
            RefreshLibrary();
            return;
        }
        if (ConfirmDiscard(castle))
        {
            var target = castleDraftTarget;
            var owner = LocalEntryFor(castle is null ? lord?.FilePath : castle.FilePath)?.Local;
            if (owner is not null)
                target = (deployment, owner);
            var document = CastleDocument.New();
            document.Title = "新蓝图";
            SetCastle(document, draftTarget: target);
        }
    });

    private void SetLord(LordDocument? document, LordDocument? baseline, string? baselineLabel = null, LordIdentity? identity = null, bool activate = true)
    {
        if (lord is not null)
            lord.Changed -= DocumentChanged;
        lord = document;
        openedDefaultLord = identity;
        if (lord is not null)
            lord.Changed += DocumentChanged;
        LordPane.ShowDocument(document, baseline, baselineLabel);
        UpdateLordProfile();
        CastlePane.SetLordFaction(document?.Value("lord_gfx_type"));
        if (activate && document is not null)
        {
            LordTab.IsChecked = true;
            Status.Text = $"已打开 {document.Title}";
        }
        UpdateState();
    }

    private void SetCastle(CastleDocument? document, CastleTemplate? template = null, bool activate = true,
        (LordDeployment Deployment, LocalLord Owner)? draftTarget = null)
    {
        SelectCastleHost(workbench.Active, activeCastleFile);
        if (castle is not null)
            castle.Changed -= DocumentChanged;
        castle = document;
        if (castle is not null && workspace is not null && activeCastleFile is Guid fileId)
        {
            if (!castleEditingSessions.TryGetValue(fileId, out var session)) castleEditingSessions[fileId] = session = new();
            castle.UseEditingSession(session);
        }
        openedCastleTemplate = template;
        castleDraftTarget = draftTarget;
        if (castle is not null)
            castle.Changed += DocumentChanged;
        CastlePane.ShowDocument(document);
        if (activate && document is not null)
        {
            CastleTab.IsChecked = true;
            Status.Text = draftTarget is { } target ? $"已为 {target.Owner.Name} 新建蓝图" : $"已打开 {document.Title}";
        }
        UpdateState();
    }

    private GameDocument? ActiveDocument => CastleTab.IsChecked == true ? castle : LordTab.IsChecked == true ? lord : null;

    private async void TabChanged(object sender, RoutedEventArgs e)
    {
        if (!initialized)
            return;
        if (activePreview is { } preview && AssetsTab.IsChecked != true)
        {
            preview.Page = CurrentPage;
            ApplyTemplatePresentation();
            if (!settingTemplatePage) await RunPreviewAsync(() => LoadTemplatePreview(preview));
            return;
        }
        if (activePreview is not null) { ExitTemplatePreview(false); UpdateProjectTabs(); }
        if (!settingTemplatePage && !bindingWorkspace && LordTab.IsChecked == true && lord is null && workspace is not null && CurrentLordContext()?.Identity is { } original && TemplatesAvailable)
        { await RunPreviewAsync(() => OpenTemplatePreview(new OriginalBehaviorResource(original), WorkspacePage.Behavior, workbench.Active?.Id)); return; }
        if (!settingTemplatePage && !bindingWorkspace && CastleTab.IsChecked == true && castle is null && workspace is not null && CurrentLordContext()?.Identity is { } castleOwner && TemplatesAvailable)
        { await RunPreviewAsync(() => OpenTemplatePreview(new OriginalCastleResource(GameLibrary.Templates(castleOwner).First()), WorkspacePage.Castle, workbench.Active?.Id)); return; }
        if (!bindingWorkspace) editorState.Page = CurrentPage;
        ApplyWorkspacePageVisibility();
        UpdateState();
        if (AssetsTab.IsChecked == true)
            await AssetsPane.LoadAsync();
        else
            AssetsPane.StopPlayback();
    }

    private void UpdateState()
    {
        if (!initialized)
            return;
        LordTab.Content = lord?.IsDirty == true ? "领主配置  ●" : "领主配置";
        CastleTab.Content = castle?.IsDirty == true ? "城堡蓝图  ●" : "城堡蓝图";
        SaveButton.IsEnabled = SaveAsButton.IsEnabled = ActiveDocument is not null;
        UndoButton.IsEnabled = ActiveDocument?.CanUndo == true;
        RedoButton.IsEnabled = ActiveDocument?.CanRedo == true;
        DeployButton.IsEnabled = ValidationButton.IsEnabled = lord is not null || castle is not null;
        var configLocation = SaveLocation(lord);
        LordPane.SetSaveLocation(configLocation.Label, configLocation.Destination);
        var blueprintLocation = SaveLocation(castle, castleDraftTarget?.Owner);
        CastlePane.SetSaveLocation(blueprintLocation.Label, blueprintLocation.Destination);
        UpdateWorkspaceState();
        UpdateCastleComparisonBaseline();
        UpdateBlueprintWindowState();
        UpdateProjectAvailability();
        ApplyTemplatePresentation();
    }

    private (string Label, string Destination) SaveLocation(GameDocument? document, LocalLord? draftOwner = null)
    {
        if (document?.FilePath is { } path)
        {
            string directory = Path.GetDirectoryName(path) ?? path;
            string name = LocalEntryFor(path)?.Label ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(directory));
            if (name.Length == 0)
                name = directory;
            return ($"保存到 {name}", path);
        }
        if (draftOwner is not null)
            return ($"保存到 {draftOwner.Name}", draftOwner.Directory);
        return ("首次保存时选择位置", "选择保存位置");
    }

    private void UpdateGameStatus()
    {
        bool installed = gamePath is not null;
        if (!installed && AssetsTab.IsChecked == true)
        {
            if (castle is not null && lord is null)
                CastleTab.IsChecked = true;
            else
                LordTab.IsChecked = true;
        }
        AssetsTab.IsEnabled = installed;
        AssetsTab.ToolTip = installed ? "浏览从游戏安装读取的素材（Ctrl+3）" : "在设置中连接游戏安装后可浏览原版素材。";
        LordPane.SetDefaultTemplateAvailable(TemplatesAvailable);
        DeployButton.Content = installed ? "部署到游戏" : "输出领主";
        GameStatus.Content = installed ? "游戏已连接" : "离线工作";
        GameStatus.ToolTip = gamePath ?? "可打开本地文件、制作头像或输出领主。设置游戏目录后可读取原版模板和素材。";
    }

    private void UpdateCompactLayout(Size size)
    {
        libraryPane.UseCompactLayout(size.Width < 970);
        filesPane.UseCompactLayout(size.Height < 625 && !recoveryMode);
        if (blueprintWindow is null) CastlePane.UseCompactLayout(size.Height < 625);
    }

    private void DocumentChanged(object? sender, EventArgs e)
    {
        if (sender is LordDocument config)
            CastlePane.SetLordFaction(config.Value("lord_gfx_type"));
        UpdateState();
    }
    private void EditorMessage(object? sender, string message)
    {
        Status.Text = message;
        blueprintWindow?.SetStatus(message);
    }
    private void UndoClick(object sender, RoutedEventArgs e) => Run(Undo);
    private void RedoClick(object sender, RoutedEventArgs e) => Run(RedoWorkspace);
    private void SaveClick(object sender, RoutedEventArgs e) => Run(() => SaveWorkspace());
    private void SaveConfigClick(object sender, RoutedEventArgs e) => Run(() => SaveWorkspace());
    private void SaveBlueprintClick(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (ReferenceEquals(sender, detachedEditor) && detachedProject is { } owner) WaitForUiTask(() => SaveProjectAsync(owner));
        else SaveWorkspace();
    });
    private void SaveAsClick(object sender, RoutedEventArgs e) => Run(() => Save(ActiveDocument, saveAs: true));
    private void RefreshClick(object sender, RoutedEventArgs e) => Run(RefreshWorkspaceLibrary);

    private void StandaloneAvatarClick(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (AvatarMakerWindow.Export(this, gamePath) is { } path)
        {
            Status.Text = $"已导出 {Path.GetFileName(path)}";
            Status.ToolTip = path;
        }
    });

    private LibraryEntry? SelectedEntry => LibraryList.SelectedItem as LibraryEntry;

    private LibraryEntry? OpenLordEntry()
    {
        if (workspace is not null && CurrentLordContext() is { } context)
            return new LibraryEntry(context.Name, context.SourceDescription, context.Identity, workspace.Owner,
                context.IsCustom ? CastleArtwork.CustomLordPortrait(workspace.Owner) : context.Identity is { } originalIdentity ? OriginalPortrait(originalIdentity) : null,
                context.IsCustom ? null : castleArtwork?.LordPortraitBackground);
        if (lord?.FilePath is { } path)
            return LocalEntryFor(path);
        return openedDefaultLord is { } identity ? library.FirstOrDefault(entry => entry.Identity == identity) : null;
    }

    private LibraryEntry? LocalEntryFor(string? path) => path is null ? null :
        library.FirstOrDefault(entry => entry.Local is { } local && SamePath(local.Directory, Path.GetDirectoryName(path)));

    private LibraryEntry? OpenCustomLord() => OpenLordEntry() is { Local.IsCustom: true } entry ? entry : null;

    private void UpdateLordProfile()
    {
        if (OpenLordEntry() is not { } entry)
        {
            LordPane.SetLordProfile(null);
            return;
        }
        var media = entry.Local is { IsCustom: true } local && workspace is not null ? new LordMediaSource(workspace.WorkingDeployment, local.Name, workspace) : null;
        LordPane.SetLordProfile(new LordEditor.LordProfile(entry.Label, entry.Portrait, entry.PortraitBackground, media));
    }

    private void ManageClick(object sender, RoutedEventArgs e)
    {
        if (loading || sender is not Button { ContextMenu: { } menu } button)
            return;
        CloneCustomItem.IsEnabled = ExportItem.IsEnabled = RenameLordItem.IsEnabled = SelectedEntry?.Local?.IsCustom == true;
        MakeAvatarItem.IsEnabled = ManageMediaItem.IsEnabled = SelectedEntry?.Local?.IsCustom == true;
        DeleteLordItem.IsEnabled = SelectedEntry?.Local?.IsCustom == true;
        OpenFolderItem.IsEnabled = SelectedEntry?.Local is not null;
        menu.PlacementTarget = button;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private async void NewLordClick(object? sender, EventArgs e) => await RunAsync(async () =>
    {
        var dialog = new NewLordWindow(deployment, gamePath is not null, SelectedEntry?.Identity, SelectedEntry?.Local, gamePath) { Owner = DialogOwner };
        if (dialog.ShowDialog() != true)
            return;
        if (dialog.ImportArchive is { } archive)
        {
            await ImportLordBundle(archive);
            return;
        }
        if (dialog.Behavior is not { } behavior || (workspace is null && (!ConfirmDiscard(lord) || !ConfirmDiscard(castle))))
            return;
        string baseline;
        if (behavior.Path is { } configPath)
            baseline = (await Task.Run(() => LordDocument.Load(configPath))).ToJson();
        else
            baseline = (await GetDefaultLords())[behavior.Identity!.Id - 1];
        var config = LordDocument.Parse(baseline);
        var blueprint = dialog.Castle switch
        {
            { Path: { } path } => await Task.Run(() => CastleDocument.Load(path)),
            { Template: { } template } => await ReadCastle(template),
            _ => CastleDocument.New()
        };
        string name = dialog.LordName;
        string? avatar = dialog.Avatar;
        var session = await Task.Run(() => LordWorkspaceSession.Create(deployment.DataDirectory, name, config, blueprint, avatar, WorkspaceCacheRoot));
        AdoptWorkspace(session);
        Status.Text = "已创建领主工作副本，保存全部后写入目标目录";
    });

    private async void CloneCustomClick(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (SelectedEntry is not { Local: { IsCustom: true } } selected) return;
        await OpenLordFiles(selected);
        if (workspace is not null && (SamePath(selected.Local!.Directory, workspace.Owner.Directory) || selected.Local.Name == workspace.OriginalName))
            CloneCurrentWorkspace();
    });

    private void MakeLordAvatarClick(object? sender, EventArgs e) => Run(() =>
    {
        if (OpenCustomLord()?.Local is { } local)
            EditAvatar(local);
    });

    private async void SelectedAvatarClick(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (SelectedEntry is not { Local: { IsCustom: true } } selected) return;
        await OpenLordFiles(selected);
        if (workspace is { IsCustom: true } && (SamePath(selected.Local!.Directory, workspace.Owner.Directory) || selected.Local.Name == workspace.OriginalName)) EditAvatar(workspace.Owner);
    });

    private void EditAvatar(LocalLord local)
    {
        if (workspace is not { IsCustom: true } || !SamePath(local.Directory, workspace.Owner.Directory))
            throw new InvalidOperationException("请先打开此领主工作区，再编辑头像。");
        string path = Path.Combine(workspace.Owner.Directory, "Avatar.png");
        if (AvatarMakerWindow.Pick(this, gamePath, path) is not { } png) return;
        if (!PrepareWorkspaceSnapshot()) return;
        workspace.WorkingDeployment.SaveAvatar(workspace.Name, png, overwrite: File.Exists(path));
        workspace.CaptureFiles(["lord/Avatar.png"]);
        RefreshLibrary();
        Status.Text = "已暂存头像，保存全部后生效";
    }

    private async void SelectedMediaClick(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (SelectedEntry is not { Local: { IsCustom: true } } entry) return;
        await OpenLordFiles(entry);
        if (workspace is not null && (workspace.Name == entry.Local!.Name || workspace.OriginalName == entry.Local.Name))
        {
            LordTab.IsChecked = true;
            LordPane.OpenMedia();
        }
    });

    private async void ImportBundleClick(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        var dialog = new OpenFileDialog { Title = "导入自定义领主", Filter = "领主 ZIP|*.zip" };
        if (WorkspaceMessageBox.ShowDialog(dialog, DialogOwner) == true)
            await ImportLordBundle(dialog.FileName);
    });

    private async Task ImportLordBundle(string archive)
    {
        if (workspace is null && (!ConfirmDiscard(lord) || !ConfirmDiscard(castle))) return;
        var session = await Task.Run(() => LordWorkspaceSession.Import(deployment.DataDirectory, archive, WorkspaceCacheRoot));
        AdoptWorkspace(session);
        Status.Text = "已导入工作副本，保存全部后安装；同名时可先为领主改名";
    }

    private async void ExportBundleClick(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (SelectedEntry is not { Local: { IsCustom: true } } selected) return;
        await OpenLordFiles(selected);
        if (workspace is not null && (SamePath(selected.Local!.Directory, workspace.Owner.Directory) || selected.Local.Name == workspace.OriginalName))
            ExportCurrentWorkspace();
    });

    private void OpenLordFolderClick(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (SelectedEntry?.Local is { } local && Directory.Exists(local.Directory))
            Process.Start(new ProcessStartInfo(local.Directory) { UseShellExecute = true });
    });

    private void ShowInstalled(string directory)
    {
        string name = Path.GetFileName(directory);
        if (LibraryScope.SelectedIndex == 2)
            LibraryScope.SelectedIndex = 1;
        if (!name.Contains(LibrarySearch.Text.Trim(), StringComparison.OrdinalIgnoreCase))
            LibrarySearch.Clear();
        RefreshLibrary();
        filesPane.SetExpanded(true);
        LibraryList.SelectedItem = library.FirstOrDefault(entry => entry.Local is { IsCustom: true } local && local.Name == name);
        if (LibraryList.SelectedItem is { } item)
            LibraryList.ScrollIntoView(item);
        Status.Text = gamePath is null ? $"已写入 {name}" : $"已安装 {name}";
        Status.ToolTip = directory;
    }

    private bool Save(GameDocument? document, bool saveAs = false)
    {
        if (workspace is not null) return saveAs ? SaveWorkspaceFileAs(document) : SaveWorkspace();
        if (document is null)
            return false;
        if (document is CastleDocument && !CastlePane.ResolveBrushDraft()) return false;
        ApplyPending(document);
        string? path = document.FilePath;
        if (path is null && !saveAs && document is CastleDocument blueprint && castleDraftTarget is { } target)
        {
            try { path = OperationWindow.Run(DialogOwner, "保存新蓝图", _ => target.Deployment.SaveNewBlueprintAsync(target.Owner, blueprint)); }
            catch (InvalidDataException error)
            {
                throw new InvalidDataException($"{error.Message}\n请修正后保存，或另存为普通草稿。", error);
            }
            CompleteSave(document, path);
            return true;
        }
        if (path is null || saveAs)
        {
            string extension = document is LordDocument ? ".lordjson" : ".aivjson";
            var dialog = new SaveFileDialog
            {
                Filter = $"{(document is LordDocument ? "领主行为" : "城堡蓝图")}|*{extension}",
                DefaultExt = extension,
                AddExtension = true,
                FileName = document.Title,
                OverwritePrompt = true,
                Title = saveAs ? "另存为" : document is LordDocument ? "保存配置" : "保存蓝图"
            };
            if (WorkspaceMessageBox.ShowDialog(dialog, DialogOwner) != true)
                return false;
            path = dialog.FileName;
            if (!Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"文件扩展名需要是 {extension}。");
        }
        Action? saveMedia = document is LordDocument ? LordPane.PrepareMediaTextSave() : null;
        OperationWindow.Run(DialogOwner, "保存文件", _ => deployment.SaveDocumentAsync(document, path));
        try { saveMedia?.Invoke(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or DecoderFallbackException)
        {
            Status.Text = "已保存行为配置，称号和字幕待保存";
            Status.ToolTip = path;
            throw new IOException($"行为配置已保存，称号和字幕保存失败。\n{error.Message}", error);
        }
        CompleteSave(document, path);
        return true;
    }

    private void CompleteSave(GameDocument document, string path)
    {
        if (document is CastleDocument)
            castleDraftTarget = null;
        RefreshLibrary();
        if (SelectedEntry?.Local is { } selected && SamePath(selected.Directory, Path.GetDirectoryName(path)) &&
            LibraryFiles.Items.OfType<LibraryFile>().FirstOrDefault(file => SamePath(file.Path, path)) is { } saved)
        {
            LibraryFiles.SelectedItem = saved;
            LibraryFiles.ScrollIntoView(saved);
        }
        Status.Text = $"已保存 {Path.GetFileName(path)}";
        Status.ToolTip = path;
    }

    private bool ConfirmDiscard(GameDocument? document)
    {
        if (workspace is not null) return ConfirmWorkspaceLeave();
        if (document is null)
            return true;
        if (document is CastleDocument && !CastlePane.ResolveBrushDraft()) return false;
        bool confirmMedia = document is LordDocument;
        try { ApplyPending(document); }
        catch (FormatException error)
        {
            return WorkspaceMessageBox.Show(DialogOwner, $"{error.Message}\n\n是否舍弃“{document.Title}”中所有未保存的修改？", "未保存的修改",
                MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes &&
                (!confirmMedia || LordPane.ConfirmMediaChanges());
        }
        if (!document.IsDirty)
            return !confirmMedia || LordPane.ConfirmMediaChanges();
        return WorkspaceMessageBox.Show(DialogOwner, $"“{document.Title}”有未保存的修改。是否先保存？", "未保存的修改",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question) switch
        {
            MessageBoxResult.Yes => Save(document),
            MessageBoxResult.No => !confirmMedia || LordPane.ConfirmMediaChanges(),
            _ => false
        };
    }

    private void WindowClosing(object? sender, CancelEventArgs e)
    {
        if (loading || WorkspaceMessageBox.IsShowing || OperationWindow.IsBusy || workbench.Sessions.Any(project => project.IsBusy) || saveAllCancellation is not null)
        {
            e.Cancel = true;
            return;
        }
        e.Cancel = true;
        Run(() => e.Cancel = !ConfirmAllWorkspaces() || workspace is null && (!ConfirmDiscard(lord) || !ConfirmDiscard(castle)));
        if (!e.Cancel)
        {
            try { SaveSettings(configuredGamePath, deployment.DataDirectory, artworkBindings, ffmpegPath, workOffline); }
            catch(Exception error) when(error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                DiagnosticLog.Error("退出时保存配置",error);
                if(WorkspaceMessageBox.Show(DialogOwner,"配置未能保存，原文件已保留。\n"+error.Message+"\n仍要退出吗？","配置保存失败",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No) != MessageBoxResult.Yes)
                { e.Cancel=true; return; }
            }
            closingMainWindow = true;
            blueprintWindow?.Close();
            draftTimer?.Stop();
            workbench.Dispose();
            templates?.Dispose();
        }
    }

    private void ValidateClick(object sender, RoutedEventArgs e) => Run(CheckWorkspace);

    private void DeployClick(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (workspace is not null)
        {
            if (!PrepareWorkspaceSnapshot()) return;
            if (!PreparePublicationAudio()) return;
            var snapshot = Workflow.CaptureOutputSnapshot();
            OperationWindow.Run(DialogOwner, "检查输出内容", _ => Task.Run(() => WorkspaceCommitService.ValidateForPublication(snapshot)));
            var name = new WorkspaceOutputWindow(snapshot, workspace.TargetDirectory, deployment.DataDirectory,
                workspace.IsCustom && !workspace.IsNew ? workspace.TargetDirectory : null) { Owner = DialogOwner };
            if (name.ShowDialog() != true) return;
            if (workspace.IsCustom && name.TargetName == workspace.Name && !workspace.IsNew && SamePath(workspace.DataDirectory, deployment.DataDirectory))
            {
                if (SaveWorkspace()) Status.Text = "已将当前作品全部保存到领主目录";
                return;
            }
            string target = OperationWindow.Run(DialogOwner, "输出领主", progress => Workflow.DeployAsync(snapshot, new(deployment.DataDirectory, name.TargetName, name.ReplaceExisting, name.TargetFingerprint), progress));
            Status.Text = "已输出当前作品 · " + target;
            RefreshLibrary();
            return;
        }
        ApplyPending(lord);
        ApplyPending(castle);
        if (!CastlePane.ResolveBrushDraft()) return;
        var dialog = new DeploymentWindow(deployment, lord, castle, openedDefaultLord, null, gamePath) { Owner = DialogOwner };
        if (dialog.ShowDialog() == true) { Status.Text = "已输出到 " + dialog.Destination; RefreshLibrary(); }
    });

    private async void SettingsClick(object sender, RoutedEventArgs e) => await ShowSettingsAsync();

    private async Task ShowSettingsAsync(string? focus = null)
    {
        if (workbench.Sessions.Any(project => project.IsBusy)) { Status.Text = "请等待作品保存完成后更改全局设置。"; return; }
        Run(() =>
        {
            var dialog = new SettingsWindow(gamePath ?? configuredGamePath, deployment.DataDirectory, ffmpegPath, workOffline,
                owner => new StorageWindow(deployment.DataDirectory, WorkspaceCacheRoot, workspace) { Owner = owner }.ShowDialog()) { SupportRequested = SettingsSupport,ConfigurationRequested=SettingsConfiguration,RecoveryRequested=SettingsRecovery,UpdatesRequested=SettingsUpdates };
            dialog.SetUpdatePreferences(checkForUpdates, includePrereleaseUpdates);
            if(DialogOwner.IsVisible) dialog.Owner=DialogOwner;
            dialog.SetConfigurationStatus(configurationRestartRequired ? "配置已恢复，重启后再修改设置。" : configurationState.Message,configurationState.CanWrite && !configurationRestartRequired);
            dialog.FocusSection(focus);
            if (dialog.ShowDialog() != true)
                return;
            RequireConfigurationWritable();
            string? selectedGame = dialog.WorkOffline ? null : GameLibrary.FindInstallation(dialog.GamePath);
            var updated = new LordDeployment(dialog.DataDirectory);
            bool dataChanged = !string.Equals(deployment.DataDirectory, updated.DataDirectory, StringComparison.OrdinalIgnoreCase);
            if (dataChanged && workspace is not null)
            {
                if (!ConfirmAllWorkspaces()) return;
                ReleaseAllWorkspaces();
            }
            if (dataChanged && !LordPane.ConfirmMediaChanges())
                return;
            string? preferred = dialog.GamePath;
            bool previousCheck = checkForUpdates, previousChannel = includePrereleaseUpdates;
            checkForUpdates = dialog.CheckForUpdates; includePrereleaseUpdates = dialog.IncludePrereleaseUpdates;
            try
            {
            SaveSettings(preferred, updated.DataDirectory, artworkBindings, dialog.FfmpegPath, dialog.WorkOffline);
            }
            catch { checkForUpdates = previousCheck; includePrereleaseUpdates = previousChannel; throw; }
            if (previousChannel != includePrereleaseUpdates) { availableUpdate = null; preparedUpdate = null; UpdateButton.Content = "软件更新"; }
            configuredGamePath = preferred;
            ffmpegPath = dialog.FfmpegPath;
            workOffline = dialog.WorkOffline;
            bool gameChanged = !string.Equals(gamePath, selectedGame, StringComparison.OrdinalIgnoreCase);
            if (gameChanged)
            {
                templates?.Dispose();
                templates = null;
                defaultLords = null;
            }
            gamePath = selectedGame;
            if (dataChanged)
                deployment = updated;
            if (gameChanged)
                ConfigureGameAssets();
            LordPane.ConfigureVoiceConverter(ffmpegPath);
            UpdateGameStatus();
            RefreshLibrary();
            Status.Text = "已保存设置";
        });
        await OpenStartupFile();
        await RestoreArtworkAsync();
        if (AssetsTab.IsChecked == true)
            await AssetsPane.LoadAsync();
    }

    private async void WindowKeyDown(object sender, KeyEventArgs e)
    {
        if (loading || OperationWindow.IsBusy)
            return;
        ModifierKeys modifiers = Keyboard.Modifiers;
        if (HandleTemplateKey(e.Key == Key.System ? e.SystemKey : e.Key, modifiers)) { e.Handled = true; return; }
        if (e.Key == Key.F1 && modifiers == ModifierKeys.Shift)
        {
            e.Handled = true; ShortcutReference.Show(this, CurrentShortcutPage); return;
        }
        if(activePreview is null && CastleTab.IsChecked==true && !ReferenceEquals(CastlePane, detachedEditor) && CastlePane.HandleInteractionKey(e.Key==Key.System?e.SystemKey:e.Key,modifiers,e.OriginalSource as DependencyObject)) { e.Handled=true; return; }
        if (activePreview is null && CastleTab.IsChecked == true && !ReferenceEquals(CastlePane, detachedEditor) && CastlePane.TryHandleNavigationKey(e.Key, modifiers, e.OriginalSource as DependencyObject))
        { e.Handled = true; return; }
        if (e.Key == Key.F1 && modifiers == ModifierKeys.None)
        {
            e.Handled = true; await ShowSupportAsync("start"); return;
        }
        if (e.Key == Key.S && (modifiers == ModifierKeys.Control || modifiers == (ModifierKeys.Control | ModifierKeys.Shift)))
        {
            e.Handled = true;
            Run(() => { if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) Save(ActiveDocument, true); else SaveWorkspace(); });
        }
        else if (e.Key == Key.O && modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            await RunAsync(OpenDialog);
        }
        else if (e.Key == Key.N && modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            if (CastleTab.IsChecked == true)
                NewCastleClick(this, e);
            else if (workspace is not null)
                await RunAsync(AddBehavior);
            else
                NewLordClick(this, e);
        }
        else if (e.Key == Key.F && modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            if (activePreview is not null && TemplatePane.FocusSearch()) return;
            if (AssetsTab.IsChecked == true)
                AssetsPane.FocusSearch();
            else if (LordTab.IsChecked != true || !LordPane.FocusSearch())
            {
                libraryPane.SetExpanded(true);
                LibrarySearch.Focus();
                LibrarySearch.SelectAll();
            }
        }
        else if ((e.Key is Key.D0 or Key.D1 or Key.D2 or Key.D3) && modifiers == ModifierKeys.Control)
        {
            var tab = e.Key switch { Key.D0 => OverviewTab, Key.D1 => LordTab, Key.D2 => CastleTab, _ => AssetsTab };
            if (tab.IsEnabled)
                tab.IsChecked = true;
            e.Handled = true;
        }
        else if (e.Key == Key.Z && modifiers == ModifierKeys.Control && Keyboard.FocusedElement is not TextBox)
        {
            e.Handled = true;
            Run(Undo);
        }
        else if (e.Key == Key.Y && modifiers == ModifierKeys.Control && Keyboard.FocusedElement is not TextBox)
        {
            e.Handled = true;
            Run(RedoWorkspace);
        }
    }

    private void Run(Action action)
    {
        if (loading || OperationWindow.IsBusy)
            return;
        try { action(); }
        catch (Exception error) { ShowError(error); }
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (loading || OperationWindow.IsBusy)
            return;
        loading = true;
        blueprintWindow?.SetBusy(true);
        try { await action(); }
        catch (Exception error) { ShowError(error); }
        finally { loading = false; blueprintWindow?.SetBusy(false); }
    }

    private void ShowError(Exception error)
    {
        DiagnosticLog.Error("界面操作", error);
        Status.Text = error.Message;
        WorkspaceMessageBox.Show(DialogOwner, error.Message, "Nephren", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void ApplyPending(GameDocument? document)
    {
        if (document is LordDocument)
            LordPane.ApplyPending();
        else if (document is CastleDocument)
            CastlePane.ApplyPending();
    }

    private void Undo()
    {
        if (workbench.Active?.IsBusy == true) return;
        if (CastlePane.HasPlacementDraft && (workspace is not null || ActiveDocument is CastleDocument)) { CastlePane.CancelWorkspaceDraft(); return; }
        if (workspace is not null)
        {
            if (!PrepareWorkspaceSnapshot()) return;
            workspace.Undo();
            return;
        }
        ApplyPending(ActiveDocument);
        ActiveDocument?.Undo();
    }
}
