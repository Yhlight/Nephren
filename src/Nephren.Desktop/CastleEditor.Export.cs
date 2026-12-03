using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Nephren.Core;

namespace Nephren.Desktop;

public partial class CastleEditor
{
    private bool exportingPreview;

    private async void ExportPreviewClick(object sender, RoutedEventArgs e)
    {
        var owner = Window.GetWindow(this);
        if (document is null || exportingPreview || OperationWindow.IsBusy || !WorkspaceMessageBox.CanInteractWith(owner)) return;
        StopPlayback();
        try
        {
            var options = new BlueprintImageExportWindow { Owner = owner };
            if (options.ShowDialog() != true) return;
            string name = document.Title;
            foreach (char invalid in Path.GetInvalidFileNameChars()) name = name.Replace(invalid, '_');
            var picker = new SaveFileDialog { Title = "导出蓝图预览图", Filter = "PNG 图像|*.png", DefaultExt = ".png", AddExtension = true,
                FileName = name + "-蓝图预览.png" };
            if (WorkspaceMessageBox.ShowDialog(picker, owner) != true) return;
            exportingPreview = true;
            using var peers = WorkspaceMessageBox.BlockPeers(null);
            Message?.Invoke(this, "正在导出蓝图预览图…");
            var image = Map.CreatePreviewImage(options.Scope, options.LongEdge);
            await Task.Run(() => BlueprintPreviewPng.Save(image, picker.FileName));
            Message?.Invoke(this, $"已导出 {image.PixelWidth} × {image.PixelHeight} 蓝图预览图 · {picker.FileName}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException)
        {
            DiagnosticLog.Error("导出蓝图预览图", error);
            Message?.Invoke(this, error.Message);
            WorkspaceMessageBox.Show(owner, error.Message, "导出蓝图预览图", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { exportingPreview = false; }
    }
}

internal sealed class BlueprintImageExportWindow : EditorDialog
{
    private readonly ComboBox scope;
    private readonly ComboBox resolution;
    internal BlueprintImageScope Scope => (BlueprintImageScope)scope.SelectedIndex;
    internal int LongEdge => (int)resolution.SelectedItem;

    internal BlueprintImageExportWindow() : this(false) { }
    internal BlueprintImageExportWindow(bool stages) : base(stages ? "导出阶段预览图" : "导出蓝图预览图", 500)
    {
        ((Border)Content).Background = (Brush)FindResource("Background");
        AddTitle(stages ? "导出阶段预览图" : "导出蓝图预览图");
        AddLabel("导出范围");
        scope = new ComboBox { ItemsSource = new[] { "完整蓝图 · 全部施工步骤", "当前画面 · 当前视角与施工预览" }, SelectedIndex = 0, Margin = new Thickness(0, 4, 0, 10) };
        System.Windows.Automation.AutomationProperties.SetName(scope, "预览图导出范围");
        scope.Background = (Brush)FindResource("Raised"); scope.Foreground = (Brush)FindResource("Text"); scope.BorderBrush = (Brush)FindResource("Border");
        if (stages) scope.ItemsSource = new[] { "每个阶段末 · 统一全图取景" };
        scope.SelectedIndex = 0;
        Panel.Children.Add(scope);
        AddLabel("图像长边（像素）");
        resolution = new ComboBox { ItemsSource = new[] { 1024, 2048, 4096 }, SelectedItem = 2048, Margin = new Thickness(0, 4, 0, 10),
            ToolTip = "完整蓝图导出为正方形，当前画面保留画布的宽高比。" };
        System.Windows.Automation.AutomationProperties.SetName(resolution, "预览图分辨率");
        resolution.Background = (Brush)FindResource("Raised"); resolution.Foreground = (Brush)FindResource("Text"); resolution.BorderBrush = (Brush)FindResource("Border");
        Panel.Children.Add(resolution);
        AddNote().Text = "建筑名称、网格、施工步号和驻军显示沿用画布设置。选区、锁定标记和绘制草稿不进入图像。";
        AddActions("导出 PNG…", () => DialogResult = true);
        FitToWorkArea();
    }
}
