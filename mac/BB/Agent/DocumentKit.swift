//
//  DocumentKit.swift
//  BB
//
//  Reads and fills documents: PDF (real forms and printed blanks), Word,
//  Excel, PowerPoint (read only), text, Markdown, CSV and pictures. Filling
//  never rewrites a document from scratch: Brains finds the blanks (form
//  fields, ____ lines, empty table cells, empty spreadsheet cells next to a
//  label), decides what goes in each one, and writes only those, so every
//  other part of the file stays exactly as it was. The filled copy is saved
//  next to the original.
//

import AppKit
import PDFKit

enum DocumentKit {
    enum Kind { case pdf, word, excel, powerPoint, text, image, other }

    static func kind(of url: URL) -> Kind {
        switch url.pathExtension.lowercased() {
        case "pdf": return .pdf
        case "docx", "doc", "rtf", "odt": return .word
        case "xlsx", "xlsm": return .excel
        case "pptx": return .powerPoint
        case "txt", "md", "markdown", "csv", "tsv", "json", "html", "htm", "xml", "tex": return .text
        case "png", "jpg", "jpeg", "heic", "tiff", "gif", "webp", "bmp": return .image
        default: return .other
        }
    }

    static func canFill(_ url: URL) -> Bool {
        switch kind(of: url) {
        case .pdf, .text: return true
        case .word: return url.pathExtension.lowercased() == "docx"
        case .excel: return url.pathExtension.lowercased() == "xlsx"
        default: return false
        }
    }

    // MARK: Reading

