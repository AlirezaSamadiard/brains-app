using System.Drawing;
using System.Drawing.Imaging;
using BB.Windows.Native;
using Forms = System.Windows.Forms;

namespace BB.Windows.Services;

/// <summary>One captured screen (Mac: CompanionScreenCapture). Rectangles are physical pixels.</summary>
public sealed record ScreenShot(
    byte[] JpegData,
    string Label,
    bool IsCursorScreen,
    Rectangle DisplayBounds,
    int ScreenshotWidth,
    int ScreenshotHeight,
    Bitmap Image);

/// <summary>
/// Captures every monitor (cursor screen first) or just the focus area, as
/// JPEG, with the Mac's labels and sizes. BB's own windows are hidden from
/// capture (WDA_EXCLUDEFROMCAPTURE), so the AI sees only the user's content.
/// </summary>
public static class ScreenCapture
{
    public static Rectangle[] MonitorBounds() => Forms.Screen.AllScreens.Select(screen => screen.Bounds).ToArray();

    public static Point CursorPosition()
    {
        Win32.GetCursorPos(out var point);
        return new Point(point.X, point.Y);
    }

    public static List<ScreenShot> CaptureAll(Rectangle? focusRegion)
    {
        var cursor = CursorPosition();
        if (focusRegion is { } region && region.Width > 4 && region.Height > 4)
        {
            return new List<ScreenShot> { CaptureFocusRegion(region) };
        }

        var screens = Forms.Screen.AllScreens
            .OrderByDescending(screen => screen.Bounds.Contains(cursor))
            .ToList();
        var captures = new List<ScreenShot>();
        for (var index = 0; index < screens.Count; index++)
        {
            var bounds = screens[index].Bounds;
            var isCursorScreen = bounds.Contains(cursor);
            // Smaller images upload and read faster; the cursor screen keeps enough detail for UI labels.
            var maxDimension = isCursorScreen ? 1280 : 960;
            var (width, height) = bounds.Width >= bounds.Height
                ? (maxDimension, (int)(maxDimension / (bounds.Width / (double)bounds.Height)))
                : ((int)(maxDimension * (bounds.Width / (double)bounds.Height)), maxDimension);
            var image = Grab(bounds, width, height);
            string label;
            if (screens.Count == 1) { label = "user's screen (cursor is here)"; }
            else if (isCursorScreen) { label = $"screen {index + 1} of {screens.Count} — cursor is on this screen (primary focus)"; }
            else { label = $"screen {index + 1} of {screens.Count} — secondary screen"; }
            captures.Add(new ScreenShot(EncodeJpeg(image, 70), label, isCursorScreen, bounds, width, height, image));
        }
        return captures;
    }

    private static ScreenShot CaptureFocusRegion(Rectangle region)
    {
        const double maxDimension = 1600;
        var scaleToFit = Math.Min(1.0, maxDimension / Math.Max(region.Width, region.Height));
        var width = Math.Max(1, (int)(region.Width * scaleToFit));
        var height = Math.Max(1, (int)(region.Height * scaleToFit));
        var image = Grab(region, width, height);
        return new ScreenShot(EncodeJpeg(image, 80), "the area of the screen the user selected (focus on this)", true, region, width, height, image);
    }

    private static Bitmap Grab(Rectangle bounds, int width, int height)
    {
        using var fullSize = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(fullSize))
        {
            graphics.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
        }
        var scaled = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using (var graphics = Graphics.FromImage(scaled))
        {
            graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            graphics.DrawImage(fullSize, 0, 0, width, height);
        }
        return scaled;
    }

    public static byte[] EncodeJpeg(Bitmap image, long quality)
    {
        var encoder = ImageCodecInfo.GetImageEncoders().First(codec => codec.FormatID == ImageFormat.Jpeg.Guid);
        using var parameters = new EncoderParameters(1);
        parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
        using var stream = new MemoryStream();
        image.Save(stream, encoder, parameters);
        return stream.ToArray();
    }

    /// <summary>A sharper close-up of the circled area (Mac: croppedCloseUp).</summary>
    public static byte[]? CroppedCloseUp(Rectangle physicalArea, ScreenShot capture)
    {
        var clipped = Rectangle.Intersect(physicalArea, capture.DisplayBounds);
        if (clipped.Width <= 4 || clipped.Height <= 4) { return null; }
        using var closeUp = new Bitmap(clipped.Width, clipped.Height, PixelFormat.Format24bppRgb);
        using (var graphics = Graphics.FromImage(closeUp))
        {
            graphics.CopyFromScreen(clipped.Left, clipped.Top, 0, 0, clipped.Size, CopyPixelOperation.SourceCopy);
        }
        return EncodeJpeg(closeUp, 85);
    }
}
