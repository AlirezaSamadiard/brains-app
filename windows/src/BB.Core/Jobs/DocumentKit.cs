using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using BB.Sketching;
using BB.Speech;

namespace BB.Jobs;

/// <summary>
/// Reads and fills documents (Mac: DocumentKit): PDF (form fields and printed
/// blanks), Word, Excel, PowerPoint (read only), text, Markdown and CSV.
/// Filling never rewrites a document from scratch: Brains finds the blanks,
/// decides what goes in each, and writes only those, so everything else stays
/// exactly as it was. The filled copy is saved next to the original.
/// </summary>
public static class DocumentKit
{
    public enum Kind { Pdf, Word, Excel, PowerPoint, Text, Image, Other }

    /// <summary>Text in a picture, read on this PC. Set by the Windows app.</summary>
    public static Func<string, string>? ImageTextReader { get; set; }

    public static Kind KindOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".pdf" => Kind.Pdf,
        ".docx" => Kind.Word,
        ".xlsx" or ".xlsm" => Kind.Excel,
        ".pptx" => Kind.PowerPoint,
        ".txt" or ".md" or ".markdown" or ".csv" or ".tsv" or ".json" or ".html" or ".htm" or ".xml" or ".tex" => Kind.Text,
        ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".tif" or ".tiff" or ".webp" => Kind.Image,
        _ => Kind.Other,
    };

    public static bool CanFill(string path) => KindOf(path) is Kind.Pdf or Kind.Word or Kind.Excel or Kind.Text;

    // ——— Reading ———

    /// <summary>The whole document as text, with its structure kept.</summary>
    public static string Read(string path)
    {
        try
        {
            switch (KindOf(path))
            {
                case Kind.Pdf:
                    using (var document = UglyToad.PdfPig.PdfDocument.Open(path))
                    {
                        return string.Join("\n\n", document.GetPages().Take(200).Select(page => $"--- page {page.Number} ---\n" + PageText.Read(page)));
                    }
                case Kind.Word:
                    return new WordDocument(path).Outline(markingBlanks: false);
                case Kind.Excel:
                    return new Workbook(path).Outline(markingBlanks: false);
                case Kind.PowerPoint:
                    using (var archive = ZipFile.OpenRead(path))
                    {
                        var slides = archive.Entries.Where(entry => Regex.IsMatch(entry.FullName, @"^ppt/slides/slide\d+\.xml$"))
                            .OrderBy(entry => int.Parse(Regex.Match(entry.FullName, @"\d+").Value)).ToList();
                        return string.Join("\n\n", slides.Select((entry, index) =>
                        {
                            using var stream = entry.Open();
                            var xml = XDocument.Load(stream);
                            var paragraphs = xml.Descendants().Where(element => element.Name.LocalName == "p")
                                .Select(paragraph => string.Concat(paragraph.Descendants().Where(element => element.Name.LocalName == "t").Select(element => element.Value)))
                                .Where(text => text.Length > 0);
                            return $"--- slide {index + 1} ---\n" + string.Join("\n", paragraphs);
                        }));
                    }
                case Kind.Text:
                    return File.ReadAllText(path);
                case Kind.Image:
                    return ImageTextReader?.Invoke(path) ?? "";
                default:
                    return "";
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or System.Xml.XmlException or UnauthorizedAccessException) { return ""; }
    }

    // ——— Filling ———

    public sealed record Blank(string Id, string Context);

    public const string FillingPrompt = """
    you fill in a document for the user. you get its text and a numbered list of its blanks. for each blank, decide exactly what belongs there.
    - questions or exercises: give the correct, complete answer that fits the space (a value, a word, a short worked answer). solve carefully and check your work.
    - personal details (names, dates, addresses, ids, signatures) that you don't know from the user's instructions: leave them out. never invent personal information.
    - a value you can compute from the document (totals, dates, sums): compute it exactly.
    - leave a blank empty when nothing sensible belongs there, for example the quantity or unit price columns of a "grand total" row: only the total itself gets a value.
    - write in the document's own language. keep each answer as short as the space needs.
    reply with ONLY a json array: [{"id":"the blank's id","value":"what to write"}]. include only blanks you can fill correctly.
    """;

    /// <summary>Fills the blanks and saves "&lt;name&gt; (filled).&lt;ext&gt;" next to the original.</summary>
    public static async Task<(string Path, string Summary)> FillAsync(string path, string instructions, string apiKey, Action<string> progress, CancellationToken cancellationToken)
    {
        var isPersian = SpokenLanguageDetector.ContainsPersian(instructions);
        progress(isPersian ? "پیدا کردن جاهای خالی" : "Finding every blank");
        var output = Path.Combine(Path.GetDirectoryName(path) ?? ".", Path.GetFileNameWithoutExtension(path) + (isPersian ? " (پر شده)" : " (filled)") + Path.GetExtension(path));
        switch (KindOf(path))
        {
            case Kind.Word:
            {
                var word = new WordDocument(path);
                var blanks = word.Blanks();
                if (blanks.Count == 0) { throw new InvalidOperationException(isPersian ? "جای خالی‌ای در این سند پیدا نشد." : "There are no blanks to fill in this document."); }
                var answers = await DecideAsync(blanks, word.Outline(markingBlanks: true), instructions, apiKey, progress, isPersian, cancellationToken);
                var filled = word.Apply(answers);
                word.Save(path, output);
                return (output, Summary(filled, blanks.Count, isPersian));
            }
            case Kind.Excel:
            {
                var workbook = new Workbook(path);
                var blanks = workbook.Blanks();
                if (blanks.Count == 0) { throw new InvalidOperationException(isPersian ? "خانه خالی‌ای برای پر کردن پیدا نشد." : "There are no empty cells to fill in this sheet."); }
                var answers = await DecideAsync(blanks, workbook.Outline(markingBlanks: true), instructions, apiKey, progress, isPersian, cancellationToken);
                var filled = workbook.Apply(answers);
                workbook.Save(path, output);
                return (output, Summary(filled, blanks.Count, isPersian));
            }
            case Kind.Text:
            {
                var text = File.ReadAllText(path);
                var blanks = TextBlanks.Find(text);
                if (blanks.Count == 0) { throw new InvalidOperationException(isPersian ? "جای خالی‌ای پیدا نشد." : "There are no blanks to fill."); }
                var answers = await DecideAsync(blanks, TextBlanks.Marked(text), instructions, apiKey, progress, isPersian, cancellationToken);
                var (result, filled) = TextBlanks.Apply(answers, text);
                await File.WriteAllTextAsync(output, result, cancellationToken);
                return (output, Summary(filled, blanks.Count, isPersian));
            }
            case Kind.Pdf:
            {
                var form = new PdfBlanks(path);
                if (form.Blanks.Count == 0) { throw new InvalidOperationException(isPersian ? "جای خالی‌ای در این پی‌دی‌اف پیدا نشد." : "There are no blanks to fill in this PDF."); }
                var answers = await DecideAsync(form.Blanks, Read(path), instructions, apiKey, progress, isPersian, cancellationToken);
                var filled = form.Write(answers, output);
                return (output, Summary(filled, form.Blanks.Count, isPersian));
            }
            default:
                throw new InvalidOperationException(isPersian ? "این نوع فایل رو هنوز نمی‌تونم پر کنم؛ پی‌دی‌اف، ورد، اکسل یا متن بده." : "Brains can fill PDF, Word, Excel and text files.");
        }
    }

    private static string Summary(int filled, int total, bool isPersian)
    {
        var left = total - filled;
        return isPersian
            ? $"{filled} از {total} جای خالی پر شد." + (left > 0 ? $" {left} مورد (مثل اطلاعات شخصی) را خودت پر کن." : "")
            : $"Filled {filled} of {total} blanks." + (left > 0 ? $" {left} left for you (like personal details Brains doesn't know)." : "");
    }

    private static async Task<Dictionary<string, string>> DecideAsync(IReadOnlyList<Blank> blanks, string documentText, string instructions, string apiKey, Action<string> progress, bool isPersian, CancellationToken cancellationToken)
    {
        var answers = new Dictionary<string, string>();
        var batches = blanks.Chunk(40).ToList();
        for (var index = 0; index < batches.Count; index++)
        {
            progress(isPersian ? $"پر کردن ({index + 1} از {batches.Count})" : $"Filling in ({index + 1} of {batches.Count})");
            var list = string.Join("\n", batches[index].Select(blank => $"{blank.Id}: {blank.Context}"));
            var document = documentText.Length > 60000 ? documentText[..60000] : documentText;
            var reply = await ExamSolver.AskAsync(new[] { "glm-4.7-flash", "glm-4.5-flash" }, new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = FillingPrompt },
                new JsonObject { ["role"] = "user", ["content"] = $"the user's instructions: {instructions}\n\nthe document (blanks marked like [[P4]]):\n{document}\n\nthe blanks to fill:\n{list}" },
            }, apiKey, 16000, true, 300, 8, 0.2, cancellationToken);
            if (reply is null) { continue; }
            int start = reply.IndexOf('['), end = reply.LastIndexOf(']');
            if (start < 0 || end <= start) { continue; }
            try
            {
                foreach (var item in (JsonNode.Parse(reply[start..(end + 1)]) as JsonArray ?? new JsonArray()).OfType<JsonObject>())
                {
                    var value = item["value"]?.ToString() ?? "";
                    if (item["id"]?.ToString() is { } id && value.Trim().Length > 0) { answers[id] = BBPrivacy.Scrub(value); }
                }
            }
            catch (System.Text.Json.JsonException) { }
        }
        return answers;
    }

    internal static IEnumerable<XElement> Named(this XContainer container, string localName) => container.Descendants().Where(element => element.Name.LocalName == localName);
    internal static IEnumerable<XElement> ChildrenNamed(this XElement element, string localName) => element.Elements().Where(child => child.Name.LocalName == localName);
    internal static string AllText(this XElement element) => string.Concat(element.Named("t").Select(text => text.Value));
}