    /// The whole document as text, with its structure kept: pages, tables as rows, sheets as tables.
    static func read(_ url: URL) -> String {
        switch kind(of: url) {
        case .pdf:
            guard let document = PDFDocument(url: url) else { return "" }
            return (0..<min(document.pageCount, 200)).compactMap { index in
                document.page(at: index).map { "--- page \(index + 1) ---\n" + PageText.read($0) }
            }.joined(separator: "\n\n")
        case .word:
            if url.pathExtension.lowercased() == "docx", let word = try? WordDocument(url: url) { return word.outline(markingBlanks: false) }
            return (try? NSAttributedString(url: url, options: [:], documentAttributes: nil))?.string ?? ""
        case .excel:
            return (try? Workbook(url: url))?.outline(markingBlanks: false) ?? ""
        case .powerPoint:
            return Zip.texts(in: url, matching: #"^ppt/slides/slide\d+\.xml$"#).enumerated().map { "--- slide \($0.offset + 1) ---\n\($0.element)" }.joined(separator: "\n\n")
        case .text:
            guard let data = try? Data(contentsOf: url) else { return "" }
            return String(data: data, encoding: .utf8) ?? String(data: data, encoding: .isoLatin1) ?? ""
        case .image:
            guard let data = try? Data(contentsOf: url) else { return "" }
            return ScreenTextReader.textItems(imageData: data).map(\.text).joined(separator: "\n")
        case .other:
            return BBAgentTools.readDocumentText(at: url) ?? ""
        }
    }

    // MARK: Filling

    /// One blank: where it is, and what's around it so the model knows what belongs there.
    struct Blank: Codable { let id: String; let context: String }

    static let fillingPrompt = """
    you fill in a document for the user. you get its text and a numbered list of its blanks. for each blank, decide exactly what belongs there.
    - questions or exercises: give the correct, complete answer that fits the space (a value, a word, a short worked answer). solve carefully and check your work.
    - personal details (names, dates, addresses, ids, signatures) that you don't know from the user's instructions: leave them out. never invent personal information.
    - a value you can compute from the document (totals, dates, sums): compute it exactly.
    - leave a blank empty when nothing sensible belongs there, for example the quantity or unit price columns of a "grand total" row: only the total itself gets a value.
    - write in the document's own language. keep each answer as short as the space needs.
    reply with ONLY a json array: [{"id":"the blank's id","value":"what to write"}]. include only blanks you can fill correctly.
    """

    /// Fills the blanks and saves "<name> (filled).<ext>" next to the original.
    static func fill(_ url: URL, instructions: String, apiKey: String, progress: @escaping @MainActor (String) -> Void) async throws -> (url: URL, summary: String) {
        let isPersian = SpokenLanguage.detect(in: instructions) == .persian
        await progress(isPersian ? "پیدا کردن جاهای خالی" : "Finding every blank")
        let output = url.deletingLastPathComponent().appendingPathComponent(url.deletingPathExtension().lastPathComponent + (isPersian ? " (پر شده)." : " (filled).") + url.pathExtension)
        switch kind(of: url) {
        case .pdf:
            guard let document = PDFDocument(url: url) else { throw failure(isPersian ? "این پی‌دی‌اف باز نشد." : "That PDF couldn't be opened.") }
            let form = PDFForm(document: document)
            guard !form.blanks.isEmpty else { throw failure(isPersian ? "جای خالی‌ای در این پی‌دی‌اف پیدا نشد." : "There are no blanks to fill in this PDF.") }
            let answers = try await decide(form.blanks, documentText: read(url), instructions: instructions, apiKey: apiKey, progress: progress, isPersian: isPersian)
            let filled = form.apply(answers)
            guard document.write(to: output) else { throw failure(isPersian ? "ذخیره نشد." : "The filled copy couldn't be saved.") }
            return (output, summary(filled: filled, total: form.blanks.count, isPersian: isPersian))
        case .word:
            let word = try WordDocument(url: url)
            let blanks = word.blanks()
            guard !blanks.isEmpty else { throw failure(isPersian ? "جای خالی‌ای در این سند پیدا نشد." : "There are no blanks to fill in this document.") }
            let answers = try await decide(blanks, documentText: word.outline(markingBlanks: true), instructions: instructions, apiKey: apiKey, progress: progress, isPersian: isPersian)
            let filled = word.apply(answers)
            try word.save(to: output)
            return (output, summary(filled: filled, total: blanks.count, isPersian: isPersian))
        case .excel:
            let workbook = try Workbook(url: url)
            let blanks = workbook.blanks()
            guard !blanks.isEmpty else { throw failure(isPersian ? "خانه خالی‌ای برای پر کردن پیدا نشد." : "There are no empty cells to fill in this sheet.") }
            let answers = try await decide(blanks, documentText: workbook.outline(markingBlanks: true), instructions: instructions, apiKey: apiKey, progress: progress, isPersian: isPersian)
            let filled = workbook.apply(answers)
            try workbook.save(to: output)
            return (output, summary(filled: filled, total: blanks.count, isPersian: isPersian))
        case .text:
            let text = read(url)
            let blanks = TextBlanks.find(in: text)
            guard !blanks.isEmpty else { throw failure(isPersian ? "جای خالی‌ای پیدا نشد." : "There are no blanks to fill.") }
            let answers = try await decide(blanks, documentText: TextBlanks.marked(text), instructions: instructions, apiKey: apiKey, progress: progress, isPersian: isPersian)
            let (result, filled) = TextBlanks.apply(answers, to: text)
            try result.write(to: output, atomically: true, encoding: .utf8)
            return (output, summary(filled: filled, total: blanks.count, isPersian: isPersian))
        default:
            throw failure(isPersian ? "این نوع فایل رو هنوز نمی‌تونم پر کنم؛ پی‌دی‌اف، ورد، اکسل یا متن بده." : "Brains can fill PDF, Word, Excel and text files.")
        }
    }

    private static func failure(_ message: String) -> NSError { NSError(domain: "DocumentKit", code: 1, userInfo: [NSLocalizedDescriptionKey: message]) }

    private static func summary(filled: Int, total: Int, isPersian: Bool) -> String {
        let left = total - filled
        if isPersian { return "\(filled) از \(total) جای خالی پر شد." + (left > 0 ? " \(left) مورد (مثل اطلاعات شخصی) را خودت پر کن." : "") }
        return "Filled \(filled) of \(total) blanks." + (left > 0 ? " \(left) left for you (like personal details Brains doesn't know)." : "")
    }

    /// Asks for every blank's value, a batch at a time, with the whole document as context.
    private static func decide(_ blanks: [Blank], documentText: String, instructions: String, apiKey: String, progress: @escaping @MainActor (String) -> Void, isPersian: Bool) async throws -> [String: String] {
        var answers: [String: String] = [:]
        let batches = stride(from: 0, to: blanks.count, by: 40).map { Array(blanks[$0..<min($0 + 40, blanks.count)]) }
        for (index, batch) in batches.enumerated() {
            try Task.checkCancellation()
            await progress(isPersian ? "پر کردن (\(index + 1) از \(batches.count))" : "Filling in (\(index + 1) of \(batches.count))")
            let list = batch.map { "\($0.id): \($0.context)" }.joined(separator: "\n")
            let user = "the user's instructions: \(instructions)\n\nthe document (blanks marked like [[P4]]):\n\(documentText.prefix(60000))\n\nthe blanks to fill:\n\(list)"
            guard let reply = await ExamSolver.ask(models: ["glm-4.7-flash", "glm-4.5-flash"], messages: [["role": "system", "content": fillingPrompt], ["role": "user", "content": user]],
                                                   apiKey: apiKey, maxTokens: 16000, thinks: true, timeout: 300, attempts: 8) else { continue }
            guard let start = reply.firstIndex(of: "["), let end = reply.lastIndex(of: "]"), start < end,
                  let items = try? JSONSerialization.jsonObject(with: Data(reply[start...end].utf8)) as? [[String: Any]] else { continue }
            for item in items {
                guard let id = item["id"] as? String else { continue }
                let value = (item["value"] as? String) ?? (item["value"] as? NSNumber)?.stringValue ?? ""
                if !value.trimmingCharacters(in: .whitespaces).isEmpty { answers[id] = BBPrivacy.scrub(value) }
            }
        }
        return answers
    }
}

// MARK: - XML

extension XMLNode {
    /// Every element below this one with that local name, in document order. A plain walk:
    /// relative XPath on these documents can reach past the node.
    func descendants(named name: String) -> [XMLElement] {
        var found: [XMLElement] = []
        func walk(_ node: XMLNode) {
            for child in node.children ?? [] {
                if let element = child as? XMLElement, element.localName == name { found.append(element) }
                walk(child)
            }
        }
        walk(self)
        return found
    }

