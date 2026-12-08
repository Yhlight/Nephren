using System.IO;
using System.Text.Json;
using System.Windows.Controls;
using Nephren.Core;
using Nephren.Desktop;
using Nephren.Desktop.Workspaces;

internal static partial class DesktopRegression
{
    private static void Editor11Apply(MainWindow window,LordWorkspaceSession session,string root)
    {
        Media09Fixture(window,root);var media=Media09Pane(window);((ComboBox)Field(media,"OriginalLord")!).SelectedValue=26;Media09Await(media);
        SetSubtitle("before raw subtitle");HpInput(window).Text="first invalid";
        Call(window,"StoreEditorDrafts");var owner=Manager(window).Active!;
        string hidden="lord:"+Guid.NewGuid();owner.Editors.Drafts[hidden]=JsonSerializer.Serialize(new {Fields=new[]{new {Id="lord_hps_percent",Index=(int?)null,Text="hidden invalid"}},Media=new[]{new {Tag="TAUNT2",Text="hidden old subtitle",Original=""}}});
        Call(media,"ApplyOriginal",new Func<string,bool>(_=>true));Media09Await(media);
        Assert(CurrentSubtitle()=="字幕 851","Apply failed to replace raw subtitle.");
        HpInput(window).Text="later invalid";Call(window,"Undo");Media09Await(media);
        Assert(CurrentSubtitle()=="before raw subtitle" && HpInput(window).Text=="later invalid" && owner.Editors.Drafts[hidden].Contains("hidden old subtitle") &&
            !File.Exists(session.Resolve("media/TAUNT1.wav")),"Toolbar undo lost pre-apply subtitles, later unrelated invalid input or file ownership.");
        Call(window,"RedoWorkspace");Media09Await(media);
        Assert(CurrentSubtitle()=="字幕 851" && HpInput(window).Text=="later invalid" && !owner.Editors.Drafts[hidden].Contains("hidden old subtitle") && File.Exists(session.Resolve("media/TAUNT1.wav")),"Redo restored files and raw input at different boundaries.");
        Call(window,"Undo");Media09Await(media);Call(window,"StoreEditorDrafts");
        string backup=Path.Combine(root,"input-history.nephren-backup");session.ExportBackup(backup);var info=LordWorkspaceSession.InspectBackup(backup);
        using var copy=LordWorkspaceSession.RestoreBackup(backup,info.Fingerprint,Path.Combine(root,"copy-data"),"Copy",cacheRoot:Path.Combine(root,"copy-cache"));
        Assert(copy.CanRedoEditorState && copy.PendingState.Contains("before raw subtitle"),"Complete backup omitted editor undo state.");
        copy.RedoWithEditorState(WorkspaceEditorHistory.Merge);Assert(!copy.PendingState.Contains("before raw subtitle") && copy.PendingState.Contains("later invalid"),"Backup redo applied stale subtitle inputs or lost unrelated fields.");
        void SetSubtitle(string text)=>Field(Media09Row(media,"TAUNT1.wav"),"Subtitle")!.GetType().GetProperty("Text")!.SetValue(Field(Media09Row(media,"TAUNT1.wav"),"Subtitle"),text);
        string CurrentSubtitle()=>(string)Field(Field(Media09Row(media,"TAUNT1.wav"),"Subtitle")!,"Text")!;
    }
    private static void Editor11Clear(MainWindow window,LordWorkspaceSession session,string root)
    {
        Media09Fixture(window,root);var media=Media09Pane(window);((ComboBox)Field(media,"OriginalLord")!).SelectedValue=26;Media09Await(media);
        Call(media,"ApplyOriginal",new Func<string,bool>(_=>true));Media09Await(media);
        var subtitle=Field(Media09Row(media,"TAUNT1.wav"),"Subtitle")!;subtitle.GetType().GetProperty("Text")!.SetValue(subtitle,"retain clear raw");HpInput(window).Text="invalid while clear";
        Call(media,"ClearSpeech",new Func<string,bool>(_=>true));Media09Await(media);
        Call(window,"Undo");Media09Await(media);
        Assert(File.Exists(session.Resolve("media/TAUNT1.wav")) && HpInput(window).Text=="invalid while clear" &&
            (string)Field(Field(Media09Row(media,"TAUNT1.wav"),"Subtitle")!,"Text")! =="retain clear raw","Clear undo was blocked by or discarded raw inputs.");
        Call(window,"RedoWorkspace");Media09Await(media);
        Assert(!File.Exists(session.Resolve("media/TAUNT1.wav")) && HpInput(window).Text=="invalid while clear","Clear redo applied unrelated invalid input.");
        SeedLibrary(session,"Other owner");Call(window,"RefreshLibrary");var owner=Manager(window).Active!;OpenLord(window,"Other owner");
        Call(window,"ActivateProject",owner,null);Media09Await(media);Call(window,"Undo");Media09Await(media);
        Assert(File.Exists(session.Resolve("media/TAUNT1.wav")) && HpInput(window).Text=="invalid while clear","Switching owners detached batch history from its inputs.");
    }
    private static void Editor11Merge(MainWindow window,LordWorkspaceSession session,string root)
    {
        _=window;_=session;_=root;
        string Draft(string field,string subtitle)=>JsonSerializer.Serialize(new {Editors=new Dictionary<string,string>{["lord:a"]=JsonSerializer.Serialize(new {Fields=new[]{new{Id="lord_hps_percent",Index=(int?)null,Text=field}},Media=subtitle.Length==0 ? Array.Empty<object>() : new object[]{new{Tag="TAUNT1",Text=subtitle,Original="saved"}}})},Lord=(Guid?)null,Castle=(Guid?)null,Page=1});
        string before=Draft("before","old raw"),after=Draft("before",""),current=Draft("later","new unrelated value");
        string merged=WorkspaceEditorHistory.Merge(current,after,before);
        Assert(merged.Contains("later") && merged.Contains("old raw") && !merged.Contains("new unrelated value"),"Undo delta replaced unrelated fields or ignored affected subtitle.");
        Assert(WorkspaceEditorHistory.Merge(current,before,before)==current,"No-op history changed raw state.");
        try { WorkspaceEditorHistory.Merge("unreadable",after,before);throw new InvalidOperationException("Unreadable raw state was discarded."); } catch(JsonException) { }
    }

