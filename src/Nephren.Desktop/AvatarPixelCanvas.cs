using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Nephren.Desktop;

internal enum AvatarTool { Pencil, Eraser, Fill, Eyedropper }

internal sealed class AvatarPixelCanvas : FrameworkElement
{
    internal const int Size = AvatarFrame.Size;
    private const int Stride = Size * sizeof(int);
    private const double MinimumZoom = 0.125;
    private const double MaximumZoom = 64;
    private static readonly Int32Rect Area = new(0, 0, Size, Size);
    private static readonly Brush ViewportBrush = new SolidColorBrush(Color.FromRgb(20, 25, 31));
    private static readonly Pen GridPen = new(new SolidColorBrush(Color.FromArgb(49, 178, 194, 209)), 0.5);
    private static readonly Pen PointerPen = new(Brushes.White, 1);
    private readonly AvatarPixels pixels = new();
    private readonly WriteableBitmap bitmap = new(Size, Size, 96, 96, PixelFormats.Bgra32, null);
    private (int X, int Y)? previous;
    private (int X, int Y)? hovered;
    private MouseButton? panButton;
    private bool movingPlacement;
    private Point lastDrag;
    private Point center = new(Size / 2.0, Size / 2.0);
    private double? manualZoom;
    private ImageSource? frame;
    private BitmapSource? placementPreview;
    private bool showGrid;