/// <summary>Printed blanks in plain text: ____, ......, ……, [ ], ☐ and ( ).</summary>
public static class TextBlanks
{
    public const string Pattern = @"_{3,}|\.{5,}|…{2,}|\[\s?\]|☐|\(\s{1,3}\)";

    public static List<DocumentKit.Blank> Find(string text) => Regex.Matches(text, Pattern).Select((match, index) =>
    {
        int start = Math.Max(0, match.Index - 160), end = Math.Min(text.Length, match.Index + match.Length + 80);
        return new DocumentKit.Blank($"B{index + 1}", text[start..end].Replace('\n', ' '));
    }).ToList();

    public static string Marked(string text)
    {
        var counter = 0;
        return Regex.Replace(text, Pattern, _ => $"[[B{++counter}]]");
    }

    public static (string Text, int Filled) Apply(IReadOnlyDictionary<string, string> answers, string text)
    {
        int counter = 0, filled = 0;
        var result = Regex.Replace(text, Pattern, match =>
        {
            counter++;
            if (!answers.TryGetValue($"B{counter}", out var value)) { return match.Value; }
            filled++;
            // A tick box gets a tick; a line gets the answer.
            return match.Value.StartsWith('[') || match.Value == "☐" || match.Value.StartsWith('(') ? "[x] " + value : value;
        });
        return (result, filled);
    }
}

