using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Nephren.Core;
using Nephren.Desktop;

internal static partial class DesktopRegression
{
    private static Window PublicHelp(MainWindow window,string section = "start",bool allowStart = true)
    {
        var context = Call(window,"SupportContext",(object?)null)!;
        return (Window)Activator.CreateInstance(typeof(MainWindow).Assembly.GetType("Nephren.Desktop.SupportWindow")!,Hidden,null,[context,section,allowStart],null)!;
    }
    private static void StarterWorkspace(MainWindow window,LordWorkspaceSession session,string root)
    {
        string path = Path.Combine(AppContext.BaseDirectory,"samples","IndustryDemo.lordjson");
        byte[] before = SHA256.HashData(File.ReadAllBytes(path));
        string[] originalFiles = Directory.GetFiles(session.TargetDirectory).Order().ToArray();
        ((Task)Call(window,"OpenDemoWorkspace")!).GetAwaiter().GetResult();
        var example = (LordWorkspaceSession)Field(window,"workspace")!;
        Assert(example.IsNew && example.IsDirty && example.Name.StartsWith("产业示例") && example.Snapshot.Files.Any(file=>file.Path.EndsWith(".aivjson")),"Starter did not create an independent editable project.");
        Assert(!Directory.Exists(example.TargetDirectory) && Directory.GetFiles(session.TargetDirectory).Order().SequenceEqual(originalFiles),"Opening the sample installed data or altered the previous project.");
        Assert(SHA256.HashData(File.ReadAllBytes(path)).SequenceEqual(before),"Starter modified its bundled source.");
        Assert((bool)Call(window,"SaveWorkspace")!,"A complete starter could not be saved.");
        Assert(Directory.Exists(example.TargetDirectory) && !example.IsDirty && SHA256.HashData(File.ReadAllBytes(path)).SequenceEqual(before),"Saving a starter overwrote the bundled sample.");
    }
    private static void PublicDiagnosticDrafts(MainWindow window,LordWorkspaceSession session,string root)
    {
        HpInput(window).Text = "pending-public-input";
        var dialog = PublicHelp(window,"environment");
        Call(dialog,"RefreshEnvironment");
        string pending = session.PendingState;
        Assert(pending.Contains("pending-public-input") && HpInput(window).Text == "pending-public-input","Environment inspection lost a raw field draft.");
        string? copied = null;
        dialog.GetType().GetField("CopyText",Hidden)!.SetValue(dialog,new Action<string>(text=>copied=text));
        Call(dialog,"CopyEnvironment");
        Assert(copied is not null && !copied.Contains(root,StringComparison.OrdinalIgnoreCase),"Environment copying exposed the fixture's absolute paths.");
        ((TextBox)Field(dialog,"reproduction")!).Text = "步骤：打开文件；预期保存；实际失败。";
        Call(dialog,"GeneratePreview");
        var preview = (TextBox)Field(dialog,"preview")!;
        var reviewed = (CheckBox)Field(dialog,"reviewed")!;
        var export = (Button)Field(dialog,"export")!;
        Assert(preview.Text.Contains("Nephren") && !export.IsEnabled && reviewed.IsChecked != true,"Diagnostic output bypassed preview review.");
        string output = Path.Combine(root,"reviewed.zip");
        try { Call(dialog,"SaveReport",output); throw new InvalidOperationException("Unreviewed diagnostics were exported."); } catch (InvalidOperationException error) when (error.Message.Contains("预览")) { }
        preview.Text += "\n人工检查后的补充说明";
        reviewed.IsChecked = true;
        Assert(export.IsEnabled,"Editing a report prevented explicit review.");
        Call(dialog,"SaveReport",output);
        using (var archive = ZipFile.OpenRead(output))
        using (var reader = new StreamReader(archive.GetEntry("diagnostic-report.txt")!.Open()))
            Assert(reader.ReadToEnd().Contains("人工检查后的补充说明"),"Export ignored the reviewed preview.");
        ((TextBox)Field(dialog,"reproduction")!).Text += "changed";
        Assert(!export.IsEnabled && reviewed.IsChecked == false,"Changing reproduction retained stale approval.");
        Assert(session.PendingState == pending && HpInput(window).Text == "pending-public-input" && window.IsEnabled,"Diagnostics altered drafts or left the editor blocked.");
        dialog.Close();
    }
    private static void SettingsEnvironmentRepair(MainWindow window,LordWorkspaceSession session,string root)
    {
        var type = typeof(MainWindow).Assembly.GetType("Nephren.Desktop.SettingsWindow")!;
        var settings = (Window)Activator.CreateInstance(type,Hidden,null,[null,session.DataDirectory,null,true,null],null)!;
        bool handled = false;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(10) };
        timer.Tick += (_,_) =>
        {
            var help = Application.Current.Windows.Cast<Window>().FirstOrDefault(candidate=>candidate.GetType().Name == "SupportWindow");
            if (help is null || Field(help,"report") is null || ((StackPanel)Field(help,"environmentRows")!).Children.Count == 0) return;
            var buttons = StorageChildren(help).OfType<Button>().ToArray();
            Assert(buttons.Where(button=>Equals(button.Content,"从离线示例开始")).All(button=>!button.IsEnabled),"Unsaved settings allowed starting a project with unrelated paths.");
            timer.Stop();
            var remedy = StorageChildren((StackPanel)Field(help,"environmentRows")!).OfType<Button>().First(button=>Equals(button.Content,"选择游戏目录…"));
            remedy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); handled = true;
        };
        settings.Loaded += (_,_) =>
        {
            timer.Start();
            try
            {
                Call(window,"SettingsSupport",settings);
                Assert(handled && ((TextBox)Field(settings,"game")!).IsKeyboardFocusWithin,"Repair did not return focus to the requested setting.");
            }
            finally { timer.Stop(); settings.Close(); }
        };
        settings.ShowDialog();
        Assert(handled && window.IsEnabled && !session.IsDirty,"Nested environment repair changed saved settings or blocked peers.");
    }
    private static void PublicHelpRouting(MainWindow window,LordWorkspaceSession session,string root)
    {
        var dialog = PublicHelp(window);
        var tabs = (TabControl)Field(dialog,"tabs")!;
        Assert(tabs.Items.Count == 6 && tabs.Items.OfType<TabItem>().Any(item => Equals(item.Tag, "features")) && StorageChildren(dialog).OfType<Button>().Any(button=>Equals(button.Content,"从离线示例开始")),"Public guidance entry is incomplete.");
        Assert(((Button)Field(window,"SupportButton")!).Content!.ToString()!.Contains("F1"),"Main help entry is missing.");
        dialog.Close();
        Call(window,"DetachCastle",false);
        var detached = (Window)Field(window,"blueprintWindow")!;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(10) };
        bool opened = false;
        timer.Tick += (_,_) =>
        {
            var help = Application.Current.Windows.Cast<Window>().FirstOrDefault(candidate=>candidate.GetType().Name == "SupportWindow");
            if (help is null || !help.IsVisible) return;
            opened = true; timer.Stop(); help.Close();
        };
        timer.Start();
        try { ((Task)Call(window,"ShowSupportAsync","start")!).GetAwaiter().GetResult(); }
        finally { timer.Stop(); }
        Assert(opened && window.IsEnabled && detached.IsEnabled && ReferenceEquals(Field(window,"workspace"),session),"Opening help changed ownership or left a peer blocked.");
        detached.Close();
    }
    private static void PublicHelpLayout(MainWindow window,LordWorkspaceSession session,string root)
    {
        var dialog = PublicHelp(window,"feedback");
        var content = (FrameworkElement)dialog.Content;
        content.SetValue(TextElement.ForegroundProperty,Application.Current.FindResource("Text"));
        content.Measure(new Size(760,520)); content.Arrange(new Rect(0,0,760,520)); content.UpdateLayout();
        var tabs = (TabControl)Field(dialog,"tabs")!;
        Assert(tabs.Items.Cast<TabItem>().All(tab=>tab.ActualWidth > 0) && tabs.ActualWidth <= 760,"Help tabs are clipped.");
        var picture = new RenderTargetBitmap(760,520,96,96,PixelFormats.Pbgra32); picture.Render(content);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(picture));
        using (var output = File.Create(Path.Combine(AppContext.BaseDirectory,"preview10-help.png"))) encoder.Save(output);
        dialog.Close();
    }
}
