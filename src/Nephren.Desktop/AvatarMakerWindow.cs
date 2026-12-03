using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Nephren.Core;

namespace Nephren.Desktop;

internal sealed class AvatarMakerWindow : EditorDialog
{
    private const int GameSize = AvatarFrame.Size;
    internal static Brush TransparencyPreview { get; } = CreateTransparencyPreview();

    private readonly AvatarPixelCanvas canvas = new();
    private readonly Image previewImage = new();
    private readonly Image previewFrame = new();
    private readonly Slider imageZoom = new() { Minimum = 0.25, Maximum = 4, SmallChange = 0.05, LargeChange = 0.25, Value = 1, Width = 115 };
    private readonly ComboBox placementMode = new() { ItemsSource = new[] { "完整放入", "填满裁切" }, SelectedIndex = 0 };
    private readonly WrapPanel editToolbar = new() { Margin = new Thickness(0, 0, 0, 6) };
    private readonly WrapPanel placementToolbar = new() { Margin = new Thickness(0, 0, 0, 6), Visibility = Visibility.Collapsed };
    private readonly StackPanel editTools = new();
    private readonly TextBlock location = new();
    private readonly CheckBox useFrame = new() { Content = "叠加官方边框", IsEnabled = false };
    private readonly TextBox hexColor = new() { MinWidth = 95, Padding = new Thickness(5, 4, 5, 4) };
    private readonly Border colorSample = new() { Width = 23, Height = 23 };
    private readonly Button undo = new() { Content = "撤销", ToolTip = "撤销一笔或一次导入（Ctrl+Z）" };
    private readonly Button redo = new() { Content = "重做", ToolTip = "重做（Ctrl+Y）" };
    private readonly ComboBox tools = new() { ItemsSource = new[] { "画笔", "橡皮", "填充", "吸管" }, SelectedIndex = 0 };
    private readonly Button accept;
    private readonly TextBlock frameNote;
    private readonly TextBlock error;
    private BitmapSource? source;
    private BitmapSource? placementPreview;
    private AvatarFrame? frame;
    private BitmapSource? separatedPortrait;
    private Vector offset;
    private byte[]? png;

    private AvatarMakerWindow() : base("快捷制作头像 · 144 × 144", 820)
    {
        ShortcutReference.BindHelp(this, "avatar");
        SizeToContent = SizeToContent.Manual;
        ResizeMode = ResizeMode.CanResizeWithGrip;
        MinWidth = 460;
        MinHeight = 360;
        Width = Math.Min(820, SystemParameters.WorkArea.Width);
        Height = Math.Min(700, SystemParameters.WorkArea.Height);

        var paintPanel = CreatePaintPanel();
        var footer = new StackPanel();
        var footerRow = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        accept = AddActions("使用此头像", Accept, container: footerRow);
        accept.ToolTip = "输出 144 × 144 透明 PNG。";
        var actions = (StackPanel)accept.Parent;
        actions.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(actions, Dock.Right);
        var frames = new WrapPanel();
        useFrame.VerticalAlignment = VerticalAlignment.Center;
        useFrame.Margin = new Thickness(0, 0, 12, 0);
        useFrame.ToolTip = "预览和导出时叠加官方 4 像素外框，画布上的像素仍可编辑。";
        var selectTemplate = new Button { Content = "选择边框样板…", ToolTip = "选择官方编辑器的 avatar.png。" };
        frames.Children.Add(useFrame);
        frames.Children.Add(selectTemplate);
        footerRow.Children.Add(frames);
        footer.Children.Add(footerRow);
        frameNote = AddNote(footer);
        error = AddNote(footer);
        var optionalNote = new Style(typeof(TextBlock), (Style)FindResource("MutedLabel"));
        var empty = new Trigger { Property = TextBlock.TextProperty, Value = "" };
        empty.Setters.Add(new Setter(VisibilityProperty, Visibility.Collapsed));
        optionalNote.Triggers.Add(empty);
        frameNote.Style = error.Style = optionalNote;

        useFrame.Checked += (_, _) => UpdateFrame();
        useFrame.Unchecked += (_, _) => UpdateFrame();
        selectTemplate.Click += (_, _) =>
        {
            var picker = new OpenFileDialog { Title = "选择官方头像样板", Filter = "PNG 图像|*.png" };
            if (picker.ShowDialog(this) == true)
                LoadTemplate(picker.FileName, enable: true);
        };

        canvas.Changed += (_, _) => UpdateHistory();
        canvas.PlacementMoved += MovePlacement;
        canvas.PlacementScaled += ScalePlacement;
        canvas.ColorPicked += color =>
        {
            SetColor(color);
            tools.SelectedIndex = (int)AvatarTool.Pencil;
        };
        SetColor(Color.FromRgb(37, 45, 55));
        UpdateHistory();
        PreviewKeyDown += HandlePlacementKeys;
        KeyDown += HandleHistoryKeys;

        var content = (Border)Content;
        content.Padding = new Thickness(12);
        content.Child = null;
        var layout = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(footer);
        layout.Children.Add(paintPanel);
        content.Child = layout;
    }