    private static void Editor11Failure(MainWindow window,LordWorkspaceSession session,string root)
    {
        Media09Fixture(window,root);var media=Media09Pane(window);((ComboBox)Field(media,"OriginalLord")!).SelectedValue=26;Media09Await(media);
        var subtitle=Field(Media09Row(media,"TAUNT1.wav"),"Subtitle")!;subtitle.GetType().GetProperty("Text")!.SetValue(subtitle,"recover this raw");
        Call(media,"ApplyOriginal",new Func<string,bool>(_=>true));Media09Await(media);Call(window,"StoreEditorDrafts");
        var document=Field(window,"lord");
        using(var held=new FileStream(Path.Combine(session.CacheDirectory,"workspace.json"),FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            try { Call(window,"Undo");throw new InvalidOperationException("Locked undo checkpoint accepted."); } catch(Exception error) when(error is IOException or UnauthorizedAccessException) { }
        }
        Assert(File.Exists(session.Resolve("media/TAUNT1.wav")) && ReferenceEquals(document,Field(window,"lord")) &&
            (string)Field(Field(Media09Row(media,"TAUNT1.wav"),"Subtitle")!,"Text")! =="字幕 851","Failed undo detached the editor or accepted partial media/input state.");
        HpInput(window).Text="125";Call(window,"Undo");Media09Await(media);
        Assert(!File.Exists(session.Resolve("media/TAUNT1.wav")) && HpInput(window).Text=="125" &&
            (string)Field(Field(Media09Row(media,"TAUNT1.wav"),"Subtitle")!,"Text")! =="recover this raw","Retry lost later edits or duplicated the failed undo.");
        Call(window,"RedoWorkspace");Media09Await(media);Assert((bool)Call(window,"SaveWorkspace")!,"Undo retry detached document saving.");
    }

    private static void Editor11Background(MainWindow window,LordWorkspaceSession session,string root)
    {
        Media09Fixture(window,root);var media=Media09Pane(window);((ComboBox)Field(media,"OriginalLord")!).SelectedValue=26;Media09Await(media);
        object raw=Field(Media09Row(media,"TAUNT1.wav"),"Subtitle")!;raw.GetType().GetProperty("Text")!.SetValue(raw,"background old raw");HpInput(window).Text="background invalid";
        Call(media,"ApplyOriginal",new Func<string,bool>(_=>true));Media09Await(media);var owner=Manager(window).Active!;
        SeedLibrary(session,"Peer");Call(window,"RefreshLibrary");OpenLord(window,"Peer");HpInput(window).Text="peer invalid";
        Assert((bool)Call(window,"TryEditorHistory",owner,false)!,"Inactive owner did not retain its undo boundary.");
        Assert(HpInput(window).Text=="peer invalid" && Manager(window).Active!=owner && owner.Editors.Drafts.Values.Any(value=>value.Contains("background old raw")),"Background undo changed the visible peer or omitted owner raw input.");
        Call(window,"ActivateProject",owner,null);Call(Field(window,"LordPane")!,"OpenMedia");Media09Await(media);
        Assert(HpInput(window).Text=="background invalid" && (string)Field(Field(Media09Row(media,"TAUNT1.wav"),"Subtitle")!,"Text")! =="background old raw" && !File.Exists(session.Resolve("media/TAUNT1.wav")),"Activating the owner overwrote its undone raw inputs.");
    }
}
