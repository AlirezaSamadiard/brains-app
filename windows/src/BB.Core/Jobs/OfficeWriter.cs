using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace BB.Jobs;

/// <summary>
/// Real documents for the agent with no extra library (Mac: BBOfficeWriter):
/// Word (.docx), Excel (.xlsx) and PowerPoint (.pptx) as Office Open XML,
/// plus HTML. Persian (right-to-left) text is marked as such in every format.
/// </summary>
public static class OfficeWriter
{
    public static string Xml(string text) => WebUtility.HtmlEncode(text).Replace("&#39;", "'");

    public static bool IsRightToLeft(string text) => text.Any(character => character is >= '֐' and <= 'ࣿ' or >= 'יִ' and <= '﻿');

    /// <summary>"a **b** c" → [("a ", false), ("b", true), (" c", false)]</summary>
    public static IEnumerable<(string Text, bool Bold)> BoldRuns(string text) =>
        text.Split("**").Select((part, index) => (part, index % 2 == 1)).Where(item => item.part.Length > 0);

    private static void Package(IEnumerable<(string Path, string Content)> files, string outputPath)
    {
        if (File.Exists(outputPath)) { File.Delete(outputPath); }
        using var archive = ZipFile.Open(outputPath, ZipArchiveMode.Create);
        foreach (var (path, content) in files)
        {
            var entry = archive.CreateEntry(path, CompressionLevel.Optimal);
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            writer.Write(content);
        }
    }

    // MARK: Markdown blocks

    public abstract record Block;
    public sealed record Heading(int Level, string Text) : Block;
    public sealed record Bullet(string Text) : Block;
    public sealed record Numbered(string Number, string Text) : Block;
    public sealed record Paragraph(string Text) : Block;
    public sealed record Table(List<List<string>> Rows) : Block;
    public sealed record Rule : Block;

