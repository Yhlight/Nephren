using System.Diagnostics;
using System.Windows.Input;
using System.Windows.Threading;
using System.Windows;

namespace Nephren.Desktop;

public sealed partial class CastleCanvas
{
    private readonly HashSet<Key> panKeys = [];
    private readonly DispatcherTimer panTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly Stopwatch panClock = new();
    private Window? navigationWindow;
    private void InitializeKeyboardPan()
    {
        panTimer.Tick += (_, _) =>
        {
            if (!IsKeyboardFocusWithin || !IsVisible || dragStart is not null || panStart is not null) { StopKeyboardPan(); return; }
            PanKeyboard(Math.Clamp(panClock.Elapsed.TotalSeconds, 0, 0.06)); panClock.Restart();
        };
        LostKeyboardFocus += (_, _) => { StopKeyboardPan(); EndSpacePan(); };
        Loaded += (_, _) => { navigationWindow = Window.GetWindow(this); if (navigationWindow is not null) navigationWindow.Deactivated += StopPanOnDeactivation; };
        Unloaded += (_, _) => { StopKeyboardPan(); if (navigationWindow is not null) navigationWindow.Deactivated -= StopPanOnDeactivation; navigationWindow = null; };
    }
    private void StopPanOnDeactivation(object? sender, EventArgs e) { StopKeyboardPan(); EndSpacePan(); CancelGesture(); }
    internal bool BeginKeyboardPan(Key key, ModifierKeys modifiers)
    {
        if (key is not (Key.W or Key.A or Key.S or Key.D or Key.Left or Key.Right or Key.Up or Key.Down) ||
            modifiers is not (ModifierKeys.None or ModifierKeys.Shift) || dragStart is not null || panStart is not null) return false;
        if (panKeys.Add(key)) PanKeyboard(1d / 60);
        if (!panTimer.IsEnabled) { panClock.Restart(); panTimer.Start(); }
        return true;
    }
    private void PanKeyboard(double seconds)
    {
        int x = (panKeys.Any(key => key is Key.D or Key.Right) ? 1 : 0) - (panKeys.Any(key => key is Key.A or Key.Left) ? 1 : 0);
        int y = (panKeys.Any(key => key is Key.W or Key.Up) ? 1 : 0) - (panKeys.Any(key => key is Key.S or Key.Down) ? 1 : 0);
        double distance = 420 * seconds / cellSize * (Keyboard.Modifiers == ModifierKeys.Shift ? 2 : 1) / (x != 0 && y != 0 ? Math.Sqrt(2) : 1);
        center = new(Math.Clamp(center.X + x * distance, -20, 120), Math.Clamp(center.Y + y * distance, -20, 120));
        RefreshView();
    }
    private void EndKeyboardPan(Key key)
    {
        panKeys.Remove(key); if (panKeys.Count == 0) StopKeyboardPan();
    }
    private void StopKeyboardPan() { panKeys.Clear(); panTimer.Stop(); panClock.Reset(); }
}
