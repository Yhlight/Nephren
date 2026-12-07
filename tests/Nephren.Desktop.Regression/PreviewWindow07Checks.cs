using System.Collections;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Nephren.Core;
using Nephren.Desktop;
using Nephren.Desktop.Workspaces;

internal static partial class DesktopRegression
{
    private static CastlePreviewWindow CreationPreview(MainWindow window) => (CastlePreviewWindow)Field(Creation(window),"previewWindow")!;
    private static CastleDocument? ShownCastle(CastlePreviewWindow window) => (CastleDocument?)Field(window,"shown");
    private static void Preview07Lifecycle(MainWindow window,LordWorkspaceSession session,string root)
    {
        string before=TreeFingerprint(session.DataDirectory); var project=Manager(window).Active!;
        HpInput(window).Text="keep project input"; window.Show(); OpenCreation(window); var pane=Creation(window);
        ((TextBox)Field(pane,"LordName")!).Text="Preview form";
        string portrait=CreationPng(root,"popup-avatar.png",180);
        UiTask(()=>(Task)Call(pane,"SetAvatarPath",portrait,true)!);
        Call(pane,"OpenPreview",false); var preview=CreationPreview(window); ReviewLayout(preview);
        Call(pane,"OpenPreview",false);
        Assert(ReferenceEquals(CreationPreview(window),preview) && ReferenceEquals(ShownCastle(preview),Field(pane,"readyCastle")),"Preview duplicated its host or stopped showing the creation snapshot.");
        Assert(ShownCastle(preview)!.IsReadOnly,"Creation preview exposed an editable source.");
        Call(window,"ActivateProject",project,null);
        Assert(preview.IsVisible && HpInput(window).Text=="keep project input","Switching work closed the preview or changed another work's input.");
        ((Button)Field(preview,"ReturnButton")!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert((bool)Field(window,"creationActive")! && Field(pane,"previewWindow") is null && ((TextBox)Field(pane,"LordName")!).Text=="Preview form" &&
            ((TextBox)Field(pane,"AvatarPath")!).Text==portrait,"Returning from preview lost the creation form or failed to activate its tab.");
        Call(pane,"OpenPreview",false); var closed=CreationPreview(window); Call(window,"CloseCreation",true,false);
        Assert(!closed.IsVisible && ShownCastle(closed) is null && Field(Field(closed,"Map")!,"artwork") is null && TreeFingerprint(session.DataDirectory)==before,
            "Canceling creation retained a window/snapshot/artwork or wrote game files.");
        OpenCreation(window); Call(Creation(window),"OpenPreview",false); var createdPreview=CreationPreview(window);
        ((TextBox)Field(Creation(window),"LordName")!).Text="Popup Created";
        UiTask(()=>(Task)Call(Creation(window),"Submit")!);
        Assert(!createdPreview.IsVisible && Field(Creation(window),"previewWindow") is null && Manager(window).Active!.Workspace.IsNew && TreeFingerprint(session.DataDirectory)==before,
            "Creating a staged work retained the preview or implicitly installed files.");
    }
    private static void Preview07Async(MainWindow window,LordWorkspaceSession session,string root)
    {
        var source=UseTemplateFixture(window,root); OpenCreation(window); var pane=Creation(window); Call(pane,"OpenPreview",false); var preview=CreationPreview(window);
        var choices=(ComboBox)Field(pane,"Behavior")!;
        object Choice(string directory)=>choices.Items.Cast<object>().Single(item=>item.GetType().GetProperty("Identity")!.GetValue(item) is LordIdentity identity && identity.Directory==directory);
        var slow=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        source.Reader=resource=>resource is OriginalCastleResource castle && castle.Identity==Baldwin ? slow.Task : Task.FromResult(source.Text(resource));
        Task old=Task.CompletedTask;
        UiTask(()=>{choices.SelectedItem=Choice("Baldwin");old=(Task)Field(pane,"Pending")!;return Task.CompletedTask;});
        Assert(ShownCastle(preview) is null && ((FrameworkElement)Field(preview,"Empty")!).Visibility==Visibility.Visible,"Loading kept a stale castle visible in the popup.");
        UiTask(async()=>{choices.SelectedItem=Choice("Rat");await (Task)Field(pane,"Pending")!;});
        var current=Field(pane,"readyCastle");
        UiTask(async()=>{slow.SetResult(source.Text(new OriginalCastleResource(GameLibrary.Templates(Baldwin).First())));await old;});
        Assert(current is not null && ReferenceEquals(ShownCastle(preview),current),"Late castle completion replaced the popup's current choice.");
        source.Reader=resource=>resource is OriginalCastleResource ? throw new InvalidDataException("popup fixture unavailable") : Task.FromResult(source.Text(resource));
        UiTask(async()=>{choices.SelectedItem=Choice("Snake");await (Task)Field(pane,"Pending")!;});
        Assert(ShownCastle(preview) is null && ((TextBlock)Field(preview,"StatusLabel")!).Text.Contains("读取失败") && !((Button)Field(pane,"PreviewWindowButton")!).IsEnabled,
            "Failed loading left stale content or enabled another preview.");
        source.Reader=resource=>Task.FromResult(source.Text(resource));
        UiTask(()=>{Call(pane,"RetryClick",pane,new RoutedEventArgs());return (Task)Field(pane,"Pending")!;});
        Assert(ShownCastle(preview) is not null && ((FrameworkElement)Field(preview,"Empty")!).Visibility==Visibility.Collapsed,"Retry did not replace the failed popup state.");
        Call(window,"CloseCreation",true,false);
    }
    private static void Preview07Presentation(MainWindow window,LordWorkspaceSession session,string root)
    {
        window.Show(); OpenCreation(window); var pane=Creation(window); ((TextBox)Field(pane,"LordName")!).Text="Fullscreen form";
        Call(pane,"OpenPreview",false); var preview=CreationPreview(window); preview.Width=790;preview.Height=540; ReviewLayout(preview);
        Rect bounds=preview.RestoreBounds; var style=preview.WindowStyle;var resize=preview.ResizeMode;
        Assert(!(bool)Call(preview,"HandleViewKey",Key.S,ModifierKeys.Control)!,"Readonly preview consumed a save shortcut.");
        Call(pane,"OpenPreview",true); ReviewLayout(preview);
        Assert(ReferenceEquals(CreationPreview(window),preview) && (bool)Field(preview,"IsFullscreen")! && preview.WindowStyle==WindowStyle.None && preview.WindowState==WindowState.Maximized,"Fullscreen did not reuse the preview host.");
        Call(preview,"HandleViewKey",Key.Escape,ModifierKeys.None);ReviewLayout(preview);
        Assert(!(bool)Field(preview,"IsFullscreen")! && preview.WindowState==WindowState.Normal && preview.WindowStyle==style && preview.ResizeMode==resize && Math.Abs(preview.Width-bounds.Width)<2 && Math.Abs(preview.Height-bounds.Height)<2,"Esc did not restore the original window state and size.");
        preview.WindowState=WindowState.Maximized; Call(preview,"HandleViewKey",Key.F11,ModifierKeys.None); Call(preview,"HandleViewKey",Key.F11,ModifierKeys.None);
        Assert(preview.WindowState==WindowState.Maximized,"Exiting fullscreen lost the prior maximized state.");preview.WindowState=WindowState.Normal;
        var type=typeof(MainWindow).Assembly.GetType("Nephren.Desktop.WorkspaceMessageBox")!;
        using((IDisposable)type.GetMethod("BlockPeers",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,[window])!)
        {
            Assert(!preview.IsEnabled,"Modal confirmation did not block the peer preview.");preview.Close();
            Assert(preview.IsVisible,"Closing a preview bypassed a pending modal operation.");
        }
        Assert(preview.IsEnabled,"Preview stayed disabled after modal completion.");
        foreach(var size in new[]{new Size(1080,780),new Size(520,360)})
        {
            preview.Width=size.Width;preview.Height=size.Height;ReviewLayout(preview);var content=(FrameworkElement)preview.Content;
            foreach(string name in new[]{"FitButton","FullscreenButton","ReturnButton","ClosePreviewButton"})
            {
                var button=(Button)Field(preview,name)!;var point=button.TranslatePoint(new Point(),content);
                Assert(point.X>=0 && point.Y>=0 && point.X+button.ActualWidth<=content.ActualWidth+1 && point.Y+button.ActualHeight<=content.ActualHeight+1,"Preview toolbar clipped at "+size+": "+name);
            }
            Assert(((FrameworkElement)Field(preview,"Map")!).ActualHeight>80,"Preview toolbar consumed the canvas.");
            SaveVisual(content,(int)content.ActualWidth,(int)content.ActualHeight,Path.Combine(DisplayEvidence(),$"preview7-window-{size.Width}.png"));
        }
        window.Width=760;window.Height=460;ReviewLayout(window);((FrameworkElement)Field(pane,"Previews")!).BringIntoView();ReviewLayout(window);
        var inline=(Button)Field(pane,"PreviewWindowButton")!;var parent=(FrameworkElement)Field(pane,"Previews")!;
        Assert(inline.TranslatePoint(new Point(),parent).X+inline.ActualWidth<=parent.ActualWidth+1,"Compact creation clipped the preview entry.");
        preview.Close(); Assert(((TextBox)Field(pane,"LordName")!).Text=="Fullscreen form","Closing fullscreen preview lost the form.");
        Call(pane,"OpenPreview",true);preview=CreationPreview(window);window.Close();
        Assert(!preview.IsVisible && ShownCastle(preview) is null,"Main exit retained its fullscreen creation popup.");
    }
    private static void Workbench07Navigation(MainWindow window,LordWorkspaceSession session,string root)
    {
        var navigation=(WorkbenchNavigation)Field(window,"navigation")!;var project=Manager(window).Active!;
        HpInput(window).Text="project draft"; string path=LooseLord(root,"Navigation");OpenLoose(window,path);var document=Manager(window).ActiveDocument!;HpInput(window).Text="document draft";
        UseTemplateFixture(window,root);Preview(window,new OriginalBehaviorResource(Baldwin));var original=CurrentPreview(window);
        Assert(navigation.Current is OriginalTarget && navigation.Tabs().Count(tab=>tab.Active)==1,"Original navigation did not override the hidden editable context.");
        OpenCreation(window);Assert(navigation.Current is CreationTarget && navigation.Tabs().Single(tab=>tab.Active).Id==navigation.Creation.Id,"Creation projected multiple active tabs.");
        Call(window,"CloseCreation",true,false);Assert(navigation.Current is OriginalTarget,"Closing creation did not return to its original target.");
        Call(window,"ActivateWorkbenchTarget",navigation.Resolve(document.Id)!);
        Assert(HpInput(window).Text=="document draft" && navigation.Current?.Id==document.Id,"Typed activation applied or lost a file draft.");
        Call(window,"ActivateWorkbenchTarget",navigation.Resolve(project.Id)!);
        Assert(HpInput(window).Text=="project draft","Typed activation lost a hidden project draft.");
        Call(window,"CloseWorkbenchTarget",navigation.Resolve(original.Id)!);Assert(navigation.Resolve(original.Id) is null && navigation.Tabs().All(tab=>tab.Id!=original.Id),"Closed native target remained navigable.");
        Assert(navigation.Resolve(Guid.NewGuid()) is null && navigation.Tabs().Count(tab=>tab.Active)==1,"Unknown target resolved or tab projection lost its single active owner.");
    }
    private sealed class CapturingDocument(DocumentEditSession session) : IDocumentEditors
    {
        public int Captures { get; private set; }
        public bool Apply()=>throw new InvalidOperationException("Close must not prepare another editor.");
        public void Rebind()=>throw new InvalidOperationException("Close must not rebind another editor.");
        public void Capture() { Captures++;session.Editors.Drafts[session.DraftKey]="unsubmitted raw input"; }
    }
    private static void Workbench07Commands(MainWindow window,LordWorkspaceSession session,string root)
    {
        var manager=Manager(window);var commands=(WorkbenchCommands)Field(window,"workbenchCommands")!;
        string a=LooseLord(root,"Command A"),b=LooseLord(root,"Command B");OpenLoose(window,a,b);var first=manager.FindDocument(a)!;var second=manager.FindDocument(b)!;
        var editors=new CapturingDocument(first);int saves=0;
        Assert(!commands.TryLeaveDocument(first,editors,_=>WorkspaceLeaveChoice.Cancel,()=>{saves++;return true;}) && editors.Captures==1 && first.IsDirty && saves==0,"Close cancel applied or lost a raw draft.");
        Assert(!commands.TryLeaveDocument(first,editors,_=>WorkspaceLeaveChoice.Save,()=>false) && first.IsDirty,"Failed save allowed closing the file.");
        Assert(commands.TryLeaveDocument(first,editors,_=>WorkspaceLeaveChoice.Discard,()=>false) && !first.IsDirty && manager.Documents.Contains(first),"Discard removed the session before its host was released.");
        var active=manager.ActiveDocument;var visited=new List<Guid>();ProjectSaveBatchResult? result=null;DocumentEditSession? later=null;
        UiTask(async()=>result=await commands.SaveAllAsync(_=>
        {
            string path=LooseLord(root,"Opened during save");later=manager.AddDocument(new(LordDocument.Load(path),path,Path.Combine(root,"documents")));return Task.FromResult(true);
        },doc=>{visited.Add(doc.Id);if(doc==first) throw new IOException("first failed");return Task.FromResult(true);},CancellationToken.None));
        Assert(visited.SequenceEqual(new[]{first.Id,second.Id}) && later is not null && result!.Failures.Single().Id==first.Id && result.Saved.Contains(second.Id) && ReferenceEquals(active,manager.ActiveDocument),"Batch did not preserve its original cohort, failure identity or active file.");
        visited.Clear();using var stop=new CancellationTokenSource();
        UiTask(async()=>result=await commands.SaveAllAsync(_=>Task.FromResult(true),doc=>{visited.Add(doc.Id);stop.Cancel();return Task.FromResult(true);},stop.Token));
        Assert(result!.Canceled && visited.SequenceEqual(new[]{first.Id}),"Cancellation ran a subsequent file.");
    }
}
