using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BB.Sketching;
using Drawing = System.Drawing;

namespace BB.Windows.Services;

/// <summary>Reads pictures into plain pixels for the shared 3D builder.</summary>
public static class PictureCutter
{
    public static ObjectCutout? Cut(byte[]? encodedImage)
    {
        if (encodedImage is null) { return null; }
        try
        {
            var decoder = BitmapDecoder.Create(new MemoryStream(encodedImage), BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
            var converted = new FormatConvertedBitmap(decoder.Frames[0], PixelFormats.Bgra32, null, 0);
            var pixels = new byte[converted.PixelWidth * converted.PixelHeight * 4];
            converted.CopyPixels(pixels, converted.PixelWidth * 4, 0);
            return ObjectCutout.Make(pixels, converted.PixelWidth, converted.PixelHeight);
        }
        catch (Exception exception) when (exception is NotSupportedException or FileFormatException or InvalidOperationException) { return null; }
    }

    public static ObjectCutout? Cut(Drawing.Bitmap image, (double X, double Y)? point)
    {
        var bounds = new Drawing.Rectangle(0, 0, image.Width, image.Height);
        var data = image.LockBits(bounds, Drawing.Imaging.ImageLockMode.ReadOnly, Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            var pixels = new byte[image.Width * image.Height * 4];
            for (var y = 0; y < image.Height; y++)
            {
                System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * image.Width * 4, image.Width * 4);
            }
            return ObjectCutout.Make(pixels, image.Width, image.Height, point);
        }
        finally { image.UnlockBits(data); }
    }

    public static byte[] Jpeg(ObjectCutout cutout)
    {
        var source = BitmapSource.Create(cutout.SkinWidth, cutout.SkinHeight, 96, 96, PixelFormats.Bgra32, null, cutout.Skin, cutout.SkinWidth * 4);
        var encoder = new JpegBitmapEncoder { QualityLevel = 70 };
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
}
