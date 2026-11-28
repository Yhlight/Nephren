using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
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
    private static Window ConfigurationDialog(MainWindow window) => (Window)Activator.CreateInstance(
        typeof(MainWindow).Assembly.GetType("Nephren.Desktop.ConfigurationWindow")!,Hidden,null,[Field(window,"configurationStore")],null)!;
    private static string ConfigurationHash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    private static MainWindow ConfiguredWindow(string path,string? legacy = null) => (MainWindow)Activator.CreateInstance(typeof(MainWindow),Hidden,null,
        legacy is null ? new object?[]{null,path} : new object?[]{null,path,legacy},null)!;
    private static void ConfigurationMigration(MainWindow window,LordWorkspaceSession session,string root)
    {
        string legacy=Path.Combine(root,"legacy-settings.json"), current=Path.Combine(root,"new-settings.json");
        File.WriteAllText(legacy,JsonSerializer.Serialize(new { DataDirectory=session.DataDirectory, WorkOffline=true, WindowWidth=1000, FutureOption=new[]{1,2},
            ArtworkBindings=new Dictionary<string,object> { ["25"]=new { RelativePath="assets/picture.png", Name="wall", UnknownBinding="preserve" } } }));
        string before=ConfigurationHash(legacy); var migrated=ConfiguredWindow(current,legacy);
        try
        {
            Assert(migrated.Width == 1000 && !File.Exists(current),"Loading legacy settings wrote migration early or lost the window preference.");
            Call(migrated,"SaveSettings",null,session.DataDirectory,Field(migrated,"artworkBindings"),null,true);
            var saved=new ConfigurationStore(current).Load();
            Assert(saved.Values!["FutureOption"]!.AsArray().Count == 2 && saved.Values["ArtworkBindings"]!["25"]!["UnknownBinding"]!.GetValue<string>() == "preserve","Typed settings serialization lost unknown configuration or binding fields.");
            Assert(ConfigurationHash(legacy) == before && saved.Version == 1,"Migration rewrote the old program's configuration.");
        }
        finally { migrated.Close(); }
        var validator=typeof(MainWindow).GetMethod("ValidateSettingsValues",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic)!;
        foreach(string source in new[]{"{\"DataDirectory\":\"relative\"}","{\"WindowWidth\":999999}","{\"ArtworkBindings\":{\"1\":null}}","{\"LastFiles\":{\"key\":null}}"})
        {
            bool rejected=false;
            try { validator.Invoke(null,[JsonNode.Parse(source)!.AsObject()]); }
            catch(System.Reflection.TargetInvocationException error) when(error.InnerException is InvalidDataException) { rejected=true; }
            Assert(rejected,"Invalid typed configuration was accepted: "+source);
        }
    }
    private static void ConfigurationProtection(MainWindow window,LordWorkspaceSession session,string root)
    {
        foreach(bool future in new[]{false,true})
        {
            string path=Path.Combine(root,future ? "future.json" : "broken.json");
            File.WriteAllText(path,future ? "{\"Kind\":\"NephrenConfiguration\",\"Version\":99}" : "{\"unfinished\":");
            string before=ConfigurationHash(path); var protectedWindow=ConfiguredWindow(path);
            try
            {
                Assert(((FrameworkElement)Field(protectedWindow,"ConfigurationNotice")!).Visibility == Visibility.Visible && (bool)Field(protectedWindow,"workOffline")!,"Protected configuration lacks a visible notice or allowed automatic game access.");
                Call(protectedWindow,"SaveSettings",null,session.DataDirectory,Field(protectedWindow,"artworkBindings"),null,true);
                Assert(ConfigurationHash(path) == before,"Automatic settings save replaced protected metadata.");
                var dialog=ConfigurationDialog(protectedWindow); Call(dialog,"Refresh");
                Assert(!((Button)Field(dialog,"export")!).IsEnabled && ((Button)Field(dialog,"reset")!).IsEnabled == !future,"Configuration recovery did not distinguish corruption from a future format."); dialog.Close();
            }
            finally { protectedWindow.Close(); }
            Assert(ConfigurationHash(path) == before,"Closing the application overwrote protected configuration.");
        }
    }
    private static void ConfigurationDrafts(MainWindow window,LordWorkspaceSession session,string root)
    {
        HpInput(window).Text="pending-config-field";
        Call(Field(window,"CastlePane")!,"RestoreDraft","""{"Brush":{"Type":25,"Steps":[{"Type":25,"Offsets":[2020,2021],"Pause":false}]},"Index":0,"Delay":null}""");
        var dialog=ConfigurationDialog(window); Call(dialog,"Refresh"); string pending=session.PendingState;
        string output=Path.Combine(root,"preferences.nephren-settings"); Call(dialog,"ExportTo",output); Call(dialog,"LoadBackup",output);
        Assert(((TextBox)Field(dialog,"preview")!).Text.Contains(session.DataDirectory) && ((Button)Field(dialog,"restore")!).IsEnabled,"Configuration preview omitted the target or was not verified.");
        string invalid=Path.Combine(root,"invalid.nephren-settings"); File.WriteAllText(invalid,"invalid");
        try { Call(dialog,"LoadBackup",invalid); throw new InvalidOperationException("Invalid configuration accepted"); } catch(JsonException) { }
        Assert(!((Button)Field(dialog,"restore")!).IsEnabled && Field(dialog,"selected") is null,"Failed configuration inspection retained a stale restore target.");
        Assert(session.PendingState == pending && HpInput(window).Text == "pending-config-field" && pending.Contains("2020") && window.IsEnabled,"Configuration operations changed raw field or blueprint drafts.");
        dialog.Close();
    }
    private static void ConfigurationRestore(MainWindow window,LordWorkspaceSession session,string root)
    {
        string source=Path.Combine(root,"external-preferences.nephren-settings"), newData=Path.Combine(root,"other 作品");
        var external=new ConfigurationStore(source); external.Save(external.Load(),new JsonObject { ["DataDirectory"]=newData,["WorkOffline"]=true,["WorkspaceInfoCollapsed"]=true });
        HpInput(window).Text="raw-before-config-restore";
        bool restored=false; var timer=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(15) };
        timer.Tick+=(_,_)=>
        {
            var dialog=Application.Current.Windows.Cast<Window>().FirstOrDefault(item=>item.GetType().Name == "ConfigurationWindow" && item.IsVisible);
            if(dialog is null || Field(dialog,"state") is null || Application.Current.Windows.Cast<Window>().Any(item=>item.GetType().Name == "OperationWindow" && item.IsVisible)) return;
            timer.Stop(); Call(dialog,"LoadBackup",source); Call(dialog,"ApplyBackup"); restored=true;
        };
        timer.Start(); try { Call(window,"ShowConfiguration",(object?)null); } finally { timer.Stop(); }
        string path=Path.Combine(root,"settings.json"), hash=ConfigurationHash(path);
        Assert(restored && (bool)Field(window,"configurationRestartRequired")! && ReferenceEquals(Field(window,"workspace"),session) && HpInput(window).Text == "raw-before-config-restore","Configuration restoration switched the live target or discarded raw input.");
        Assert(((FrameworkElement)Field(window,"ConfigurationNotice")!).Visibility == Visibility.Visible && !Directory.Exists(newData),"Restoration was not marked pending restart or moved project data.");
        HpInput(window).Text="145"; Assert((bool)Call(window,"SaveWorkspace")!,"A pending configuration restart blocked normal project saving.");
        Assert(ConfigurationHash(path) == hash && ((LordDocument)session.OpenDocument(session.Resolve("lord/行为配置.lordjson"))).Value("lord_hps_percent") == 145,"Project saving overwrote restored preferences or used the wrong data target.");
        var reopened=ConfiguredWindow(path);
        try { Assert(((LordDeployment)Field(reopened,"deployment")!).DataDirectory == newData && ((FrameworkElement)Field(reopened,"WorkspaceInfo")!).Visibility == Visibility.Collapsed,"Restart did not apply restored paths and preferences."); }
        finally { reopened.Close(); }
    }
    private static void ConfigurationLayout(MainWindow window,LordWorkspaceSession session,string root)
    {
        Assert(((Button)Field(window,"ConfigurationButton")!).Content!.ToString()!.Contains("配置"),"Main configuration entry is missing.");
        var help=PublicHelp(window,"help"); Assert(StorageChildren(help).OfType<Button>().Any(button=>Equals(button.Content,"配置备份与恢复")),"Help has no configuration route."); help.Close();
        var dialog=ConfigurationDialog(window); Call(dialog,"Refresh");
        var content=(FrameworkElement)dialog.Content; content.SetValue(TextElement.ForegroundProperty,Application.Current.FindResource("Text"));
        content.Measure(new Size(760,600)); content.Arrange(new Rect(0,0,760,600)); content.UpdateLayout();
        var close=StorageChildren(dialog).OfType<Button>().Single(button=>Equals(button.Content,"关闭")); var position=close.TranslatePoint(new Point(),content);
        Assert(position.Y+close.ActualHeight <= 600 && close.ActualHeight > 0,"Configuration recovery close command is clipped.");
        var picture=new RenderTargetBitmap(760,600,96,96,PixelFormats.Pbgra32); picture.Render(content); var encoder=new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(picture));
        using(var output=File.Create(Path.Combine(AppContext.BaseDirectory,"preview12-configuration.png"))) encoder.Save(output); dialog.Close();
        var settingsType=typeof(MainWindow).Assembly.GetType("Nephren.Desktop.SettingsWindow")!;
        var settings=(Window)Activator.CreateInstance(settingsType,Hidden,null,[null,session.DataDirectory,null,true,null],null)!;
        bool invoked=false; settingsType.GetProperty("ConfigurationRequested",Hidden)!.SetValue(settings,new Action<Window>(owner=>invoked=ReferenceEquals(owner,settings)));
        StorageChildren(settings).OfType<Button>().Single(button=>Equals(button.Content,"配置备份与恢复…")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert(invoked,"Settings did not dispatch configuration recovery with its owner."); settings.Close();
    }
}