    public static List<Block> Blocks(string markdown)
    {
        var result = new List<Block>();
        var tableRows = new List<List<string>>();
        void FlushTable()
        {
            if (tableRows.Count > 0) { result.Add(new Table(tableRows)); tableRows = new List<List<string>>(); }
        }
        foreach (var raw in markdown.Replace("\r", "").Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith('|'))
            {
                var cells = line.Trim('|').Split('|').Select(cell => cell.Trim()).ToList();
                if (cells.All(cell => cell.All(character => "-: ".Contains(character)))) { continue; }
                tableRows.Add(cells);
                continue;
            }
            FlushTable();
            if (line.Length == 0) { continue; }
            if (line is "---" or "***") { result.Add(new Rule()); continue; }
            var heading = Regex.Match(line, @"^(#{1,6}) (.*)$");
            var numbered = Regex.Match(line, @"^(\d+[.)]) (.*)$");
            if (heading.Success) { result.Add(new Heading(heading.Groups[1].Length, heading.Groups[2].Value)); }
            else if (line.StartsWith("- ") || line.StartsWith("* ") || line.StartsWith("• ")) { result.Add(new Bullet(line[2..])); }
            else if (numbered.Success) { result.Add(new Numbered(numbered.Groups[1].Value, numbered.Groups[2].Value)); }
            else { result.Add(new Paragraph(line)); }
        }
        FlushTable();
        return result;
    }

    // MARK: Word

    public static void WriteDocx(string markdown, string title, string outputPath)
    {
        static string Runs(string text, int? size = null, bool bold = false)
        {
            var rtl = IsRightToLeft(text);
            return string.Concat(BoldRuns(text).Select(run =>
            {
                var properties = new StringBuilder();
                if (bold || run.Bold) { properties.Append("<w:b/><w:bCs/>"); }
                if (size is { } value) { properties.Append($"<w:sz w:val=\"{value}\"/><w:szCs w:val=\"{value}\"/>"); }
                if (rtl) { properties.Append("<w:rtl/>"); }
                return $"<w:r>{(properties.Length > 0 ? $"<w:rPr>{properties}</w:rPr>" : "")}<w:t xml:space=\"preserve\">{Xml(run.Text)}</w:t></w:r>";
            }));
        }
        static string ParagraphXml(string text, string? style = null, int indent = 0, bool bold = false)
        {
            var properties = new StringBuilder();
            if (style is not null) { properties.Append($"<w:pStyle w:val=\"{style}\"/>"); }
            if (IsRightToLeft(text)) { properties.Append("<w:bidi/>"); }
            if (indent > 0) { properties.Append($"<w:ind w:start=\"{indent}\" w:hanging=\"280\"/>"); }
            return $"<w:p>{(properties.Length > 0 ? $"<w:pPr>{properties}</w:pPr>" : "")}{Runs(text, bold: bold)}</w:p>";
        }
        var body = new StringBuilder();
        if (title.Length > 0) { body.Append(ParagraphXml(title, "Title")); }
        foreach (var block in Blocks(markdown))
        {
            switch (block)
            {
                case Heading heading: body.Append(ParagraphXml(heading.Text, $"Heading{Math.Min(heading.Level, 3)}")); break;
                case Bullet bullet: body.Append(ParagraphXml("•  " + bullet.Text, indent: 560)); break;
                case Numbered numbered: body.Append(ParagraphXml(numbered.Number + "  " + numbered.Text, indent: 560)); break;
                case Paragraph paragraph: body.Append(ParagraphXml(paragraph.Text)); break;
                case Rule: body.Append("<w:p><w:pPr><w:pBdr><w:bottom w:val=\"single\" w:sz=\"6\" w:space=\"1\" w:color=\"CCCCCC\"/></w:pBdr></w:pPr></w:p>"); break;
                case Table table:
                {
                    var columns = table.Rows.Max(row => row.Count);
                    const string border = "<w:top w:val=\"single\" w:sz=\"4\" w:color=\"D0D0D5\"/><w:start w:val=\"single\" w:sz=\"4\" w:color=\"D0D0D5\"/><w:bottom w:val=\"single\" w:sz=\"4\" w:color=\"D0D0D5\"/><w:end w:val=\"single\" w:sz=\"4\" w:color=\"D0D0D5\"/><w:insideH w:val=\"single\" w:sz=\"4\" w:color=\"D0D0D5\"/><w:insideV w:val=\"single\" w:sz=\"4\" w:color=\"D0D0D5\"/>";
                    body.Append($"<w:tbl><w:tblPr><w:tblW w:w=\"5000\" w:type=\"pct\"/><w:tblBorders>{border}</w:tblBorders>{(table.Rows.Any(row => row.Any(IsRightToLeft)) ? "<w:bidiVisual/>" : "")}</w:tblPr><w:tblGrid>");
                    body.Append(string.Concat(Enumerable.Repeat("<w:gridCol/>", columns))).Append("</w:tblGrid>");
                    for (var rowIndex = 0; rowIndex < table.Rows.Count; rowIndex++)
                    {
                        body.Append("<w:tr>");
                        for (var column = 0; column < columns; column++)
                        {
                            var cell = column < table.Rows[rowIndex].Count ? table.Rows[rowIndex][column] : "";
                            var shade = rowIndex == 0 ? "<w:shd w:val=\"clear\" w:color=\"auto\" w:fill=\"EEF2FB\"/>" : "";
                            body.Append($"<w:tc><w:tcPr>{shade}</w:tcPr>{ParagraphXml(cell, bold: rowIndex == 0)}</w:tc>");
                        }
                        body.Append("</w:tr>");
                    }
                    body.Append("</w:tbl>").Append(ParagraphXml(""));
                    break;
                }
            }
        }
        var document = $"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><w:body>{body}<w:sectPr><w:pgSz w:w=\"11906\" w:h=\"16838\"/><w:pgMar w:top=\"1300\" w:right=\"1300\" w:bottom=\"1300\" w:left=\"1300\" w:header=\"708\" w:footer=\"708\" w:gutter=\"0\"/></w:sectPr></w:body></w:document>";
        const string styles = """
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <w:styles xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
        <w:docDefaults><w:rPrDefault><w:rPr><w:rFonts w:ascii="Calibri" w:hAnsi="Calibri" w:cs="Tahoma" w:eastAsia="Calibri"/><w:sz w:val="22"/><w:szCs w:val="22"/></w:rPr></w:rPrDefault><w:pPrDefault><w:pPr><w:spacing w:after="140" w:line="300" w:lineRule="auto"/></w:pPr></w:pPrDefault></w:docDefaults>
        <w:style w:type="paragraph" w:default="1" w:styleId="Normal"><w:name w:val="Normal"/></w:style>
        <w:style w:type="paragraph" w:styleId="Title"><w:name w:val="Title"/><w:basedOn w:val="Normal"/><w:pPr><w:spacing w:after="280"/></w:pPr><w:rPr><w:b/><w:bCs/><w:color w:val="111114"/><w:sz w:val="48"/><w:szCs w:val="48"/></w:rPr></w:style>
        <w:style w:type="paragraph" w:styleId="Heading1"><w:name w:val="heading 1"/><w:basedOn w:val="Normal"/><w:pPr><w:keepNext/><w:spacing w:before="320" w:after="120"/><w:outlineLvl w:val="0"/></w:pPr><w:rPr><w:b/><w:bCs/><w:color w:val="1F4FB8"/><w:sz w:val="34"/><w:szCs w:val="34"/></w:rPr></w:style>
        <w:style w:type="paragraph" w:styleId="Heading2"><w:name w:val="heading 2"/><w:basedOn w:val="Normal"/><w:pPr><w:keepNext/><w:spacing w:before="260" w:after="100"/><w:outlineLvl w:val="1"/></w:pPr><w:rPr><w:b/><w:bCs/><w:color w:val="111114"/><w:sz w:val="28"/><w:szCs w:val="28"/></w:rPr></w:style>
        <w:style w:type="paragraph" w:styleId="Heading3"><w:name w:val="heading 3"/><w:basedOn w:val="Normal"/><w:pPr><w:keepNext/><w:spacing w:before="200" w:after="80"/><w:outlineLvl w:val="2"/></w:pPr><w:rPr><w:b/><w:bCs/><w:color w:val="333338"/><w:sz w:val="24"/><w:szCs w:val="24"/></w:rPr></w:style>
        </w:styles>
        """;
        Package(new[]
        {
            ("[Content_Types].xml", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/><Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/><Override PartName=\"/word/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml\"/></Types>"),
            ("_rels/.rels", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/></Relationships>"),
            ("word/_rels/document.xml.rels", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/></Relationships>"),
            ("word/document.xml", document),
            ("word/styles.xml", styles),
        }, outputPath);
    }

    // MARK: Excel

    public static List<List<string>> ParseCsv(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;
        text = text.Replace("\r\n", "\n");
        var firstLine = text.Split('\n').FirstOrDefault() ?? "";
        var delimiter = firstLine.Count(character => character == '\t') > firstLine.Count(character => character == ',') ? '\t' : ',';
        for (var index = 0; index < text.Length; index++)
        {
            var character = text[index];
            if (inQuotes)
            {
                if (character == '"')
                {
                    if (index + 1 < text.Length && text[index + 1] == '"') { field.Append('"'); index++; } else { inQuotes = false; }
                }
                else { field.Append(character); }
            }
            else if (character == '"') { inQuotes = true; }
            else if (character == delimiter) { row.Add(field.ToString()); field.Clear(); }
            else if (character == '\n') { row.Add(field.ToString()); rows.Add(row); row = new List<string>(); field.Clear(); }
            else { field.Append(character); }
        }
        if (field.Length > 0 || row.Count > 0) { row.Add(field.ToString()); rows.Add(row); }
        return rows.Where(item => !item.All(cell => cell.Trim().Length == 0)).ToList();
    }

    public static string ColumnName(int index)
    {
        var name = "";
        for (var value = index + 1; value > 0; value = (value - 1) / 26) { name = (char)('A' + (value - 1) % 26) + name; }
        return name;
    }

    public static void WriteXlsx(string csv, string sheetName, string outputPath)
    {
        var rows = ParseCsv(csv);
        if (rows.Count == 0) { throw new InvalidOperationException("No rows in the CSV."); }
        var columns = rows.Max(row => row.Count);
        var widths = Enumerable.Repeat(8, columns).ToArray();
        var sheetRows = new StringBuilder();
        for (var rowIndex = 0; rowIndex < rows.Count; rowIndex++)
        {
            sheetRows.Append($"<row r=\"{rowIndex + 1}\">");
            for (var columnIndex = 0; columnIndex < rows[rowIndex].Count; columnIndex++)
            {
                var value = rows[rowIndex][columnIndex].Trim();
                widths[columnIndex] = Math.Min(60, Math.Max(widths[columnIndex], value.Length + 2));
                var reference = $"{ColumnName(columnIndex)}{rowIndex + 1}";
                var style = rowIndex == 0 ? " s=\"1\"" : "";
                if (value.StartsWith('=')) { sheetRows.Append($"<c r=\"{reference}\"{style}><f>{Xml(value[1..])}</f></c>"); }
                else if (rowIndex > 0 && value.Length > 0 && double.TryParse(value.Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                {
                    sheetRows.Append($"<c r=\"{reference}\"{style}><v>{number.ToString(CultureInfo.InvariantCulture)}</v></c>");
                }
                else if (value.Length > 0) { sheetRows.Append($"<c r=\"{reference}\" t=\"inlineStr\"{style}><is><t xml:space=\"preserve\">{Xml(value)}</t></is></c>"); }
            }
            sheetRows.Append("</row>");
        }
        var rtl = rows.SelectMany(row => row).Any(IsRightToLeft);
        var cols = string.Concat(widths.Select((width, index) => $"<col min=\"{index + 1}\" max=\"{index + 1}\" width=\"{width}\" customWidth=\"1\"/>"));
        var safeSheet = new string(sheetName.Where(character => !"[]:*?/\\".Contains(character)).ToArray());
        if (safeSheet.Length > 31) { safeSheet = safeSheet[..31]; }
        if (safeSheet.Length == 0) { safeSheet = "Sheet1"; }
        Package(new[]
        {
            ("[Content_Types].xml", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/><Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/><Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/><Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/></Types>"),
            ("_rels/.rels", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>"),
            ("xl/workbook.xml", $"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"{Xml(safeSheet)}\" sheetId=\"1\" r:id=\"rId1\"/></sheets><calcPr calcId=\"191029\" fullCalcOnLoad=\"1\"/></workbook>"),
            ("xl/_rels/workbook.xml.rels", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/><Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/></Relationships>"),
            ("xl/styles.xml", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><fonts count=\"2\"><font><sz val=\"11\"/><name val=\"Calibri\"/></font><font><b/><sz val=\"11\"/><name val=\"Calibri\"/></font></fonts><fills count=\"3\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill><fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFEEF2FB\"/><bgColor indexed=\"64\"/></patternFill></fill></fills><borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders><cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs><cellXfs count=\"2\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/><xf numFmtId=\"0\" fontId=\"1\" fillId=\"2\" borderId=\"0\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\"/></cellXfs></styleSheet>"),
            ("xl/worksheets/sheet1.xml", $"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetViews><sheetView workbookViewId=\"0\"{(rtl ? " rightToLeft=\"1\"" : "")}><pane ySplit=\"1\" topLeftCell=\"A2\" activePane=\"bottomLeft\" state=\"frozen\"/></sheetView></sheetViews><cols>{cols}</cols><sheetData>{sheetRows}</sheetData></worksheet>"),
        }, outputPath);
    }

    // MARK: PowerPoint

    public static void WritePptx(string slidesText, string outputPath)
    {
        var slides = new List<(string Title, List<string> Lines)>();
        foreach (var chunk in slidesText.Replace("\r", "").Split("\n---"))
        {
            var title = "";
            var lines = new List<string>();
            foreach (var raw in chunk.Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line == "---") { continue; }
                if (title.Length == 0 && line.StartsWith('#')) { title = line.Trim('#', ' '); continue; }
                lines.Add(line.StartsWith("- ") || line.StartsWith("* ") ? line[2..] : line);
            }
            if (title.Length > 0 || lines.Count > 0)
            {
                slides.Add(title.Length > 0 ? (title, lines) : (lines[0], lines.Skip(1).ToList()));
            }
        }
        if (slides.Count == 0) { throw new InvalidOperationException("No slides found."); }

        const string ns = "xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" xmlns:p=\"http://schemas.openxmlformats.org/presentationml/2006/main\"";
        const string groupProperties = "<p:nvGrpSpPr><p:cNvPr id=\"1\" name=\"\"/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"0\" cy=\"0\"/><a:chOff x=\"0\" y=\"0\"/><a:chExt cx=\"0\" cy=\"0\"/></a:xfrm></p:grpSpPr>";
        static string TextBox(int id, string name, int x, int y, int width, int height, IEnumerable<(string Text, int Size, bool Bold, string Color)> paragraphs)
        {
            var body = string.Concat(paragraphs.Select(paragraph =>
            {
                var rtl = IsRightToLeft(paragraph.Text);
                var runs = string.Concat(BoldRuns(paragraph.Text).Select(run =>
                    $"<a:r><a:rPr lang=\"{(rtl ? "fa-IR" : "en-US")}\" sz=\"{paragraph.Size}\" b=\"{(paragraph.Bold || run.Bold ? 1 : 0)}\" dirty=\"0\"><a:solidFill><a:srgbClr val=\"{paragraph.Color}\"/></a:solidFill><a:latin typeface=\"Calibri\"/><a:cs typeface=\"Tahoma\"/></a:rPr><a:t>{Xml(run.Text)}</a:t></a:r>"));
                return $"<a:p><a:pPr{(rtl ? " algn=\"r\" rtl=\"1\"" : "")}><a:spcAft><a:spcPts val=\"900\"/></a:spcAft></a:pPr>{runs}</a:p>";
            }));
            return $"<p:sp><p:nvSpPr><p:cNvPr id=\"{id}\" name=\"{name}\"/><p:cNvSpPr txBox=\"1\"/><p:nvPr/></p:nvSpPr><p:spPr><a:xfrm><a:off x=\"{x}\" y=\"{y}\"/><a:ext cx=\"{width}\" cy=\"{height}\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom><a:noFill/></p:spPr><p:txBody><a:bodyPr wrap=\"square\" rtlCol=\"0\"><a:normAutofit/></a:bodyPr><a:lstStyle/>{body}</p:txBody></p:sp>";
        }
        const string accentBar = "<p:sp><p:nvSpPr><p:cNvPr id=\"2\" name=\"Accent\"/><p:cNvSpPr/><p:nvPr/></p:nvSpPr><p:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"12192000\" cy=\"120000\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom><a:solidFill><a:srgbClr val=\"3380FF\"/></a:solidFill><a:ln><a:noFill/></a:ln></p:spPr></p:sp>";
        const string relationshipsHeader = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">";

        var slideFiles = new List<(string, string)>();
        var slideOverrides = new StringBuilder();
        var slideIds = new StringBuilder();
        var presentationRelationships = new StringBuilder();
        for (var index = 0; index < slides.Count; index++)
        {
            var number = index + 1;
            var (title, lines) = slides[index];
            var isCover = index == 0 && lines.Count <= 1;
            var content = isCover
                ? accentBar + TextBox(3, "Title", 900000, 2300000, 10400000, 1400000, new[] { (title, 5400, true, "111114") })
                  + (lines.Count > 0 ? TextBox(4, "Subtitle", 900000, 3800000, 10400000, 900000, new[] { (lines[0], 2400, false, "5A5A63") }) : "")
                : accentBar + TextBox(3, "Title", 700000, 450000, 10800000, 1000000, new[] { (title, 3600, true, "111114") })
                  + TextBox(4, "Body", 700000, 1600000, 10800000, 4800000, lines.Select(line => ("•  " + line, 2200, false, "2A2A30")));
            slideFiles.Add(($"ppt/slides/slide{number}.xml", $"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><p:sld {ns}><p:cSld><p:spTree>{groupProperties}{content}</p:spTree></p:cSld><p:clrMapOvr><a:masterClrMapping/></p:clrMapOvr></p:sld>"));
            slideFiles.Add(($"ppt/slides/_rels/slide{number}.xml.rels", relationshipsHeader + "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/slideLayout\" Target=\"../slideLayouts/slideLayout1.xml\"/></Relationships>"));
            slideOverrides.Append($"<Override PartName=\"/ppt/slides/slide{number}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.presentationml.slide+xml\"/>");
            slideIds.Append($"<p:sldId id=\"{255 + number}\" r:id=\"rId{number + 2}\"/>");
            presentationRelationships.Append($"<Relationship Id=\"rId{number + 2}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/slide\" Target=\"slides/slide{number}.xml\"/>");
        }

        var colors = new[] { ("dk1", "000000"), ("lt1", "FFFFFF"), ("dk2", "111114"), ("lt2", "EEF2FB"), ("accent1", "3380FF"), ("accent2", "22C55E"), ("accent3", "F5B400"), ("accent4", "FF3B4E"), ("accent5", "A855F7"), ("accent6", "14B8A6"), ("hlink", "3380FF"), ("folHlink", "A855F7") };
        const string fill = "<a:solidFill><a:schemeClr val=\"phClr\"/></a:solidFill>";
        const string lineStyle = "<a:ln w=\"9525\"><a:solidFill><a:schemeClr val=\"phClr\"/></a:solidFill></a:ln>";
        var theme = $"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><a:theme xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" name=\"Brains\"><a:themeElements><a:clrScheme name=\"Brains\">{string.Concat(colors.Select(color => $"<a:{color.Item1}><a:srgbClr val=\"{color.Item2}\"/></a:{color.Item1}>"))}</a:clrScheme><a:fontScheme name=\"Brains\"><a:majorFont><a:latin typeface=\"Calibri\"/><a:ea typeface=\"\"/><a:cs typeface=\"\"/></a:majorFont><a:minorFont><a:latin typeface=\"Calibri\"/><a:ea typeface=\"\"/><a:cs typeface=\"\"/></a:minorFont></a:fontScheme><a:fmtScheme name=\"Brains\"><a:fillStyleLst>{fill}{fill}{fill}</a:fillStyleLst><a:lnStyleLst>{lineStyle}{lineStyle}{lineStyle}</a:lnStyleLst><a:effectStyleLst><a:effectStyle><a:effectLst/></a:effectStyle><a:effectStyle><a:effectLst/></a:effectStyle><a:effectStyle><a:effectLst/></a:effectStyle></a:effectStyleLst><a:bgFillStyleLst>{fill}{fill}{fill}</a:bgFillStyleLst></a:fmtScheme></a:themeElements><a:objectDefaults/><a:extraClrSchemeLst/></a:theme>";
        const string colorMap = "<p:clrMap bg1=\"lt1\" tx1=\"dk1\" bg2=\"lt2\" tx2=\"dk2\" accent1=\"accent1\" accent2=\"accent2\" accent3=\"accent3\" accent4=\"accent4\" accent5=\"accent5\" accent6=\"accent6\" hlink=\"hlink\" folHlink=\"folHlink\"/>";
        var files = new List<(string, string)>
        {
            ("[Content_Types].xml", $"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/><Override PartName=\"/ppt/presentation.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.presentationml.presentation.main+xml\"/><Override PartName=\"/ppt/slideMasters/slideMaster1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.presentationml.slideMaster+xml\"/><Override PartName=\"/ppt/slideLayouts/slideLayout1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.presentationml.slideLayout+xml\"/><Override PartName=\"/ppt/theme/theme1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.theme+xml\"/>{slideOverrides}</Types>"),
            ("_rels/.rels", relationshipsHeader + "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"ppt/presentation.xml\"/></Relationships>"),
            ("ppt/presentation.xml", $"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><p:presentation {ns} saveSubsetFonts=\"1\"><p:sldMasterIdLst><p:sldMasterId id=\"2147483648\" r:id=\"rId1\"/></p:sldMasterIdLst><p:sldIdLst>{slideIds}</p:sldIdLst><p:sldSz cx=\"12192000\" cy=\"6858000\"/><p:notesSz cx=\"6858000\" cy=\"9144000\"/></p:presentation>"),
            ("ppt/_rels/presentation.xml.rels", relationshipsHeader + $"<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/slideMaster\" Target=\"slideMasters/slideMaster1.xml\"/><Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/theme\" Target=\"theme/theme1.xml\"/>{presentationRelationships}</Relationships>"),
            ("ppt/slideMasters/slideMaster1.xml", $"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><p:sldMaster {ns}><p:cSld><p:bg><p:bgPr><a:solidFill><a:srgbClr val=\"FFFFFF\"/></a:solidFill><a:effectLst/></p:bgPr></p:bg><p:spTree>{groupProperties}</p:spTree></p:cSld>{colorMap}<p:sldLayoutIdLst><p:sldLayoutId id=\"2147483649\" r:id=\"rId1\"/></p:sldLayoutIdLst></p:sldMaster>"),
            ("ppt/slideMasters/_rels/slideMaster1.xml.rels", relationshipsHeader + "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/slideLayout\" Target=\"../slideLayouts/slideLayout1.xml\"/><Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/theme\" Target=\"../theme/theme1.xml\"/></Relationships>"),
            ("ppt/slideLayouts/slideLayout1.xml", $"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><p:sldLayout {ns} type=\"blank\" preserve=\"1\"><p:cSld name=\"Blank\"><p:spTree>{groupProperties}</p:spTree></p:cSld><p:clrMapOvr><a:masterClrMapping/></p:clrMapOvr></p:sldLayout>"),
            ("ppt/slideLayouts/_rels/slideLayout1.xml.rels", relationshipsHeader + "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/slideMaster\" Target=\"../slideMasters/slideMaster1.xml\"/></Relationships>"),
            ("ppt/theme/theme1.xml", theme),
        };
        files.AddRange(slideFiles);
        Package(files, outputPath);
    }

    // MARK: HTML

    public static string Html(string markdown, string title)
    {
        static string Inline(string text) => string.Concat(BoldRuns(text).Select(run => run.Bold ? $"<strong>{Xml(run.Text)}</strong>" : Xml(run.Text)));
        var body = new StringBuilder(title.Length > 0 ? $"<h1 dir=\"auto\">{Inline(title)}</h1>" : "");
        var openList = "";
        void CloseList()
        {
            if (openList.Length > 0) { body.Append($"</{openList}>"); openList = ""; }
        }
        var offset = title.Length > 0 ? 1 : 0;
        foreach (var block in Blocks(markdown))
        {
            switch (block)
            {
                case Bullet bullet:
                    if (openList != "ul") { CloseList(); body.Append("<ul>"); openList = "ul"; }
                    body.Append($"<li dir=\"auto\">{Inline(bullet.Text)}</li>");
                    break;
                case Numbered numbered:
                    if (openList != "ol") { CloseList(); body.Append("<ol>"); openList = "ol"; }
                    body.Append($"<li dir=\"auto\">{Inline(numbered.Text)}</li>");
                    break;
                case Heading heading:
                    CloseList();
                    var level = Math.Min(heading.Level + offset, 4);
                    body.Append($"<h{level} dir=\"auto\">{Inline(heading.Text)}</h{level}>");
                    break;
                case Paragraph paragraph: CloseList(); body.Append($"<p dir=\"auto\">{Inline(paragraph.Text)}</p>"); break;
                case Rule: CloseList(); body.Append("<hr>"); break;
                case Table table:
                    CloseList();
                    body.Append("<table dir=\"auto\">");
                    for (var index = 0; index < table.Rows.Count; index++)
                    {
                        body.Append("<tr>").Append(string.Concat(table.Rows[index].Select(cell => index == 0 ? $"<th>{Inline(cell)}</th>" : $"<td>{Inline(cell)}</td>"))).Append("</tr>");
                    }
                    body.Append("</table>");
                    break;
            }
        }
        CloseList();
        return $$"""
        <!doctype html><html><head><meta charset="utf-8"><title>{{Xml(title.Length > 0 ? title : "Brains")}}</title>
        <style>body{font:15px/1.6 "Segoe UI",Tahoma,-apple-system,sans-serif;color:#1a1a1f;max-width:820px;margin:40px auto;padding:0 24px}
        h1{font-size:30px;margin:0 0 18px}h2{font-size:22px;color:#1F4FB8;margin:28px 0 8px}h3{font-size:18px;margin:22px 0 6px}
        table{border-collapse:collapse;width:100%;margin:14px 0}th,td{border:1px solid #d6d8de;padding:7px 10px;text-align:start}th{background:#eef2fb}
        hr{border:0;border-top:1px solid #ddd;margin:24px 0}</style></head><body>{{body}}</body></html>
        """;
    }
}