    private Grid CreatePaintPanel()
    {
        var panel = new Grid { Margin = new Thickness(8) };
        panel.ColumnDefinitions.Add(new ColumnDefinition());
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(178) });
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition());
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        AutomationProperties.SetName(canvas, "144 × 144 头像画布");
        AutomationProperties.SetHelpText(canvas, "滚轮按指针位置缩放。按住中键或空格拖动平移。用左键绘制。");
        AutomationProperties.SetName(tools, "画布工具");
        tools.Background = (Brush)FindResource("Raised");
        tools.Foreground = (Brush)FindResource("Text");
        tools.BorderBrush = (Brush)FindResource("Border");
        tools.SelectionChanged += (_, _) => canvas.Tool = (AvatarTool)tools.SelectedIndex;

        var scaleDown = new Button { Content = "−", ToolTip = "缩小（-）", Padding = new Thickness(8, 3, 8, 3) };
        var scaleUp = new Button { Content = "+", ToolTip = "放大（+）", Padding = new Thickness(8, 3, 8, 3) };
        var actual = new Button { Content = "100%", ToolTip = "按原始尺寸显示头像" };
        var fit = new Button { Content = "适应", ToolTip = "居中显示完整头像（F）" };
        var scaleLabel = new TextBlock { Style = (Style)FindResource("MutedLabel"), Width = 54,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 0, 0) };
        scaleDown.Click += (_, _) => canvas.ZoomBy(0.8);
        scaleUp.Click += (_, _) => canvas.ZoomBy(1.25);
        actual.Click += (_, _) => canvas.ShowActualSize();
        fit.Click += (_, _) => canvas.Fit();
        foreach (Button button in new[] { scaleDown, scaleUp, actual, fit })
        {
            button.Margin = new Thickness(0, 0, 4, 0);
            editToolbar.Children.Add(button);
        }
        editToolbar.Children.Add(scaleLabel);
        var import = new Button { Content = "导入原图…", ToolTip = "导入图片并裁切到 144 × 144 画布。" };
        import.Click += (_, _) => BrowseImage();
        editToolbar.Children.Add(import);
        BuildPlacementToolbar();
        Grid.SetColumnSpan(editToolbar, 2);
        Grid.SetColumnSpan(placementToolbar, 2);
        panel.Children.Add(editToolbar);
        panel.Children.Add(placementToolbar);

        location.Style = (Style)FindResource("MutedLabel");
        location.Margin = new Thickness(0, 5, 0, 0);
        location.TextWrapping = TextWrapping.NoWrap;
        location.TextTrimming = TextTrimming.CharacterEllipsis;
        UpdateCanvasHint();
        Grid.SetRow(location, 2);
        Grid.SetColumnSpan(location, 2);
        panel.Children.Add(location);
        var viewport = new Border { Child = canvas, BorderThickness = new Thickness(1), BorderBrush = (Brush)FindResource("Border") };
        Grid.SetRow(viewport, 1);
        panel.Children.Add(viewport);
        canvas.ViewChanged += (_, _) => scaleLabel.Text = $"{canvas.Zoom:P0}";
        canvas.HoverChanged += UpdateCanvasHint;
        canvas.KeyDown += (_, e) =>
        {
            if (source is not null && Keyboard.Modifiers == ModifierKeys.None)
            {
                Vector nudge = e.Key switch
                {
                    Key.Left => new Vector(-1, 0),
                    Key.Right => new Vector(1, 0),
                    Key.Up => new Vector(0, -1),
                    Key.Down => new Vector(0, 1),
                    _ => default
                };
                if (nudge != default)
                {
                    MovePlacement(nudge);
                    e.Handled = true;
                    return;
                }
            }
            switch (e.Key)
            {
                case Key.Add or Key.OemPlus when source is not null: ScalePlacement(1.25); break;
                case Key.Subtract or Key.OemMinus when source is not null: ScalePlacement(0.8); break;
                case Key.Add or Key.OemPlus: canvas.ZoomBy(1.25); break;
                case Key.Subtract or Key.OemMinus: canvas.ZoomBy(0.8); break;
                case Key.F: canvas.Fit(); break;
                default: return;
            }
            e.Handled = true;
        };

        var sidebar = new StackPanel { Margin = new Thickness(0, 0, 4, 0) };
        var toolScroll = new ScrollViewer { Content = sidebar, Margin = new Thickness(12, 0, 0, 0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetRow(toolScroll, 1);
        Grid.SetColumn(toolScroll, 1);
        panel.Children.Add(toolScroll);
        sidebar.Children.Add(CreatePreview());
        sidebar.Children.Add(editTools);
        var controls = editTools;
        controls.Children.Add(new TextBlock { Text = "画布工具", Margin = new Thickness(0, 7, 0, 3) });
        controls.Children.Add(tools);

        var sizeLabel = new TextBlock { Text = "笔宽 1 像素", Margin = new Thickness(0, 7, 0, 0) };
        controls.Children.Add(sizeLabel);
        var sizes = new Slider { Minimum = 1, Maximum = 24, Value = 1, IsSnapToTickEnabled = true, TickFrequency = 1 };
        AutomationProperties.SetName(sizes, "画笔和橡皮的像素宽度");
        sizes.ValueChanged += (_, e) =>
        {
            canvas.BrushSize = (int)e.NewValue;
            sizeLabel.Text = $"笔宽 {canvas.BrushSize} 像素";
        };
        controls.Children.Add(sizes);

        AutomationProperties.SetName(hexColor, "十六进制颜色");
        hexColor.Background = (Brush)FindResource("Raised");
        hexColor.Foreground = (Brush)FindResource("Text");
        hexColor.BorderBrush = (Brush)FindResource("Border");
        hexColor.CaretBrush = (Brush)FindResource("Text");
        hexColor.ToolTip = "输入 #RRGGBB 或 #AARRGGBB，后者的前两位为透明度。";
        hexColor.TextChanged += (_, _) =>
        {
            if (TryReadColor(hexColor.Text, out Color color))
            {
                canvas.Color = color;
                colorSample.Background = new SolidColorBrush(color);
                if (error is not null)
                    error.Text = "";
            }
        };
        var colorRow = new DockPanel();
        var sample = new Border { Child = colorSample, Background = TransparencyPreview,
            BorderBrush = (Brush)FindResource("Border"), BorderThickness = new Thickness(1), Margin = new Thickness(6, 0, 0, 0) };
        DockPanel.SetDock(sample, Dock.Right);
        colorRow.Children.Add(sample);
        colorRow.Children.Add(hexColor);
        controls.Children.Add(colorRow);
        var colors = new WrapPanel { Margin = new Thickness(0, 4, 0, 3) };
        foreach (string value in new[] { "#00000000", "#252D37", "#FFFFFF", "#A83D3B", "#D98749", "#E5BB58", "#467453", "#497DA0", "#755985" })
        {
            var color = (Color)ColorConverter.ConvertFromString(value);
            string label = color.A == 0 ? "透明色" : $"颜色 {value}";
            var swatch = new Button { Width = 26, Height = 25, MinHeight = 0, Padding = new Thickness(3), Margin = new Thickness(0, 0, 4, 4),
                Content = new Border { Width = 16, Height = 15, Background = color.A == 0 ? TransparencyPreview : new SolidColorBrush(color) },
                ToolTip = label };
            AutomationProperties.SetName(swatch, label);
            swatch.Click += (_, _) => SetColor(color);
            colors.Children.Add(swatch);
        }
        controls.Children.Add(colors);

        var grid = new CheckBox { Content = "显示像素网格", IsChecked = true, Margin = new Thickness(0, 2, 0, 5),
            ToolTip = "放大后显示像素边界，也可随时关闭。" };
        canvas.SetGrid(true);
        grid.Checked += (_, _) => canvas.SetGrid(true);
        grid.Unchecked += (_, _) => canvas.SetGrid(false);
        controls.Children.Add(grid);

        var history = new WrapPanel();
        undo.Margin = new Thickness(0, 0, 4, 0);
        redo.Margin = new Thickness(0, 0, 4, 0);
        undo.Click += (_, _) => canvas.Undo();
        redo.Click += (_, _) => canvas.Redo();
        history.Children.Add(undo);
        history.Children.Add(redo);
        var clear = new Button { Content = "清空", ToolTip = "清空像素画布，可撤销。" };
        clear.Click += (_, _) => canvas.Clear();
        history.Children.Add(clear);
        controls.Children.Add(history);
        return panel;
    }

    private Border CreatePreview()
    {
        var preview = new Grid { Width = 96, Height = 96, Background = TransparencyPreview };
        RenderOptions.SetBitmapScalingMode(preview, BitmapScalingMode.NearestNeighbor);
        previewImage.Source = canvas.Image;
        preview.Children.Add(previewImage);
        preview.Children.Add(previewFrame);
        AutomationProperties.SetName(preview, "头像缩小预览");
        return new Border { Child = preview, HorizontalAlignment = HorizontalAlignment.Center,
            BorderThickness = new Thickness(1), BorderBrush = (Brush)FindResource("Border") };
    }

    private void BuildPlacementToolbar()
    {
        AutomationProperties.SetName(placementMode, "图片摆放方式");
        AutomationProperties.SetName(imageZoom, "图片缩放");
        placementMode.SelectionChanged += (_, _) => CenterPlacement();
        var scale = new TextBlock { Text = "100%", MinWidth = 48, VerticalAlignment = VerticalAlignment.Center };
        imageZoom.ValueChanged += (_, _) =>
        {
            scale.Text = $"{imageZoom.Value:P0}";
            UpdatePlacement();
        };
        imageZoom.VerticalAlignment = VerticalAlignment.Center;
        var center = new Button { Content = "居中", ToolTip = "恢复初始位置和缩放" };
        center.Click += (_, _) => CenterPlacement();
        var place = new Button { Content = "放入画布", ToolTip = "Enter", Style = (Style)FindResource("PrimaryButton") };
        place.Click += (_, _) => CommitPlacement();
        var cancel = new Button { Content = "取消摆放", ToolTip = "Esc" };
        cancel.Click += (_, _) => EndPlacement();
        foreach (FrameworkElement control in new FrameworkElement[] { placementMode, imageZoom, scale, center, place, cancel })
        {
            control.Margin = new Thickness(0, 0, 6, 3);
            placementToolbar.Children.Add(control);
        }
    }

    internal static byte[]? Pick(Window owner, string? gameDirectory = null, string? existing = null)
    {
        var dialog = new AvatarMakerWindow { Owner = owner };
        if (GameLibrary.FindAvatarTemplate(gameDirectory) is { } template)
            dialog.LoadTemplate(template, enable: false);
        if (existing is not null && File.Exists(existing))
            dialog.TryLoadImage(existing, editExisting: true);
        return dialog.ShowDialog() == true ? dialog.png : null;
    }

    internal static void Export(Window owner, TextBox field, string? gameDirectory)
    {
        if (Export(owner, gameDirectory, field.Text.Trim()) is { } path)
            field.Text = path;
    }

    internal static string? Export(Window owner, string? gameDirectory, string? existing = null)
    {
        if (Pick(owner, gameDirectory, existing) is not { } data)
            return null;
        var picker = new SaveFileDialog { Title = "保存制作好的头像", Filter = "PNG 图像|*.png", DefaultExt = ".png", FileName = "Avatar.png" };
        if (picker.ShowDialog(owner) != true)
            return null;
        LordDeployment.ExportAvatar(picker.FileName, data, overwrite: true);
        return picker.FileName;
    }

    private void SetColor(Color color)
    {
        canvas.Color = color;
        hexColor.Text = color.A == 255 ? $"#{color.R:X2}{color.G:X2}{color.B:X2}" : color.ToString();
    }

    private static bool TryReadColor(string input, out Color color)
    {
        string value = input.Trim();
        if (value.Length is 7 or 9 && value.StartsWith('#') && value.AsSpan(1).IndexOfAnyExcept("0123456789abcdefABCDEF") == -1)
        {
            color = (Color)ColorConverter.ConvertFromString(value);
            return true;
        }
        color = default;
        return false;
    }

    private void UpdateHistory()
    {
        undo.IsEnabled = canvas.CanUndo;
        redo.IsEnabled = canvas.CanRedo;
    }

    private void HandleHistoryKeys(object sender, KeyEventArgs e)
    {
        if (source is not null || hexColor.IsKeyboardFocusWithin || Keyboard.Modifiers != ModifierKeys.Control)
            return;
        if (e.Key == Key.Z)
            canvas.Undo();
        else if (e.Key == Key.Y)
            canvas.Redo();
        else
            return;
        e.Handled = true;
    }

    private void HandlePlacementKeys(object sender, KeyEventArgs e)
    {
        if (source is null || placementMode.IsDropDownOpen || Keyboard.Modifiers != ModifierKeys.None)
            return;
        if (e.Key == Key.Enter)
            CommitPlacement();
        else if (e.Key == Key.Escape)
            EndPlacement();
        else
            return;
        e.Handled = true;
    }

    private void BrowseImage()
    {
        var picker = new OpenFileDialog { Title = "选择头像原图", Filter = "图像|*.png;*.jpg;*.jpeg;*.bmp;*.gif" };
        if (picker.ShowDialog(this) == true)
            TryLoadImage(picker.FileName, editExisting: false);
    }

    private void TryLoadImage(string path, bool editExisting)
    {
        try
        {
            BitmapSource loaded = LoadImage(path);
            if (editExisting && loaded.PixelWidth == GameSize && loaded.PixelHeight == GameSize)
                canvas.Replace(loaded, keepHistory: false);
            else
            {
                source = loaded;
                separatedPortrait = frame?.SeparatePortrait(loaded);
                placementMode.SelectedIndex = 0;
                CenterPlacement();
                canvas.Fit();
                UpdatePlacementControls();
                canvas.Focus();
            }
            error.Text = "";
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or FormatException or NotSupportedException or ArgumentException)
        {
            ShowError(error, $"无法打开头像原图。{problem.Message}");
        }
    }

    private void CommitPlacement()
    {
        if (placementPreview is not { } image)
            return;
        canvas.Replace(image);
        EndPlacement();
    }

    private void EndPlacement()
    {
        source = separatedPortrait = placementPreview = null;
        canvas.SetPlacementPreview(null);
        previewImage.Source = canvas.Image;
        UpdatePlacementControls();
        canvas.Focus();
    }

    private void UpdatePlacementControls()
    {
        bool placing = source is not null;
        placementToolbar.Visibility = placing ? Visibility.Visible : Visibility.Collapsed;
        editToolbar.Visibility = placing ? Visibility.Collapsed : Visibility.Visible;
        accept.IsEnabled = editTools.IsEnabled = !placing;
        AutomationProperties.SetHelpText(canvas, placing
            ? "拖动或按方向键定位图片，滚轮缩放图片。Enter 放入，Esc 取消。"
            : "滚轮缩放画布，中键或空格拖动。用左键绘制。");
        UpdateCanvasHint();
    }

    private void UpdateCanvasHint((int X, int Y)? pixel = null)
    {
        location.Text = source is not null ? "拖动图片定位 · 滚轮缩放图片"
            : pixel is { } point ? $"像素 X {point.X} · Y {point.Y}" : "滚轮缩放 · 中键或空格拖动";
    }

    private void CenterPlacement()
    {
        offset = default;
        imageZoom.Value = 1;
        UpdatePlacement();
    }

    private void ScalePlacement(double multiplier) => imageZoom.Value = Math.Clamp(imageZoom.Value * multiplier, imageZoom.Minimum, imageZoom.Maximum);

    private void MovePlacement(Vector delta)
    {
        offset += delta;
        UpdatePlacement();
    }

    private void Accept()
    {
        try
        {
            if (!TryReadColor(hexColor.Text, out _))
            {
                ShowError(error, "颜色应使用 #RRGGBB 或 #AARRGGBB 格式。");
                hexColor.Focus();
                return;
            }
            if (source is not null)
                return;
            BitmapSource? overlay = useFrame.IsChecked == true ? frame?.Image : null;
            var result = overlay is null ? canvas.Image : Render(canvas.Image, new Rect(0, 0, GameSize, GameSize), overlay);
            png = EncodeAvatar(result);
            DialogResult = true;
        }
        catch (Exception problem) when (problem is InvalidDataException or NotSupportedException)
        {
            ShowError(error, problem.Message);
        }
    }

    private void LoadTemplate(string path, bool enable)
    {
        try
        {
            frame = AvatarFrame.Read(path);
            separatedPortrait = source is null ? null : frame.SeparatePortrait(source);
            useFrame.IsEnabled = true;
            if (enable)
                useFrame.IsChecked = true;
            frameNote.Text = "官方边框可用";
            frameNote.ToolTip = frame.Path;
            error.Text = "";
            UpdateFrame();
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException or FormatException)
        {
            ShowError(error, problem.Message);
        }
    }

    private void UpdateFrame()
    {
        BitmapSource? overlay = useFrame.IsChecked == true ? frame?.Image : null;
        canvas.SetFrame(overlay);
        previewFrame.Source = overlay;
        UpdatePlacement();
    }

    private static BitmapSource LoadImage(string path)
    {
        using var stream = File.OpenRead(path);
        var meta = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.OnDemand);
        int maxSide = Math.Max(meta.PixelWidth, meta.PixelHeight);
        ushort orientation = 1;
        try
        {
            if (meta.Metadata is BitmapMetadata metadata && metadata.GetQuery("/app1/ifd/{ushort=274}") is ushort value)
                orientation = value;
        }
        catch (NotSupportedException) { }
        stream.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        if (maxSide > 3072)
            image.DecodePixelWidth = Math.Max(1, (int)((long)meta.PixelWidth * 3072 / maxSide));
        image.Rotation = orientation switch { 3 or 4 => Rotation.Rotate180, 5 or 6 => Rotation.Rotate90, 7 or 8 => Rotation.Rotate270, _ => Rotation.Rotate0 };
        image.EndInit();
        return orientation is 2 or 4 or 5 or 7 ? new TransformedBitmap(image, new ScaleTransform(-1, 1)) : image;
    }

    private void UpdatePlacement()
    {
        if (source is null)
            return;
        BitmapSource portrait = useFrame.IsChecked == true ? separatedPortrait ?? source : source;
        bool fit = placementMode.SelectedIndex == 0;
        double inset = useFrame.IsChecked == true && fit ? AvatarFrame.Thickness : 0;
        var bounds = GetImageBounds(portrait.PixelWidth, portrait.PixelHeight, imageZoom.Value, ref offset, fit, inset);
        placementPreview = portrait.PixelWidth == GameSize && portrait.PixelHeight == GameSize && bounds == new Rect(0, 0, GameSize, GameSize)
            ? portrait : Render(portrait, bounds);
        canvas.SetPlacementPreview(placementPreview);
        previewImage.Source = placementPreview;
    }

    private static BitmapSource Render(BitmapSource portrait, Rect bounds, BitmapSource? border = null)
    {
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawImage(portrait, bounds);
            if (border is not null)
                drawing.DrawImage(border, new Rect(0, 0, GameSize, GameSize));
        }
        var bitmap = new RenderTargetBitmap(GameSize, GameSize, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        return bitmap;
    }

    private static Rect GetImageBounds(int width, int height, double zoom, ref Vector offset, bool fit, double inset)
    {
        double extent = GameSize - 2 * inset;
        double scale = extent * zoom / (fit ? Math.Max(width, height) : Math.Min(width, height));
        double scaledWidth = width * scale, scaledHeight = height * scale;
        double horizontal = Math.Abs(scaledWidth - extent) / 2;
        double vertical = Math.Abs(scaledHeight - extent) / 2;
        offset.X = Math.Clamp(offset.X, -horizontal, horizontal);
        offset.Y = Math.Clamp(offset.Y, -vertical, vertical);
        return new Rect(offset.X + (GameSize - scaledWidth) / 2, offset.Y + (GameSize - scaledHeight) / 2, scaledWidth, scaledHeight);
    }

    private static Brush CreateTransparencyPreview()
    {
        var tiles = new DrawingGroup();
        using (var drawing = tiles.Open())
        {
            var dark = new SolidColorBrush(Color.FromRgb(33, 39, 45));
            var light = new SolidColorBrush(Color.FromRgb(48, 56, 63));
            drawing.DrawRectangle(dark, null, new Rect(0, 0, 24, 24));
            drawing.DrawRectangle(light, null, new Rect(0, 0, 12, 12));
            drawing.DrawRectangle(light, null, new Rect(12, 12, 12, 12));
        }
        var brush = new DrawingBrush(tiles) { TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, 24, 24) };
        brush.Freeze();
        return brush;
    }

    internal static byte[] EncodeAvatar(BitmapSource crop)
    {
        byte[] data = Encode(crop);
        if (data.Length < 80_000)
            return data;

        const int stride = GameSize * 4;
        const int edge = AvatarFrame.Thickness;
        var original = new byte[stride * GameSize];
        new FormatConvertedBitmap(crop, PixelFormats.Bgra32, null, 0).CopyPixels(original, stride, 0);
        // Reduce color precision only inside the frame. Keep every alpha value and the original frame colors.
        foreach (int levels in new[] { 63, 31, 15, 7 })
        {
            var pixels = (byte[])original.Clone();
            for (int y = edge; y < GameSize - edge; y++)
                for (int x = edge; x < GameSize - edge; x++)
                {
                    int pixel = y * stride + x * 4;
                    for (int channel = 0; channel < 3; channel++)
                        pixels[pixel + channel] = (byte)(((original[pixel + channel] * levels + 127) / 255) * 255 / levels);
                }
            data = Encode(BitmapSource.Create(GameSize, GameSize, 96, 96, PixelFormats.Bgra32, null, pixels, stride));
            if (data.Length < 80_000)
                return data;
        }
        throw new InvalidDataException("压缩后的头像仍超过游戏大小限制。");

        static byte[] Encode(BitmapSource bitmap)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            return stream.ToArray();
        }
    }
}
