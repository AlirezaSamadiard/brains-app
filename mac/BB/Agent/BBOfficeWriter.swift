//
//  BBOfficeWriter.swift
//  BB
//
//  Makes real documents for the agent without any extra library:
//  Word (.docx), Excel (.xlsx) and PowerPoint (.pptx) are written as
//  Office Open XML and zipped with /usr/bin/zip; PDF is laid out with
//  Core Text from Markdown; charts are drawn with Core Graphics.
//  Persian (right-to-left) text is marked as such in every format.
//

import AppKit
import CoreText
import Foundation

enum BBOfficeWriter {
    // MARK: - Shared

    static func xml(_ text: String) -> String {
        text.replacingOccurrences(of: "&", with: "&amp;").replacingOccurrences(of: "<", with: "&lt;")
            .replacingOccurrences(of: ">", with: "&gt;").replacingOccurrences(of: "\"", with: "&quot;")
    }

    static func isRightToLeft(_ text: String) -> Bool {
        text.unicodeScalars.contains { (0x0590...0x08FF).contains($0.value) || (0xFB1D...0xFEFF).contains($0.value) }
    }

    /// "a **b** c" → [("a ", false), ("b", true), (" c", false)]
    static func boldRuns(_ text: String) -> [(String, Bool)] {
        let parts = text.components(separatedBy: "**")
        return parts.enumerated().compactMap { index, part in part.isEmpty ? nil : (part, index % 2 == 1) }
    }