    func childElements(named name: String) -> [XMLElement] {
        (children ?? []).compactMap { $0 as? XMLElement }.filter { $0.localName == name }
    }

    var allText: String { descendants(named: "t").compactMap(\.stringValue).joined() }
}

// MARK: - Zip files (Word, Excel, PowerPoint)

enum Zip {
    static func extract(_ url: URL) throws -> URL {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("BB-doc-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        try run("/usr/bin/unzip", ["-qq", "-o", url.path, "-d", folder.path])
        return folder
    }

    static func pack(_ folder: URL, to url: URL) throws {
        try? FileManager.default.removeItem(at: url)
        // [Content_Types].xml first, as Office expects.
        try run("/usr/bin/zip", ["-q", "-X", url.path, "[Content_Types].xml"], in: folder)
        try run("/usr/bin/zip", ["-q", "-X", "-r", url.path, ".", "-x", "[Content_Types].xml"], in: folder)
    }

    private static func run(_ tool: String, _ arguments: [String], in folder: URL? = nil) throws {
        let process = Process()
        process.executableURL = URL(fileURLWithPath: tool)
        process.arguments = arguments
        if let folder { process.currentDirectoryURL = folder }
        process.standardOutput = FileHandle.nullDevice
        process.standardError = FileHandle.nullDevice
        try process.run()
        process.waitUntilExit()
        guard process.terminationStatus == 0 || process.terminationStatus == 1 else {
            throw NSError(domain: "DocumentKit", code: 2, userInfo: [NSLocalizedDescriptionKey: "The file couldn't be opened."])
        }
    }

    /// The text of every part whose path matches, in order (slides, for example).
    static func texts(in url: URL, matching pattern: String) -> [String] {
        guard let folder = try? extract(url) else { return [] }
        defer { try? FileManager.default.removeItem(at: folder) }
        let paths = (FileManager.default.subpaths(atPath: folder.path) ?? []).filter { $0.range(of: pattern, options: .regularExpression) != nil }
            .sorted { $0.localizedStandardCompare($1) == .orderedAscending }
        return paths.compactMap { path in
            guard let document = try? XMLDocument(contentsOf: folder.appendingPathComponent(path)) else { return nil }
            return document.descendants(named: "p").map(\.allText).filter { !$0.isEmpty }.joined(separator: "\n")
        }
    }
}

// MARK: - Printed blanks in text

enum TextBlanks {
    /// ____, ......, ……, [ ], ☐ and "( )" answer boxes.
    static let pattern = #"_{3,}|\.{5,}|…{2,}|\[\s?\]|☐|\(\s{1,3}\)"#