    internal AvatarPixelCanvas()
    {
        Cursor = Cursors.Cross;
        Focusable = true;
        ClipToBounds = true;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);
    }

    internal BitmapSource Image => bitmap;
    internal AvatarTool Tool { get; set; }
    internal Color Color { get; set; } = Colors.Black;
    internal int BrushSize { get; set; } = 1;
    internal bool CanUndo => pixels.CanUndo;
    internal bool CanRedo => pixels.CanRedo;
    internal double Zoom => manualZoom ?? Math.Clamp(Math.Min(ActualWidth, ActualHeight) / Size, MinimumZoom, MaximumZoom);
    internal event Action<Color>? ColorPicked;
    internal event Action<(int X, int Y)?>? HoverChanged;
    internal event Action<Vector>? PlacementMoved;
    internal event Action<double>? PlacementScaled;
    internal event EventHandler? Changed;
    internal event EventHandler? ViewChanged;

    private Point ViewCenter => new(ActualWidth / 2, ActualHeight / 2);
    private Rect ImageBounds => new(ViewCenter.X - center.X * Zoom, ViewCenter.Y - center.Y * Zoom, Size * Zoom, Size * Zoom);

    internal void Fit()
    {
        manualZoom = null;
        center = new Point(Size / 2.0, Size / 2.0);
        RefreshView();
    }

    internal void ZoomBy(double multiplier) => ZoomAt(Zoom * multiplier, ViewCenter);
    internal void ShowActualSize() => ZoomAt(1, ViewCenter);

    internal void ZoomAt(double requested, Point anchor)
    {
        if (previous is not null || panButton is not null || movingPlacement)
            return;
        double next = Math.Clamp(requested, MinimumZoom, MaximumZoom);
        Point imageAnchor = ToImagePoint(anchor);
        manualZoom = next;
        center = ConstrainCenter(imageAnchor + (ViewCenter - anchor) / next);
        RefreshView();
    }

    internal void SetFrame(ImageSource? value)
    {
        frame = value;
        InvalidateVisual();
    }

    internal void SetPlacementPreview(BitmapSource? image)
    {
        bool changedMode = (placementPreview is null) != (image is null);
        placementPreview = image;
        if (changedMode)
        {
            if (movingPlacement)
                ReleaseMouseCapture();
            Cursor = image is null ? Cursors.Cross : Cursors.SizeAll;
            SetHovered(null);
        }
        InvalidateVisual();
    }

    internal void SetGrid(bool value)
    {
        showGrid = value;
        InvalidateVisual();
    }

    internal void Replace(BitmapSource image, bool keepHistory = true)
    {
        if (image.PixelWidth != Size || image.PixelHeight != Size)
            throw new ArgumentException("头像画布需要 144 × 144 像素。", nameof(image));
        var buffer = new int[Size * Size];
        new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0).CopyPixels(Area, buffer, Stride, 0);
        pixels.Replace(buffer, keepHistory);
        UpdateBitmap(committed: true);
    }

    internal void Clear()
    {
        pixels.Replace(new int[Size * Size]);
        UpdateBitmap(committed: true);
    }

    internal void Undo()
    {
        if (pixels.Undo())
            UpdateBitmap(committed: true);
    }

    internal void Redo()
    {
        if (pixels.Redo())
            UpdateBitmap(committed: true);
    }

    protected override void OnRender(DrawingContext drawing)
    {
        drawing.DrawRectangle(ViewportBrush, null, new Rect(RenderSize));
        var bounds = ImageBounds;
        drawing.DrawRectangle(AvatarMakerWindow.TransparencyPreview, null, bounds);
        drawing.DrawImage(placementPreview ?? bitmap, bounds);
        if (frame is not null)
            drawing.DrawImage(frame, bounds);
        if (placementPreview is not null)
        {
            drawing.DrawRectangle(null, PointerPen, bounds);
            return;
        }
        if (showGrid && Zoom >= 5)
        {
            for (int index = 1; index < Size; index++)
            {
                double x = bounds.Left + index * Zoom, y = bounds.Top + index * Zoom;
                drawing.DrawLine(GridPen, new Point(x, bounds.Top), new Point(x, bounds.Bottom));
                drawing.DrawLine(GridPen, new Point(bounds.Left, y), new Point(bounds.Right, y));
            }
        }
        if (hovered is { } point && Zoom >= 5 && panButton is null)
            drawing.DrawRectangle(null, PointerPen, new Rect(bounds.Left + point.X * Zoom, bounds.Top + point.Y * Zoom, Zoom, Zoom));
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        RefreshView();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        double multiplier = Math.Pow(1.25, e.Delta / 120.0);
        if (placementPreview is not null && !Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            PlacementScaled?.Invoke(multiplier);
        else
            ZoomAt(Zoom * multiplier, e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.ChangedButton == MouseButton.Middle)
            StartPan(e);
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (panButton == e.ChangedButton)
        {
            ReleaseMouseCapture();
            e.Handled = true;
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (Keyboard.IsKeyDown(Key.Space))
        {
            StartPan(e);
            return;
        }
        if (panButton is not null)
            return;
        if (placementPreview is not null)
        {
            Focus();
            if (CaptureMouse())
            {
                movingPlacement = true;
                lastDrag = e.GetPosition(this);
            }
            e.Handled = true;
            return;
        }
        var point = PixelAt(e.GetPosition(this));
        if (point.X is < 0 or >= Size || point.Y is < 0 or >= Size)
            return;
        Focus();
        int value = Tool == AvatarTool.Eraser ? 0 : Pack(Color);
        if (Tool == AvatarTool.Eyedropper)
        {
            int sampled = pixels.Buffer[point.Y * Size + point.X];
            ColorPicked?.Invoke(Color.FromArgb((byte)(sampled >> 24), (byte)(sampled >> 16), (byte)(sampled >> 8), (byte)sampled));
        }
        else if (Tool == AvatarTool.Fill)
        {
            pixels.Fill(point.X, point.Y, value);
            UpdateBitmap(committed: true);
        }
        else
        {
            previous = point;
            CaptureMouse();
            pixels.BeginStroke();
            pixels.Stroke(point, point, BrushSize, value);
            UpdateBitmap();
            if (!IsMouseCaptured)
                FinishStroke();
        }
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Point position = e.GetPosition(this);
        if (panButton is not null)
        {
            PanBy(position - lastDrag);
            lastDrag = position;
            return;
        }
        if (placementPreview is not null)
        {
            if (movingPlacement && e.LeftButton == MouseButtonState.Pressed)
            {
                PlacementMoved?.Invoke((position - lastDrag) / Zoom);
                lastDrag = position;
            }
            return;
        }
        SetHovered(PixelAt(position));
        if (previous is not { } start || e.LeftButton != MouseButtonState.Pressed)
            return;
        var end = PixelAt(position);
        if (end == start)
            return;
        if (pixels.Stroke(start, end, BrushSize, Tool == AvatarTool.Eraser ? 0 : Pack(Color)))
            UpdateBitmap();
        previous = end;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (movingPlacement)
        {
            ReleaseMouseCapture();
            e.Handled = true;
            return;
        }
        if (previous is not null)
        {
            FinishStroke();
            ReleaseMouseCapture();
        }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        SetHovered(null);
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        panButton = null;
        movingPlacement = false;
        Cursor = placementPreview is null ? Cursors.Cross : Cursors.SizeAll;
        InvalidateVisual();
        FinishStroke();
    }

    private void FinishStroke()
    {
        if (previous is null)
            return;
        previous = null;
        if (pixels.EndStroke())
            Changed?.Invoke(this, EventArgs.Empty);
    }

    private void StartPan(MouseButtonEventArgs e)
    {
        if (previous is not null || panButton is not null || movingPlacement)
            return;
        Focus();
        if (!CaptureMouse())
            return;
        panButton = e.ChangedButton;
        lastDrag = e.GetPosition(this);
        Cursor = Cursors.SizeAll;
        InvalidateVisual();
        e.Handled = true;
    }

    private void PanBy(Vector delta)
    {
        manualZoom = Zoom;
        center = ConstrainCenter(center - delta / Zoom);
        RefreshView();
    }

    private void RefreshView()
    {
        if (placementPreview is null && IsMouseOver)
            SetHovered(PixelAt(Mouse.GetPosition(this)));
        InvalidateVisual();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SetHovered((int X, int Y)? pixel)
    {
        if (pixel is not { X: >= 0 and < Size, Y: >= 0 and < Size })
            pixel = null;
        if (pixel == hovered)
            return;
        hovered = pixel;
        HoverChanged?.Invoke(pixel);
        InvalidateVisual();
    }

    private (int X, int Y) PixelAt(Point point)
    {
        Point image = ToImagePoint(point);
        return ((int)Math.Clamp(Math.Floor(image.X), -Size, 2 * Size),
            (int)Math.Clamp(Math.Floor(image.Y), -Size, 2 * Size));
    }

    private Point ToImagePoint(Point point) => center + (point - ViewCenter) / Zoom;

    private static Point ConstrainCenter(Point point) => new(Math.Clamp(point.X, 0, Size), Math.Clamp(point.Y, 0, Size));

    private void UpdateBitmap(bool committed = false)
    {
        bitmap.WritePixels(Area, pixels.Buffer, Stride, 0);
        if (committed)
            Changed?.Invoke(this, EventArgs.Empty);
    }

    private static int Pack(Color value) => value.A == 0 ? 0 : value.A << 24 | value.R << 16 | value.G << 8 | value.B;
}

internal sealed class AvatarPixels
{
    private const int Size = AvatarFrame.Size;
    private const int HistoryLimit = 32;
    private readonly List<int[]> undo = [];
    private readonly List<int[]> redo = [];
    private int[]? strokeStart;

    internal int[] Buffer { get; private set; } = new int[Size * Size];
    internal bool CanUndo => undo.Count > 0;
    internal bool CanRedo => redo.Count > 0;

    internal void Replace(int[] pixels, bool keepHistory = true)
    {
        if (!keepHistory)
        {
            undo.Clear();
            redo.Clear();
        }
        else if (Buffer.AsSpan().SequenceEqual(pixels))
            return;
        else
            Remember(Buffer);
        Buffer = pixels;
    }

    internal void BeginStroke() => strokeStart = (int[])Buffer.Clone();

    internal bool EndStroke()
    {
        int[]? start = strokeStart;
        strokeStart = null;
        if (start is null || Buffer.AsSpan().SequenceEqual(start))
            return false;
        Remember(start);
        return true;
    }

    internal bool Stroke((int X, int Y) start, (int X, int Y) end, int width, int value)
    {
        int dx = Math.Abs(end.X - start.X), dy = -Math.Abs(end.Y - start.Y);
        int sx = Math.Sign(end.X - start.X), sy = Math.Sign(end.Y - start.Y);
        int error = dx + dy;
        bool changed = false;
        int left = (width - 1) / 2;
        while (true)
        {
            for (int y = Math.Max(0, start.Y - left); y < Math.Min(Size, start.Y - left + width); y++)
                for (int x = Math.Max(0, start.X - left); x < Math.Min(Size, start.X - left + width); x++)
                {
                    int index = y * Size + x;
                    if (Buffer[index] == value)
                        continue;
                    Buffer[index] = value;
                    changed = true;
                }
            if (start == end)
                return changed;
            int twice = 2 * error;
            if (twice >= dy)
            {
                error += dy;
                start.X += sx;
            }
            if (twice <= dx)
            {
                error += dx;
                start.Y += sy;
            }
        }
    }

    internal void Fill(int x, int y, int value)
    {
        int start = y * Size + x;
        int old = Buffer[start];
        if (old == value || ((old | value) >>> 24) == 0)
            return;
        Remember((int[])Buffer.Clone());
        var pending = new Queue<int>();
        Add(start);
        while (pending.TryDequeue(out int index))
        {
            if (index % Size > 0)
                Add(index - 1);
            if (index % Size < Size - 1)
                Add(index + 1);
            if (index >= Size)
                Add(index - Size);
            if (index < Buffer.Length - Size)
                Add(index + Size);
        }

        void Add(int index)
        {
            int current = Buffer[index];
            if (current != old && ((current | old) >>> 24) != 0)
                return;
            Buffer[index] = value;
            pending.Enqueue(index);
        }
    }

    internal bool Undo() => Restore(undo, redo);
    internal bool Redo() => Restore(redo, undo);

    private void Remember(int[] before)
    {
        undo.Add(before);
        if (undo.Count > HistoryLimit)
            undo.RemoveAt(0);
        redo.Clear();
    }

    private bool Restore(List<int[]> from, List<int[]> to)
    {
        if (from.Count == 0)
            return false;
        to.Add(Buffer);
        Buffer = from[^1];
        from.RemoveAt(from.Count - 1);
        return true;
    }
}
