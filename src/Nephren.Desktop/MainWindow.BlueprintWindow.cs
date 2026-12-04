using System.Windows;
using System.Windows.Automation;

namespace Nephren.Desktop;

public partial class MainWindow
{
    private BlueprintWindow? blueprintWindow;
    private bool closingMainWindow;
    private Window DialogOwner => blueprintWindow?.IsActive == true ? blueprintWindow : this;

    private bool? libraryBeforeBlueprintFocus;
    private void InitializeBlueprintWindow()
    {
        CastlePane.FocusModeChanged+=(_,focused)=>
        {
            if(focused && blueprintWindow is null) { libraryBeforeBlueprintFocus=libraryPane.IsExpanded; libraryPane.SetExpanded(false); }
            else if(!focused && libraryBeforeBlueprintFocus is bool previous) { libraryPane.SetExpanded(previous); libraryBeforeBlueprintFocus=null; }
        };
        CastlePane.WindowModeRequested += (_, _) => Run(() =>
        {
            if (blueprintWindow is not null) blueprintWindow.Close();
            else DetachCastle();
        });
    }

    private void WorkspaceInfoToggleClick(object sender, RoutedEventArgs e) => SetWorkspaceInfoCollapsed(WorkspaceInfo.Visibility == Visibility.Visible);
    private void SetWorkspaceInfoCollapsed(bool collapsed)
    {
        WorkspaceInfo.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        WorkspaceInfoToggle.Content = collapsed ? "+ 信息" : "− 信息";
        WorkspaceInfoToggle.ToolTip = collapsed ? "展开作品名称、保存路径与当前文件" : "收起作品信息，扩大编辑区域";
        AutomationProperties.SetName(WorkspaceInfoToggle, collapsed ? "展开作品信息" : "收起作品信息");
    }

    private void DetachCastle(bool showWindow = true)
    {
        if (blueprintWindow is not null) { ShowBlueprintWindow(); return; }
        var window = new BlueprintWindow();
        CastleDock.Children.Remove(CastlePane);
        window.Host(CastlePane);
        blueprintWindow = window;
        DetachedCastlePlaceholder.Visibility = Visibility.Visible;
        CastlePane.SetDetached(true);
        window.Command += BlueprintCommandRequested;
        window.SizeChanged += (_, e) => CastlePane.UseCompactLayout(e.NewSize.Height < 625);
        window.Closed += (_, _) => AttachCastle(window);
        window.Closing += (_, e) => { if (WorkspaceMessageBox.IsShowing) e.Cancel = true; };
        window.AllowDrop = true;
        window.PreviewDragOver += WindowDragOver;
        window.PreviewDrop += WindowDrop;
        UpdateBlueprintWindowState();
        if (showWindow)
        {
            window.WindowState = WindowState.Maximized;
            window.Show();
            window.Activate();
        }
    }

    private void AttachCastle(BlueprintWindow window)
    {
        if (!ReferenceEquals(blueprintWindow, window)) return;
        window.Command -= BlueprintCommandRequested;
        window.ReleaseEditor();
        blueprintWindow = null;
        CastleDock.Children.Insert(0, CastlePane);
        DetachedCastlePlaceholder.Visibility = Visibility.Collapsed;
        CastlePane.SetDetached(false);
        CastlePane.UseCompactLayout(ActualHeight > 0 ? ActualHeight < 625 : Height < 625);
        if (!closingMainWindow)
        {
            CastleTab.IsChecked = true;
            if (IsVisible) ShowMainWindow();
        }
        UpdateState();
    }

    private void ShowBlueprintWindowClick(object sender, RoutedEventArgs e) => ShowBlueprintWindow();
    private void DockBlueprintClick(object sender, RoutedEventArgs e) => blueprintWindow?.Close();
    private void ShowBlueprintWindow()
    {
        if (blueprintWindow is not { } window) return;
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        if (!window.IsVisible) window.Show();
        window.Activate();
    }

    private void FocusCastleEditor()
    {
        CastleTab.IsChecked = true;
        if (blueprintWindow is not null) ShowBlueprintWindow();
    }

    private void ShowMainWindow()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        if (!IsVisible) Show();
        Activate();
    }

    private async void BlueprintCommandRequested(object? sender, BlueprintCommand command)
    {
        if (loading) return;
        if (command == BlueprintCommand.Shortcuts) { ShortcutReference.Show(blueprintWindow, "blueprint"); return; }
        if (command == BlueprintCommand.FeatureGuide) { FeatureGuide.Show(blueprintWindow, "blueprint"); return; }
        if (command == BlueprintCommand.Help) { await ShowSupportAsync("start"); return; }
        if (command == BlueprintCommand.Open) { await RunAsync(OpenDialog); return; }
        Run(() => ExecuteBlueprintCommand(command));
    }

    private void ExecuteBlueprintCommand(BlueprintCommand command)
    {
        switch (command)
        {
            case BlueprintCommand.Save: Save(castle); break;
            case BlueprintCommand.SaveCopy: Save(castle, true); break;
            case BlueprintCommand.New: NewCastleClick(this, EventArgs.Empty); break;
            case BlueprintCommand.Undo:
                if (workspace is not null) Undo();
                else if (CastlePane.HasPlacementDraft) CastlePane.CancelWorkspaceDraft();
                else { CastlePane.ApplyPending(); castle?.Undo(); }
                break;
            case BlueprintCommand.Redo:
                if (workspace is not null) RedoWorkspace();
                else { CastlePane.ApplyPending(); castle?.Redo(); }
                break;
            case BlueprintCommand.Check: CheckWorkspace(); ShowMainWindow(); break;
            case BlueprintCommand.ShowMain: ShowMainWindow(); break;
            case BlueprintCommand.Dock: blueprintWindow?.Close(); break;
        }
        UpdateState();
    }

    private void UpdateBlueprintWindowState()
    {
        if (blueprintWindow is null) return;
        bool pending = CastlePane.HasPendingEdits;
        var file = workspace?.Snapshot.Files.FirstOrDefault(file => file.Id == activeCastleFile);
        bool dirty = pending || (workspace is null ? castle?.IsDirty == true : file is not null && workspace.Baseline.FirstOrDefault(saved => saved.Id == file.Id) != file);
        bool canUndo = workspace is null ? castle?.CanUndo == true || pending : workspace.CanUndo || pending || LordPane.HasPendingEdits || editorDrafts.Count > 0;
        blueprintWindow.UpdateEditorState(workspace?.Name ?? "独立文件", castle?.Title ?? "城堡蓝图", dirty, canUndo,
            workspace?.CanRedo ?? castle?.CanRedo == true);
    }
}
