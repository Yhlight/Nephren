using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

internal static partial class DesktopRegression
{
    // Routed test events still read real desktop modifiers and focus. Wait for the declared fixture;
    // never release physical keys, block input, retry the command or relax its resulting assertions.
    private static void StabilizeKeyboardFixture(Window window,UIElement target)
    {
        window.Activate();target.Focus();ReviewLayout(window);
        bool Ready()=>window.IsActive && target.IsKeyboardFocusWithin && Keyboard.Modifiers==ModifierKeys.None;
        if(Ready()) return;
        var frame=new DispatcherFrame();var clock=Stopwatch.StartNew();
        var timer=new DispatcherTimer(DispatcherPriority.Background) { Interval=TimeSpan.FromMilliseconds(25) };
        timer.Tick+=(_,_)=>{if(Ready() || clock.ElapsedMilliseconds>=3000) frame.Continue=false;};
        timer.Start();try { Dispatcher.PushFrame(frame); } finally { timer.Stop(); }
        Assert(Ready(),"Keyboard fixture unavailable: modifiers="+Keyboard.Modifiers+", active="+window.IsActive+", focus="+Keyboard.FocusedElement?.GetType().Name);
    }
}