    static func find(in text: String) -> [DocumentKit.Blank] {
        guard let regex = try? NSRegularExpression(pattern: pattern) else { return [] }
        let nsText = text as NSString
        return regex.matches(in: text, range: NSRange(location: 0, length: nsText.length)).enumerated().map { index, match in
            let start = max(0, match.range.location - 160), end = min(nsText.length, match.range.location + match.range.length + 80)
            let context = nsText.substring(with: NSRange(location: start, length: end - start)).replacingOccurrences(of: "\n", with: " ")
            return DocumentKit.Blank(id: "B\(index + 1)", context: context)
        }
    }

    static func marked(_ text: String) -> String {
        guard let regex = try? NSRegularExpression(pattern: pattern) else { return text }
        var counter = 0
        var result = ""
        var last = text.startIndex
        for match in regex.matches(in: text, range: NSRange(text.startIndex..., in: text)) {
            guard let range = Range(match.range, in: text) else { continue }
            counter += 1
            result += text[last..<range.lowerBound] + "[[B\(counter)]]"
            last = range.upperBound
        }
        return result + text[last...]
    }

    static func apply(_ answers: [String: String], to text: String) -> (String, Int) {
        guard let regex = try? NSRegularExpression(pattern: pattern) else { return (text, 0) }
        var counter = 0, filled = 0
        var result = ""
        var last = text.startIndex
        for match in regex.matches(in: text, range: NSRange(text.startIndex..., in: text)) {
            guard let range = Range(match.range, in: text) else { continue }
            counter += 1
            result += text[last..<range.lowerBound]
            if let value = answers["B\(counter)"] {
                // A tick box gets a tick; a line gets the answer.
                result += text[range].contains("[") || text[range] == "☐" || text[range].hasPrefix("(") ? "[x] " + value : value
                filled += 1
            } else {
                result += text[range]
            }
            last = range.upperBound
        }
        return (result + text[last...], filled)
    }
}

// MARK: - PDF forms and printed blanks

/// A PDF's real form fields, and the printed ____ lines of a PDF that has none.
final class PDFForm {
    private let document: PDFDocument
    private(set) var blanks: [DocumentKit.Blank] = []
    private var fields: [String: PDFAnnotation] = [:]
    private var lines: [String: (page: PDFPage, box: CGRect)] = [:]

