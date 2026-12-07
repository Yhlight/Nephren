using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Nephren.Core;
using Nephren.Desktop;

internal static partial class DesktopRegression
{
    private static void Media10Apply(MainWindow window,LordWorkspaceSession session,string root)
    {
        session.PutFile("media/text.txt",Encoding.UTF8.GetBytes("NICKNAME1 = \"Title\"\nUNKNOWN = keep\nTAUNT1 = \"old subtitle\"\n"));
        session.PutFile("media/TAUNT4.wav",Media09Wave());
        var library=Media09Fixture(window,root);var media=Media09Pane(window);
        ((ComboBox)Field(media,"OriginalLord")!).SelectedValue=26;Media09Await(media);
        object row=Media09Row(media,"TAUNT1.wav");object subtitle=Field(row,"Subtitle")!;
        subtitle.GetType().GetProperty("Text")!.SetValue(subtitle,"unsubmitted subtitle");HpInput(window).Text="retain-invalid";
        Call(window,"StoreEditorDrafts");
        var project=Manager(window).Active!;string other="lord:"+Guid.NewGuid();
        project.Editors.Drafts[other]=JsonSerializer.Serialize(new {Fields=new[]{new{Id="lord_hps_percent",Index=(int?)null,Text="other invalid"}},Media=new[]{new{Tag="TAUNT2",Text="old hidden subtitle",Original=""}}});
        string before=JsonSerializer.Serialize(session.Snapshot.Files);
        Call(media,"ApplyOriginal",new Func<string,bool>(message=>{Assert(message.Contains("替换全部") && message.Contains("缺失项清空"),"Apply confirmation omitted replacement scope.");return false;}));
        Assert(JsonSerializer.Serialize(session.Snapshot.Files)==before && (string)Field(subtitle,"Text")! =="unsubmitted subtitle","Cancel applied media or discarded raw text.");
        Call(media,"ApplyOriginal",new Func<string,bool>(_=>true));Media09Await(media);
        string text=File.ReadAllText(session.Resolve("media/text.txt"));
        Assert(CustomLordMedia.GetText(text,"TAUNT1")=="字幕 851" && CustomLordMedia.GetText(text,"NICKNAME1")=="Title" && text.Contains("UNKNOWN = keep") &&
            !File.Exists(session.Resolve("media/TAUNT4.wav")) && CustomLordMedia.Video.All(slot=>File.Exists(session.Resolve("media/"+slot))),"Apply did not replace all supported media while preserving title and unrelated tags.");
        Assert(HpInput(window).Text=="retain-invalid" && project.Editors.Drafts[other].Contains("other invalid") && !project.Editors.Drafts[other].Contains("old hidden subtitle") &&
            (string)Field(Field(Media09Row(media,"TAUNT1.wav"),"Subtitle")!,"Text")! =="字幕 851","Applied subtitles were restored from old drafts or unrelated raw input was lost.");
        Call(window,"StoreEditorDrafts");session.Undo();Media09Await(media);
        Assert(File.Exists(session.Resolve("media/TAUNT4.wav")) && CustomLordMedia.GetText(File.ReadAllText(session.Resolve("media/text.txt")),"TAUNT1")=="old subtitle","Apply undo did not restore prior staged media.");
        _=library;
    }
    private static void Media10Clear(MainWindow window,LordWorkspaceSession session,string root)
    {
        Media09Fixture(window,root);var media=Media09Pane(window);((ComboBox)Field(media,"OriginalLord")!).SelectedValue=26;Media09Await(media);
        Call(media,"ApplyOriginal",new Func<string,bool>(_=>true));Media09Await(media);
        object subtitle=Field(Media09Row(media,"TAUNT1.wav"),"Subtitle")!;subtitle.GetType().GetProperty("Text")!.SetValue(subtitle,"keep raw subtitle");
        string before=File.ReadAllText(session.Resolve("media/text.txt"));
        Call(media,"ClearSpeech",new Func<string,bool>(_=>false));Assert(File.Exists(session.Resolve("media/TAUNT1.wav")),"Canceled clear removed audio.");
        Call(media,"ClearSpeech",new Func<string,bool>(_=>true));Media09Await(media);
        Assert(session.Snapshot.Files.All(file=>!file.Path.EndsWith(".wav")) && CustomLordMedia.Video.All(slot=>File.Exists(session.Resolve("media/"+slot))) && File.ReadAllText(session.Resolve("media/text.txt"))==before &&
            (string)Field(Field(Media09Row(media,"TAUNT1.wav"),"Subtitle")!,"Text")! =="keep raw subtitle","Clear removed expressions, subtitles or pending subtitle input.");
        session.Undo();Media09Await(media);Assert(File.Exists(session.Resolve("media/TAUNT1.wav")),"Clear did not undo in one step.");
        Call(media,"ClearSpeech",new Func<string,bool>(_=>true));
        Assert((bool)Call(window,"SaveWorkspace")!,"Clear could not save.");
        string installed=new LordDeployment(session.DataDirectory).MediaDirectory(session.Name);
        Assert(!Directory.EnumerateFiles(installed,"*.wav").Any() && File.Exists(Path.Combine(installed,"angry.webm")) && File.Exists(Path.Combine(installed,"text.txt")),"Saving clear installed audio or lost other media.");
    }
}
