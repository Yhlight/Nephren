using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Nephren.Core;

namespace Nephren.Desktop;

public partial class MainWindow
{
    private bool recoveryMode;
    private bool changingLibraryMode;
    private List<LibraryEntry> recoveryEntries = [];
    private string normalLibrarySearch = "";
    private string recoveryLibrarySearch = "";
    private string? normalLibrarySelection;
    private string? recoveryLibrarySelection;
    private string? displayedRecovery;
    private bool filesExpandedBeforeRecovery;
    private bool updatingRecoveryList;

    private static string RecoveryKey(ArchivedCustomLord archive) => archive.Key + "/" + archive.Name;
    private string RecoveryDirectory(ArchivedCustomLord archive) =>
        Path.Combine(deployment.DataDirectory, ".nephren-trash", archive.Key, "CustomLords", archive.Name);

    private void RecoveryModeChanged(object sender, RoutedEventArgs e)
    {
        if (!initialized || changingLibraryMode) return;
        Run(() => SetRecoveryMode(RecoveryModeToggle.IsChecked == true));
        changingLibraryMode = true;
        try { RecoveryModeToggle.IsChecked = recoveryMode; }
        finally { changingLibraryMode = false; }
    }
    private void RestoreLordClick(object sender, RoutedEventArgs e) => Run(() => SetRecoveryMode(true));

    private void SetRecoveryMode(bool enabled)
    {
        if (changingLibraryMode) return;
        if (recoveryMode == enabled) { if (enabled) RefreshLibrary(); return; }
        changingLibraryMode = true;
        try
        {
            if (enabled)
            {
                normalLibrarySearch = LibrarySearch.Text;
                normalLibrarySelection = (LibraryList.SelectedItem as LibraryEntry)?.Label;
                filesExpandedBeforeRecovery = filesPane.IsExpanded;
            }
            else
            {
                recoveryLibrarySearch = LibrarySearch.Text;
                recoveryLibrarySelection = (LibraryList.SelectedItem as LibraryEntry)?.Archive is { } item ? RecoveryKey(item) : null;
            }
            recoveryMode = enabled;
            RecoveryModeToggle.IsChecked = enabled;
            LibraryHeading.Text = enabled ? "已删除领主" : "领主库";
            RecoveryModeToggle.ToolTip = enabled ? "取消勾选，返回正常领主库。" : "勾选，查看已删除的领主。";
            LibraryCreateActions.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
            RecoveryHelp.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
            LibraryFileContents.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
            RecoveryDetails.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
            filesPane.SetCaption(enabled ? "恢复选项" : "文件与模板");
            LibraryScope.IsEnabled = !enabled;
            LibrarySearchHint.Text = enabled ? "搜索已删除领主" : "搜索领主";
            AutomationProperties.SetName(LibrarySearch, LibrarySearchHint.Text);
            LibrarySearch.Text = enabled ? recoveryLibrarySearch : normalLibrarySearch;
            LibraryList.ItemTemplate = (DataTemplate)FindResource(enabled ? "ArchivedLordRow" : "LordLibraryRow");
            displayedRecovery = null;
            RefreshLibrary();
            if (enabled)
            {
                libraryPane.SetExpanded(true);
                filesPane.SetExpanded(true);
            }
            else
            {
                filesPane.SetExpanded(filesExpandedBeforeRecovery);
                LibraryList.SelectedItem = LibraryList.Items.Cast<LibraryEntry>().FirstOrDefault(entry => entry.Label == normalLibrarySelection)
                    ?? LibraryList.Items.Cast<LibraryEntry>().FirstOrDefault();
            }
        }
        finally { changingLibraryMode = false; }
    }

    private void RefreshRecoveryEntries()
    {
        recoveryEntries = deployment.ArchivedCustomLords().Select(archive => new LibraryEntry(archive.Name,
            $"删除于 {archive.DeletedAtUtc.ToLocalTime():g}", null, null,
            CastleArtwork.CustomLordPortrait(new(archive.Name, true, RecoveryDirectory(archive))), Archive: archive)).ToList();
    }