    /// Writes the files into a temp folder and zips them (first file first).
    private static func zipPackage(_ files: [(path: String, content: String)], to url: URL) throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("bb-office-\(UUID().uuidString)", isDirectory: true)
        defer { try? FileManager.default.removeItem(at: folder) }
        for file in files {
            let fileURL = folder.appendingPathComponent(file.path)
            try FileManager.default.createDirectory(at: fileURL.deletingLastPathComponent(), withIntermediateDirectories: true)
            try file.content.write(to: fileURL, atomically: true, encoding: .utf8)
        }
        try? FileManager.default.removeItem(at: url)
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/usr/bin/zip")
        process.currentDirectoryURL = folder
        process.arguments = ["-X", "-q", "-r", url.path] + files.map(\.path)
        process.standardOutput = FileHandle.nullDevice
        process.standardError = FileHandle.nullDevice
        try process.run()
        process.waitUntilExit()
        guard process.terminationStatus == 0 else {
            throw NSError(domain: "BBOfficeWriter", code: 1, userInfo: [NSLocalizedDescriptionKey: "Couldn't package the document."])
        }
    }

    // MARK: - Markdown blocks

    enum Block {
        case heading(Int, String)
        case bullet(String)
        case numbered(String, String)
        case paragraph(String)
        case table([[String]])
        case rule
    }

    static func blocks(_ markdown: String) -> [Block] {
        var result: [Block] = []
        var tableRows: [[String]] = []
        func flushTable() {
            if !tableRows.isEmpty { result.append(.table(tableRows)); tableRows = [] }
        }
        for rawLine in markdown.replacingOccurrences(of: "\r", with: "").components(separatedBy: "\n") {
            let line = rawLine.trimmingCharacters(in: .whitespaces)
            if line.hasPrefix("|") {
                let cells = line.trimmingCharacters(in: CharacterSet(charactersIn: "|")).components(separatedBy: "|").map { $0.trimmingCharacters(in: .whitespaces) }
                if cells.allSatisfy({ $0.allSatisfy { "-: ".contains($0) } }) { continue } // |---|---|
                tableRows.append(cells)
                continue
            }
            flushTable()
            if line.isEmpty { continue }
            if line == "---" || line == "***" { result.append(.rule); continue }
            if let match = line.range(of: #"^#{1,6} "#, options: .regularExpression) {
                result.append(.heading(line[match].filter { $0 == "#" }.count, String(line[match.upperBound...])))
            } else if line.hasPrefix("- ") || line.hasPrefix("* ") || line.hasPrefix("• ") {
                result.append(.bullet(String(line.dropFirst(2))))
            } else if let match = line.range(of: #"^\d+[.)] "#, options: .regularExpression) {
                result.append(.numbered(String(line[match]).trimmingCharacters(in: .whitespaces), String(line[match.upperBound...])))
            } else {
                result.append(.paragraph(line))
            }
        }
        flushTable()
        return result
    }

    // MARK: - Word

    static func writeDocx(markdown: String, title: String, to url: URL) throws {
        func runs(_ text: String, size: Int? = nil, bold: Bool = false) -> String {
            let rtl = isRightToLeft(text)
            return boldRuns(text).map { part, isBold in
                var properties = ""
                if bold || isBold { properties += "<w:b/><w:bCs/>" }
                if let size { properties += "<w:sz w:val=\"\(size)\"/><w:szCs w:val=\"\(size)\"/>" }
                if rtl { properties += "<w:rtl/>" }
                return "<w:r>\(properties.isEmpty ? "" : "<w:rPr>\(properties)</w:rPr>")<w:t xml:space=\"preserve\">\(xml(part))</w:t></w:r>"
            }.joined()
        }
        func paragraph(_ text: String, style: String? = nil, indent: Int = 0, size: Int? = nil, bold: Bool = false) -> String {
            var properties = ""
            if let style { properties += "<w:pStyle w:val=\"\(style)\"/>" }
            if isRightToLeft(text) { properties += "<w:bidi/>" }
            if indent > 0 { properties += "<w:ind w:start=\"\(indent)\" w:hanging=\"280\"/>" }
            return "<w:p>\(properties.isEmpty ? "" : "<w:pPr>\(properties)</w:pPr>")\(runs(text, size: size, bold: bold))</w:p>"
        }
        var body = ""
        if !title.isEmpty { body += paragraph(title, style: "Title") }
        for block in blocks(markdown) {
            switch block {
            case .heading(let level, let text): body += paragraph(text, style: "Heading\(min(level, 3))")
            case .bullet(let text): body += paragraph("•  " + text, indent: 560)
            case .numbered(let number, let text): body += paragraph(number + "  " + text, indent: 560)
            case .paragraph(let text): body += paragraph(text)
            case .rule: body += "<w:p><w:pPr><w:pBdr><w:bottom w:val=\"single\" w:sz=\"6\" w:space=\"1\" w:color=\"CCCCCC\"/></w:pBdr></w:pPr></w:p>"
            case .table(let rows):
                let columns = rows.map(\.count).max() ?? 1
                let border = "<w:top w:val=\"single\" w:sz=\"4\" w:color=\"D0D0D5\"/><w:start w:val=\"single\" w:sz=\"4\" w:color=\"D0D0D5\"/><w:bottom w:val=\"single\" w:sz=\"4\" w:color=\"D0D0D5\"/><w:end w:val=\"single\" w:sz=\"4\" w:color=\"D0D0D5\"/><w:insideH w:val=\"single\" w:sz=\"4\" w:color=\"D0D0D5\"/><w:insideV w:val=\"single\" w:sz=\"4\" w:color=\"D0D0D5\"/>"
                body += "<w:tbl><w:tblPr><w:tblW w:w=\"5000\" w:type=\"pct\"/><w:tblBorders>\(border)</w:tblBorders>\(rows.contains(where: { $0.contains(where: isRightToLeft) }) ? "<w:bidiVisual/>" : "")</w:tblPr><w:tblGrid>"
                body += String(repeating: "<w:gridCol/>", count: columns) + "</w:tblGrid>"
                for (rowIndex, row) in rows.enumerated() {
                    body += "<w:tr>"
                    for column in 0..<columns {
                        let cell = column < row.count ? row[column] : ""
                        let shade = rowIndex == 0 ? "<w:shd w:val=\"clear\" w:color=\"auto\" w:fill=\"EEF2FB\"/>" : ""
                        body += "<w:tc><w:tcPr>\(shade)</w:tcPr>\(paragraph(cell, bold: rowIndex == 0))</w:tc>"
                    }
                    body += "</w:tr>"
                }
                body += "</w:tbl>" + paragraph("")
            }
        }
        let document = """
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><w:body>\(body)<w:sectPr><w:pgSz w:w="11906" w:h="16838"/><w:pgMar w:top="1300" w:right="1300" w:bottom="1300" w:left="1300" w:header="708" w:footer="708" w:gutter="0"/></w:sectPr></w:body></w:document>
        """
        let styles = """
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <w:styles xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
        <w:docDefaults><w:rPrDefault><w:rPr><w:rFonts w:ascii="Calibri" w:hAnsi="Calibri" w:cs="Tahoma" w:eastAsia="Calibri"/><w:sz w:val="22"/><w:szCs w:val="22"/></w:rPr></w:rPrDefault><w:pPrDefault><w:pPr><w:spacing w:after="140" w:line="300" w:lineRule="auto"/></w:pPr></w:pPrDefault></w:docDefaults>
        <w:style w:type="paragraph" w:default="1" w:styleId="Normal"><w:name w:val="Normal"/></w:style>
        <w:style w:type="paragraph" w:styleId="Title"><w:name w:val="Title"/><w:basedOn w:val="Normal"/><w:pPr><w:spacing w:after="280"/></w:pPr><w:rPr><w:b/><w:bCs/><w:color w:val="111114"/><w:sz w:val="48"/><w:szCs w:val="48"/></w:rPr></w:style>
        <w:style w:type="paragraph" w:styleId="Heading1"><w:name w:val="heading 1"/><w:basedOn w:val="Normal"/><w:pPr><w:keepNext/><w:spacing w:before="320" w:after="120"/><w:outlineLvl w:val="0"/></w:pPr><w:rPr><w:b/><w:bCs/><w:color w:val="1F4FB8"/><w:sz w:val="34"/><w:szCs w:val="34"/></w:rPr></w:style>
        <w:style w:type="paragraph" w:styleId="Heading2"><w:name w:val="heading 2"/><w:basedOn w:val="Normal"/><w:pPr><w:keepNext/><w:spacing w:before="260" w:after="100"/><w:outlineLvl w:val="1"/></w:pPr><w:rPr><w:b/><w:bCs/><w:color w:val="111114"/><w:sz w:val="28"/><w:szCs w:val="28"/></w:rPr></w:style>
        <w:style w:type="paragraph" w:styleId="Heading3"><w:name w:val="heading 3"/><w:basedOn w:val="Normal"/><w:pPr><w:keepNext/><w:spacing w:before="200" w:after="80"/><w:outlineLvl w:val="2"/></w:pPr><w:rPr><w:b/><w:bCs/><w:color w:val="333338"/><w:sz w:val="24"/><w:szCs w:val="24"/></w:rPr></w:style>
        </w:styles>
        """
        try zipPackage([
            ("[Content_Types].xml", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/><Override PartName="/word/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml"/></Types>
            """),
            ("_rels/.rels", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/></Relationships>
            """),
            ("word/_rels/document.xml.rels", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/></Relationships>
            """),
            ("word/document.xml", document),
            ("word/styles.xml", styles),
        ], to: url)
    }

    // MARK: - Excel

    static func parseCSV(_ text: String) -> [[String]] {
        var rows: [[String]] = [], row: [String] = [], field = "", inQuotes = false
        let characters = Array(text.replacingOccurrences(of: "\r\n", with: "\n"))
        let delimiter: Character = (text.split(separator: "\n").first.map { $0.filter { $0 == "\t" }.count > $0.filter { $0 == "," }.count } ?? false) ? "\t" : ","
        var index = 0
        while index < characters.count {
            let character = characters[index]
            if inQuotes {
                if character == "\"" {
                    if index + 1 < characters.count, characters[index + 1] == "\"" { field.append("\""); index += 1 } else { inQuotes = false }
                } else { field.append(character) }
            } else if character == "\"" { inQuotes = true }
            else if character == delimiter { row.append(field); field = "" }
            else if character == "\n" { row.append(field); rows.append(row); row = []; field = "" }
            else { field.append(character) }
            index += 1
        }
        if !field.isEmpty || !row.isEmpty { row.append(field); rows.append(row) }
        return rows.filter { !$0.allSatisfy { $0.trimmingCharacters(in: .whitespaces).isEmpty } }
    }

    static func columnName(_ index: Int) -> String {
        var name = "", value = index + 1
        while value > 0 { let remainder = (value - 1) % 26; name = String(UnicodeScalar(65 + remainder)!) + name; value = (value - 1) / 26 }
        return name
    }

    static func writeXlsx(csv: String, sheetName: String, to url: URL) throws {
        let rows = parseCSV(csv)
        guard !rows.isEmpty else { throw NSError(domain: "BBOfficeWriter", code: 2, userInfo: [NSLocalizedDescriptionKey: "No rows in the CSV."]) }
        let columns = rows.map(\.count).max() ?? 1
        var widths = Array(repeating: 8, count: columns)
        var sheetRows = ""
        for (rowIndex, row) in rows.enumerated() {
            sheetRows += "<row r=\"\(rowIndex + 1)\">"
            for (columnIndex, raw) in row.enumerated() {
                let value = raw.trimmingCharacters(in: .whitespaces)
                widths[columnIndex] = min(60, max(widths[columnIndex], value.count + 2))
                let reference = "\(columnName(columnIndex))\(rowIndex + 1)"
                let style = rowIndex == 0 ? " s=\"1\"" : ""
                if value.hasPrefix("=") {
                    sheetRows += "<c r=\"\(reference)\"\(style)><f>\(xml(String(value.dropFirst())))</f></c>"
                } else if rowIndex > 0, let number = Double(value.replacingOccurrences(of: ",", with: "")), !value.isEmpty {
                    sheetRows += "<c r=\"\(reference)\"\(style)><v>\(number)</v></c>"
                } else if !value.isEmpty {
                    sheetRows += "<c r=\"\(reference)\" t=\"inlineStr\"\(style)><is><t xml:space=\"preserve\">\(xml(value))</t></is></c>"
                }
            }
            sheetRows += "</row>"
        }
        let rtl = rows.flatMap { $0 }.contains(where: isRightToLeft)
        let cols = widths.enumerated().map { "<col min=\"\($0.offset + 1)\" max=\"\($0.offset + 1)\" width=\"\($0.element)\" customWidth=\"1\"/>" }.joined()
        let safeSheet = String(sheetName.components(separatedBy: CharacterSet(charactersIn: "[]:*?/\\")).joined().prefix(31))
        try zipPackage([
            ("[Content_Types].xml", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/><Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/></Types>
            """),
            ("_rels/.rels", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/></Relationships>
            """),
            ("xl/workbook.xml", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets><sheet name="\(xml(safeSheet.isEmpty ? "Sheet1" : safeSheet))" sheetId="1" r:id="rId1"/></sheets><calcPr calcId="191029" fullCalcOnLoad="1"/></workbook>
            """),
            ("xl/_rels/workbook.xml.rels", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/><Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/></Relationships>
            """),
            ("xl/styles.xml", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><fonts count="2"><font><sz val="11"/><name val="Calibri"/></font><font><b/><sz val="11"/><name val="Calibri"/></font></fonts><fills count="3"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill><fill><patternFill patternType="solid"><fgColor rgb="FFEEF2FB"/><bgColor indexed="64"/></patternFill></fill></fills><borders count="1"><border><left/><right/><top/><bottom/><diagonal/></border></borders><cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs><cellXfs count="2"><xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/><xf numFmtId="0" fontId="1" fillId="2" borderId="0" xfId="0" applyFont="1" applyFill="1"/></cellXfs></styleSheet>
            """),
            ("xl/worksheets/sheet1.xml", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetViews><sheetView workbookViewId="0"\(rtl ? " rightToLeft=\"1\"" : "")><pane ySplit="1" topLeftCell="A2" activePane="bottomLeft" state="frozen"/></sheetView></sheetViews><cols>\(cols)</cols><sheetData>\(sheetRows)</sheetData></worksheet>
            """),
        ], to: url)
    }

    // MARK: - PowerPoint

    static func writePptx(slidesText: String, to url: URL) throws {
        // Slides are separated by a line with --- ; each starts with "# Title".
        var slides: [(title: String, lines: [String])] = []
        for chunk in slidesText.replacingOccurrences(of: "\r", with: "").components(separatedBy: "\n---") {
            var title = "", lines: [String] = []
            for raw in chunk.components(separatedBy: "\n") {
                let line = raw.trimmingCharacters(in: .whitespaces)
                if line.isEmpty || line == "---" { continue }
                if title.isEmpty, line.hasPrefix("#") { title = line.trimmingCharacters(in: CharacterSet(charactersIn: "# ")); continue }
                lines.append(line.hasPrefix("- ") || line.hasPrefix("* ") ? String(line.dropFirst(2)) : line)
            }
            if !title.isEmpty || !lines.isEmpty { slides.append((title.isEmpty ? (lines.first ?? "") : title, title.isEmpty ? Array(lines.dropFirst()) : lines)) }
        }
        guard !slides.isEmpty else { throw NSError(domain: "BBOfficeWriter", code: 3, userInfo: [NSLocalizedDescriptionKey: "No slides found."]) }

        let ns = "xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" xmlns:p=\"http://schemas.openxmlformats.org/presentationml/2006/main\""
        let groupProperties = "<p:nvGrpSpPr><p:cNvPr id=\"1\" name=\"\"/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"0\" cy=\"0\"/><a:chOff x=\"0\" y=\"0\"/><a:chExt cx=\"0\" cy=\"0\"/></a:xfrm></p:grpSpPr>"
        func textBox(id: Int, name: String, x: Int, y: Int, width: Int, height: Int, paragraphs: [(String, Int, Bool, String)]) -> String {
            let body = paragraphs.map { text, size, bold, color -> String in
                let rtl = isRightToLeft(text)
                return "<a:p><a:pPr\(rtl ? " algn=\"r\" rtl=\"1\"" : "")><a:spcAft><a:spcPts val=\"900\"/></a:spcAft></a:pPr>" + boldRuns(text).map { part, isBold in
                    "<a:r><a:rPr lang=\"\(rtl ? "fa-IR" : "en-US")\" sz=\"\(size)\" b=\"\(bold || isBold ? 1 : 0)\" dirty=\"0\"><a:solidFill><a:srgbClr val=\"\(color)\"/></a:solidFill><a:latin typeface=\"Calibri\"/><a:cs typeface=\"Tahoma\"/></a:rPr><a:t>\(xml(part))</a:t></a:r>"
                }.joined() + "</a:p>"
            }.joined()
            return "<p:sp><p:nvSpPr><p:cNvPr id=\"\(id)\" name=\"\(name)\"/><p:cNvSpPr txBox=\"1\"/><p:nvPr/></p:nvSpPr><p:spPr><a:xfrm><a:off x=\"\(x)\" y=\"\(y)\"/><a:ext cx=\"\(width)\" cy=\"\(height)\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom><a:noFill/></p:spPr><p:txBody><a:bodyPr wrap=\"square\" rtlCol=\"0\"><a:normAutofit/></a:bodyPr><a:lstStyle/>\(body)</p:txBody></p:sp>"
        }
        let accentBar = "<p:sp><p:nvSpPr><p:cNvPr id=\"2\" name=\"Accent\"/><p:cNvSpPr/><p:nvPr/></p:nvSpPr><p:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"12192000\" cy=\"120000\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom><a:solidFill><a:srgbClr val=\"3380FF\"/></a:solidFill><a:ln><a:noFill/></a:ln></p:spPr></p:sp>"

        var files: [(String, String)] = []
        var slideOverrides = "", slideIDs = "", presentationRels = ""
        for (index, slide) in slides.enumerated() {
            let number = index + 1
            let isCover = index == 0 && slide.lines.count <= 1
            let content: String
            if isCover {
                content = accentBar
                    + textBox(id: 3, name: "Title", x: 900000, y: 2300000, width: 10400000, height: 1400000, paragraphs: [(slide.title, 5400, true, "111114")])
                    + (slide.lines.first.map { textBox(id: 4, name: "Subtitle", x: 900000, y: 3800000, width: 10400000, height: 900000, paragraphs: [($0, 2400, false, "5A5A63")]) } ?? "")
            } else {
                content = accentBar
                    + textBox(id: 3, name: "Title", x: 700000, y: 450000, width: 10800000, height: 1000000, paragraphs: [(slide.title, 3600, true, "111114")])
                    + textBox(id: 4, name: "Body", x: 700000, y: 1600000, width: 10800000, height: 4800000, paragraphs: slide.lines.map { ("•  " + $0, 2200, false, "2A2A30") })
            }
            files.append(("ppt/slides/slide\(number).xml", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><p:sld \(ns)><p:cSld><p:spTree>\(groupProperties)\(content)</p:spTree></p:cSld><p:clrMapOvr><a:masterClrMapping/></p:clrMapOvr></p:sld>"))
            files.append(("ppt/slides/_rels/slide\(number).xml.rels", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/slideLayout\" Target=\"../slideLayouts/slideLayout1.xml\"/></Relationships>"))
            slideOverrides += "<Override PartName=\"/ppt/slides/slide\(number).xml\" ContentType=\"application/vnd.openxmlformats-officedocument.presentationml.slide+xml\"/>"
            slideIDs += "<p:sldId id=\"\(255 + number)\" r:id=\"rId\(number + 2)\"/>"
            presentationRels += "<Relationship Id=\"rId\(number + 2)\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/slide\" Target=\"slides/slide\(number).xml\"/>"
        }

        let colors = [("dk1", "000000"), ("lt1", "FFFFFF"), ("dk2", "111114"), ("lt2", "EEF2FB"), ("accent1", "3380FF"), ("accent2", "22C55E"),
                      ("accent3", "F5B400"), ("accent4", "FF3B4E"), ("accent5", "A855F7"), ("accent6", "14B8A6"), ("hlink", "3380FF"), ("folHlink", "A855F7")]
        let fill = "<a:solidFill><a:schemeClr val=\"phClr\"/></a:solidFill>"
        let line = "<a:ln w=\"9525\"><a:solidFill><a:schemeClr val=\"phClr\"/></a:solidFill></a:ln>"
        let theme = """
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?><a:theme xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main" name="Brains"><a:themeElements><a:clrScheme name="Brains">\(colors.map { "<a:\($0.0)><a:srgbClr val=\"\($0.1)\"/></a:\($0.0)>" }.joined())</a:clrScheme><a:fontScheme name="Brains"><a:majorFont><a:latin typeface="Calibri"/><a:ea typeface=""/><a:cs typeface=""/></a:majorFont><a:minorFont><a:latin typeface="Calibri"/><a:ea typeface=""/><a:cs typeface=""/></a:minorFont></a:fontScheme><a:fmtScheme name="Brains"><a:fillStyleLst>\(fill)\(fill)\(fill)</a:fillStyleLst><a:lnStyleLst>\(line)\(line)\(line)</a:lnStyleLst><a:effectStyleLst><a:effectStyle><a:effectLst/></a:effectStyle><a:effectStyle><a:effectLst/></a:effectStyle><a:effectStyle><a:effectLst/></a:effectStyle></a:effectStyleLst><a:bgFillStyleLst>\(fill)\(fill)\(fill)</a:bgFillStyleLst></a:fmtScheme></a:themeElements><a:objectDefaults/><a:extraClrSchemeLst/></a:theme>
        """
        let clrMap = "<p:clrMap bg1=\"lt1\" tx1=\"dk1\" bg2=\"lt2\" tx2=\"dk2\" accent1=\"accent1\" accent2=\"accent2\" accent3=\"accent3\" accent4=\"accent4\" accent5=\"accent5\" accent6=\"accent6\" hlink=\"hlink\" folHlink=\"folHlink\"/>"
        let relsHeader = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
        files = [
            ("[Content_Types].xml", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/><Override PartName=\"/ppt/presentation.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.presentationml.presentation.main+xml\"/><Override PartName=\"/ppt/slideMasters/slideMaster1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.presentationml.slideMaster+xml\"/><Override PartName=\"/ppt/slideLayouts/slideLayout1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.presentationml.slideLayout+xml\"/><Override PartName=\"/ppt/theme/theme1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.theme+xml\"/>\(slideOverrides)</Types>"),
            ("_rels/.rels", relsHeader + "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"ppt/presentation.xml\"/></Relationships>"),
            ("ppt/presentation.xml", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><p:presentation \(ns) saveSubsetFonts=\"1\"><p:sldMasterIdLst><p:sldMasterId id=\"2147483648\" r:id=\"rId1\"/></p:sldMasterIdLst><p:sldIdLst>\(slideIDs)</p:sldIdLst><p:sldSz cx=\"12192000\" cy=\"6858000\"/><p:notesSz cx=\"6858000\" cy=\"9144000\"/></p:presentation>"),
            ("ppt/_rels/presentation.xml.rels", relsHeader + "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/slideMaster\" Target=\"slideMasters/slideMaster1.xml\"/><Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/theme\" Target=\"theme/theme1.xml\"/>\(presentationRels)</Relationships>"),
            ("ppt/slideMasters/slideMaster1.xml", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><p:sldMaster \(ns)><p:cSld><p:bg><p:bgPr><a:solidFill><a:srgbClr val=\"FFFFFF\"/></a:solidFill><a:effectLst/></p:bgPr></p:bg><p:spTree>\(groupProperties)</p:spTree></p:cSld>\(clrMap)<p:sldLayoutIdLst><p:sldLayoutId id=\"2147483649\" r:id=\"rId1\"/></p:sldLayoutIdLst></p:sldMaster>"),
            ("ppt/slideMasters/_rels/slideMaster1.xml.rels", relsHeader + "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/slideLayout\" Target=\"../slideLayouts/slideLayout1.xml\"/><Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/theme\" Target=\"../theme/theme1.xml\"/></Relationships>"),
            ("ppt/slideLayouts/slideLayout1.xml", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><p:sldLayout \(ns) type=\"blank\" preserve=\"1\"><p:cSld name=\"Blank\"><p:spTree>\(groupProperties)</p:spTree></p:cSld><p:clrMapOvr><a:masterClrMapping/></p:clrMapOvr></p:sldLayout>"),
            ("ppt/slideLayouts/_rels/slideLayout1.xml.rels", relsHeader + "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/slideMaster\" Target=\"../slideMasters/slideMaster1.xml\"/></Relationships>"),
            ("ppt/theme/theme1.xml", theme),
        ] + files
        try zipPackage(files.map { (path: $0.0, content: $0.1) }, to: url)
    }

    // MARK: - HTML & PDF

    static func html(markdown: String, title: String) -> String {
        func inline(_ text: String) -> String {
            boldRuns(text).map { part, bold in bold ? "<strong>\(xml(part))</strong>" : xml(part) }.joined()
        }
        var body = title.isEmpty ? "" : "<h1 dir=\"auto\">\(inline(title))</h1>"
        var openList = ""
        func closeList() { if !openList.isEmpty { body += "</\(openList)>"; openList = "" } }
        for block in blocks(markdown) {
            switch block {
            case .bullet(let text):
                if openList != "ul" { closeList(); body += "<ul>"; openList = "ul" }
                body += "<li dir=\"auto\">\(inline(text))</li>"
            case .numbered(_, let text):
                if openList != "ol" { closeList(); body += "<ol>"; openList = "ol" }
                body += "<li dir=\"auto\">\(inline(text))</li>"
            default:
                closeList()
                switch block {
                case .heading(let level, let text): body += "<h\(min(level + (title.isEmpty ? 0 : 1), 4)) dir=\"auto\">\(inline(text))</h\(min(level + (title.isEmpty ? 0 : 1), 4))>"
                case .paragraph(let text): body += "<p dir=\"auto\">\(inline(text))</p>"
                case .rule: body += "<hr>"
                case .table(let rows):
                    body += "<table dir=\"auto\">" + rows.enumerated().map { index, row in
                        "<tr>" + row.map { index == 0 ? "<th>\(inline($0))</th>" : "<td>\(inline($0))</td>" }.joined() + "</tr>"
                    }.joined() + "</table>"
                default: break
                }
            }
        }
        closeList()
        return """
        <!doctype html><html><head><meta charset="utf-8"><title>\(xml(title.isEmpty ? "Brains" : title))</title>
        <style>body{font:15px/1.6 -apple-system,"Segoe UI",Tahoma,sans-serif;color:#1a1a1f;max-width:820px;margin:40px auto;padding:0 24px}
        h1{font-size:30px;margin:0 0 18px}h2{font-size:22px;color:#1F4FB8;margin:28px 0 8px}h3{font-size:18px;margin:22px 0 6px}
        table{border-collapse:collapse;width:100%;margin:14px 0}th,td{border:1px solid #d6d8de;padding:7px 10px;text-align:start}th{background:#eef2fb}
        hr{border:0;border-top:1px solid #ddd;margin:24px 0}</style></head><body>\(body)</body></html>
        """
    }

    /// Markdown → paginated A4 PDF (Core Text, so Persian shapes correctly).
    static func writePDF(markdown: String, title: String, to url: URL) async throws {
        // Core Text can't draw HTML tables, so table rows become text lines
        // (header in bold), with the cells padded into columns.
        var lines: [String] = []
        var table: [[String]] = []
        func flushTable() {
            guard !table.isEmpty else { return }
            let columns = table.map(\.count).max() ?? 1
            let widths = (0..<columns).map { column in table.map { column < $0.count ? $0[column].count : 0 }.max() ?? 0 }
            for (index, row) in table.enumerated() {
                let cells = (0..<columns).map { column -> String in
                    let cell = column < row.count ? row[column] : ""
                    return cell + String(repeating: "\u{2007}", count: max(0, widths[column] - cell.count))
                }
                let joined = cells.joined(separator: "   ·   ")
                lines.append(index == 0 ? "**\(joined)**" : joined)
            }
            lines.append("")
            table = []
        }
        for raw in markdown.components(separatedBy: "\n") {
            let line = raw.trimmingCharacters(in: .whitespaces)
            if line.hasPrefix("|") {
                let cells = line.trimmingCharacters(in: CharacterSet(charactersIn: "|")).components(separatedBy: "|").map { $0.trimmingCharacters(in: .whitespaces) }
                if !cells.allSatisfy({ $0.allSatisfy { "-: ".contains($0) } }) { table.append(cells) }
            } else {
                flushTable()
                lines.append(raw)
            }
        }
        flushTable()
        let htmlData = Data(html(markdown: lines.joined(separator: "\n"), title: title).utf8)
        let attributed: NSAttributedString = try await MainActor.run {
            try NSAttributedString(data: htmlData, options: [.documentType: NSAttributedString.DocumentType.html, .characterEncoding: String.Encoding.utf8.rawValue], documentAttributes: nil)
        }
        var pageBox = CGRect(x: 0, y: 0, width: 595, height: 842)
        guard let consumer = CGDataConsumer(url: url as CFURL), let pdf = CGContext(consumer: consumer, mediaBox: &pageBox, nil) else {
            throw NSError(domain: "BBOfficeWriter", code: 4, userInfo: [NSLocalizedDescriptionKey: "Couldn't create the PDF."])
        }
        let framesetter = CTFramesetterCreateWithAttributedString(attributed as CFAttributedString)
        let textRect = pageBox.insetBy(dx: 54, dy: 60)
        var location = 0
        let length = attributed.length
        repeat {
            pdf.beginPDFPage(nil)
            let path = CGPath(rect: textRect, transform: nil)
            let frame = CTFramesetterCreateFrame(framesetter, CFRange(location: location, length: 0), path, nil)
            CTFrameDraw(frame, pdf)
            let visible = CTFrameGetVisibleStringRange(frame)
            pdf.endPDFPage()
            if visible.length == 0 { break }
            location += visible.length
        } while location < length
        pdf.closePDF()
    }
}

// MARK: - Charts

enum BBChartRenderer {
    static let palette: [CGColor] = ["3380FF", "22C55E", "F5B400", "FF3B4E", "A855F7", "14B8A6", "F97316", "64748B"].map { hex in
        let value = Int(hex, radix: 16) ?? 0
        return CGColor(red: CGFloat((value >> 16) & 255) / 255, green: CGFloat((value >> 8) & 255) / 255, blue: CGFloat(value & 255) / 255, alpha: 1)
    }

    static func render(type: String, title: String, labels: [String], series: [(name: String, values: [Double])]) -> CGImage? {
        let width = 1600, height = 1000
        guard let context = CGContext(data: nil, width: width, height: height, bitsPerComponent: 8, bytesPerRow: 0,
                                      space: CGColorSpace(name: CGColorSpace.sRGB)!, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else { return nil }
        context.setFillColor(CGColor(gray: 1, alpha: 1))
        context.fill(CGRect(x: 0, y: 0, width: width, height: height))
        let ink = CGColor(red: 0.07, green: 0.07, blue: 0.08, alpha: 1), muted = CGColor(gray: 0.45, alpha: 1), grid = CGColor(gray: 0.9, alpha: 1)

        func text(_ string: String, at point: CGPoint, size: CGFloat, color: CGColor, bold: Bool = false, align: CGFloat = 0) {
            let font = CTFontCreateWithName((bold ? "HelveticaNeue-Bold" : "HelveticaNeue") as CFString, size, nil)
            let attributed = NSAttributedString(string: string, attributes: [NSAttributedString.Key(kCTFontAttributeName as String): font, NSAttributedString.Key(kCTForegroundColorAttributeName as String): color])
            let line = CTLineCreateWithAttributedString(attributed)
            let lineWidth = CTLineGetTypographicBounds(line, nil, nil, nil)
            context.textPosition = CGPoint(x: point.x - CGFloat(lineWidth) * align, y: point.y)
            CTLineDraw(line, context)
        }
        func short(_ value: Double) -> String {
            let magnitude = abs(value)
            if magnitude >= 1_000_000_000 { return String(format: "%.1fB", value / 1e9) }
            if magnitude >= 1_000_000 { return String(format: "%.1fM", value / 1e6) }
            if magnitude >= 10_000 { return String(format: "%.0fK", value / 1e3) }
            return value == value.rounded() ? String(Int(value)) : String(format: "%.2f", value)
        }

        if !title.isEmpty { text(title, at: CGPoint(x: 80, y: CGFloat(height) - 90), size: 46, color: ink, bold: true) }
        // legend
        if series.count > 1 || type == "pie" {
            var x: CGFloat = 80
            let entries = type == "pie" ? labels : series.map(\.name)
            for (index, name) in entries.enumerated() {
                context.setFillColor(palette[index % palette.count])
                context.fill(CGRect(x: x, y: CGFloat(height) - 150, width: 22, height: 22))
                text(name, at: CGPoint(x: x + 32, y: CGFloat(height) - 146), size: 24, color: muted)
                x += CGFloat(name.count) * 13 + 80
                if x > CGFloat(width) - 200 { break }
            }
        }

        if type == "pie" {
            let values = series[0].values.prefix(labels.count).map { max(0, $0) }
            let total = values.reduce(0, +)
            guard total > 0 else { return context.makeImage() }
            let center = CGPoint(x: CGFloat(width) / 2, y: 430), radius: CGFloat = 330
            var angle = CGFloat.pi / 2
            for (index, value) in values.enumerated() {
                let sweep = CGFloat(value / total) * 2 * .pi
                context.setFillColor(palette[index % palette.count])
                context.move(to: center)
                context.addArc(center: center, radius: radius, startAngle: angle, endAngle: angle - sweep, clockwise: true)
                context.closePath()
                context.fillPath()
                let middle = angle - sweep / 2
                if value / total > 0.04 {
                    text(String(format: "%.0f%%", value / total * 100), at: CGPoint(x: center.x + cos(middle) * radius * 0.68, y: center.y + sin(middle) * radius * 0.68 - 12), size: 30, color: CGColor(gray: 1, alpha: 1), bold: true, align: 0.5)
                }
                angle -= sweep
            }
            return context.makeImage()
        }

        let plot = CGRect(x: 150, y: 140, width: CGFloat(width) - 230, height: CGFloat(height) - 330)
        let allValues = series.flatMap(\.values)
        let maxValue = max(allValues.max() ?? 1, 0), minValue = min(allValues.min() ?? 0, 0)
        let span = max(maxValue - minValue, 1e-9)
        let step = pow(10, floor(log10(span / 5)))
        let niceStep = [1.0, 2, 2.5, 5, 10].map { $0 * step }.first { span / $0 <= 6 } ?? step * 10
        let top = ceil(maxValue / niceStep) * niceStep, bottom = floor(minValue / niceStep) * niceStep
        func y(_ value: Double) -> CGFloat { plot.minY + CGFloat((value - bottom) / max(top - bottom, 1e-9)) * plot.height }

        var tick = bottom
        while tick <= top + niceStep / 2 {
            context.setStrokeColor(grid)
            context.setLineWidth(2)
            context.move(to: CGPoint(x: plot.minX, y: y(tick)))
            context.addLine(to: CGPoint(x: plot.maxX, y: y(tick)))
            context.strokePath()
            text(short(tick), at: CGPoint(x: plot.minX - 20, y: y(tick) - 9), size: 24, color: muted, align: 1)
            tick += niceStep
        }
        let slot = plot.width / CGFloat(max(labels.count, 1))
        for (index, label) in labels.enumerated() {
            let shown = label.count > 14 ? String(label.prefix(13)) + "…" : label
            text(shown, at: CGPoint(x: plot.minX + slot * (CGFloat(index) + 0.5), y: plot.minY - 44), size: 24, color: muted, align: 0.5)
        }
        if type == "line" {
            for (seriesIndex, item) in series.enumerated() {
                let color = palette[seriesIndex % palette.count]
                context.setStrokeColor(color)
                context.setLineWidth(6)
                context.setLineJoin(.round)
                for (index, value) in item.values.prefix(labels.count).enumerated() {
                    let point = CGPoint(x: plot.minX + slot * (CGFloat(index) + 0.5), y: y(value))
                    if index == 0 { context.move(to: point) } else { context.addLine(to: point) }
                }
                context.strokePath()
                context.setFillColor(color)
                for (index, value) in item.values.prefix(labels.count).enumerated() {
                    context.fillEllipse(in: CGRect(x: plot.minX + slot * (CGFloat(index) + 0.5) - 9, y: y(value) - 9, width: 18, height: 18))
                }
            }
        } else {
            let groupWidth = slot * 0.7, barWidth = groupWidth / CGFloat(series.count)
            for (seriesIndex, item) in series.enumerated() {
                for (index, value) in item.values.prefix(labels.count).enumerated() {
                    // set every time: drawing a value label changes the fill colour
                    context.setFillColor(palette[seriesIndex % palette.count])
                    let x = plot.minX + slot * CGFloat(index) + (slot - groupWidth) / 2 + barWidth * CGFloat(seriesIndex)
                    let rect = CGRect(x: x + 3, y: min(y(0), y(value)), width: barWidth - 6, height: abs(y(value) - y(0)))
                    context.addPath(CGPath(roundedRect: rect, cornerWidth: min(8, rect.width / 2), cornerHeight: min(8, rect.height / 2), transform: nil))
                    context.fillPath()
                    if series.count == 1, labels.count <= 16 {
                        text(short(value), at: CGPoint(x: rect.midX, y: max(y(0), y(value)) + 10), size: 22, color: ink, align: 0.5)
                    }
                }
            }
        }
        return context.makeImage()
    }
}
