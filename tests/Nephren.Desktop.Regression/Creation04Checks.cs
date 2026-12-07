using System.Collections;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Nephren.Core;
using Nephren.Desktop;
using Nephren.Desktop.Workspaces;

internal static partial class DesktopRegression
{
    private static object Creation(MainWindow window) => Field(window,"CreationPane")!;
    private static void AwaitCreation(MainWindow window) => UiTask(() => (Task)Field(Creation(window),"Pending")!);
    private static void OpenCreation(MainWindow window) => UiTask(async () => { Call(window,"OpenCreation"); await (Task)Field(Creation(window),"Pending")!; });
    private static string CreationPng(string root,string name,byte color)
    {
        byte[] pixels = new byte[144*144*4];
        for (int index=0;index<pixels.Length;index+=4) { pixels[index]=color; pixels[index+2]=(byte)(255-color); pixels[index+3]=255; }
        var image = BitmapSource.Create(144,144,96,96,PixelFormats.Bgra32,null,pixels,144*4);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
        string path=Path.Combine(root,name); using var file=File.Create(path); encoder.Save(file); return path;
    }
    private static void Creation04Cancel(MainWindow window,LordWorkspaceSession session,string root)
    {
        string before=TreeFingerprint(session.DataDirectory); var work=((WorkbenchSessionManager)Field(window,"workbench")!).Active!;
        HpInput(window).Text="unfinished before creation"; OpenCreation(window);
        ((TextBox)Field(Creation(window),"LordName")!).Text="Cancelled Lord";
        string image=CreationPng(root,"avatar.png",220);
        UiTask(()=>(Task)Call(Creation(window),"SetAvatarPath",image,true)!);
        Call(window,"ActivateProject",work,null); Call(window,"ActivateCreation");
        Assert(((TextBox)Field(Creation(window),"LordName")!).Text=="Cancelled Lord" && ((Image)Field(Creation(window),"AvatarPreview")!).Source is not null,
            "Switching away discarded the creation form or portrait.");
        Call(window,"CloseCreation",true,false);
        Assert(TreeFingerprint(session.DataDirectory)==before && ((WorkbenchSessionManager)Field(window,"workbench")!).Sessions.Count==1 && HpInput(window).Text=="unfinished before creation",
            "Cancelling installed a lord or discarded the existing work draft.");
    }
    private static void Creation04Staging(MainWindow window,LordWorkspaceSession session,string root)
    {
        string originalCastle=Path.Combine(session.TargetDirectory,"城堡蓝图.aivjson");
        var source=CastleDocument.Load(originalCastle); source.AddStage("保留阶段",0,0); source.Save(originalCastle);
        string before=TreeFingerprint(session.DataDirectory); var first=((WorkbenchSessionManager)Field(window,"workbench")!).Active!;
        HpInput(window).Text="invalid existing work"; OpenCreation(window);
        ((TextBox)Field(Creation(window),"LordName")!).Text="Created Draft";
        string image=CreationPng(root,"output.png",160);
        UiTask(()=>(Task)Call(Creation(window),"SetAvatarPath",image,true)!);
        UiTask(()=>(Task)Call(Creation(window),"Submit")!);
        var created=((WorkbenchSessionManager)Field(window,"workbench")!).Active!;
        Assert(created!=first && created.Workspace.IsNew && created.IsDirty && TreeFingerprint(session.DataDirectory)==before &&
            first.Editors.Drafts.Values.Any(value=>value.Contains("invalid existing work")),"Creation installed before saving, failed to open a new work or touched another work's invalid input.");
        var blue=created.Workspace.Snapshot.Files.Single(file=>file.Path.EndsWith(".aivjson"));
        Assert(((CastleDocument)created.Workspace.OpenDocument(created.Workspace.Resolve(blue.Path))).Stages.Single().Name=="保留阶段", "Creation dropped source blueprint metadata.");
        Assert((bool)Call(window,"SaveWorkspace")!,"Created work could not be explicitly saved.");
        Assert(File.ReadAllBytes(Path.Combine(created.Workspace.TargetDirectory,"Avatar.png")).SequenceEqual(File.ReadAllBytes(image)) &&
            CastleDocument.Load(Path.Combine(created.Workspace.TargetDirectory,"城堡蓝图.aivjson")).Stages.Count==1,"Saved creation changed the chosen portrait or companion data.");
    }
    private static void Creation04Late(MainWindow window,LordWorkspaceSession session,string root)
    {
        var source=UseTemplateFixture(window,root); OpenCreation(window);
        var choices=(ComboBox)Field(Creation(window),"Behavior")!;
        object Choice(string directory)=>choices.Items.Cast<object>().Single(item=>item.GetType().GetProperty("Identity")!.GetValue(item) is LordIdentity identity && identity.Directory==directory);
        var slow=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        source.Reader=resource=>resource is OriginalBehaviorResource behavior && behavior.Identity==Baldwin ? slow.Task : Task.FromResult(source.Text(resource));
        Task old=Task.CompletedTask;
        UiTask(()=>{choices.SelectedItem=Choice("Baldwin");old=(Task)Field(Creation(window),"Pending")!;return Task.CompletedTask;});
        UiTask(async()=>{choices.SelectedItem=Choice("Rat");await (Task)Field(Creation(window),"Pending")!;});
        UiTask(async()=>{slow.SetResult(source.Text(new OriginalBehaviorResource(Baldwin))); await old;});
        Assert(((LordDocument)Field(Creation(window),"readyBehavior")!).Value("lord_hps_percent")==101,"Late behavior replaced the newer creation choice.");
        source.Reader=_=>throw new InvalidDataException("fixture unavailable");
        UiTask(async()=>{choices.SelectedItem=Choice("Snake");await (Task)Field(Creation(window),"Pending")!;});
        Assert(Field(Creation(window),"readyBehavior") is null && !((Button)Field(Creation(window),"Create")!).IsEnabled,"Failed preview supplied defaults or enabled creating.");
        string before=TreeFingerprint(session.DataDirectory); Call(window,"CloseCreation",true,false);
        Assert(TreeFingerprint(session.DataDirectory)==before,"Closing failed preview installed files.");
    }
    private static void Creation04Siege(MainWindow window,LordWorkspaceSession session,string root)
    {
        var document=(LordDocument)Field(window,"lord")!; var field=LordSchema.Fields.Single(item=>item.Id=="siege_machines");
        document.SetValues(field,[(0,41),(1,61)]); var editor=Field(window,"LordPane")!; Call(editor,"Locate","lord.siege_machines[0]");
        var inputs=((IEnumerable)Field(editor,"inputs")!).Cast<object>().Where(input=>((LordField)input.GetType().GetProperty("Field")!.GetValue(input)!).Id=="siege_machines").ToArray();
        foreach(var input in inputs)
        {
            int slot=(int)input.GetType().GetProperty("Index")!.GetValue(input)!; var combo=(ComboBox)input.GetType().GetProperty("Control")!.GetValue(input)!;
            var invalid=combo.Items.Cast<object>().Where(choice=>choice.GetType().GetProperty("Value")!.GetValue(choice) is int id && id is 41 or 61).ToArray();
            Assert(invalid.Length==(slot<2?1:0),"Tower engines were offered as new siege choices.");
            if(slot<2) Assert(combo.SelectedItem!.GetType().GetProperty("Label")!.GetValue(combo.SelectedItem)!.ToString()!.Contains("塔防旧值"),"Legacy siege engine was shown as an ordinary new choice.");
        }
        Assert((bool)Call(window,"SaveWorkspace")! && LordDocument.Load(Path.Combine(session.TargetDirectory,"行为配置.lordjson")).Value("siege_machines",1)==61,"Saving coerced an existing tower value.");
    }
    private static void Creation04Layout(MainWindow window,LordWorkspaceSession session,string root)
    {
        string reference=Path.Combine(session.TargetDirectory,"Avatar.png"); File.Copy(CreationPng(root,"reference.png",30),reference);
        OpenCreation(window); ((TextBox)Field(Creation(window),"LordName")!).Text="Layout Draft";
        UiTask(()=>(Task)Call(Creation(window),"SetAvatarPath",CreationPng(root,"custom.png",230),true)!);
        Assert(((Image)Field(Creation(window),"ReferencePortrait")!).Source is not null && ((Image)Field(Creation(window),"AvatarPreview")!).Source is not null,"Creation has no reference/output portrait previews.");
        string output=Path.Combine(Environment.CurrentDirectory,"artifacts","creation04",DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff")); Directory.CreateDirectory(output);
        window.Show();
        foreach(var size in new[]{new Size(1280,860),new Size(760,460)})
        {
            window.Width=size.Width;window.Height=size.Height; Call(window,"UpdateCompactLayout",size);
            Dispatcher.CurrentDispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);window.UpdateLayout();
            var content=(FrameworkElement)window.Content; var create=(Button)Field(Creation(window),"Create")!;var point=create.TranslatePoint(new Point(),content);
            Assert(create.IsEnabled&&point.X>=0&&point.X+create.ActualWidth<=content.ActualWidth&&point.Y+create.ActualHeight<content.ActualHeight-20,"Creation footer clips at "+size);
            if(size.Width<900) ((FrameworkElement)Field(Creation(window),"Previews")!).BringIntoView();
            window.UpdateLayout(); var bitmap=new RenderTargetBitmap((int)size.Width,(int)size.Height,96,96,PixelFormats.Pbgra32);bitmap.Render(content);
            var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));using var file=File.Create(Path.Combine(output,$"create-{size.Width}x{size.Height}.png"));png.Save(file);
        }
        Console.WriteLine("INFO Creation04 layout "+output);Call(window,"CloseCreation",true,false);
    }
}
