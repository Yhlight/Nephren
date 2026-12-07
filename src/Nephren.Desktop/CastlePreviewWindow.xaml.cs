using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Nephren.Core;

namespace Nephren.Desktop;

public partial class CastlePreviewWindow : Window
{
    private readonly WindowPresentation presentation;
    private CastleDocument? shown;
    private long revision;
    internal bool IsFullscreen => presentation.IsFullscreen;
    internal event EventHandler? ReturnRequested;
    public CastlePreviewWindow()
    {
        InitializeComponent(); presentation=new(this);
        Width=Math.Min(Width,SystemParameters.WorkArea.Width); Height=Math.Min(Height,SystemParameters.WorkArea.Height);
        Map.MinimumZoom=0.5; Map.SetDisplayOptions(new(1,1,false));
        Closed+=(_,_)=>Clear();
    }
    internal void ShowPreview(string label,CastleDocument? castle,int? faction,CastleArtwork? artwork,string status)
    {
        bool changed=!ReferenceEquals(shown,castle); shown=castle; long current=changed ? ++revision : revision;
        SourceLabel.Text=label; Title=label+" · 起始城堡预览 · Nephren";
        Map.SetArtwork(artwork); Map.SetLayers(true,true,true,false,faction is 1 or 2 or 6 or 7);
        var steps=castle?.Steps ?? [];
        Map.Show(steps,castle?.Markers ?? [],steps.Count-1,true,false,new HashSet<int>(),null);
        Empty.Visibility=castle is null ? Visibility.Visible : Visibility.Collapsed; StatusLabel.Text=status;
        FitButton.IsEnabled=castle is not null;
        if(changed && castle is not null) Dispatcher.BeginInvoke(()=>{if(current==revision && shown is not null) Map.Fit();},DispatcherPriority.ContextIdle);
    }
    internal void SetFullscreen(bool enabled)
    {
        presentation.SetFullscreen(enabled); FullscreenButton.Content=enabled ? "退出全屏 F11" : "全屏 F11";
    }
    internal bool HandleViewKey(Key key,ModifierKeys modifiers)
    {
        if(modifiers!=ModifierKeys.None) return false;
        if(key==Key.F11) { SetFullscreen(!IsFullscreen); return true; }
        if(key==Key.Escape && IsFullscreen) { SetFullscreen(false); return true; }
        return false;
    }
    internal void Clear()
    {
        revision++; shown=null; Map.Show([],[],-1,false,false,new HashSet<int>(),null); Map.SetArtwork(null);
    }
    private void WindowKeyDown(object sender,KeyEventArgs e) { if(HandleViewKey(e.Key,Keyboard.Modifiers)) e.Handled=true; }
    private void FullscreenClick(object sender,RoutedEventArgs e) => SetFullscreen(!IsFullscreen);
    private void FitClick(object sender,RoutedEventArgs e) => Map.Fit();
    private void ReturnClick(object sender,RoutedEventArgs e) => ReturnRequested?.Invoke(this,EventArgs.Empty);
    private void CloseClick(object sender,RoutedEventArgs e) => Close();
}