    init(document: PDFDocument) {
        self.document = document
        var number = 0
        for pageIndex in 0..<document.pageCount {
            guard let page = document.page(at: pageIndex) else { continue }
            for annotation in page.annotations where annotation.widgetFieldType == .text || annotation.widgetFieldType == .button || annotation.widgetFieldType == .choice {
                number += 1
                let id = "F\(number)"
                // What's printed just left of and above the field is its label.
                let around = annotation.bounds.insetBy(dx: -220, dy: -14).offsetBy(dx: -110, dy: 6)
                let label = page.selection(for: around)?.string?.replacingOccurrences(of: "\n", with: " ") ?? ""
                let kind = annotation.widgetFieldType == .button ? "tick box (answer yes or no)" : (annotation.widgetFieldType == .choice ? "choice: " + (annotation.choices ?? []).joined(separator: " / ") : "text field")
                blanks.append(DocumentKit.Blank(id: id, context: "page \(pageIndex + 1), \(kind), named \"\(annotation.fieldName ?? "")\", near: \(label.prefix(200))"))
                fields[id] = annotation
            }
        }
        guard fields.isEmpty else { return }
        // No form: the printed lines are the blanks.
        for pageIndex in 0..<document.pageCount {
            guard let page = document.page(at: pageIndex), let text = page.string, let regex = try? NSRegularExpression(pattern: #"_{3,}|\.{6,}|…{3,}"#) else { continue }
            let nsText = text as NSString
            for match in regex.matches(in: text, range: NSRange(location: 0, length: nsText.length)) {
                guard let selection = page.selection(for: match.range) else { continue }
                number += 1
                let id = "L\(number)"
                let start = max(0, match.range.location - 160)
                let context = nsText.substring(with: NSRange(location: start, length: match.range.location - start)).replacingOccurrences(of: "\n", with: " ")
                blanks.append(DocumentKit.Blank(id: id, context: "page \(pageIndex + 1), a line to write on, after: \(context)"))
                lines[id] = (page, selection.bounds(for: page))
            }
        }
    }

    /// Writes the answers in; returns how many blanks were filled.
    func apply(_ answers: [String: String]) -> Int {
        var filled = 0
        for (id, value) in answers {
            if let field = fields[id] {
                if field.widgetFieldType == .button {
                    field.buttonWidgetState = ["yes", "true", "x", "✓", "بله", "on", "checked"].contains(value.lowercased().trimmingCharacters(in: .whitespaces)) ? .onState : .offState
                } else {
                    field.widgetStringValue = value
                }
                filled += 1
            } else if let line = lines[id] {
                // Written on the line, in dark blue like ink, sized to fit.
                let box = line.box.insetBy(dx: 0, dy: -2).offsetBy(dx: 0, dy: 3)
                let annotation = PDFAnnotation(bounds: CGRect(x: box.minX, y: box.minY, width: max(box.width, CGFloat(value.count) * 5.5), height: max(12, box.height)), forType: .freeText, withProperties: nil)
                annotation.contents = value
                annotation.font = NSFont.systemFont(ofSize: min(12, max(9, box.height * 0.8)))
                annotation.fontColor = NSColor(red: 0.1, green: 0.2, blue: 0.55, alpha: 1)
                annotation.color = .clear
                let border = PDFBorder()
                border.lineWidth = 0
                annotation.border = border
                line.page.addAnnotation(annotation)
                filled += 1
            }
        }
        return filled
    }
}

// MARK: - Word

/// A .docx: its paragraphs and table cells, with the blanks found and filled in place.
final class WordDocument {
    private let folder: URL
    private let xml: XMLDocument
    private var paragraphs: [(id: String, node: XMLElement)] = []
    private var cells: [(id: String, node: XMLElement, label: String)] = []

    init(url: URL) throws {
        folder = try Zip.extract(url)
        xml = try XMLDocument(contentsOf: folder.appendingPathComponent("word/document.xml"), options: [.nodePreserveAll])
        let body = xml.descendants(named: "body").first
        var paragraphNumber = 0, tableNumber = 0
        for child in body?.children ?? [] {
            guard let element = child as? XMLElement else { continue }
            if element.localName == "p" {
                paragraphNumber += 1
                paragraphs.append(("P\(paragraphNumber)", element))
            } else if element.localName == "tbl" {
                tableNumber += 1
                let rows = element.childElements(named: "tr")
                let header = rows.first.map { Self.cellTexts($0) } ?? []
                for (rowIndex, row) in rows.enumerated() {
                    let texts = Self.cellTexts(row)
                    let rowCells = row.childElements(named: "tc")
                    for (columnIndex, cell) in rowCells.enumerated() {
                        let id = "T\(tableNumber)R\(rowIndex + 1)C\(columnIndex + 1)"
                        let label = "row starts: \"\(texts.first ?? "")\", column header: \"\(columnIndex < header.count ? header[columnIndex] : "")\""
                        cells.append((id, cell, label))
                        for paragraph in cell.descendants(named: "p") {
                            paragraphNumber += 1
                            paragraphs.append(("P\(paragraphNumber)", paragraph))
                        }
                    }
                }
            }
        }
    }

