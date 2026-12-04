using System.IO;
using System.Windows;
using Nephren.Core;

namespace Nephren.Desktop;

public partial class MainWindow
{
    private LordPresetLibrary BehaviorPresets => new(Path.Combine(Path.GetDirectoryName(settingsPath)!, "behavior-presets"));
    private void ShowBehaviorPresets()
    {
        if (loading || OperationWindow.IsBusy) return;
        if (LordPane.IsMediaBusy) { Status.Text = "请等待媒体导入完成。"; return; }
        CheckpointBeforeOperation(); LordPane.ApplyPending();
        var dialog = new LordPresetsWindow(BehaviorPresets, lord, preset =>
        {
            var batch = new LordPresetBatchWindow(deployment.DataDirectory, preset, workspace?.TargetDirectory, workspace is null ? lord?.FilePath : null);
            batch.Owner = Application.Current.Windows.OfType<LordPresetsWindow>().FirstOrDefault(item => item.IsVisible) ?? DialogOwner;
            batch.ShowDialog();
        }) { Owner = DialogOwner };
        dialog.ShowDialog(); UpdateState();
    }
}