/// <summary>A .docx: its paragraphs and table cells, with the blanks found and filled in place.</summary>
public sealed class WordDocument
{
    private static readonly XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private readonly XDocument xml;
    private readonly List<(string Id, XElement Node)> paragraphs = new();
    private readonly List<(string Id, XElement Node, string Label)> cells = new();

    public WordDocument(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        using var stream = (archive.GetEntry("word/document.xml") ?? throw new InvalidDataException("not a Word document")).Open();
        xml = XDocument.Load(stream, LoadOptions.PreserveWhitespace);
        var body = xml.Named("body").FirstOrDefault();
        int paragraphNumber = 0, tableNumber = 0;
        foreach (var element in body?.Elements() ?? Enumerable.Empty<XElement>())
        {
            if (element.Name.LocalName == "p") { paragraphs.Add(($"P{++paragraphNumber}", element)); }
            else if (element.Name.LocalName == "tbl")
            {
                tableNumber++;
                var rows = element.ChildrenNamed("tr").ToList();
                var header = rows.FirstOrDefault()?.ChildrenNamed("tc").Select(cell => cell.AllText().Trim()).ToList() ?? new List<string>();
                for (var rowIndex = 0; rowIndex < rows.Count; rowIndex++)
                {
                    var rowCells = rows[rowIndex].ChildrenNamed("tc").ToList();
                    var first = rowCells.FirstOrDefault()?.AllText().Trim() ?? "";
                    for (var columnIndex = 0; columnIndex < rowCells.Count; columnIndex++)
                    {
                        var label = $"row starts: \"{first}\", column header: \"{(columnIndex < header.Count ? header[columnIndex] : "")}\"";
                        cells.Add(($"T{tableNumber}R{rowIndex + 1}C{columnIndex + 1}", rowCells[columnIndex], label));
                        foreach (var paragraph in rowCells[columnIndex].Named("p")) { paragraphs.Add(($"P{++paragraphNumber}", paragraph)); }
                    }
                }
            }
        }
    }