    deinit { try? FileManager.default.removeItem(at: folder) }

    private static func text(of node: XMLNode) -> String { node.allText }

    private static func cellTexts(_ row: XMLNode) -> [String] {
        row.childElements(named: "tc").map { text(of: $0).trimmingCharacters(in: .whitespaces) }
    }

    private func isBlankCell(_ cell: XMLElement) -> Bool { Self.text(of: cell).trimmingCharacters(in: .whitespaces).isEmpty }

    private func hasPrintedBlank(_ text: String) -> Bool {
        text.range(of: TextBlanks.pattern, options: .regularExpression) != nil
            || text.trimmingCharacters(in: .whitespaces).range(of: #"[:：]\s*$"#, options: .regularExpression) != nil
    }

    func blanks() -> [DocumentKit.Blank] {
        var result: [DocumentKit.Blank] = []
        for (id, node) in paragraphs where hasPrintedBlank(Self.text(of: node)) {
            result.append(DocumentKit.Blank(id: id, context: "a line with a blank: \"\(Self.text(of: node).prefix(220))\""))
        }
        for (id, cell, label) in cells where isBlankCell(cell) {
            result.append(DocumentKit.Blank(id: id, context: "an empty table cell, \(label)"))
        }
        return result
    }

    func outline(markingBlanks: Bool) -> String {
        let blankIDs = markingBlanks ? Set(blanks().map(\.id)) : []
        var lines: [String] = []
        for (id, node) in paragraphs {
            let text = Self.text(of: node)
            if blankIDs.contains(id) { lines.append("[[\(id)]] \(text)") } else if !text.isEmpty { lines.append(text) }
        }
        for (id, _, label) in cells where blankIDs.contains(id) { lines.append("[[\(id)]] (empty cell, \(label))") }
        return lines.joined(separator: "\n")
    }

    /// The answer replaces the paragraph's blank (or follows its label); an empty cell gets the answer as its text.
    func apply(_ answers: [String: String]) -> Int {
        var filled = 0
        for (id, node) in paragraphs {
            guard let value = answers[id] else { continue }
            let textNodes = node.descendants(named: "t")
            guard let first = textNodes.first else { continue }
            let original = textNodes.compactMap(\.stringValue).joined()
            var updated: String
            if let range = original.range(of: TextBlanks.pattern, options: .regularExpression) {
                updated = original.replacingCharacters(in: range, with: value)
            } else {
                updated = original.trimmingCharacters(in: .whitespaces) + " " + value
            }
            updated = updated.replacingOccurrences(of: #"_{3,}"#, with: "", options: .regularExpression)
            first.stringValue = updated
            first.addAttribute(XMLNode.attribute(withName: "xml:space", stringValue: "preserve") as! XMLNode)
            for other in textNodes.dropFirst() { other.stringValue = "" }
            filled += 1
        }
        for (id, cell, _) in cells {
            guard let value = answers[id], isBlankCell(cell) else { continue }
            let paragraph = cell.childElements(named: "p").first ?? {
                let created = XMLElement(name: "w:p")
                cell.addChild(created)
                return created
            }()
            let run = XMLElement(name: "w:r")
            let text = XMLElement(name: "w:t", stringValue: value)
            text.addAttribute(XMLNode.attribute(withName: "xml:space", stringValue: "preserve") as! XMLNode)
            run.addChild(text)
            paragraph.addChild(run)
            filled += 1
        }
        return filled
    }

    func save(to url: URL) throws {
        try xml.xmlData(options: [.nodePreserveAll]).write(to: folder.appendingPathComponent("word/document.xml"))
        try Zip.pack(folder, to: url)
    }
}

// MARK: - Excel

/// An .xlsx: every sheet's cells, with empty cells next to a label found and filled in place.
final class Workbook {
    private let folder: URL
    private var sharedStrings: [String] = []
    private var sheets: [(name: String, path: String, xml: XMLDocument)] = []

    init(url: URL) throws {
        folder = try Zip.extract(url)
        if let strings = try? XMLDocument(contentsOf: folder.appendingPathComponent("xl/sharedStrings.xml")) {
            sharedStrings = strings.descendants(named: "si").map(\.allText)
        }
        let workbook = try XMLDocument(contentsOf: folder.appendingPathComponent("xl/workbook.xml"))
        let relationships = try? XMLDocument(contentsOf: folder.appendingPathComponent("xl/_rels/workbook.xml.rels"))
        var targets: [String: String] = [:]
        for relationship in relationships?.descendants(named: "Relationship") ?? [] {
            if let id = relationship.attribute(forName: "Id")?.stringValue, let target = relationship.attribute(forName: "Target")?.stringValue { targets[id] = target }
        }
        for (index, sheet) in workbook.descendants(named: "sheet").enumerated() {
            let name = sheet.attribute(forName: "name")?.stringValue ?? "Sheet\(index + 1)"
            let relationshipID = sheet.attributes?.first { $0.localName == "id" }?.stringValue ?? ""
            var path = targets[relationshipID] ?? "worksheets/sheet\(index + 1).xml"
            if path.hasPrefix("/") { path = String(path.dropFirst()) } else { path = "xl/" + path }
            if let xml = try? XMLDocument(contentsOf: folder.appendingPathComponent(path), options: [.nodePreserveAll]) { sheets.append((name, path, xml)) }
        }
    }

    deinit { try? FileManager.default.removeItem(at: folder) }

    private static func split(_ reference: String) -> (column: String, row: Int) {
        let letters = reference.prefix { $0.isLetter }
        return (String(letters), Int(reference.dropFirst(letters.count)) ?? 0)
    }

    private static func columnNumber(_ letters: String) -> Int { letters.uppercased().unicodeScalars.reduce(0) { $0 * 26 + Int($1.value) - 64 } }
    private static func columnLetters(_ number: Int) -> String {
        var number = number, letters = ""
        while number > 0 { let remainder = (number - 1) % 26; letters = String(UnicodeScalar(65 + remainder)!) + letters; number = (number - 1) / 26 }
        return letters
    }

    private func value(of cell: XMLElement) -> String {
        let type = cell.attribute(forName: "t")?.stringValue
        if type == "inlineStr" { return cell.allText }
        let raw = cell.childElements(named: "v").first?.stringValue ?? ""
        if type == "s", let index = Int(raw), index < sharedStrings.count { return sharedStrings[index] }
        return raw
    }

    /// Every sheet's values as a grid: [row][column number] → text.
    private func grid(_ sheet: XMLDocument) -> [Int: [Int: String]] {
        var grid: [Int: [Int: String]] = [:]
        for cell in sheet.descendants(named: "c") {
            guard let reference = cell.attribute(forName: "r")?.stringValue else { continue }
            let (column, row) = Self.split(reference)
            let text = value(of: cell)
            if !text.isEmpty { grid[row, default: [:]][Self.columnNumber(column)] = text }
        }
        return grid
    }

    func outline(markingBlanks: Bool) -> String {
        let blankIDs = markingBlanks ? Set(blanks().map(\.id)) : []
        return sheets.map { sheet in
            let grid = grid(sheet.xml)
            let maxColumn = grid.values.flatMap(\.keys).max() ?? 0
            let rows = grid.keys.sorted().map { row -> String in
                let values = (1...max(1, maxColumn)).map { column -> String in
                    let id = "\(sheet.name)!\(Self.columnLetters(column))\(row)"
                    if blankIDs.contains(id) { return "[[\(id)]]" }
                    return grid[row]?[column] ?? ""
                }
                return "| \(row) | " + values.joined(separator: " | ") + " |"
            }
            return "### sheet \"\(sheet.name)\"\n| row | " + (1...max(1, maxColumn)).map { Self.columnLetters($0) }.joined(separator: " | ") + " |\n" + rows.joined(separator: "\n")
        }.joined(separator: "\n\n")
    }

    /// Empty cells inside the used area that have a label to their left and a header above.
    func blanks() -> [DocumentKit.Blank] {
        var result: [DocumentKit.Blank] = []
        for sheet in sheets {
            let grid = grid(sheet.xml)
            guard let firstRow = grid.keys.min(), let lastRow = grid.keys.max() else { continue }
            let maxColumn = grid.values.flatMap(\.keys).max() ?? 0
            guard maxColumn >= 2 else { continue }
            for row in (firstRow + 1)...max(firstRow + 1, lastRow) {
                guard let label = grid[row]?[1] ?? grid[row]?.min(by: { $0.key < $1.key })?.value, !label.isEmpty else { continue }
                for column in 2...maxColumn where grid[row]?[column] == nil {
                    guard let header = grid[firstRow]?[column], !header.isEmpty else { continue }
                    let id = "\(sheet.name)!\(Self.columnLetters(column))\(row)"
                    result.append(DocumentKit.Blank(id: id, context: "empty cell in row \"\(label)\", column \"\(header)\""))
                }
            }
        }
        return result
    }

    func apply(_ answers: [String: String]) -> Int {
        var filled = 0
        for (id, value) in answers {
            let parts = id.split(separator: "!", maxSplits: 1).map(String.init)
            guard parts.count == 2, let sheet = sheets.first(where: { $0.name == parts[0] }),
                  let sheetData = sheet.xml.descendants(named: "sheetData").first else { continue }
            let (column, rowNumber) = Self.split(parts[1])
            let rows = sheetData.childElements(named: "row")
            var row = rows.first { Int($0.attribute(forName: "r")?.stringValue ?? "") == rowNumber }
            if row == nil {
                let created = XMLElement(name: "row")
                created.addAttribute(XMLNode.attribute(withName: "r", stringValue: "\(rowNumber)") as! XMLNode)
                let index = rows.firstIndex { (Int($0.attribute(forName: "r")?.stringValue ?? "") ?? 0) > rowNumber } ?? rows.count
                sheetData.insertChild(created, at: index)
                row = created
            }
            guard let row else { continue }
            let cells = row.childElements(named: "c")
            let cell = cells.first { $0.attribute(forName: "r")?.stringValue == parts[1] } ?? {
                let created = XMLElement(name: "c")
                created.addAttribute(XMLNode.attribute(withName: "r", stringValue: parts[1]) as! XMLNode)
                let index = cells.firstIndex { Self.columnNumber(Self.split($0.attribute(forName: "r")?.stringValue ?? "").column) > Self.columnNumber(column) } ?? cells.count
                row.insertChild(created, at: index)
                return created
            }()
            cell.setChildren(nil)
            cell.removeAttribute(forName: "t")
            let number = Double(value.replacingOccurrences(of: ",", with: ""))
            if let number, value.range(of: #"^-?[\d,]*\.?\d+$"#, options: .regularExpression) != nil {
                cell.addChild(XMLElement(name: "v", stringValue: String(number)))
            } else {
                cell.addAttribute(XMLNode.attribute(withName: "t", stringValue: "inlineStr") as! XMLNode)
                let inline = XMLElement(name: "is")
                inline.addChild(XMLElement(name: "t", stringValue: value))
                cell.addChild(inline)
            }
            filled += 1
        }
        return filled
    }

    func save(to url: URL) throws {
        for sheet in sheets { try sheet.xml.xmlData(options: [.nodePreserveAll]).write(to: folder.appendingPathComponent(sheet.path)) }
        // Excel recalculates formulas that depend on the new values when it opens the file.
        let workbookURL = folder.appendingPathComponent("xl/workbook.xml")
        if var text = try? String(contentsOf: workbookURL, encoding: .utf8), !text.contains("fullCalcOnLoad") {
            if text.contains("<calcPr") { text = text.replacingOccurrences(of: "<calcPr", with: "<calcPr fullCalcOnLoad=\"1\"") }
            try? text.write(to: workbookURL, atomically: true, encoding: .utf8)
        }
        try Zip.pack(folder, to: url)
    }
}
