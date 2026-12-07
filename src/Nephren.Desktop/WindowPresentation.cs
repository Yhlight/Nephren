using System.Windows;

namespace Nephren.Desktop;

/// <summary>One fullscreen lifecycle for preview and editor hosts; content ownership stays with each host.</summary>
internal sealed class WindowPresentation(Window window)
{
    private WindowState state;
    private WindowStyle style;
    private ResizeMode resize;
    internal bool IsFullscreen { get; private set; }
    internal void SetFullscreen(bool enabled)
    {
        if(IsFullscreen==enabled) return;
        if(enabled)
        {
            state=window.WindowState==WindowState.Minimized ? WindowState.Normal : window.WindowState;
            style=window.WindowStyle; resize=window.ResizeMode;
            window.WindowState=WindowState.Normal; window.WindowStyle=WindowStyle.None;
            window.ResizeMode=ResizeMode.NoResize; window.WindowState=WindowState.Maximized;
        }
        else
        {
            window.WindowState=WindowState.Normal; window.WindowStyle=style; window.ResizeMode=resize;
            window.WindowState=state;
        }
        IsFullscreen=enabled;
    }
}