    private static bool HasPrintedBlank(string text) => Regex.IsMatch(text, TextBlanks.Pattern) || Regex.IsMatch(text.Trim(), @"[:：]\s*$");

    public List<DocumentKit.Blank> Blanks()
    {
        var result = paragraphs.Where(item => HasPrintedBlank(item.Node.AllText()))
            .Select(item => new DocumentKit.Blank(item.Id, $"a line with a blank: \"{Truncate(item.Node.AllText(), 220)}\"")).ToList();
        result.AddRange(cells.Where(item => item.Node.AllText().Trim().Length == 0).Select(item => new DocumentKit.Blank(item.Id, $"an empty table cell, {item.Label}")));
        return result;
    }

    private static string Truncate(string text, int length) => text.Length > length ? text[..length] : text;

    public string Outline(bool markingBlanks)
    {
        var blankIds = markingBlanks ? Blanks().Select(blank => blank.Id).ToHashSet() : new HashSet<string>();
        var lines = new List<string>();
        foreach (var (id, node) in paragraphs)
        {
            var text = node.AllText();
            if (blankIds.Contains(id)) { lines.Add($"[[{id}]] {text}"); } else if (text.Length > 0) { lines.Add(text); }
        }
        lines.AddRange(cells.Where(item => blankIds.Contains(item.Id)).Select(item => $"[[{item.Id}]] (empty cell, {item.Label})"));
        return string.Join("\n", lines);
    }

    public int Apply(IReadOnlyDictionary<string, string> answers)
    {
        var filled = 0;
        foreach (var (id, node) in paragraphs)
        {
            if (!answers.TryGetValue(id, out var value)) { continue; }
            var texts = node.Named("t").ToList();
            if (texts.Count == 0) { continue; }
            var original = string.Concat(texts.Select(text => text.Value));
            var match = Regex.Match(original, TextBlanks.Pattern);
            var updated = match.Success ? original[..match.Index] + value + original[(match.Index + match.Length)..] : original.TrimEnd() + " " + value;
            texts[0].Value = Regex.Replace(updated, "_{3,}", "");
            texts[0].SetAttributeValue(XNamespace.Xml + "space", "preserve");
            foreach (var other in texts.Skip(1)) { other.Value = ""; }
            filled++;
        }
        foreach (var (id, cell, _) in cells)
        {
            if (!answers.TryGetValue(id, out var value) || cell.AllText().Trim().Length > 0) { continue; }
            var paragraph = cell.ChildrenNamed("p").FirstOrDefault();
            if (paragraph is null) { paragraph = new XElement(w + "p"); cell.Add(paragraph); }
            paragraph.Add(new XElement(w + "r", new XElement(w + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), value)));
            filled++;
        }
        return filled;
    }

    public void Save(string original, string output)
    {
        File.Copy(original, output, overwrite: true);
        using var archive = ZipFile.Open(output, ZipArchiveMode.Update);
        archive.GetEntry("word/document.xml")?.Delete();
        using var stream = archive.CreateEntry("word/document.xml").Open();
        xml.Save(stream, SaveOptions.DisableFormatting);
    }
}

