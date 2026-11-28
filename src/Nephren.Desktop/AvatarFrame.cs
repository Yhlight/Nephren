using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Nephren.Core;

namespace Nephren.Desktop;

internal sealed class AvatarFrame
{
    public const int Size = 144;
    public const int Thickness = 4;
    private const int Stride = Size * 4;
    private readonly byte[] framePixels;

    private AvatarFrame(string path, byte[] pixels)
    {
        Path = path;
        framePixels = pixels;
        Image = Bitmap(pixels);
    }

    public string Path { get; }
    public BitmapSource Image { get; }

    public static AvatarFrame Read(string path)
    {
        using var stream = new MemoryStream(LordDeployment.ReadAvatar(path));
        var image = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        byte[] pixels = ReadPixels(image);
        // The official sample has a finished frame around a demonstration silhouette.
        for (int y = Thickness; y < Size - Thickness; y++)
            Array.Clear(pixels, y * Stride + Thickness * 4, (Size - Thickness * 2) * 4);
        return new(path, pixels);
    }

    public BitmapSource? SeparatePortrait(BitmapSource source)
    {
        if (source.PixelWidth != Size || source.PixelHeight != Size)
            return null;

        byte[] pixels = ReadPixels(source);
        for (int y = 0; y < Size; y++)
        {
            int start = y * Stride;
            if (y < Thickness || y >= Size - Thickness)
            {
                if (!pixels.AsSpan(start, Stride).SequenceEqual(framePixels.AsSpan(start, Stride)))
                    return null;
                Array.Clear(pixels, start, Stride);
                continue;
            }

            int right = start + Stride - Thickness * 4, edge = Thickness * 4;
            if (!pixels.AsSpan(start, edge).SequenceEqual(framePixels.AsSpan(start, edge)) ||
                !pixels.AsSpan(right, edge).SequenceEqual(framePixels.AsSpan(right, edge)))
                return null;
            Array.Clear(pixels, start, edge);
            Array.Clear(pixels, right, edge);
        }
        return Bitmap(pixels);
    }

    private static byte[] ReadPixels(BitmapSource source)
    {
        var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[Stride * Size];
        converted.CopyPixels(pixels, Stride, 0);
        return pixels;
    }

    private static BitmapSource Bitmap(byte[] pixels)
    {
        var bitmap = BitmapSource.Create(Size, Size, 96, 96, PixelFormats.Bgra32, null, pixels, Stride);
        bitmap.Freeze();
        return bitmap;
    }
}
