using System.Collections;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Nephren.Core;
using Nephren.Desktop;
using Nephren.Desktop.Workspaces;

internal static partial class DesktopRegression
{
    private static byte[] Media09Wave()=>Convert.FromHexString("524946462600000057415645666d7420100000000100010044ac0000885801000200100064617461020000000000");
    private static object Media09Pane(MainWindow window)=>Field(Field(window,"LordPane")!,"MediaPane")!;
    private static void Media09Await(object media)=>UiTask(()=>(Task)Field(media,"PendingOriginal")!);
    private static OriginalSpeechLibrary Media09Fixture(MainWindow window,string root)
    {
        string game=Path.Combine(root,"game"),folder=Path.Combine(GameLibrary.GameDataDirectory(game),"StreamingAssets","EnglishSpeech","AI");Directory.CreateDirectory(folder);
        foreach(int id in new[]{1,26})
            foreach(string slot in new[]{"TAUNT1.wav","TAUNT2.wav","ADD_PLAYER.wav"})
                File.WriteAllBytes(Path.Combine(folder,OriginalSpeechLibrary.FileName(id,slot)),Media09Wave());
        string text=Path.Combine(game,"Assets/Text/crusader.txt");Directory.CreateDirectory(Path.GetDirectoryName(text)!);
        var lines=new List<string>{"zhCN",">>TEXTSTART"};
        for(int section=1;section<=222;section++) { lines.Add(">>"+section+"-----");lines.AddRange(section==222 ? Enumerable.Range(0,1020).Select(index=>"字幕 "+index) : ["text"]); }
        File.WriteAllLines(text,lines);
        string videos=Path.Combine(GameLibrary.GameDataDirectory(game),"Assets/GUI/Video/Lords");Directory.CreateDirectory(videos);
        foreach(string slot in CustomLordMedia.Video) File.WriteAllBytes(Path.Combine(videos,OriginalLordMediaLibrary.VideoName(26,slot)!),[0x1A,0x45,0xDF,0xA3,..new byte[28]]);
        var library=new OriginalSpeechLibrary(game);Call(Field(window,"LordPane")!,"ConfigureOriginalSpeech",library);
        ((RadioButton)Field(window,"LordTab")!).IsChecked=true;Call(Field(window,"LordPane")!,"OpenMedia");Media09Await(Media09Pane(window));return library;
    }
    private static object Media09Row(object media,string file)=>((IEnumerable)Field(media,"rows")!).Cast<object>().Single(row=>Field(row,"File")!.Equals(file));
    private static void Media09Reuse(MainWindow window,LordWorkspaceSession session,string root)
    {
        string before=TreeFingerprint(session.DataDirectory);Media09Fixture(window,root);var media=Media09Pane(window);
        ((ComboBox)Field(media,"OriginalLord")!).SelectedValue=26;Media09Await(media);
        var row=Media09Row(media,"TAUNT1.wav");
        Assert((bool)Field(row,"CanPreview")! && !(bool)Field(row,"Installed")! && ((TextBlock)Field(media,"OriginalStatus")!).Text.Contains("3/32"),"Original speech did not expose previewable references separately from custom files.");
        Call(media,"PreviewClick",new Button { DataContext=row },new RoutedEventArgs());
        Assert(Field(media,"playing") is not null,"Original reference audition did not start its player.");
        Call(media,"StopPreview");
        Assert(TreeFingerprint(session.DataDirectory)==before && !File.Exists(session.Resolve("media/TAUNT1.wav")),"Audition copied or installed the reference.");
        HpInput(window).Text="raw input retained";
        Call(media,"ApplyOriginal",new Func<string,bool>(_=>true));
        Assert(session.Snapshot.Files.Count(file=>file.Path.StartsWith("media/") && file.Path.EndsWith(".wav"))==3 && TreeFingerprint(session.DataDirectory)==before && HpInput(window).Text=="raw input retained",
            "Speech reuse changed another raw field, failed to stage all selected available clips or installed early.");
        session.Undo();Media09Await(media);Assert(!File.Exists(session.Resolve("media/TAUNT1.wav")),"Speech batch did not undo in one step.");
        Call(media,"ReuseOriginalClick",new Button { DataContext=Media09Row(media,"TAUNT2.wav") },new RoutedEventArgs());
        Assert(File.Exists(session.Resolve("media/TAUNT2.wav")) && !File.Exists(session.Resolve("media/TAUNT1.wav")),"Single-event reuse touched other slots.");
        HpInput(window).Text="100";Assert((bool)Call(window,"SaveWorkspace")!,"Reused speech could not save.");
        Assert(File.ReadAllBytes(new LordDeployment(session.DataDirectory).MediaDirectory(session.Name)+Path.DirectorySeparatorChar+"TAUNT2.wav").SequenceEqual(Media09Wave()),"Saved speech bytes differ from the selected source.");
    }
    private static void Media09Ownership(MainWindow window,LordWorkspaceSession session,string root)
    {
        Media09Fixture(window,root);var media=Media09Pane(window);var a=Manager(window).Active!;
        ((ComboBox)Field(media,"OriginalLord")!).SelectedValue=26;Media09Await(media);
        UiTask(async()=>
        {
            var pending=new List<Task>();foreach(int id in new[]{1,26,1,26})
            { ((ComboBox)Field(media,"OriginalLord")!).SelectedValue=id;pending.Add((Task)Field(media,"PendingOriginal")!); }
            await Task.WhenAll(pending);
        });
        Assert(((OriginalSpeechPlan)Field(media,"originalPlan")!).Lord==26,"Late original voice reading replaced the newest choice.");
        SeedLibrary(session,"Other voice");Call(window,"RefreshLibrary");OpenLord(window,"Other voice");
        Call(Field(window,"LordPane")!,"OpenMedia");((ComboBox)Field(media,"OriginalLord")!).SelectedValue=1;Media09Await(media);
        Call(window,"ActivateProject",a,null);Call(Field(window,"LordPane")!,"OpenMedia");Media09Await(media);
        Assert((int)Field(media,"OriginalLordId")! ==26,"Voice source view leaked across work tabs.");
        int? field=((LordDocument)Field(window,"lord")!).Value("opponent_type_for_speech");
        Call(media,"ApplyOriginal",new Func<string,bool>(_=>true));
        Assert(Manager(window).Active==a && a.Workspace.Snapshot.Files.Any(file=>file.Path=="media/TAUNT1.wav") &&
            Manager(window).Sessions.Single(project=>project!=a).Workspace.Snapshot.Files.All(file=>file.Path!="media/TAUNT1.wav") &&
            ((LordDocument)Field(window,"lord")!).Value("opponent_type_for_speech")==field,"Original audio reuse switched targets or silently rewrote the raw speech identity.");
    }
    private static void Media09Failure(MainWindow window,LordWorkspaceSession session,string root)
    {
        var library=Media09Fixture(window,root);var media=Media09Pane(window);((ComboBox)Field(media,"OriginalLord")!).SelectedValue=1;Media09Await(media);
        string file=library.Plan(1).Clips.First(clip=>clip.Slot=="TAUNT2.wav").Path!;File.WriteAllBytes(file,[1,2,3]);
        try { Call(media,"ApplyOriginal",new Func<string,bool>(_=>true));throw new InvalidOperationException("Bad original audio accepted."); } catch(InvalidDataException) { }
        Assert( !File.Exists(session.Resolve("media/TAUNT1.wav")) && !(bool)Field(media,"assigning")!,"A failed import partially staged audio or left the editor busy.");
        File.WriteAllBytes(file,Media09Wave());Call(media,"RetryOriginalClick",media,new RoutedEventArgs());Media09Await(media);
        Call(media,"ApplyOriginal",new Func<string,bool>(_=>true));Assert(File.Exists(session.Resolve("media/TAUNT1.wav")),"Retry did not recover original speech reuse.");
    }
    private static void Media09Layout(MainWindow window,LordWorkspaceSession session,string root)
    {
        Media09Fixture(window,root);var media=(FrameworkElement)Media09Pane(window);
        ((ComboBox)Field(media,"OriginalLord")!).SelectedValue=26;Media09Await(media);window.Show();
        foreach(double dpi in new[]{1d,1.5,2d})
        {
            VisualTreeHelper.SetRootDpi(window,new(dpi,dpi));
            foreach(var size in new[]{new Size(1440,900),new Size(900,640),new Size(760,460)})
            {
                window.Width=size.Width;window.Height=size.Height;Call(window,"UpdateCompactLayout",size);
                foreach(var element in ReviewVisuals(window).OfType<UIElement>()) element.InvalidateMeasure();
                ReviewLayout(window);
                var scroll=(ScrollViewer)Field(Field(window,"LordPane")!,"FieldScroll")!;
                scroll.ScrollToVerticalOffset(((FrameworkElement)Field(media,"OriginalLord")!).TranslatePoint(new Point(),scroll).Y+scroll.VerticalOffset);ReviewLayout(window);
                foreach(var button in ReviewVisuals(media).OfType<Button>())
                {
                    if(button.ActualWidth==0 || button.Visibility!=Visibility.Visible) continue;
                    var point=button.TranslatePoint(new Point(),media);
                    Assert(point.X>=-1 && point.X+button.ActualWidth<=media.ActualWidth+1,$"Media action overflow: {size}, dpi={dpi}, {button.Content}, {point.X}+{button.ActualWidth}>{media.ActualWidth}");
                }
                Assert(((ComboBox)Field(media,"OriginalLord")!).ActualWidth>120,"Original voice picker collapsed in a compact editor.");
                if(dpi==1) SaveVisual((FrameworkElement)window.Content,(int)((FrameworkElement)window.Content).ActualWidth,(int)((FrameworkElement)window.Content).ActualHeight,Path.Combine(DisplayEvidence(),$"media09-{size.Width}.png"));
            }
        }
        VisualTreeHelper.SetRootDpi(window,new(1,1));
    }
}
