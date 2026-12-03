using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Nephren.Desktop;

internal enum BlueprintImageScope { EntireBlueprint, CurrentView }

public sealed partial class CastleCanvas
{
    internal BitmapSource CreatePreviewImage(BlueprintImageScope scope, int longEdge) => CreatePreviewImageCore(scope, longEdge, null, null);
    internal BitmapSource CreateStagePreviewImage(int throughStep, int longEdge, string caption) => CreatePreviewImageCore(BlueprintImageScope.EntireBlueprint, longEdge, throughStep, caption);
    private BitmapSource CreatePreviewImageCore(BlueprintImageScope scope, int longEdge, int? throughStep, string? caption)
    {
        if (scope is not (BlueprintImageScope.EntireBlueprint or BlueprintImageScope.CurrentView) || longEdge is < 512 or > 4096)
            throw new ArgumentOutOfRangeException(nameof(longEdge));
        bool entire = scope == BlueprintImageScope.EntireBlueprint;
        var size = entire ? new Size(1024, 1024) : RenderSize;
        if (size.Width <= 0 || size.Height <= 0) throw new InvalidOperationException("请先显示蓝图画布。");

        // Use an isolated canvas so exporting never changes the editor's view or retained drawings.
        var copy = new CastleCanvas();
        VisualTreeHelper.SetRootDpi(copy, new DpiScale(1, 1));
        copy.SetArtwork(artwork);
        copy.SetLayers(showArtwork, showGrid, showFootprints, showLabels, mosques);
        copy.SetDisplayOptions(displayOptions);
        copy.Show(steps, showMarkers ? markers : [], entire ? steps.Count - 1 : stepIndex, !entire && showFuture, showMarkers, new HashSet<int>(), null);
        copy.Measure(size); copy.Arrange(new Rect(size));
        if (entire) copy.Fit();
        else { copy.center = center; copy.cellSize = cellSize; }
        // Fit all frames first, then hide later work: every stage uses identical framing.
        if (throughStep is { } last)
        {
            if (!entire || last < 0 || last >= steps.Count) throw new ArgumentOutOfRangeException(nameof(throughStep));
            copy.Show(steps, showMarkers ? markers : [], last, false, showMarkers, new HashSet<int>(), null);
        }

        double scale = longEdge / Math.Max(size.Width, size.Height);
        int width = Math.Max(1, (int)Math.Round(size.Width * scale));
        int height = Math.Max(1, (int)Math.Round(size.Height * scale));
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var drawing = visual.RenderOpen())
        {
            drawing.PushClip(new RectangleGeometry(new Rect(0, 0, width, height)));
            drawing.PushTransform(new ScaleTransform(scale, scale));
            copy.DrawSnapshot(drawing);
            if (!string.IsNullOrEmpty(caption))
            {
                var text = new FormattedText(caption, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Labels, 15, Brushes.White, 1)
                { MaxTextWidth = size.Width - 24, Trimming = TextTrimming.CharacterEllipsis };
                drawing.DrawRectangle(Outside, null, new Rect(0, size.Height - 38, size.Width, 38));
                drawing.DrawText(text, new Point(12, size.Height - 29));
            }
            drawing.Pop(); drawing.Pop();
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual); bitmap.Freeze();
        return bitmap;
    }
}

internal static class BlueprintPreviewPng
{
    internal static void Save(BitmapSource image, string path)
    {
        string destination = Path.GetFullPath(path);
        string temporary = Path.Combine(Path.GetDirectoryName(destination)!, "." + Path.GetFileName(destination) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { encoder.Save(stream); stream.Flush(true); }
            File.Move(temporary, destination, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
