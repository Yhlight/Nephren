using System.Collections;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Nephren.Core;
using Nephren.Desktop;

internal static partial class DesktopRegression
{
    private static BitmapSource PreviewImage(CastleCanvas map, bool entire, int edge) => (BitmapSource)Call(map, "CreatePreviewImage",
        Enum.Parse(typeof(CastleCanvas).Assembly.GetType("Nephren.Desktop.BlueprintImageScope")!, entire ? "EntireBlueprint" : "CurrentView"), edge)!;
    private static byte[] PreviewPixels(BitmapSource image)
    {
        byte[] pixels = new byte[image.PixelWidth * image.PixelHeight * 4]; image.CopyPixels(pixels, image.PixelWidth * 4, 0); return pixels;
    }
    private static void SavePreview(BitmapSource image, string path)
    {
        try { typeof(CastleCanvas).Assembly.GetType("Nephren.Desktop.BlueprintPreviewPng")!.GetMethod("Save", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [image, path]); }
        catch (TargetInvocationException error) when (error.InnerException is not null) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException).Throw(); }
    }
    private static void BlueprintPreviewExportIsolation(MainWindow window, LordWorkspaceSession session, string root)
    {
        var editor = CopyEditor(window); var document = CopyDocument(window); var map = (CastleCanvas)Field(editor, "Map")!;
        document.InsertSteps(1, [new(25, [3030, 3031, 3032], false), new(110, [4040], false), new(74, [4650], false)]);
        document.InsertMarker(6, 4040);
        var artworkType = typeof(CastleCanvas).Assembly.GetType("Nephren.Desktop.CastleArtwork")!;
        var artwork = Activator.CreateInstance(artworkType, [Path.Combine(root, "no-game")])!;
        byte[] spritePixels = Enumerable.Range(0, 256).SelectMany(_ => new byte[] { 12, 65, 245, 255 }).ToArray();
        var sprite = BitmapSource.Create(16, 16, 96, 96, PixelFormats.Bgra32, null, spritePixels, 64); sprite.Freeze();
        artworkType.GetMethod("SetOverride")!.Invoke(artwork, [110, sprite]); Call(map, "SetArtwork", artwork);
        Call(map, "SetLayers", true, true, true, true, false);
        ((CheckBox)Field(editor, "FollowSelection")!).IsChecked = false;
        ((CheckBox)Field(editor, "ShowFuture")!).IsChecked = false;
        Call(editor, "ReviewTo", 1); Call(editor, "SelectSteps", new[] { 1 }, 1, Array.Empty<int>());
        RenderMap(map); map.CenterOn(new(40, 40));
        ((TextBox)Field(editor, "PauseDelay")!).Text = "raw preview export input";
        document.SetLayoutLocks(new HashSet<int> { 1 }, new HashSet<int>(), true);
        Call(map, "SetMergeAreas", new[] { new CastleCellBounds(29, 29, 34, 34) });
        Call(map, "SetMergePreview", new[] { 3030 });
        map.GetType().GetField("hover", Hidden)!.SetValue(map, new CastleCell(30, 30));
        string json = document.ToJson(), draft = (string)Call(editor, "CaptureDraft")!;
        var center = Field(map, "center"); double zoom = map.Zoom; var size = map.RenderSize;
        int builds = (int)map.GetType().GetProperty("NumberLayoutBuildCount", Hidden)!.GetValue(map)!;
        var full = PreviewImage(map, true, 2048); var current = PreviewImage(map, false, 800);
        Assert(full.IsFrozen && full.PixelWidth == 2048 && full.PixelHeight == 2048 && full.DpiX == 96, "Full blueprint export has incorrect pixels or DPI.");
        byte[] fullPixels = PreviewPixels(full); int spriteCount = 0;
        for (int index = 0; index < fullPixels.Length; index += 4) if (fullPixels[index] == 12 && fullPixels[index + 1] == 65 && fullPixels[index + 2] == 245) spriteCount++;
        Assert(spriteCount > 100, "Export lost building artwork from the live canvas.");
        Assert(current.IsFrozen && current.PixelWidth == 800 && current.PixelHeight == 600, "Current-view export lost the canvas aspect ratio.");
        Assert(Equals(center, Field(map, "center")) && zoom == map.Zoom && size == map.RenderSize &&
            builds == (int)map.GetType().GetProperty("NumberLayoutBuildCount", Hidden)!.GetValue(map)!, "Export changed the live canvas view or number cache.");
        Assert(document.ToJson() == json && (string)Call(editor, "CaptureDraft")! == draft && document.LockedSteps.SetEquals([1]), "Export changed document data, locks or pending input.");
        Call(editor, "SelectSteps", new[] { 2 }, 2, new[] { 0 });
        Call(map, "SetMergeAreas", new[] { new CastleCellBounds(50, 50, 60, 60) }); Call(map, "SetMergePreview", new[] { 5050 });
        map.GetType().GetField("hover", Hidden)!.SetValue(map, new CastleCell(40, 40));
        Assert(PreviewPixels(current).SequenceEqual(PreviewPixels(PreviewImage(map, false, 800))), "Selection, hover, locks or merge overlays leaked into the image.");
        Call(editor, "ReviewTo", 3);
        Assert(!PreviewPixels(current).SequenceEqual(PreviewPixels(PreviewImage(map, false, 800))), "Current-view export ignored construction progress.");
        Assert(PreviewPixels(full).SequenceEqual(PreviewPixels(PreviewImage(map, true, 2048))), "Full export depended on construction progress or editing overlays.");
        var large = PreviewImage(map, true, 4096); Assert(large.PixelWidth == 4096 && large.PixelHeight == 4096, "4096-pixel export failed.");
        string evidence = DisplayEvidence(); SavePreview(full, Path.Combine(evidence, "preview8-full-blueprint.png")); SavePreview(current, Path.Combine(evidence, "preview8-current-view.png"));
        Console.WriteLine("INFO Preview PNG evidence " + evidence);
    }
    private static void BlueprintPreviewExportFiles(MainWindow window, LordWorkspaceSession session, string root)
    {
        var map = (CastleCanvas)Field(CopyEditor(window), "Map")!; RenderMap(map);
        var image = PreviewImage(map, true, 1024);
        string directory = Directory.CreateDirectory(Path.Combine(root, "中文 空格 图像")).FullName, path = Path.Combine(directory, "城堡预览.png");
        Task.Run(() => SavePreview(image, path)).GetAwaiter().GetResult();
        using (var stream = File.OpenRead(path))
        {
            var decoder = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            Assert(decoder.Frames[0].PixelWidth == 1024 && decoder.Frames[0].PixelHeight == 1024 && PreviewPixels(image).SequenceEqual(PreviewPixels(decoder.Frames[0])), "Exported PNG did not preserve rendered pixels.");
        }
        byte[] original = File.ReadAllBytes(path);
        using (var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            bool failed = false;
            try { SavePreview(image, path); } catch (IOException) { failed = true; } catch (UnauthorizedAccessException) { failed = true; }
            Assert(failed, "Export unexpectedly replaced a locked destination.");
        }
        Assert(original.SequenceEqual(File.ReadAllBytes(path)) && Directory.GetFiles(directory).Length == 1, "Failed export damaged the previous image or left a temporary file.");
        SavePreview(image, path);
        Assert(Directory.GetFiles(directory).Length == 1, "Successful export left temporary data.");
    }
    private static object NewShortcutWindow(string page) => Activator.CreateInstance(typeof(CastleCanvas).Assembly.GetType("Nephren.Desktop.ShortcutWindow")!, Hidden, null, [page], null)!;
    private static string ShortcutPageId(object page) => (string)page.GetType().GetProperty("Id")!.GetValue(page)!;
    private static void PreviewShortcutPages(MainWindow window, LordWorkspaceSession session, string root)
    {
        var editor = CopyEditor(window); ShowReview(window, editor);
        ((TextBox)Field(editor, "PauseDelay")!).Text = "shortcut window raw draft";
        string draft = (string)Call(editor, "CaptureDraft")!, json = CopyDocument(window).ToJson();
        bool inspected = false;
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            var dialog = Application.Current.Windows.Cast<Window>().Single(item => item.Title == "快捷键");
            Assert(ReferenceEquals(dialog.Owner, window) && !window.IsEnabled, "Shortcut lookup did not own and protect its workspace.");
            var page = (ComboBox)Field(dialog, "page")!; var search = (TextBox)Field(dialog, "search")!;
            Assert(ShortcutPageId(page.SelectedItem) == "blueprint", "Bottom shortcut entry did not open the current page.");
            var scroll = (ScrollViewer)Field(dialog, "scroll")!;
            dialog.UpdateLayout(); scroll.ScrollToEnd(); dialog.UpdateLayout();
            Assert(scroll.VerticalOffset > 0, "Shortcut scrolling test did not reach the lower commands.");
            page.SelectedItem = page.Items.Cast<object>().Single(item => ShortcutPageId(item) == "behavior"); dialog.UpdateLayout();
            Assert(scroll.VerticalOffset == 0, "Switching shortcut pages retained the previous scroll position.");
            page.SelectedItem = page.Items.Cast<object>().Single(item => ShortcutPageId(item) == "blueprint");
            search.Text = "Ctrl+Shift+E";
            Assert(StorageChildren(dialog).OfType<TextBlock>().Any(text => text.Text == "导出蓝图预览图"), "Shortcut search did not find the PNG export command.");
            page.SelectedItem = page.Items.Cast<object>().Single(item => ShortcutPageId(item) == "recovery"); search.Text = "连续";
            Assert(StorageChildren(dialog).OfType<TextBlock>().Any(text => text.Text == "连续选择一段记录"), "Page-specific shortcut search failed.");
            page.SelectedItem = page.Items.Cast<object>().Single(item => ShortcutPageId(item) == "behavior"); search.Text = "";
            Assert(StorageChildren(dialog).OfType<TextBlock>().Any(text => text.Text == "应用当前参数输入") &&
                !StorageChildren(dialog).OfType<TextBlock>().Any(text => text.Text == "导出蓝图预览图"), "Shortcut pages mixed unrelated actions.");
            inspected = true; dialog.Close();
        }));
        ((Button)Field(window, "ShortcutsButton")!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert(inspected && window.IsEnabled && (string)Call(editor, "CaptureDraft")! == draft && CopyDocument(window).ToJson() == json, "Shortcut lookup changed pending edits or failed to restore its owner.");
        foreach (var (tab, page) in new[] { ("OverviewTab", "overview"), ("LordTab", "behavior"), ("CastleTab", "blueprint") })
        {
            ((System.Windows.Controls.Primitives.ToggleButton)Field(window, tab)!).IsChecked = true;
            Assert((string)window.GetType().GetProperty("CurrentShortcutPage", Hidden)!.GetValue(window)! == page, "Shortcut context did not follow the work page.");
        }
        Call(window, "DetachCastle", false);
        var detached = (Window)Field(window, "blueprintWindow")!;
        detached.Show(); detached.UpdateLayout();
        bool detachedInspected = false;
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            var dialog = Application.Current.Windows.Cast<Window>().Single(item => item.Title == "快捷键");
            Assert(ReferenceEquals(dialog.Owner, detached) && ShortcutPageId(((ComboBox)Field(dialog, "page")!).SelectedItem) == "blueprint", "Detached shortcut lookup lost the blueprint context.");
            detachedInspected = true; dialog.Close();
        }));
        ((Button)Field(detached, "ShortcutsButton")!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert(detachedInspected && detached.IsEnabled, "Detached shortcut lookup did not restore the editor."); detached.Close();
    }
    private static void PreviewExportShortcutLayout(MainWindow window, LordWorkspaceSession session, string root)
    {
        var editor = CopyEditor(window); window.Width = 760; window.Height = 460; ShowReview(window, editor);
        var export = (Button)Field(editor, "ExportPreviewButton")!; var palette = (ListBox)Field(editor, "ToolList")!;
        Assert(export.IsVisible && export.ActualWidth > 60 && palette.ActualHeight >= 32, "Export command squeezed out the compact blueprint tools.");
        var options = (Window)Activator.CreateInstance(typeof(CastleCanvas).Assembly.GetType("Nephren.Desktop.BlueprintImageExportWindow")!, Hidden, null, [], null)!;
        try
        {
            options.Owner = window; options.Show(); options.UpdateLayout();
            Assert((int)options.GetType().GetProperty("LongEdge", Hidden)!.GetValue(options)! == 2048, "PNG dialog did not default to 2048 pixels.");
            ((ComboBox)Field(options, "scope")!).SelectedIndex = 1; ((ComboBox)Field(options, "resolution")!).SelectedItem = 4096;
            Assert(options.GetType().GetProperty("Scope", Hidden)!.GetValue(options)!.ToString() == "CurrentView" &&
                (int)options.GetType().GetProperty("LongEdge", Hidden)!.GetValue(options)! == 4096, "PNG export choices did not reach the renderer options.");
            ((ComboBox)Field(options, "scope")!).SelectedIndex = 0; ((ComboBox)Field(options, "resolution")!).SelectedItem = 2048;
            SaveVisual((FrameworkElement)options.Content, (int)((FrameworkElement)options.Content).ActualWidth, (int)((FrameworkElement)options.Content).ActualHeight, Path.Combine(DisplayEvidence(), "preview8-export-options.png"));
        }
        finally { options.Close(); }
        var buttons = new[] { "ShortcutsButton", "SupportButton", "RecoveryCenterButton", "ConfigurationButton", "UpdateButton" }.Select(name => (Button)Field(window, name)!).ToArray();
        var bounds = buttons.Select(button => new Rect(button.TranslatePoint(new Point(), window), button.RenderSize)).ToArray();
        Assert(bounds.All(rect => rect.Left >= 0 && rect.Right <= window.ActualWidth && rect.Bottom <= window.ActualHeight), "Bottom shortcut entry overflowed the compact window.");
        for (int index = 0; index < bounds.Length; index++) for (int other = index + 1; other < bounds.Length; other++) Assert(!bounds[index].IntersectsWith(bounds[other]), "Bottom commands overlap.");
        var dialog = (Window)NewShortcutWindow("blueprint");
        try
        {
            dialog.Width = 600; dialog.Height = 420; dialog.Owner = window; dialog.Show(); dialog.UpdateLayout();
            var search = (TextBox)Field(dialog, "search")!; var page = (ComboBox)Field(dialog, "page")!;
            Assert(search.ActualWidth > 180 && page.ActualWidth > 150 && StorageChildren(dialog).OfType<ScrollViewer>().Any(view => view.ActualHeight > 100), "Compact shortcut lookup lost its filters or scrollable content.");
            SaveVisual((FrameworkElement)dialog.Content, (int)((FrameworkElement)dialog.Content).ActualWidth, (int)((FrameworkElement)dialog.Content).ActualHeight, Path.Combine(DisplayEvidence(), "preview8-shortcuts-compact.png"));
        }
        finally { dialog.Close(); }
    }
}
