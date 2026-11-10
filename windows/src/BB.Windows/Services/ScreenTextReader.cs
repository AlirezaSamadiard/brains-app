using System.Drawing;
using System.Drawing.Imaging;
using ImageFormat = System.Drawing.Imaging.ImageFormat;
using BB.Infra;
using Tesseract;
using WinOcr = global::Windows.Media.Ocr;

namespace BB.Windows.Services;

/// <summary>
/// Lets text-only models "see" the screen (Mac: ScreenTextReader). Reads
/// every visible word on-device and lists it with its center on a 0–1000 grid,
/// in exactly the Mac's format: "text" @ (x,y) size wxh.
/// Windows' own OCR reads Latin text fast; Tesseract (fas) reads Persian.
/// </summary>
public static class ScreenTextReader
{
    private const int MaximumTextItemCount = 220;
    private static readonly object tesseractLock = new();
    private static TesseractEngine? persianEngine;
    private static bool hasTriedPersianEngine;
    private static WinOcr.OcrEngine? latinEngine;

    private sealed record TextItem(string Text, int CenterX, int CenterY, int Width, int Height);

    /// <summary>Loads the text readers early so the first question is fast.</summary>
    public static void Prewarm() => Task.Run(() =>
    {
        try
        {
            using var image = new Bitmap(64, 32);
            using (var graphics = Graphics.FromImage(image)) { graphics.Clear(Color.White); }
            _ = Describe(image, "warmup");
        }
        catch (Exception exception)
        {
            Log.Error("Text reader warm-up failed", exception);
        }
    });

    public static string Describe(Bitmap image, string label)
    {
        try
        {
            var items = ReadLatin(image).Concat(ReadPersian(image)).ToList();
            if (items.Count == 0) { return $"{label}: no readable text on screen."; }
            var sortedItems = items.OrderBy(item => item, Comparer<TextItem>.Create((first, second) =>
            {
                if (Math.Abs(first.CenterY - second.CenterY) > 8) { return first.CenterY.CompareTo(second.CenterY); }
                return first.CenterX.CompareTo(second.CenterX);
            })).Take(MaximumTextItemCount);
            var lines = sortedItems.Select(item => $"\"{item.Text.Replace("\"", "'")}\" @ ({item.CenterX},{item.CenterY}) size {item.Width}x{item.Height}");
            return $"{label} — text visible on screen, with positions on a 0-1000 grid (x from left, y from top):\n" + string.Join("\n", lines);
        }
        catch (Exception exception)
        {
            Log.Error("Screen reading failed", exception);
            return $"{label}: (couldn't read this screen)";
        }
    }

    private static List<TextItem> ReadLatin(Bitmap image)
    {
        var items = new List<TextItem>();
        latinEngine ??= WinOcr.OcrEngine.TryCreateFromLanguage(new global::Windows.Globalization.Language("en-US"))
            ?? WinOcr.OcrEngine.TryCreateFromUserProfileLanguages();
        if (latinEngine is null) { return items; }

        using var pngStream = new MemoryStream();
        image.Save(pngStream, ImageFormat.Png);
        var randomAccessStream = new global::Windows.Storage.Streams.InMemoryRandomAccessStream();
        var writer = new global::Windows.Storage.Streams.DataWriter(randomAccessStream);
        writer.WriteBytes(pngStream.ToArray());
        writer.StoreAsync().AsTask().GetAwaiter().GetResult();
        writer.DetachStream();
        randomAccessStream.Seek(0);
        var decoder = global::Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(randomAccessStream).AsTask().GetAwaiter().GetResult();
        using var softwareBitmap = decoder.GetSoftwareBitmapAsync().AsTask().GetAwaiter().GetResult();
        var result = latinEngine.RecognizeAsync(softwareBitmap).AsTask().GetAwaiter().GetResult();

        foreach (var line in result.Lines)
        {
            if (line.Words.Count == 0 || string.IsNullOrWhiteSpace(line.Text)) { continue; }
            var left = line.Words.Min(word => word.BoundingRect.Left);
            var top = line.Words.Min(word => word.BoundingRect.Top);
            var right = line.Words.Max(word => word.BoundingRect.Right);
            var bottom = line.Words.Max(word => word.BoundingRect.Bottom);
            items.Add(ToGridItem(line.Text.Trim(), left, top, right, bottom, image.Width, image.Height));
        }
        return items;
    }

    private static List<TextItem> ReadPersian(Bitmap image)
    {
        var items = new List<TextItem>();
        lock (tesseractLock)
        {
            if (!hasTriedPersianEngine)
            {
                hasTriedPersianEngine = true;
                var tessdataDirectory = Path.Combine(AppContext.BaseDirectory, "tessdata");
                try
                {
                    if (File.Exists(Path.Combine(tessdataDirectory, "fas.traineddata")))
                    {
                        persianEngine = new TesseractEngine(tessdataDirectory, "fas", EngineMode.LstmOnly);
                    }
                }
                catch (Exception exception)
                {
                    Log.Error("Persian text reader unavailable", exception);
                }
            }
            if (persianEngine is null) { return items; }

            using var pngStream = new MemoryStream();
            image.Save(pngStream, ImageFormat.Png);
            using var pix = Pix.LoadFromMemory(pngStream.ToArray());
            using var page = persianEngine.Process(pix, PageSegMode.SparseText);
            using var iterator = page.GetIterator();
            iterator.Begin();
            do
            {
                var text = iterator.GetText(PageIteratorLevel.TextLine)?.Trim();
                if (string.IsNullOrEmpty(text) || !text.Any(UI.Ui.IsPersianCharacter)) { continue; }
                if (iterator.GetConfidence(PageIteratorLevel.TextLine) < 45) { continue; }
                if (iterator.TryGetBoundingBox(PageIteratorLevel.TextLine, out var box))
                {
                    items.Add(ToGridItem(text, box.X1, box.Y1, box.X2, box.Y2, image.Width, image.Height));
                }
            } while (iterator.Next(PageIteratorLevel.TextLine));
        }
        return items;
    }

    private static TextItem ToGridItem(string text, double left, double top, double right, double bottom, int imageWidth, int imageHeight) => new(
        text,
        (int)Math.Round((left + right) / 2 / imageWidth * 1000),
        (int)Math.Round((top + bottom) / 2 / imageHeight * 1000),
        (int)Math.Round((right - left) / imageWidth * 1000),
        (int)Math.Round((bottom - top) / imageHeight * 1000));
}
