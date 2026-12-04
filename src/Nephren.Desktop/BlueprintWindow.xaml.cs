using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Nephren.Desktop;

internal enum BlueprintCommand { Undo, Redo, New, Open, Save, SaveCopy, Check, ShowMain, Dock, Help, Shortcuts, FeatureGuide }

public partial class BlueprintWindow : Window
{
    internal IReadOnlyDictionary<string, string>? BlueprintShortcuts => (EditorHost.Content as CastleEditor)?.EditorPreferences.Shortcuts;
    private WindowState stateBeforeFullscreen;
    private WindowStyle styleBeforeFullscreen;
    private ResizeMode resizeBeforeFullscreen;
    internal bool IsFullscreen { get; private set; }
    internal event EventHandler<BlueprintCommand>? Command;

    public BlueprintWindow()
    {
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
    }

    internal void Host(CastleEditor editor) => EditorHost.Content = editor;
    internal void ReleaseEditor() => EditorHost.Content = null;
    internal void SetBusy(bool busy) => EditorHost.IsEnabled = !busy;
    internal void SetStatus(string text) => StatusLabel.Text = text;
    internal void UpdateEditorState(string owner, string file, bool dirty, bool canUndo, bool canRedo)
    {
        Title = $"{file}{(dirty ? " ●" : "")} · {owner} · Nephren 蓝图编辑器";
        OwnerLabel.Text = owner + (dirty ? "  ●" : "");
        UndoButton.IsEnabled = canUndo;
        RedoButton.IsEnabled = canRedo;
    }

    internal void SetFullscreen(bool enabled)
    {
        if (IsFullscreen == enabled) return;
        if (enabled)
        {
            stateBeforeFullscreen = WindowState;
            styleBeforeFullscreen = WindowStyle;
            resizeBeforeFullscreen = ResizeMode;
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
        }
        else
        {
            WindowState = WindowState.Normal;
            WindowStyle = styleBeforeFullscreen;
            ResizeMode = resizeBeforeFullscreen;
            WindowState = stateBeforeFullscreen;
        }
        IsFullscreen = enabled;
        FullscreenButton.Content = enabled ? "退出全屏 F11" : "全屏 F11";
    }

    private void WindowKeyDown(object sender, KeyEventArgs e)
    {
        ModifierKeys modifiers = Keyboard.Modifiers;
        if (e.Key == Key.F1 && modifiers == ModifierKeys.Shift) { e.Handled = true; Command?.Invoke(this, BlueprintCommand.Shortcuts); return; }
        if(EditorHost.Content is CastleEditor activeEditor && activeEditor.HandleInteractionKey(e.Key==Key.System?e.SystemKey:e.Key,modifiers,e.OriginalSource as DependencyObject)) { e.Handled=true; return; }
        if (EditorHost.Content is CastleEditor editor && editor.TryHandleNavigationKey(e.Key, modifiers, e.OriginalSource as DependencyObject))
        { e.Handled = true; return; }
        if (e.Key == Key.F1 && modifiers == ModifierKeys.None) { e.Handled = true; Command?.Invoke(this,BlueprintCommand.Help); return; }
        if (e.Key == Key.F11 && modifiers == ModifierKeys.None) { SetFullscreen(!IsFullscreen); e.Handled = true; return; }
        if (e.Key == Key.Escape && IsFullscreen && EditorHost.Content is not CastleEditor { HasActiveInteraction: true }) { SetFullscreen(false); e.Handled = true; return; }
        BlueprintCommand? command = (e.Key, modifiers) switch
        {
            (Key.S, ModifierKeys.Control) => BlueprintCommand.Save,
            (Key.S, ModifierKeys.Control | ModifierKeys.Shift) => BlueprintCommand.SaveCopy,
            (Key.O, ModifierKeys.Control) => BlueprintCommand.Open,
            (Key.N, ModifierKeys.Control) => BlueprintCommand.New,
            (Key.D, ModifierKeys.Control | ModifierKeys.Shift) => BlueprintCommand.Dock,
            (Key.Z, ModifierKeys.Control) when Keyboard.FocusedElement is not TextBox => BlueprintCommand.Undo,
            (Key.Y, ModifierKeys.Control) when Keyboard.FocusedElement is not TextBox => BlueprintCommand.Redo,
            _ => null
        };
        if (command is not null) { e.Handled = true; Command?.Invoke(this, command.Value); }
    }

    private void UndoClick(object sender, RoutedEventArgs e) => Command?.Invoke(this, BlueprintCommand.Undo);
    private void RedoClick(object sender, RoutedEventArgs e) => Command?.Invoke(this, BlueprintCommand.Redo);
    private void CheckClick(object sender, RoutedEventArgs e) => Command?.Invoke(this, BlueprintCommand.Check);
    private void ShowMainClick(object sender, RoutedEventArgs e) => Command?.Invoke(this, BlueprintCommand.ShowMain);
    private void FullscreenClick(object sender, RoutedEventArgs e) => SetFullscreen(!IsFullscreen);
    private void ShortcutsClick(object sender, RoutedEventArgs e) => Command?.Invoke(this, BlueprintCommand.Shortcuts);
    private void FeatureGuideClick(object sender, RoutedEventArgs e) => Command?.Invoke(this, BlueprintCommand.FeatureGuide);
}