/// <summary>An .xlsx: every sheet's cells, with empty cells next to a label found and filled in place.</summary>
public sealed class Workbook
{
    private readonly List<string> sharedStrings = new();
    private readonly List<(string Name, string Path, XDocument Xml)> sheets = new();

    public Workbook(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        XDocument Load(string name)
        {
            using var stream = (archive.GetEntry(name) ?? throw new InvalidDataException(name)).Open();
            return XDocument.Load(stream, LoadOptions.PreserveWhitespace);
        }
        if (archive.GetEntry("xl/sharedStrings.xml") is not null) { sharedStrings.AddRange(Load("xl/sharedStrings.xml").Named("si").Select(item => item.AllText())); }
        var targets = archive.GetEntry("xl/_rels/workbook.xml.rels") is null ? new Dictionary<string, string>()
            : Load("xl/_rels/workbook.xml.rels").Named("Relationship").ToDictionary(item => (string?)item.Attribute("Id") ?? "", item => (string?)item.Attribute("Target") ?? "");
        var index = 0;
        foreach (var sheet in Load("xl/workbook.xml").Named("sheet"))
        {
            index++;
            var relationship = sheet.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == "id")?.Value ?? "";
            var target = targets.TryGetValue(relationship, out var found) ? found : $"worksheets/sheet{index}.xml";
            var sheetPath = target.StartsWith('/') ? target[1..] : "xl/" + target;
            if (archive.GetEntry(sheetPath) is not null) { sheets.Add(((string?)sheet.Attribute("name") ?? $"Sheet{index}", sheetPath, Load(sheetPath))); }
        }
    }

    private static (string Column, int Row) Split(string reference)
    {
        var letters = new string(reference.TakeWhile(char.IsLetter).ToArray());
        return (letters, int.TryParse(reference[letters.Length..], out var row) ? row : 0);
    }

    private static int ColumnNumber(string letters) => letters.ToUpperInvariant().Aggregate(0, (total, c) => total * 26 + c - 'A' + 1);

    private static string ColumnLetters(int number)
    {
        var letters = "";
        while (number > 0) { var remainder = (number - 1) % 26; letters = (char)('A' + remainder) + letters; number = (number - 1) / 26; }
        return letters;
    }

    private string Value(XElement cell)
    {
        var type = (string?)cell.Attribute("t");
        if (type == "inlineStr") { return cell.AllText(); }
        var raw = cell.ChildrenNamed("v").FirstOrDefault()?.Value ?? "";
        return type == "s" && int.TryParse(raw, out var index) && index < sharedStrings.Count ? sharedStrings[index] : raw;
    }

    private Dictionary<int, Dictionary<int, string>> Grid(XDocument sheet)
    {
        var grid = new Dictionary<int, Dictionary<int, string>>();
        foreach (var cell in sheet.Named("c"))
        {
            if ((string?)cell.Attribute("r") is not { } reference) { continue; }
            var (column, row) = Split(reference);
            var text = Value(cell);
            if (text.Length == 0) { continue; }
            if (!grid.TryGetValue(row, out var cells)) { grid[row] = cells = new(); }
            cells[ColumnNumber(column)] = text;
        }
        return grid;
    }

    public string Outline(bool markingBlanks)
    {
        var blankIds = markingBlanks ? Blanks().Select(blank => blank.Id).ToHashSet() : new HashSet<string>();
        return string.Join("\n\n", sheets.Select(sheet =>
        {
            var grid = Grid(sheet.Xml);
            var maxColumn = Math.Max(1, grid.Values.SelectMany(row => row.Keys).DefaultIfEmpty(1).Max());
            var header = "| row | " + string.Join(" | ", Enumerable.Range(1, maxColumn).Select(ColumnLetters)) + " |";
            var rows = grid.Keys.OrderBy(row => row).Select(row => $"| {row} | " + string.Join(" | ", Enumerable.Range(1, maxColumn).Select(column =>
            {
                var id = $"{sheet.Name}!{ColumnLetters(column)}{row}";
                return blankIds.Contains(id) ? $"[[{id}]]" : grid[row].GetValueOrDefault(column, "");
            })) + " |");
            return $"### sheet \"{sheet.Name}\"\n{header}\n" + string.Join("\n", rows);
        }));
    }

    /// <summary>Empty cells inside the used area that have a label to their left and a header above.</summary>
    public List<DocumentKit.Blank> Blanks()
    {
        var result = new List<DocumentKit.Blank>();
        foreach (var sheet in sheets)
        {
            var grid = Grid(sheet.Xml);
            if (grid.Count == 0) { continue; }
            int firstRow = grid.Keys.Min(), lastRow = grid.Keys.Max();
            var maxColumn = grid.Values.SelectMany(row => row.Keys).DefaultIfEmpty(0).Max();
            if (maxColumn < 2) { continue; }
            for (var row = firstRow + 1; row <= lastRow; row++)
            {
                if (!grid.TryGetValue(row, out var cells) || cells.Count == 0) { continue; }
                var label = cells.TryGetValue(1, out var first) ? first : cells.OrderBy(pair => pair.Key).First().Value;
                for (var column = 2; column <= maxColumn; column++)
                {
                    if (cells.ContainsKey(column) || !grid[firstRow].TryGetValue(column, out var columnHeader) || columnHeader.Length == 0) { continue; }
                    result.Add(new DocumentKit.Blank($"{sheet.Name}!{ColumnLetters(column)}{row}", $"empty cell in row \"{label}\", column \"{columnHeader}\""));
                }
            }
        }
        return result;
    }

    public int Apply(IReadOnlyDictionary<string, string> answers)
    {
        var filled = 0;
        foreach (var (id, value) in answers)
        {
            var parts = id.Split('!', 2);
            if (parts.Length != 2 || sheets.FirstOrDefault(sheet => sheet.Name == parts[0]) is not { Xml: { } xml } || xml.Named("sheetData").FirstOrDefault() is not { } sheetData) { continue; }
            var ns = sheetData.Name.Namespace;
            var (column, rowNumber) = Split(parts[1]);
            var row = sheetData.ChildrenNamed("row").FirstOrDefault(item => (string?)item.Attribute("r") == rowNumber.ToString());
            if (row is null)
            {
                row = new XElement(ns + "row", new XAttribute("r", rowNumber));
                var after = sheetData.ChildrenNamed("row").LastOrDefault(item => int.TryParse((string?)item.Attribute("r"), out var number) && number < rowNumber);
                if (after is null) { sheetData.AddFirst(row); } else { after.AddAfterSelf(row); }
            }
            var cell = row.ChildrenNamed("c").FirstOrDefault(item => (string?)item.Attribute("r") == parts[1]);
            if (cell is null)
            {
                cell = new XElement(ns + "c", new XAttribute("r", parts[1]));
                var before = row.ChildrenNamed("c").LastOrDefault(item => ColumnNumber(Split((string?)item.Attribute("r") ?? "").Column) < ColumnNumber(column));
                if (before is null) { row.AddFirst(cell); } else { before.AddAfterSelf(cell); }
            }
            cell.RemoveNodes();
            cell.Attribute("t")?.Remove();
            if (Regex.IsMatch(value, @"^-?[\d,]*\.?\d+$") && double.TryParse(value.Replace(",", ""), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number))
            {
                cell.Add(new XElement(ns + "v", number.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }
            else
            {
                cell.SetAttributeValue("t", "inlineStr");
                cell.Add(new XElement(ns + "is", new XElement(ns + "t", value)));
            }
            filled++;
        }
        return filled;
    }

    public void Save(string original, string output)
    {
        File.Copy(original, output, overwrite: true);
        using var archive = ZipFile.Open(output, ZipArchiveMode.Update);
        foreach (var (_, sheetPath, xml) in sheets)
        {
            archive.GetEntry(sheetPath)?.Delete();
            using var stream = archive.CreateEntry(sheetPath).Open();
            xml.Save(stream, SaveOptions.DisableFormatting);
        }
    }
}

/// <summary>A PDF's form fields and printed ____ lines, filled by writing the answers onto the page.</summary>
public sealed class PdfBlanks
{
    private readonly string path;
    private readonly Dictionary<string, (int Page, double X, double Y, double Height)> spots = new();
    public List<DocumentKit.Blank> Blanks { get; } = new();

    public PdfBlanks(string path)
    {
        this.path = path;
        using var document = UglyToad.PdfPig.PdfDocument.Open(path);
        var number = 0;
        foreach (var page in document.GetPages())
        {
            // Form fields first.
            foreach (var annotation in page.GetAnnotations().Where(item => item.Type == UglyToad.PdfPig.Annotations.AnnotationType.Widget))
            {
                var box = annotation.Rectangle;
                var label = string.Concat(page.Letters.Where(letter => letter.GlyphRectangle.Bottom >= box.Bottom - 4 && letter.GlyphRectangle.Top <= box.Top + 14 && letter.GlyphRectangle.Right <= box.Left + 2 && letter.GlyphRectangle.Left > box.Left - 220).Select(letter => letter.Value));
                var id = $"F{++number}";
                Blanks.Add(new DocumentKit.Blank(id, $"page {page.Number}, a form field named \"{annotation.Name}\", near: {label}"));
                spots[id] = (page.Number, box.Left + 2, box.Bottom + 3, box.Height);
            }
        }
        if (Blanks.Count > 0) { return; }
        // No form: the printed lines are the blanks.
        foreach (var page in document.GetPages())
        {
            var letters = page.Letters.ToList();
            for (var index = 0; index < letters.Count; index++)
            {
                if (letters[index].Value != "_") { continue; }
                var end = index;
                while (end + 1 < letters.Count && letters[end + 1].Value == "_") { end++; }
                if (end - index >= 2)
                {
                    var before = string.Concat(letters.Skip(Math.Max(0, index - 120)).Take(index - Math.Max(0, index - 120)).Select(letter => letter.Value));
                    var id = $"L{++number}";
                    Blanks.Add(new DocumentKit.Blank(id, $"page {page.Number}, a line to write on, after: {before}"));
                    spots[id] = (page.Number, letters[index].GlyphRectangle.Left, letters[index].StartBaseLine.Y + 2, letters[index].PointSize);
                }
                index = end;
            }
        }
    }

    /// <summary>Copies every page and writes each answer at its blank, in dark blue like ink.</summary>
    public int Write(IReadOnlyDictionary<string, string> answers, string output)
    {
        using var document = UglyToad.PdfPig.PdfDocument.Open(path);
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var font = builder.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica);
        var filled = 0;
        for (var pageNumber = 1; pageNumber <= document.NumberOfPages; pageNumber++)
        {
            var page = builder.AddPage(document, pageNumber);
            foreach (var (id, value) in answers)
            {
                if (!spots.TryGetValue(id, out var spot) || spot.Page != pageNumber) { continue; }
                // The built-in PDF font only has Latin letters; anything else is left for the user.
                if (value.Any(c => c > 0x24F)) { continue; }
                page.SetTextAndFillColor(25, 51, 140);
                page.AddText(value, Math.Clamp(spot.Height * 0.85, 9, 12), new UglyToad.PdfPig.Core.PdfPoint(spot.X, spot.Y), font);
                filled++;
            }
        }
        File.WriteAllBytes(output, builder.Build());
        return filled;
    }
}
