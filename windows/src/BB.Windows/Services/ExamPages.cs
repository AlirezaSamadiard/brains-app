using System.IO;
using BB.Jobs;
using Windows.Data.Pdf;
using Windows.Storage;
using Windows.Storage.Streams;

namespace BB.Windows.Services;

/// <summary>Reads exam files for the solver: the PDF's own text plus a picture of each page, so formulas and figures aren't lost.</summary>
public static class ExamPages
{
    public static List<ExamPage> Read(string path)
    {
        if (!Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            var type = Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg" ? "image/jpeg" : "image/png";
            return new List<ExamPage> { new("", File.ReadAllBytes(path), type) };
        }
        var texts = new List<string>();
        try
        {
            using var document = UglyToad.PdfPig.PdfDocument.Open(path);
            texts = document.GetPages().Take(40).Select(PageText.Read).ToList();
        }
        catch (Exception exception) { BB.Infra.Log.Error("PDF text failed", exception); }
        var pictures = RenderPages(path).GetAwaiter().GetResult();
        var count = Math.Max(texts.Count, pictures.Count);
        return Enumerable.Range(0, Math.Min(count, 40))
            .Select(index => new ExamPage(index < texts.Count ? texts[index] : "", index < pictures.Count ? pictures[index] : null)).ToList();
    }

    private static async Task<List<byte[]>> RenderPages(string path)
    {
        var pictures = new List<byte[]>();
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(path));
            var document = await PdfDocument.LoadFromFileAsync(file);
            for (uint index = 0; index < Math.Min(document.PageCount, 40u); index++)
            {
                using var page = document.GetPage(index);
                using var stream = new InMemoryRandomAccessStream();
                var scale = 1700 / Math.Max(page.Size.Width, page.Size.Height);
                await page.RenderToStreamAsync(stream, new PdfPageRenderOptions { DestinationWidth = (uint)(page.Size.Width * scale), DestinationHeight = (uint)(page.Size.Height * scale) });
                var bytes = new byte[stream.Size];
                using var reader = new DataReader(stream.GetInputStreamAt(0));
                await reader.LoadAsync((uint)stream.Size);
                reader.ReadBytes(bytes);
                pictures.Add(bytes);
            }
        }
        catch (Exception exception) { BB.Infra.Log.Error("PDF pages failed", exception); }
        return pictures;
    }
}