    private void FilterRecoveryEntries()
    {
        string search = LibrarySearch.Text.Trim();
        string? selected = (LibraryList.SelectedItem as LibraryEntry)?.Archive is { } archive ? RecoveryKey(archive) : recoveryLibrarySelection;
        var filtered = recoveryEntries.Where(entry => entry.Label.Contains(search, StringComparison.OrdinalIgnoreCase)
            || entry.Note.Contains(search, StringComparison.OrdinalIgnoreCase)).ToArray();
        LibraryCount.Text = filtered.Length == 0 ? recoveryEntries.Count == 0 ? "没有已删除的领主" : "没有匹配的恢复记录" : $"{filtered.Length} 条恢复记录";
        updatingRecoveryList = true;
        try
        {
            LibraryList.ItemsSource = filtered;
            LibraryList.SelectedItem = filtered.FirstOrDefault(entry => RecoveryKey(entry.Archive!) == selected) ?? filtered.FirstOrDefault();
        }
        finally { updatingRecoveryList = false; }
        ShowRecoverySelection();
    }

    private void ShowRecoverySelection()
    {
        if (updatingRecoveryList) return;
        var archive = (LibraryList.SelectedItem as LibraryEntry)?.Archive;
        string? key = archive is null ? null : RecoveryKey(archive);
        RecoverySelectedName.Text = archive?.Name ?? "选择要恢复的领主";
        RecoveryName.IsEnabled = archive is not null;
        if (displayedRecovery != key)
        {
            displayedRecovery = key;
            RecoveryName.Text = archive?.Name ?? "";
        }
        if (archive is null) RecoveryFileSummary.Text = "归档领主会在这里显示。";
        else
        {
            string directory = RecoveryDirectory(archive);
            int lords = Directory.Exists(directory) ? Directory.GetFiles(directory, "*.lordjson").Length : 0;
            int castles = Directory.Exists(directory) ? Directory.GetFiles(directory, "*.aivjson").Length : 0;
            RecoveryFileSummary.Text = $"{lords} 份行为 · {castles} 份蓝图";
        }
        ValidateRecoveryName();
    }

    private void RecoveryNameChanged(object sender, TextChangedEventArgs e)
    {
        if (initialized && recoveryMode) ValidateRecoveryName();
    }

    private string? RecoveryNameProblem()
    {
        if ((LibraryList.SelectedItem as LibraryEntry)?.Archive is null) return "请先选择一条恢复记录。";
        string name = RecoveryName.Text.Trim();
        if (name.Length == 0) return "请输入恢复后的领主名称。";
        string? error = ValidateLeaf(name);
        if (error is not null) return error;
        return Directory.Exists(deployment.Destination(name, true)) || File.Exists(deployment.Destination(name, true))
            || Directory.Exists(deployment.MediaDirectory(name)) || File.Exists(deployment.MediaDirectory(name))
            ? "同名领主或媒体已存在，请改用另一个名称。" : null;
    }

    private void ValidateRecoveryName()
    {
        string? error = RecoveryNameProblem();
        RecoveryError.Text = error ?? "";
        RestoreSelectedLordButton.IsEnabled = error is null;
    }

    private void RestoreSelectedLordClick(object sender, RoutedEventArgs e) => Run(RestoreSelectedLord);
    private void RestoreSelectedLord()
    {
        if (!recoveryMode || (LibraryList.SelectedItem as LibraryEntry)?.Archive is not { } selected) return;
        if (RecoveryNameProblem() is { } error) { RecoveryError.Text = error; return; }
        string name = RecoveryName.Text.Trim();
        if (!ConfirmWorkspaceLeave() || (workspace is null && (!ConfirmDiscard(lord) || !ConfirmDiscard(castle)))) return;
        var restored = LordWorkspaceSession.FromArchived(deployment.DataDirectory, selected, name, WorkspaceCacheRoot);
        SetRecoveryMode(false);
        if (LibraryScope.SelectedIndex == 2) LibraryScope.SelectedIndex = 1;
        if (!name.Contains(LibrarySearch.Text.Trim(), StringComparison.OrdinalIgnoreCase)) LibrarySearch.Clear();
        AdoptWorkspace(restored);
        LibraryList.SelectedItem = LibraryList.Items.Cast<LibraryEntry>().FirstOrDefault(entry => entry.Local?.Name == name);
        if (LibraryList.SelectedItem is { } entry) LibraryList.ScrollIntoView(entry);
        Status.Text = "已恢复到工作区，保存全部后生效 · " + name;
    }
}
