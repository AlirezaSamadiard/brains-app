//
//  WhiteboardCard.swift
//  BB
//
//  Real-time graphics: a small whiteboard card that floats next to what the
//  user is looking at, where Brains sketches the idea it's explaining — rows
//  of boxes, arrows, steps, charts and labeled diagrams, drawn stroke by stroke
//  with a yellow pen while it talks. The sketch streams in from the model as
//  JSON; every row is drawn the moment it arrives.
//
//  Correct labels: the model never places a label. It names a diagram from the
//  hand-drawn library (Resources/diagrams.json), and each part there has an
//  exact anchor; the card puts the labels in the margins and draws a leader
//  line to the part, so they can't overlap or point at the wrong thing.
//
//  Power: finished rows are a still picture. Only the row being drawn redraws.
//

import AppKit
import SwiftUI

// MARK: - Diagram library

struct WhiteboardDiagram {
    struct Shape { let points: [CGPoint]; let color: String; let fill: String?; let isClosed: Bool; let isSmooth: Bool; let width: CGFloat }
    struct Arrow { let from: CGPoint; let to: CGPoint; let color: String; let control: CGPoint? }
    struct Part { let id: String; let english: String; let persian: String; let anchor: CGPoint }
    let name: String
    let description: String
    let keywords: String
    let height: CGFloat
    let shapes: [Shape]
    let arrows: [Arrow]
    let parts: [Part]

    static let library: [String: WhiteboardDiagram] = loadLibrary()

    /// Short list for the model: "heart (the heart): aorta, vena cava, …".
    static var catalogForPrompt: String {
        library.values.sorted { $0.name < $1.name }.map { diagram in
            "- \(diagram.name) (\(diagram.description); \(diagram.keywords)): " + diagram.parts.map(\.id).joined(separator: ", ")
        }.joined(separator: "\n")
    }

    private static func loadLibrary() -> [String: WhiteboardDiagram] {
        var fileURL = Bundle.main.url(forResource: "diagrams", withExtension: "json")
        if fileURL == nil, let previewFolder = ProcessInfo.processInfo.environment["BB_PREVIEW_RESOURCES"] {
            fileURL = URL(fileURLWithPath: previewFolder).appendingPathComponent("diagrams.json")
        }
        guard let fileURL, let data = try? Data(contentsOf: fileURL),
              let json = try? JSONSerialization.jsonObject(with: data) as? [String: [String: Any]] else { return [:] }
        func point(_ raw: Any?) -> CGPoint? {
            guard let pair = raw as? [NSNumber], pair.count >= 2 else { return nil }
            return CGPoint(x: pair[0].doubleValue, y: pair[1].doubleValue)
        }
        var diagrams: [String: WhiteboardDiagram] = [:]
        for (name, value) in json {
            let shapes: [Shape] = (value["shapes"] as? [[String: Any]] ?? []).compactMap { raw in
                let points = (raw["p"] as? [Any] ?? []).compactMap(point)
                guard points.count >= 2 else { return nil }
                return Shape(points: points, color: raw["color"] as? String ?? "ink", fill: raw["fill"] as? String,
                             isClosed: raw["closed"] as? Bool ?? false, isSmooth: raw["smooth"] as? Bool ?? false,
                             width: CGFloat((raw["w"] as? NSNumber)?.doubleValue ?? 1.8))
            }
            let arrows: [Arrow] = (value["arrows"] as? [[String: Any]] ?? []).compactMap { raw in
                guard let from = point(raw["a"]), let to = point(raw["b"]) else { return nil }
                return Arrow(from: from, to: to, color: raw["color"] as? String ?? "ink", control: point(raw["c"]))
            }
            let parts: [Part] = (value["parts"] as? [[String: Any]] ?? []).compactMap { raw in
                guard let id = raw["id"] as? String, let anchor = point(raw["at"]) else { return nil }
                return Part(id: id, english: raw["en"] as? String ?? id, persian: raw["fa"] as? String ?? id, anchor: anchor)
            }
            diagrams[name] = WhiteboardDiagram(name: name, description: value["en"] as? String ?? name, keywords: value["keywords"] as? String ?? "",
                                               height: CGFloat((value["h"] as? NSNumber)?.doubleValue ?? 100), shapes: shapes, arrows: arrows, parts: parts)
        }
        return diagrams
    }
}

// MARK: - Scene

/// One row of a sketch. The model says what to draw; the card lays it out, so
/// nothing ever overlaps.
struct WhiteboardElement: Equatable {
    enum Kind: String { case pair, chain, boxes, flow, note, heading, big, split, parts, sketch, diagram, picture, model, steps, cycle, layers, bars, formula, plot, table }
    struct Mark: Equatable { var x: Double; var y: Double; var text: String }
    struct Arrow: Equatable { var x1: Double; var y1: Double; var x2: Double; var y2: Double; var color: String; var label: String }
    struct Shape: Equatable { var points: [CGPoint]; var color: String; var fill: String; var isClosed: Bool; var isSmooth: Bool }
    struct Bar: Equatable { var label: String; var value: Double; var valueText: String }

    var kind: Kind
    var text = ""
    var left = "", right = "", label = ""
    var items: [String] = []
    var colors: [String] = []
    var leftTitle = "", rightTitle = ""
    var leftItems: [String] = [], rightItems: [String] = []
    var shapes: [Shape] = []
    var marks: [Mark] = []
    var arrows: [Arrow] = []
    var bars: [Bar] = []
    var diagramName = ""
    var diagramLabels: [String] = []
    /// A picture: what it shows, and the words to look up an icon or a photo with.
    var pictureSubject = ""
    var pictureWords: [String] = []
    var drawing: WhiteboardDrawing?
    var photo: CGImage?
    /// They asked what it really looks like: a photo beats an icon.
    var wantsPhoto = false
    /// Nothing more is coming for this row.
    var isDrawingFailed = false
    var modelSpec: WhiteboardModelSpec?
    /// A 3D model still being built from a real photo.
    var isBuildingModel = false
    /// Small pictures inside chain and box rows, one per item (nil when there's none).
    var itemIcons: [WhiteboardDrawing?] = []

    /// A formula: its LaTeX, and the typeset picture once it's ready.
    var latex = ""
    var formulaImage: CGImage?
    /// A plot: the functions, the x range, which key points to mark.
    var functions: [String] = []
    var xRange: ClosedRange<Double> = -10...10
    var plotMarks: Set<String> = []
    /// A table: its header and rows.
    var tableRows: [[String]] = []

    /// A 3D model made from what the user pointed at.
    init(modelSpec: WhiteboardModelSpec) {
        kind = .model
        self.modelSpec = modelSpec
    }

    init?(json: [String: Any]) {
        guard let typeName = (json["t"] ?? json["type"]) as? String, let kind = Kind(rawValue: typeName.lowercased()) else { return nil }
        self.kind = kind
        func string(_ key: String) -> String { (json[key] as? String) ?? (json[key] as? NSNumber)?.stringValue ?? "" }
        func strings(_ raw: Any?) -> [String] { (raw as? [Any])?.map { "\($0)" } ?? [] }
        func number(_ value: Any?) -> Double { (value as? NSNumber)?.doubleValue ?? Double(value as? String ?? "") ?? 0 }
        text = string("text").isEmpty ? string("name") : string("text")
        left = string("left"); right = string("right"); label = string("label")
        colors = strings(json["colors"]).map { $0.lowercased() }
        if let color = json["color"] as? String { colors = [color.lowercased()] + colors }
        if let leftColor = json["leftColor"] as? String { colors = [leftColor.lowercased(), (json["rightColor"] as? String ?? "red").lowercased()] }
        if let leftSide = (json["leftSide"] ?? json["l"]) as? [String: Any] { leftTitle = leftSide["title"] as? String ?? ""; leftItems = strings(leftSide["items"]) }
        if let rightSide = (json["rightSide"] ?? json["r"]) as? [String: Any] { rightTitle = rightSide["title"] as? String ?? ""; rightItems = strings(rightSide["items"]) }
        func points(_ raw: Any?) -> [CGPoint] {
            ((raw as? [[Any]]) ?? []).compactMap { pair in pair.count >= 2 ? CGPoint(x: number(pair[0]), y: number(pair[1])) : nil }
        }
        for rawShape in json["shapes"] as? [[String: Any]] ?? [] {
            let shapePoints = points(rawShape["points"])
            guard shapePoints.count >= 2 else { continue }
            shapes.append(Shape(points: shapePoints, color: (rawShape["color"] as? String ?? "ink").lowercased(), fill: (rawShape["fill"] as? String ?? "none").lowercased(),
                                isClosed: rawShape["closed"] as? Bool ?? false, isSmooth: rawShape["smooth"] as? Bool ?? false))
        }
        marks = (json["labels"] as? [[String: Any]] ?? []).compactMap { raw in
            guard let markText = raw["text"] as? String else { return nil }
            return Mark(x: number(raw["x"]), y: number(raw["y"]), text: markText)
        }
        arrows = (json["arrows"] as? [[String: Any]] ?? []).map { raw in
            Arrow(x1: number(raw["x1"]), y1: number(raw["y1"]), x2: number(raw["x2"]), y2: number(raw["y2"]),
                  color: (raw["color"] as? String ?? "ink").lowercased(), label: raw["label"] as? String ?? "")
        }
        if kind == .bars {
            bars = (json["items"] as? [[String: Any]] ?? []).compactMap { raw in
                guard let barLabel = raw["label"] as? String else { return nil }
                let valueText = (raw["text"] as? String) ?? (raw["value"] as? NSNumber)?.stringValue ?? (raw["value"] as? String ?? "")
                return Bar(label: barLabel, value: number(raw["value"]), valueText: valueText)
            }
        } else {
            items = strings(json["items"])
        }
        if kind == .formula {
            latex = string("latex").isEmpty ? string("text") : string("latex")
            // "\frac" written with one backslash arrives as a form feed and "rac": put the commands back.
            latex = latex.replacingOccurrences(of: "\u{0C}", with: "\\f").replacingOccurrences(of: "\t", with: "\\t").replacingOccurrences(of: "\u{08}", with: "\\b")
                .replacingOccurrences(of: "\r", with: "\\r").replacingOccurrences(of: "\n", with: "\\n")
            latex = latex.trimmingCharacters(in: CharacterSet(charactersIn: "$ ")).replacingOccurrences(of: "\\[", with: "").replacingOccurrences(of: "\\]", with: "")
        }
        if kind == .plot {
            functions = (json["fn"] as? String).map { [$0] } ?? strings(json["fn"]) + strings(json["functions"])
            functions = Array(functions.filter { MathExpression($0) != nil }.prefix(3))
            if let range = json["x"] as? [Any], range.count == 2 {
                let low = number(range[0]), high = number(range[1])
                if high > low { xRange = low...high }
            }
            plotMarks = Set(strings(json["mark"]).map { $0.lowercased() })
            if plotMarks.isEmpty { plotMarks = ["roots", "min", "max"] }
        }
        if kind == .table {
            tableRows = ((json["rows"] as? [[Any]]) ?? []).prefix(10).map { $0.prefix(5).map { "\($0)" } }
            if let header = json["header"] as? [Any] { tableRows.insert(header.prefix(5).map { "\($0)" }, at: 0) }
        }
        if kind == .diagram {
            diagramName = string("name").lowercased().replacingOccurrences(of: " ", with: "_")
            diagramLabels = strings(json["labels"]).map { $0.lowercased() }
            // A diagram that isn't in the library still gets a picture.
            if WhiteboardDiagram.library[diagramName] == nil { self.kind = .picture }
        }
        if self.kind == .picture {
            pictureSubject = string("name").isEmpty ? string("text") : string("name")
            let libraryName = pictureSubject.lowercased().replacingOccurrences(of: " ", with: "_")
            if WhiteboardDiagram.library[libraryName] != nil {
                self.kind = .diagram
                diagramName = libraryName
                diagramLabels = strings(json["labels"]).map { $0.lowercased() }
            } else {
                items = strings(json["labels"])
                pictureWords = strings(json["words"])
                wantsPhoto = (json["real"] as? Bool) ?? false
                drawing = WhiteboardIcons.drawing(for: [pictureSubject] + pictureWords)
                if pictureSubject.isEmpty && drawing == nil { return nil }
            }
        }
        if self.kind == .model {
            diagramLabels = strings(json["labels"])
            pictureSubject = string("name")
            pictureWords = strings(json["words"])
            if let fromLibrary = WhiteboardModelSpec.find(pictureSubject) {
                modelSpec = fromLibrary
            } else if pictureSubject.isEmpty {
                return nil
            } else {
                // Not in the library: it gets built from a real photo.
                isBuildingModel = true
            }
        }
        if kind == .chain || kind == .boxes, let iconNames = json["icons"] as? [Any] {
            itemIcons = iconNames.prefix(items.count).map { WhiteboardIcons.drawing(for: ["\($0)"]) }
            if itemIcons.allSatisfy({ $0 == nil }) { itemIcons = [] }
        }
        switch self.kind {
        case .pair: if left.isEmpty && right.isEmpty { return nil }
        case .chain, .boxes, .flow, .steps, .cycle, .layers: if items.isEmpty { return nil }
        case .note, .heading, .big: if text.isEmpty { return nil }
        case .split: if leftItems.isEmpty && rightItems.isEmpty { return nil }
        case .parts: if items.isEmpty { return nil }
        case .sketch: if shapes.isEmpty && marks.isEmpty { return nil }
        case .bars: if bars.isEmpty { return nil }
        case .formula: if latex.isEmpty { return nil }
        case .plot: if functions.isEmpty { return nil }
        case .table: if tableRows.count < 2 { return nil }
        case .diagram, .picture, .model: break
        }
    }

    /// Height of this row on the card, in points.
    var rowHeight: CGFloat {
        switch kind {
        case .pair: return 46
        case .chain: return itemIcons.isEmpty ? 46 : 84
        case .boxes: return itemIcons.isEmpty ? 42 : 80
        case .flow: return 34
        case .note: return 24
        case .heading: return 30
        case .big: return 40
        case .split: return 34 + CGFloat(max(leftItems.count, rightItems.count, 1)) * 24
        case .parts: return CGFloat(max(3, (items.count + 1) / 2)) * 40 + 10
        case .sketch: return 200
        case .diagram: return 270
        case .picture: return 220
        case .model: return 330
        case .steps: return CGFloat(items.count) * 32
        case .cycle: return 190
        case .layers: return CGFloat(items.count) * 34
        case .bars: return CGFloat(bars.count) * 30
        case .formula: return formulaImage.map { min(110, max(44, CGFloat($0.height) / 2.2)) } ?? 56
        case .plot: return 230
        case .table: return CGFloat(tableRows.count) * 28 + 4
        }
    }
}

/// Reads a sketch while it streams: the header fields and every row whose JSON
/// object is complete, so drawing can start long before the model is done.
/// Scans only the new bytes each time, so a long sketch costs nothing extra.
struct WhiteboardStreamParser {
    private(set) var windowTitle = ""
    private(set) var title = ""
    private(set) var subtitle = ""
    private(set) var elements: [WhiteboardElement] = []
    private(set) var declinedToDraw = false
    private var rowsStartOffset: Int?
    private var scannedByteCount = 0

    mutating func update(with text: String) {
        let bytes = Array(text.utf8)
        if rowsStartOffset == nil {
            if text.range(of: #""draw"\s*:\s*false"#, options: .regularExpression) != nil { declinedToDraw = true; return }
            windowTitle = Self.stringField("window", in: text) ?? windowTitle
            title = Self.stringField("title", in: text) ?? title
            subtitle = Self.stringField("subtitle", in: text) ?? subtitle
            guard let rowsKey = text.range(of: #""(?:rows|elements)"\s*:\s*\["#, options: .regularExpression) else { return }
            rowsStartOffset = text.utf8.distance(from: text.utf8.startIndex, to: rowsKey.upperBound)
            scannedByteCount = rowsStartOffset ?? 0
        }
        var index = scannedByteCount
        let openBrace = UInt8(ascii: "{"), closeBrace = UInt8(ascii: "}"), quote = UInt8(ascii: "\""), backslash = UInt8(ascii: "\\")
        while index < bytes.count {
            guard let objectStart = bytes[index...].firstIndex(of: openBrace) else { return }
            var depth = 0, isInString = false, isEscaped = false, objectEnd: Int?
            for position in objectStart..<bytes.count {
                let byte = bytes[position]
                if isInString {
                    if isEscaped { isEscaped = false } else if byte == backslash { isEscaped = true } else if byte == quote { isInString = false }
                    continue
                }
                if byte == quote { isInString = true }
                else if byte == openBrace { depth += 1 }
                else if byte == closeBrace { depth -= 1; if depth == 0 { objectEnd = position; break } }
            }
            guard let objectEnd else { return } // incomplete — wait for more text
            if let json = try? JSONSerialization.jsonObject(with: Data(bytes[objectStart...objectEnd])) as? [String: Any],
               let element = WhiteboardElement(json: json), elements.count < 10 {
                elements.append(element)
            }
            index = objectEnd + 1
            scannedByteCount = index
        }
    }

    private static func stringField(_ name: String, in text: String) -> String? {
        guard let regex = try? NSRegularExpression(pattern: "\"\(name)\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\""),
              let match = regex.firstMatch(in: text, range: NSRange(text.startIndex..., in: text)),
              let range = Range(match.range(at: 1), in: text) else { return nil }
        return String(text[range]).replacingOccurrences(of: "\\\"", with: "\"")
    }
}

// MARK: - Model shown by the card

/// The pen's position inside the row being drawn. Separate from the model so
/// only that one row redraws while the pen moves.
@MainActor
final class WhiteboardPen: ObservableObject {
    @Published var progress: Double = 0
}

@MainActor
final class WhiteboardModel: ObservableObject {
    @Published var windowTitle = ""
    @Published var title = ""
    @Published var subtitle = ""
    @Published var elements: [WhiteboardElement] = []
    /// How many rows are fully drawn; the next one is being drawn.
    @Published var drawnCount = 0
    let pen = WhiteboardPen()
    var isStreamFinished = false
    private var drawingTask: Task<Void, Never>?

    var isPersian: Bool { SpokenLanguage.detect(in: title + " " + windowTitle) == .persian }

    func apply(_ parser: WhiteboardStreamParser) {
        if windowTitle != parser.windowTitle { windowTitle = parser.windowTitle }
        if title != parser.title { title = parser.title }
        if subtitle != parser.subtitle { subtitle = parser.subtitle }
        if parser.elements.count > elements.count {
            var updated = parser.elements
            // Keep what has already arrived for earlier rows.
            for index in elements.indices where elements[index].kind == .picture || elements[index].kind == .model || elements[index].kind == .formula {
                updated[index] = elements[index]
            }
            elements = updated
            startDrawingIfNeeded()
        }
    }

    /// A formula has been typeset.
    func setFormula(_ image: CGImage?, forRow index: Int) {
        guard elements.indices.contains(index), elements[index].kind == .formula, let image else { return }
        elements[index].formulaImage = image
    }

    /// The real photo for a picture row has arrived (or won't).
    func setPhoto(_ photo: CGImage?, forRow index: Int) {
        guard elements.indices.contains(index), elements[index].kind == .picture else { return }
        elements[index].photo = photo
        elements[index].isDrawingFailed = photo == nil
    }

    /// The 3D model has been built; without one, the row falls back to a flat picture.
    func setModel(_ spec: WhiteboardModelSpec?, forRow index: Int) {
        guard elements.indices.contains(index), elements[index].kind == .model else { return }
        elements[index].isBuildingModel = false
        if let spec {
            elements[index].modelSpec = spec
        } else {
            elements[index].kind = .picture
            elements[index].items = elements[index].diagramLabels
            elements[index].drawing = WhiteboardIcons.drawing(for: [elements[index].pictureSubject] + elements[index].pictureWords)
            elements[index].isDrawingFailed = true
        }
    }

    /// Shows one model straight away, for something the user pointed at.
    func show(modelSpec: WhiteboardModelSpec, window: String, title: String) {
        windowTitle = window
        self.title = title
        elements = [WhiteboardElement(modelSpec: modelSpec)]
        drawnCount = 1
        isStreamFinished = true
    }

    func reset() {
        drawingTask?.cancel()
        drawingTask = nil
        windowTitle = ""; title = ""; subtitle = ""
        elements = []; drawnCount = 0; pen.progress = 0
        isStreamFinished = false
    }

    /// Draws queued rows one by one, at about 25 frames a second.
    private func startDrawingIfNeeded() {
        guard drawingTask == nil else { return }
        drawingTask = Task { [weak self] in
            while let self, !Task.isCancelled, self.drawnCount < self.elements.count {
                let duration: Double
                switch self.elements[self.drawnCount].kind {
                case .note, .heading, .big: duration = 0.4
                case .diagram: duration = 2.4
                case .picture: duration = 1.6
                case .plot: duration = 1.6
                case .formula: duration = 0.6
                case .table: duration = 1.0
                case .model: duration = 0.3
                case .sketch, .parts, .split, .cycle: duration = 1.3
                case .steps, .layers, .bars: duration = 1.0
                default: duration = 0.7
                }
                let frameCount = max(1, Int(duration * 25))
                for frame in 1...frameCount {
                    try? await Task.sleep(nanoseconds: 40_000_000)
                    if Task.isCancelled { return }
                    self.pen.progress = Double(frame) / Double(frameCount)
                }
                self.pen.progress = 0
                self.drawnCount += 1
            }
            self?.drawingTask = nil
        }
    }
}

// MARK: - Window

private final class WhiteboardPanel: NSPanel {
    init() {
        super.init(contentRect: NSRect(x: 0, y: 0, width: 480, height: 520), styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        isFloatingPanel = true
        isOpaque = false
        backgroundColor = .clear
        hasShadow = true
        level = .floating
        collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .ignoresCycle]
        isMovableByWindowBackground = true
        hidesOnDeactivate = false
    }

    override var canBecomeKey: Bool { false }
    override var canBecomeMain: Bool { false }
}

private final class WhiteboardHostingView<Content: View>: NSHostingView<Content> {
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
}

@MainActor
final class WhiteboardCardController {
    static let cardSize = CGSize(width: 480, height: 520)
    static let headerHeight: CGFloat = 26 + 16 + 34 + 10
    let model = WhiteboardModel()
    private lazy var panel: WhiteboardPanel = {
        let panel = WhiteboardPanel()
        panel.contentView = WhiteboardHostingView(rootView: WhiteboardCardView(model: model, onClose: { [weak self] in self?.close() }))
        return panel
    }()

    var isVisible: Bool { panel.isVisible }

    /// Opens a fresh card beside the content: on the side of the screen away from the cursor.
    func open() {
        model.reset()
        guard let screen = NSScreen.screens.first(where: { $0.frame.contains(NSEvent.mouseLocation) }) ?? NSScreen.main else { return }
        let visibleFrame = screen.visibleFrame
        let isCursorOnRight = NSEvent.mouseLocation.x > visibleFrame.midX
        let originX = isCursorOnRight ? visibleFrame.minX + 40 : visibleFrame.maxX - Self.cardSize.width - 40
        // Start small near the upper middle; the card grows downward as rows arrive.
        let startHeight: CGFloat = 260
        let originY = min(visibleFrame.maxY - 40, visibleFrame.midY + Self.cardSize.height / 2) - startHeight
        panel.setFrame(NSRect(x: originX, y: originY, width: Self.cardSize.width, height: startHeight), display: true)
        panel.alphaValue = 0
        panel.orderFrontRegardless()
        NSAnimationContext.runAnimationGroup { context in
            context.duration = 0.18
            panel.animator().alphaValue = 1
        }
    }

    /// Grows (or shrinks) the card to fit its rows, keeping its top edge in place.
    func fitToContent() {
        guard panel.isVisible else { return }
        let header = Self.headerHeight + (model.subtitle.isEmpty ? 0 : 22)
        let neededHeight = header + WhiteboardRenderer.contentHeight(for: model.elements) + 14
        let visibleFrame = (panel.screen ?? NSScreen.main)?.visibleFrame ?? .zero
        let height = min(max(260, neededHeight), visibleFrame.height - 40)
        var frame = panel.frame
        guard abs(frame.height - height) > 2 else { return }
        frame.origin.y += frame.height - height
        frame.size.height = height
        if frame.minY < visibleFrame.minY + 10 { frame.origin.y = visibleFrame.minY + 10 }
        panel.setFrame(frame, display: true, animate: false)
    }

    func close() {
        guard panel.isVisible else { return }
        model.reset()
        panel.orderOut(nil)
    }
}

// MARK: - Views

enum WhiteboardInk {
    static let paper = Color(hex: "#FBF8EF")
    static let titleBar = Color(hex: "#EFEBDD")
    static let grid = Color(hex: "#ECE7DA")
    static let ink = Color(hex: "#2B2B2B")
    static let gray = Color(hex: "#8A8578")
    static let pen = Color(hex: "#E8B923")

    static func stroke(_ name: String) -> Color {
        switch name {
        case "blue": return Color(hex: "#3D73C8")
        case "red": return Color(hex: "#E06A55")
        case "green": return Color(hex: "#4E9A4E")
        case "yellow": return Color(hex: "#D9A300")
        case "purple": return Color(hex: "#8A6CD8")
        case "orange": return Color(hex: "#E58A2F")
        case "gray", "grey": return Color(hex: "#8E8A80")
        default: return ink
        }
    }

    static func fill(_ name: String) -> Color? {
        switch name {
        case "blue": return Color(hex: "#CFE0F5")
        case "red": return Color(hex: "#F7D3CC")
        case "green": return Color(hex: "#D5EDD0")
        case "yellow": return Color(hex: "#FCEFC0")
        case "purple": return Color(hex: "#E3DAF5")
        case "orange": return Color(hex: "#FBE0C8")
        case "gray", "grey": return Color(hex: "#E2E0DA")
        case "ink": return Color(hex: "#3A3A40")
        default: return nil
        }
    }

    /// Handwriting for Latin text; Vazirmatn for Persian.
    static func font(_ size: CGFloat, for text: String) -> Font {
        SpokenLanguage.detect(in: text) == .persian
            ? .custom("Vazirmatn", size: size * 0.82)
            : .custom("Patrick Hand", size: size)
    }
}

struct WhiteboardCardView: View {
    @ObservedObject var model: WhiteboardModel
    let onClose: () -> Void

    var body: some View {
        VStack(spacing: 0) {
            ZStack {
                Text(model.windowTitle.isEmpty ? "brains is sketching…" : model.windowTitle)
                    .font(WhiteboardInk.font(13, for: model.windowTitle))
                    .foregroundColor(WhiteboardInk.gray)
                    .lineLimit(1)
                HStack {
                    Button(action: onClose) {
                        Circle().fill(Color(hex: "#FF5F57")).frame(width: 11, height: 11)
                    }
                    .buttonStyle(.plain)
                    .help("Close")
                    Spacer()
                }
                .padding(.leading, 10)
            }
            .frame(height: 26)
            .background(WhiteboardInk.titleBar)

            VStack(alignment: .leading, spacing: 2) {
                Text(model.title)
                    .font(WhiteboardInk.font(26, for: model.title))
                    .foregroundColor(WhiteboardInk.ink)
                    .lineLimit(1)
                    .minimumScaleFactor(0.6)
                    .frame(maxWidth: .infinity, alignment: SpokenLanguage.detect(in: model.title) == .persian ? .trailing : .leading)
                if !model.subtitle.isEmpty {
                    Text(model.subtitle)
                        .font(WhiteboardInk.font(16, for: model.subtitle))
                        .foregroundColor(WhiteboardInk.gray)
                        .lineLimit(1)
                        .minimumScaleFactor(0.7)
                        .frame(maxWidth: .infinity, alignment: SpokenLanguage.detect(in: model.subtitle) == .persian ? .trailing : .leading)
                }
            }
            .padding(.horizontal, 22)
            .padding(.top, 16)

            ZStack {
                WhiteboardFinishedRows(model: model)
                WhiteboardLiveRow(model: model, pen: model.pen)
                WhiteboardModelOverlay(model: model)
            }
            .padding(.horizontal, 14)
            .padding(.bottom, 14)
        }
        .background(
            ZStack {
                WhiteboardInk.paper
                GridPaper()
            }
        )
        .clipShape(RoundedRectangle(cornerRadius: 10, style: .continuous))
        .overlay(RoundedRectangle(cornerRadius: 10, style: .continuous).stroke(Color.black.opacity(0.08), lineWidth: 1))
        .environment(\.layoutDirection, .leftToRight)
    }
}

private struct GridPaper: View {
    var body: some View {
        Canvas { context, size in
            var path = Path()
            let spacing: CGFloat = 18
            var x: CGFloat = 0
            while x < size.width { path.move(to: CGPoint(x: x, y: 0)); path.addLine(to: CGPoint(x: x, y: size.height)); x += spacing }
            var y: CGFloat = 26
            while y < size.height { path.move(to: CGPoint(x: 0, y: y)); path.addLine(to: CGPoint(x: size.width, y: y)); y += spacing }
            context.stroke(path, with: .color(WhiteboardInk.grid), lineWidth: 0.6)
        }
    }
}

/// The 3D model, placed exactly over its row once the pen reaches it.
private struct WhiteboardModelOverlay: View {
    @ObservedObject var model: WhiteboardModel

    var body: some View {
        GeometryReader { geometry in
            if let index = model.elements.firstIndex(where: { $0.modelSpec != nil }), index <= model.drawnCount, let spec = model.elements[index].modelSpec {
                let scale = WhiteboardRenderer.fittingScale(for: model.elements, height: geometry.size.height)
                let rect = WhiteboardRenderer.rowRects(for: model.elements, width: geometry.size.width / scale)[index]
                WhiteboardModel3DView(spec: spec, labels: model.elements[index].diagramLabels, isPersian: model.isPersian)
                    .id(spec.name)
                    .frame(width: rect.width * scale, height: rect.height * scale)
                    .position(x: rect.midX * scale, y: rect.midY * scale)
            }
        }
    }
}

/// Rows the pen has finished: a still picture until another row completes.
private struct WhiteboardFinishedRows: View {
    @ObservedObject var model: WhiteboardModel

    var body: some View {
        Canvas { context, size in
            let scale = WhiteboardRenderer.fittingScale(for: model.elements, height: size.height)
            context.scaleBy(x: scale, y: scale)
            let rects = WhiteboardRenderer.rowRects(for: model.elements, width: size.width / scale)
            for index in 0..<min(model.drawnCount, model.elements.count) {
                _ = WhiteboardRenderer.draw(model.elements[index], index: index, progress: 1, in: rects[index], isPersian: model.isPersian, context: &context)
            }
        }
    }
}

/// The one row being drawn right now, with the pen.
private struct WhiteboardLiveRow: View {
    @ObservedObject var model: WhiteboardModel
    @ObservedObject var pen: WhiteboardPen

    var body: some View {
        Canvas { context, size in
            let index = model.drawnCount
            guard index < model.elements.count, pen.progress > 0 else { return }
            let scale = WhiteboardRenderer.fittingScale(for: model.elements, height: size.height)
            context.scaleBy(x: scale, y: scale)
            let rects = WhiteboardRenderer.rowRects(for: model.elements, width: size.width / scale)
            if let penPoint = WhiteboardRenderer.draw(model.elements[index], index: index, progress: pen.progress, in: rects[index], isPersian: model.isPersian, context: &context) {
                WhiteboardRenderer.drawPen(at: penPoint, context: &context)
            }
        }
    }
}

/// Hand-drawn rendering: slightly wobbly strokes (stable per row), soft fills,
/// handwriting labels. Each row draws inside its own rectangle. Returns where
/// the pen is for the row being drawn.
enum WhiteboardRenderer {
    static let rowSpacing: CGFloat = 14

    static func rowRects(for elements: [WhiteboardElement], width: CGFloat) -> [CGRect] {
        var y: CGFloat = 6
        return elements.map { element in
            let rect = CGRect(x: 0, y: y, width: width, height: element.rowHeight)
            y += element.rowHeight + rowSpacing
            return rect
        }
    }

    static func contentHeight(for elements: [WhiteboardElement]) -> CGFloat {
        elements.reduce(6) { $0 + $1.rowHeight + rowSpacing }
    }

    /// Shrinks the drawing if it's taller than the card can get on this screen.
    static func fittingScale(for elements: [WhiteboardElement], height: CGFloat) -> CGFloat {
        let needed = contentHeight(for: elements)
        return needed > height && height > 0 ? max(0.5, height / needed) : 1
    }

    private static let defaultColors = ["blue", "purple", "green", "orange", "red", "yellow"]

    static func draw(_ element: WhiteboardElement, index: Int, progress: Double, in rect: CGRect, isPersian: Bool, context: inout GraphicsContext) -> CGPoint? {
        var random = SeededRandom(seed: UInt64(index + 1) &* 2654435761)
        func color(_ itemIndex: Int) -> String {
            element.colors.isEmpty ? defaultColors[itemIndex % defaultColors.count] : element.colors[min(itemIndex, element.colors.count - 1)]
        }
        func itemProgress(_ itemIndex: Int, of count: Int) -> Double {
            let share = 1.0 / Double(count)
            return min(1, max(0, (progress - Double(itemIndex) * share) / share))
        }

        switch element.kind {
        case .pair:
            let boxWidth = min(rect.width * 0.38, max(70, textWidth(element.left, size: 21) + 36))
            let rightWidth = min(rect.width * 0.38, max(70, textWidth(element.right, size: 21) + 36))
            // Persian reads right to left, so the first box goes on the right.
            let isRightToLeft = SpokenLanguage.detect(in: element.left + element.right) == .persian
            let leftRect = isRightToLeft
                ? CGRect(x: rect.maxX - boxWidth, y: rect.minY + 2, width: boxWidth, height: rect.height - 4)
                : CGRect(x: rect.minX, y: rect.minY + 2, width: boxWidth, height: rect.height - 4)
            let rightRect = isRightToLeft
                ? CGRect(x: rect.minX, y: rect.minY + 2, width: rightWidth, height: rect.height - 4)
                : CGRect(x: rect.maxX - rightWidth, y: rect.minY + 2, width: rightWidth, height: rect.height - 4)
            let leftColor = element.colors.first ?? "blue"
            let rightColor = element.colors.count > 1 ? element.colors[1] : "red"
            let partProgress = progress * 3
            var pen = drawBox(leftRect, text: element.left, color: leftColor, progress: min(1, partProgress), random: &random, context: &context)
            if partProgress > 1 {
                let arrowStart = isRightToLeft ? CGPoint(x: leftRect.minX - 12, y: rect.midY) : CGPoint(x: leftRect.maxX + 12, y: rect.midY)
                let arrowEnd = isRightToLeft ? CGPoint(x: rightRect.maxX + 12, y: rect.midY) : CGPoint(x: rightRect.minX - 12, y: rect.midY)
                pen = drawArrow(from: arrowStart, to: arrowEnd, control: nil, color: "ink", label: element.label, progress: min(1, partProgress - 1), random: &random, context: &context)
            }
            if partProgress > 2 {
                pen = drawBox(rightRect, text: element.right, color: rightColor, progress: min(1, partProgress - 2), random: &random, context: &context)
            }
            return pen

        case .chain, .boxes:
            let isRightToLeft = SpokenLanguage.detect(in: element.items.joined(separator: " ")) == .persian
            let count = CGFloat(element.items.count)
            let gap: CGFloat = element.kind == .chain ? 34 : 10
            let boxWidth = (rect.width - gap * (count - 1)) / count
            var pen: CGPoint?
            for (itemIndex, item) in element.items.enumerated() {
                let share = itemProgress(itemIndex, of: element.items.count)
                guard share > 0 else { break }
                let slot = isRightToLeft ? element.items.count - 1 - itemIndex : itemIndex
                let boxRect = CGRect(x: rect.minX + CGFloat(slot) * (boxWidth + gap), y: rect.minY + 2, width: boxWidth, height: rect.height - 4)
                if itemIndex < element.itemIcons.count, let icon = element.itemIcons[itemIndex] {
                    pen = drawBox(boxRect, text: "", color: color(itemIndex), progress: min(1, share * 1.4), random: &random, context: &context)
                    drawDrawing(icon, in: CGRect(x: boxRect.midX - 19, y: boxRect.minY + 5, width: 38, height: 38), progress: min(1, share * 1.4), background: false, context: &context)
                    if share > 0.4 {
                        drawLabel(item, at: CGPoint(x: boxRect.midX, y: boxRect.maxY - 15), size: fittingFontSize(item, width: boxRect.width - 8, base: 18), color: WhiteboardInk.ink, opacity: (share - 0.4) / 0.6, context: &context)
                    }
                } else {
                    pen = drawBox(boxRect, text: item, color: color(itemIndex), progress: min(1, share * 1.4), random: &random, context: &context)
                }
                if element.kind == .chain, itemIndex < element.items.count - 1, share > 0.7 {
                    let arrowStart = isRightToLeft ? CGPoint(x: boxRect.minX - 5, y: rect.midY) : CGPoint(x: boxRect.maxX + 5, y: rect.midY)
                    let arrowEnd = isRightToLeft ? CGPoint(x: boxRect.minX - gap + 5, y: rect.midY) : CGPoint(x: boxRect.maxX + gap - 5, y: rect.midY)
                    pen = drawArrow(from: arrowStart, to: arrowEnd, control: nil, color: "ink", label: "", progress: min(1, (share - 0.7) / 0.3), random: &random, context: &context)
                }
            }
            return pen

        case .flow:
            let isRightToLeft = SpokenLanguage.detect(in: element.items.joined(separator: " ")) == .persian
            let slotWidth = rect.width / CGFloat(element.items.count)
            var pen: CGPoint?
            for (itemIndex, item) in element.items.enumerated() {
                let share = itemProgress(itemIndex, of: element.items.count)
                guard share > 0 else { break }
                let slot = isRightToLeft ? element.items.count - 1 - itemIndex : itemIndex
                let center = CGPoint(x: rect.minX + slotWidth * (CGFloat(slot) + (isRightToLeft ? 0.6 : 0.4)), y: rect.midY)
                drawLabel(item, at: center, size: fittingFontSize(item, width: slotWidth * 0.66, base: 21), color: WhiteboardInk.ink, opacity: min(1, share * 2), context: &context)
                pen = CGPoint(x: center.x + 18, y: center.y + 10)
                if itemIndex < element.items.count - 1, share > 0.5 {
                    let direction: CGFloat = isRightToLeft ? -1 : 1
                    pen = drawArrow(from: CGPoint(x: center.x + direction * slotWidth * 0.34, y: rect.midY), to: CGPoint(x: center.x + direction * slotWidth * 0.66, y: rect.midY),
                                    control: nil, color: "ink", label: "", progress: min(1, (share - 0.5) * 2), random: &random, context: &context)
                }
            }
            return pen

        case .note, .heading, .big:
            let fontSize: CGFloat = element.kind == .big ? 28 : (element.kind == .heading ? 22 : 18)
            let textColor = element.kind == .note ? WhiteboardInk.gray : WhiteboardInk.ink
            let isTextPersian = SpokenLanguage.detect(in: element.text) == .persian
            let resolved = context.resolve(Text(element.text).font(WhiteboardInk.font(fittingFontSize(element.text, width: rect.width, base: fontSize), for: element.text)).foregroundColor(textColor))
            let textSize = resolved.measure(in: CGSize(width: rect.width, height: rect.height))
            let originX = element.kind == .big ? rect.midX - textSize.width / 2 : (isTextPersian ? rect.maxX - textSize.width : rect.minX)
            let origin = CGPoint(x: originX, y: rect.midY - textSize.height / 2)
            if element.kind == .big {
                // A yellow highlighter swipe under the takeaway.
                let swipe = CGRect(x: origin.x - 8, y: origin.y + textSize.height * 0.55, width: (textSize.width + 16) * min(1, progress * 1.5), height: textSize.height * 0.4)
                context.fill(Path(roundedRect: swipe, cornerRadius: 4), with: .color(Color(hex: "#FCEFC0")))
            }
            var revealContext = context
            let revealWidth = textSize.width * progress
            let revealX = isTextPersian && element.kind != .big ? origin.x + textSize.width - revealWidth : origin.x
            revealContext.clip(to: Path(CGRect(x: revealX - 2, y: origin.y - 4, width: revealWidth + 4, height: textSize.height + 8)))
            revealContext.draw(resolved, at: origin, anchor: .topLeading)
            return CGPoint(x: isTextPersian ? revealX : origin.x + revealWidth, y: origin.y + textSize.height * 0.8)

        case .split:
            let columnWidth = (rect.width - 20) / 2
            var pen: CGPoint?
            // Persian comparisons start from the right column.
            let isRightToLeft = SpokenLanguage.detect(in: element.leftTitle + element.rightTitle) == .persian
            for (side, (title, sideItems)) in [(element.leftTitle, element.leftItems), (element.rightTitle, element.rightItems)].enumerated() {
                let sideProgress = (progress - Double(side) * 0.5) / 0.5
                guard sideProgress > 0 else { break }
                let column = isRightToLeft ? 1 - side : side
                let columnX = rect.minX + CGFloat(column) * (columnWidth + 20)
                let titleColor = stroke(color(side))
                drawLabel(title, at: CGPoint(x: columnX + columnWidth / 2, y: rect.minY + 12), size: fittingFontSize(title, width: columnWidth, base: 21), color: titleColor, opacity: min(1, sideProgress * 3), context: &context)
                var underline = Path()
                underline.move(to: CGPoint(x: columnX + 10, y: rect.minY + 26))
                underline.addLine(to: CGPoint(x: columnX + columnWidth - 10, y: rect.minY + 27 + random.next(in: -1...1)))
                context.stroke(underline.trimmedPath(from: 0, to: min(1, sideProgress * 2)), with: .color(titleColor), style: StrokeStyle(lineWidth: 1.6, lineCap: .round))
                for (itemIndex, item) in sideItems.enumerated() {
                    let share = sideProgress * Double(sideItems.count + 1) - Double(itemIndex + 1)
                    guard share > 0 else { break }
                    let center = CGPoint(x: columnX + columnWidth / 2, y: rect.minY + 46 + CGFloat(itemIndex) * 24)
                    drawLabel("• " + item, at: center, size: fittingFontSize(item, width: columnWidth - 16, base: 18), color: WhiteboardInk.ink, opacity: min(1, share), context: &context)
                    pen = CGPoint(x: center.x + 30, y: center.y + 8)
                }
            }
            return pen

        case .parts:
            // The thing in the middle, its parts listed on both sides with arrows pointing at it.
            let centerRect = CGRect(x: rect.midX - rect.width * 0.17, y: rect.midY - 28, width: rect.width * 0.34, height: 56)
            var pen = drawBox(centerRect, text: element.text.isEmpty ? element.label : element.text, color: color(0), progress: min(1, progress * 3), random: &random, context: &context)
            let partsProgress = (progress - 0.33) / 0.67
            guard partsProgress > 0 else { return pen }
            let perSide = Int(ceil(Double(element.items.count) / 2))
            for (itemIndex, item) in element.items.enumerated() {
                let share = partsProgress * Double(element.items.count) - Double(itemIndex)
                guard share > 0 else { break }
                let isLeft = itemIndex < perSide
                let slot = isLeft ? itemIndex : itemIndex - perSide
                let slotCount = isLeft ? perSide : element.items.count - perSide
                let y = rect.minY + rect.height * (CGFloat(slot) + 0.5) / CGFloat(max(1, slotCount))
                let labelWidth = rect.width * 0.28
                let labelRect = CGRect(x: isLeft ? rect.minX : rect.maxX - labelWidth, y: y - 15, width: labelWidth, height: 30)
                _ = drawBox(labelRect, text: item, color: "none", progress: min(1, share * 1.5), random: &random, context: &context)
                if share > 0.6 {
                    let start = CGPoint(x: isLeft ? labelRect.maxX + 4 : labelRect.minX - 4, y: y)
                    let end = CGPoint(x: isLeft ? centerRect.minX - 4 : centerRect.maxX + 4, y: centerRect.midY + (y - centerRect.midY) * 0.4)
                    pen = drawArrow(from: start, to: end, control: nil, color: color(itemIndex + 1), label: "", progress: min(1, (share - 0.6) / 0.4), random: &random, context: &context)
                }
            }
            return pen

        case .steps:
            // A numbered list, top to bottom.
            let isRightToLeft = SpokenLanguage.detect(in: element.items.joined(separator: " ")) == .persian
            var pen: CGPoint?
            for (itemIndex, item) in element.items.enumerated() {
                let share = itemProgress(itemIndex, of: element.items.count)
                guard share > 0 else { break }
                let y = rect.minY + 32 * CGFloat(itemIndex) + 16
                let circleCenter = CGPoint(x: isRightToLeft ? rect.maxX - 13 : rect.minX + 13, y: y)
                let circle = Path(ellipseIn: CGRect(x: circleCenter.x - 11, y: y - 11, width: 22, height: 22))
                context.fill(circle, with: .color((WhiteboardInk.fill(color(itemIndex)) ?? .white).opacity(min(1, share * 3))))
                context.stroke(circle.trimmedPath(from: 0, to: min(1, share * 2)), with: .color(stroke(color(itemIndex))), lineWidth: 1.6)
                drawLabel(persianDigitsIfNeeded(itemIndex + 1, isPersian: isRightToLeft), at: circleCenter, size: 16, color: WhiteboardInk.ink, opacity: min(1, share * 3), context: &context)
                let textWidthAvailable = rect.width - 36
                let resolved = context.resolve(Text(item).font(WhiteboardInk.font(fittingFontSize(item, width: textWidthAvailable, base: 19), for: item)).foregroundColor(WhiteboardInk.ink))
                var textContext = context
                textContext.opacity = min(1, max(0, (share - 0.3) / 0.5))
                textContext.draw(resolved, at: CGPoint(x: isRightToLeft ? rect.maxX - 30 : rect.minX + 30, y: y), anchor: isRightToLeft ? .trailing : .leading)
                pen = CGPoint(x: circleCenter.x + (isRightToLeft ? -40 : 40), y: y + 8)
            }
            return pen

        case .cycle:
            // Items around a circle, each arrow leading to the next.
            let center = CGPoint(x: rect.midX, y: rect.midY)
            let radiusX = rect.width * 0.34, radiusY = rect.height * 0.36
            let count = element.items.count
            func position(_ itemIndex: Int) -> CGPoint {
                let angle = -Double.pi / 2 + 2 * .pi * Double(itemIndex) / Double(count)
                return CGPoint(x: center.x + radiusX * cos(angle), y: center.y + radiusY * sin(angle))
            }
            var pen: CGPoint?
            let boxSize = CGSize(width: min(112, rect.width / CGFloat(max(2, count)) * 1.5), height: 34)
            for (itemIndex, item) in element.items.enumerated() {
                let share = itemProgress(itemIndex, of: count)
                guard share > 0 else { break }
                let point = position(itemIndex)
                let boxRect = CGRect(x: point.x - boxSize.width / 2, y: point.y - boxSize.height / 2, width: boxSize.width, height: boxSize.height)
                pen = drawBox(boxRect, text: item, color: color(itemIndex), progress: min(1, share * 1.5), random: &random, context: &context)
                if share > 0.6 {
                    let next = position((itemIndex + 1) % count)
                    let dx = next.x - point.x, dy = next.y - point.y
                    let length = max(1, sqrt(dx * dx + dy * dy))
                    let unit = CGPoint(x: dx / length, y: dy / length)
                    // Leave the box and arrive at the next one, not through them.
                    let gapX = abs(unit.x) > 0.001 ? boxSize.width / 2 / abs(unit.x) : .infinity
                    let gapY = abs(unit.y) > 0.001 ? boxSize.height / 2 / abs(unit.y) : .infinity
                    let gap = min(gapX, gapY) + 5
                    let start = CGPoint(x: point.x + unit.x * gap, y: point.y + unit.y * gap)
                    let end = CGPoint(x: next.x - unit.x * gap, y: next.y - unit.y * gap)
                    let outward = CGPoint(x: (start.x + end.x) / 2 + (((start.x + end.x) / 2) - center.x) * 0.2, y: (start.y + end.y) / 2 + (((start.y + end.y) / 2) - center.y) * 0.2)
                    pen = drawArrow(from: start, to: end, control: outward, color: "ink", label: "", progress: min(1, (share - 0.6) / 0.4), random: &random, context: &context)
                }
            }
            return pen

        case .layers:
            // Stacked bands, top to bottom.
            var pen: CGPoint?
            for (itemIndex, item) in element.items.enumerated() {
                let share = itemProgress(itemIndex, of: element.items.count)
                guard share > 0 else { break }
                let bandRect = CGRect(x: rect.minX + 30, y: rect.minY + CGFloat(itemIndex) * 34, width: rect.width - 60, height: 30)
                pen = drawBox(bandRect, text: item, color: color(itemIndex), progress: min(1, share * 1.3), random: &random, context: &context)
            }
            return pen

        case .formula:
            if let image = element.formulaImage {
                let scale = min(rect.height / CGFloat(image.height), rect.width / CGFloat(image.width))
                let size = CGSize(width: CGFloat(image.width) * scale, height: CGFloat(image.height) * scale)
                var layer = context
                layer.opacity = min(1, progress * 1.6)
                // Math reads left to right on any card: centred, it sits well on persian ones too.
                let frame = CGRect(x: isPersian ? rect.midX - size.width / 2 : rect.minX + 4, y: rect.midY - size.height / 2, width: size.width, height: size.height)
                layer.draw(Image(decorative: image, scale: 1), in: frame)
                return CGPoint(x: frame.minX + frame.width * progress, y: frame.maxY)
            }
            // Until it's typeset: readable plain math.
            drawLabel(LatexText.plain(element.latex), at: CGPoint(x: rect.midX, y: rect.midY), size: fittingFontSize(element.latex, width: rect.width, base: 22), color: WhiteboardInk.ink, opacity: progress, context: &context)
            return nil

        case .plot:
            return drawPlot(element, in: rect, progress: progress, random: &random, context: &context)

        case .table:
            let rows = element.tableRows
            let columns = max(1, rows.map(\.count).max() ?? 1)
            let rowHeight: CGFloat = 28
            let columnWidth = rect.width / CGFloat(columns)
            var pen: CGPoint?
            for (rowIndex, row) in rows.enumerated() {
                let share = min(1, max(0, progress * Double(rows.count) - Double(rowIndex)))
                guard share > 0 else { break }
                let y = rect.minY + CGFloat(rowIndex) * rowHeight
                if rowIndex == 0 {
                    context.fill(Path(roundedRect: CGRect(x: rect.minX, y: y, width: rect.width, height: rowHeight), cornerRadius: 4), with: .color(Color(hex: "#FCEFC0").opacity(share)))
                }
                var line = Path()
                line.move(to: CGPoint(x: rect.minX, y: y + rowHeight))
                line.addLine(to: CGPoint(x: rect.minX + rect.width * share, y: y + rowHeight + random.next(in: -0.6...0.6)))
                context.stroke(line, with: .color(WhiteboardInk.ink.opacity(rowIndex == 0 ? 0.6 : 0.25)), lineWidth: rowIndex == 0 ? 1.4 : 0.9)
                for (columnIndex, value) in row.enumerated() {
                    let slot = isPersian ? columns - 1 - columnIndex : columnIndex
                    let center = CGPoint(x: rect.minX + columnWidth * (CGFloat(slot) + 0.5), y: y + rowHeight / 2)
                    drawLabel(LatexText.plain(value), at: center, size: fittingFontSize(value, width: columnWidth - 8, base: rowIndex == 0 ? 18 : 17), color: WhiteboardInk.ink, opacity: share, context: &context)
                }
                pen = CGPoint(x: rect.minX + rect.width * share, y: y + rowHeight)
            }
            return pen

        case .bars:
            // Horizontal bars scaled to the biggest value.
            let maximumValue = max(element.bars.map(\.value).max() ?? 1, 0.0001)
            let labelWidth = rect.width * 0.3
            let isRightToLeft = SpokenLanguage.detect(in: element.bars.map(\.label).joined(separator: " ")) == .persian
            var pen: CGPoint?
            for (itemIndex, bar) in element.bars.enumerated() {
                let share = itemProgress(itemIndex, of: element.bars.count)
                guard share > 0 else { break }
                let y = rect.minY + CGFloat(itemIndex) * 30
                let barMaximum = rect.width - labelWidth - 54
                let barLength = max(6, barMaximum * CGFloat(max(0, bar.value) / maximumValue)) * min(1, share * 1.3)
                let barRect = isRightToLeft
                    ? CGRect(x: rect.maxX - labelWidth - 6 - barLength, y: y + 4, width: barLength, height: 20)
                    : CGRect(x: rect.minX + labelWidth + 6, y: y + 4, width: barLength, height: 20)
                context.fill(Path(roundedRect: barRect, cornerRadius: 3), with: .color(WhiteboardInk.fill(color(itemIndex)) ?? .gray))
                context.stroke(Path(roundedRect: barRect, cornerRadius: 3), with: .color(stroke(color(itemIndex))), lineWidth: 1.5)
                let labelCenter = CGPoint(x: isRightToLeft ? rect.maxX - labelWidth / 2 : rect.minX + labelWidth / 2, y: y + 14)
                drawLabel(bar.label, at: labelCenter, size: fittingFontSize(bar.label, width: labelWidth - 4, base: 18), color: WhiteboardInk.ink, opacity: min(1, share * 3), context: &context)
                drawLabel(bar.valueText, at: CGPoint(x: isRightToLeft ? barRect.minX - 24 : barRect.maxX + 24, y: y + 14), size: 16, color: WhiteboardInk.gray, opacity: max(0, (share - 0.6) / 0.4), context: &context)
                pen = CGPoint(x: isRightToLeft ? barRect.minX : barRect.maxX, y: barRect.maxY)
            }
            return pen

        case .diagram:
            guard let diagram = WhiteboardDiagram.library[element.diagramName] else { return nil }
            return drawDiagram(diagram, labels: element.diagramLabels, progress: progress, in: rect, isPersian: isPersian, random: &random, context: &context)

        case .model:
            if element.isBuildingModel {
                let box = CGRect(x: rect.midX - rect.width * 0.25, y: rect.midY - 32, width: rect.width * 0.5, height: 64)
                return drawBox(box, text: isPersian ? "در حال ساختن…" : "building…", color: "none", progress: 1, random: &random, context: &context)
            }
            // The live 3D view sits on top of this row.
            var frame = Path(roundedRect: rect.insetBy(dx: 1, dy: 1), cornerRadius: 8)
            frame = frame.trimmedPath(from: 0, to: progress)
            context.stroke(frame, with: .color(WhiteboardInk.ink.opacity(0.14)), style: StrokeStyle(lineWidth: 1, dash: [4, 4]))
            return nil

        case .picture:
            let isWaitingForPhoto = element.photo == nil && !element.isDrawingFailed && (element.wantsPhoto || element.drawing == nil)
            if element.photo == nil, element.drawing == nil || isWaitingForPhoto {
                // A photo is on its way; or there is nothing to show but the name, plainly.
                let box = CGRect(x: rect.midX - rect.width * 0.25, y: rect.midY - 32, width: rect.width * 0.5, height: 64)
                let text = element.isDrawingFailed ? element.pictureSubject : (isPersian ? "در حال آوردن عکس…" : "finding a photo…")
                return drawBox(box, text: text, color: element.isDrawingFailed ? color(0) : "none", progress: max(progress, 0.7), random: &random, context: &context)
            }
            let hasLegend = !element.items.isEmpty
            let side = min(rect.height - 8, hasLegend ? rect.width * 0.54 : rect.width)
            let pictureCenterX = hasLegend ? rect.minX + rect.width * 0.29 : rect.midX
            let box = CGRect(x: pictureCenterX - side / 2, y: rect.midY - side / 2, width: side, height: side)
            let drawEnd = hasLegend ? 0.75 : 1
            var pen: CGPoint?
            if let photo = element.photo {
                drawPhoto(photo, in: box, progress: min(1, progress / drawEnd), context: &context)
            } else if let drawing = element.drawing {
                pen = drawDrawing(drawing, in: box, progress: min(1, progress / drawEnd), background: drawing.isIcon, context: &context)
            }
            if progress > drawEnd, hasLegend {
                let rest = (progress - drawEnd) / (1 - drawEnd)
                let isRightToLeft = SpokenLanguage.detect(in: element.items.joined(separator: " ")) == .persian
                let shown = Array(element.items.prefix(7))
                let rowHeight = min(30, rect.height / CGFloat(shown.count))
                let listTop = rect.midY - rowHeight * CGFloat(shown.count) / 2
                let listX = rect.minX + rect.width * 0.6
                for (itemIndex, item) in shown.enumerated() {
                    let share = min(1, max(0, rest * Double(shown.count) - Double(itemIndex)))
                    guard share > 0 else { break }
                    let y = listTop + rowHeight * (CGFloat(itemIndex) + 0.5)
                    let dotX = isRightToLeft ? rect.maxX - 6 : listX
                    context.fill(Path(ellipseIn: CGRect(x: dotX - 3.5, y: y - 3.5, width: 7, height: 7)), with: .color(stroke(color(itemIndex)).opacity(share)))
                    let resolved = context.resolve(Text(item).font(WhiteboardInk.font(fittingFontSize(item, width: rect.width * 0.36, base: 19), for: item)).foregroundColor(WhiteboardInk.ink))
                    var textContext = context
                    textContext.opacity = share
                    textContext.draw(resolved, at: CGPoint(x: isRightToLeft ? rect.maxX - 16 : listX + 11, y: y), anchor: isRightToLeft ? .trailing : .leading)
                    pen = CGPoint(x: dotX, y: y)
                }
            }
            return pen

        case .sketch:
            // A simple drawing by the model (graphs and such). Its labels go in
            // the margins with leader lines, so they never sit on top of each other.
            let columnWidth = element.marks.isEmpty && element.arrows.allSatisfy(\.label.isEmpty) ? 0 : rect.width * 0.22
            let box = rect.insetBy(dx: columnWidth, dy: 4)
            func map(_ x: Double, _ y: Double) -> CGPoint {
                CGPoint(x: box.minX + max(0, min(100, x)) / 100 * box.width, y: box.minY + max(0, min(100, y)) / 100 * box.height)
            }
            // A label near a curve belongs on the curve: put its dot exactly on the line.
            let drawnPoints = element.shapes.flatMap { $0.points }.map { map($0.x, $0.y) }
            func snappedToShape(_ point: CGPoint) -> CGPoint {
                guard let nearest = drawnPoints.min(by: { hypot($0.x - point.x, $0.y - point.y) < hypot($1.x - point.x, $1.y - point.y) }),
                      hypot(nearest.x - point.x, nearest.y - point.y) < box.width * 0.25 else { return point }
                return nearest
            }
            var callouts: [(text: String, anchor: CGPoint)] = element.marks.map { ($0.text, snappedToShape(map($0.x, $0.y))) }
            for arrow in element.arrows where !arrow.label.isEmpty {
                callouts.append((arrow.label, map((arrow.x1 + arrow.x2) / 2, (arrow.y1 + arrow.y2) / 2)))
            }
            let totalParts = Double(element.shapes.count + element.arrows.count + (callouts.isEmpty ? 0 : 1))
            var pen: CGPoint?
            var partIndex = 0.0
            func partProgress() -> Double { min(1, max(0, progress * totalParts - partIndex)) }
            for shape in element.shapes {
                let shapeProgress = partProgress()
                guard shapeProgress > 0 else { return pen }
                pen = drawShape(points: shape.points.map { map($0.x, $0.y) }, isClosed: shape.isClosed, isSmooth: shape.isSmooth, color: shape.color, fill: shape.fill, width: 1.8, progress: shapeProgress, random: &random, context: &context)
                partIndex += 1
            }
            for arrow in element.arrows {
                let arrowProgress = partProgress()
                guard arrowProgress > 0 else { return pen }
                pen = drawArrow(from: map(arrow.x1, arrow.y1), to: map(arrow.x2, arrow.y2), control: nil, color: arrow.color, label: "", progress: arrowProgress, random: &random, context: &context)
                partIndex += 1
            }
            if !callouts.isEmpty {
                let calloutProgress = partProgress()
                if calloutProgress > 0 { pen = drawCallouts(callouts, in: rect, around: box, progress: calloutProgress, context: &context) ?? pen }
            }
            return pen
        }
    }

    // MARK: Plot

    /// Axes, a light grid, the exact curve, and its true key points labelled with their values.
    private static func drawPlot(_ element: WhiteboardElement, in rect: CGRect, progress: Double, random: inout SeededRandom, context: inout GraphicsContext) -> CGPoint? {
        let analyses = element.functions.compactMap { function in MathExpression(function).flatMap { PlotAnalysis(expression: $0, x: element.xRange, marks: element.plotMarks) } }
        guard !analyses.isEmpty else { return nil }
        let yLow = analyses.map(\.yRange.lowerBound).min()!, yHigh = analyses.map(\.yRange.upperBound).max()!
        let box = rect.insetBy(dx: 30, dy: 12)
        let xLow = element.xRange.lowerBound, xHigh = element.xRange.upperBound
        func point(_ x: Double, _ y: Double) -> CGPoint {
            CGPoint(x: box.minX + CGFloat((x - xLow) / (xHigh - xLow)) * box.width, y: box.maxY - CGFloat((y - yLow) / (yHigh - yLow)) * box.height)
        }
        // Axes where zero is, or along the edges.
        let axisY = (yLow...yHigh).contains(0) ? point(0, 0).y : box.maxY
        let axisX = (xLow...xHigh).contains(0) ? point(0, 0).x : box.minX
        var axes = Path()
        axes.move(to: CGPoint(x: box.minX - 6, y: axisY)); axes.addLine(to: CGPoint(x: box.maxX + 6, y: axisY))
        axes.move(to: CGPoint(x: axisX, y: box.maxY + 6)); axes.addLine(to: CGPoint(x: axisX, y: box.minY - 6))
        context.stroke(axes.trimmedPath(from: 0, to: min(1, progress * 4)), with: .color(WhiteboardInk.ink.opacity(0.7)), lineWidth: 1.2)
        drawLabel("x", at: CGPoint(x: box.maxX + 14, y: axisY), size: 15, color: WhiteboardInk.gray, opacity: progress, context: &context)
        drawLabel("y", at: CGPoint(x: axisX, y: box.minY - 14), size: 15, color: WhiteboardInk.gray, opacity: progress, context: &context)
        // Tick values at both ends, so the scale is readable.
        for x in [xLow, xHigh] { drawLabel(PlotAnalysis.format(x), at: CGPoint(x: point(x, 0).x, y: axisY + 12), size: 12, color: WhiteboardInk.gray, opacity: progress, context: &context) }
        let colors = ["blue", "red", "green"]
        var pen: CGPoint?
        let curveProgress = min(1, max(0, (progress - 0.15) / 0.6))
        for (index, analysis) in analyses.enumerated() {
            var curve = Path()
            var isDrawing = false
            for sample in analysis.samples {
                guard sample.y.isFinite, sample.y > yLow - (yHigh - yLow), sample.y < yHigh + (yHigh - yLow) else { isDrawing = false; continue }
                let p = point(sample.x, min(yHigh, max(yLow, sample.y)))
                if isDrawing { curve.addLine(to: p) } else { curve.move(to: p); isDrawing = true }
            }
            var clipped = context
            clipped.clip(to: Path(box.insetBy(dx: -2, dy: -2)))
            let trimmed = curve.trimmedPath(from: 0, to: curveProgress)
            clipped.stroke(trimmed, with: .color(WhiteboardInk.stroke(colors[index % 3])), style: StrokeStyle(lineWidth: 2.2, lineCap: .round, lineJoin: .round))
            if curveProgress < 1 { pen = trimmed.currentPoint }
            if element.functions.count > 1 {
                drawLabel(element.functions[index], at: CGPoint(x: box.maxX - 50, y: box.minY + 10 + CGFloat(index) * 18), size: 14, color: WhiteboardInk.stroke(colors[index % 3]), opacity: progress, context: &context)
            }
        }
        guard progress > 0.75 else { return pen }
        let labelProgress = (progress - 0.75) / 0.25
        for analysis in analyses {
            for keyPoint in analysis.keyPoints where (yLow...yHigh).contains(keyPoint.y) {
                let p = point(keyPoint.x, keyPoint.y)
                context.fill(Path(ellipseIn: CGRect(x: p.x - 3.5, y: p.y - 3.5, width: 7, height: 7)), with: .color(WhiteboardInk.ink.opacity(labelProgress)))
                let label = keyPoint.kind == "root" ? "x = \(PlotAnalysis.format(keyPoint.x))" : "(\(PlotAnalysis.format(keyPoint.x)), \(PlotAnalysis.format(keyPoint.y)))"
                let isLow = p.y > box.midY
                drawLabel(label, at: CGPoint(x: min(box.maxX - 30, max(box.minX + 30, p.x)), y: p.y + (isLow ? -14 : 14)), size: 14, color: WhiteboardInk.ink, opacity: labelProgress, context: &context)
            }
        }
        return pen
    }

    // MARK: Picture

    /// A real photo, fitted into the box with rounded corners, fading in.
    private static func drawPhoto(_ photo: CGImage, in box: CGRect, progress: Double, context: inout GraphicsContext) {
        let aspect = CGFloat(photo.width) / CGFloat(max(photo.height, 1))
        let size = aspect > 1 ? CGSize(width: box.width, height: box.width / aspect) : CGSize(width: box.height * aspect, height: box.height)
        let frame = CGRect(x: box.midX - size.width / 2, y: box.midY - size.height / 2, width: size.width, height: size.height)
        var layer = context
        layer.opacity = min(1, progress * 1.4)
        layer.clip(to: Path(roundedRect: frame, cornerRadius: 8))
        layer.draw(Image(decorative: photo, scale: 1), in: frame)
        context.stroke(Path(roundedRect: frame, cornerRadius: 8), with: .color(WhiteboardInk.ink.opacity(0.2 * min(1, progress * 1.4))), lineWidth: 1)
    }

    /// Draws a picture stroke by stroke, fitted into the box.
    @discardableResult
    private static func drawDrawing(_ drawing: WhiteboardDrawing, in box: CGRect, progress: Double, background: Bool, context: inout GraphicsContext) -> CGPoint? {
        if background {
            let blob = box.insetBy(dx: box.width * 0.04, dy: box.height * 0.04)
            context.fill(Path(ellipseIn: blob), with: .color(Color(hex: "#FCEFC0").opacity(min(1, progress * 2) * 0.75)))
        }
        let scale = box.width / drawing.canvasSize
        // Icons fit inside their circle; the AI's drawings use the whole box.
        let inset: CGFloat = background ? 0.68 : 1
        let transform = CGAffineTransform(translationX: box.midX, y: box.midY)
            .scaledBy(x: scale * inset, y: scale * inset)
            .translatedBy(x: -drawing.canvasSize / 2, y: -drawing.canvasSize / 2)
        var pen: CGPoint?
        let count = max(1, drawing.strokes.count)
        for (index, stroke) in drawing.strokes.enumerated() {
            let share = min(1, max(0, progress * Double(count) - Double(index)))
            guard share > 0 else { break }
            let path = stroke.path.applying(transform)
            if let fill = stroke.fill { context.fill(path, with: .color(fill.opacity(share))) }
            let trimmed = path.trimmedPath(from: 0, to: share)
            let lineWidth = background ? max(1.6, stroke.width * scale * inset) : max(1.1, stroke.width * scale)
            context.stroke(trimmed, with: .color(WhiteboardInk.ink), style: StrokeStyle(lineWidth: lineWidth, lineCap: .round, lineJoin: .round))
            if share < 1 { pen = trimmed.currentPoint }
        }
        return pen
    }

    // MARK: Diagram

    private static func drawDiagram(_ diagram: WhiteboardDiagram, labels: [String], progress: Double, in rect: CGRect, isPersian: Bool, random: inout SeededRandom, context: inout GraphicsContext) -> CGPoint? {
        let columnWidth = rect.width * 0.23
        let available = rect.insetBy(dx: columnWidth, dy: 4)
        let scale = min(available.width / 100, available.height / diagram.height)
        let drawingSize = CGSize(width: 100 * scale, height: diagram.height * scale)
        let origin = CGPoint(x: available.midX - drawingSize.width / 2, y: available.midY - drawingSize.height / 2)
        func map(_ point: CGPoint) -> CGPoint { CGPoint(x: origin.x + point.x * scale, y: origin.y + point.y * scale) }

        // Drawing first, then arrows, then the labels.
        let shapesEnd = 0.6, arrowsEnd = 0.72
        var pen: CGPoint?
        let shapeCount = max(1, diagram.shapes.count)
        for (shapeIndex, shape) in diagram.shapes.enumerated() {
            let share = min(1, max(0, progress / shapesEnd * Double(shapeCount) - Double(shapeIndex)))
            guard share > 0 else { break }
            let result = drawShape(points: shape.points.map(map), isClosed: shape.isClosed, isSmooth: shape.isSmooth, color: shape.color, fill: shape.fill ?? "none", width: shape.width, progress: share, random: &random, context: &context)
            if share < 1 { pen = result }
        }
        if progress > shapesEnd {
            let arrowCount = max(1, diagram.arrows.count)
            for (arrowIndex, arrow) in diagram.arrows.enumerated() {
                let share = min(1, max(0, (progress - shapesEnd) / (arrowsEnd - shapesEnd) * Double(arrowCount) - Double(arrowIndex)))
                guard share > 0 else { break }
                let result = drawArrow(from: map(arrow.from), to: map(arrow.to), control: arrow.control.map(map), color: arrow.color, label: "", progress: share, random: &random, context: &context)
                if share < 1 { pen = result }
            }
        }
        if progress > arrowsEnd {
            let chosenParts = selectParts(of: diagram, labels: labels)
            let callouts = chosenParts.map { (text: isPersian ? $0.persian : $0.english, anchor: map($0.anchor)) }
            pen = drawCallouts(callouts, in: rect, around: available, progress: (progress - arrowsEnd) / (1 - arrowsEnd), context: &context) ?? pen
        }
        return pen
    }

    /// The parts the model asked to label, matched by name; all of them if none match.
    static func selectParts(of diagram: WhiteboardDiagram, labels: [String]) -> [WhiteboardDiagram.Part] {
        let matched = labels.compactMap { label in
            diagram.parts.first { $0.id == label }
                ?? diagram.parts.first { $0.id.contains(label) || label.contains($0.id) || $0.english.lowercased() == label }
        }
        var seen = Set<String>()
        let unique = matched.filter { seen.insert($0.id).inserted }
        return Array((unique.isEmpty ? diagram.parts : unique).prefix(10))
    }

    /// Labels in the left and right margins, in vertical order, with a leader
    /// line ending in a dot exactly on the part. Evenly spread so they can't overlap.
    private static func drawCallouts(_ callouts: [(text: String, anchor: CGPoint)], in rect: CGRect, around box: CGRect, progress: Double, context: inout GraphicsContext) -> CGPoint? {
        guard !callouts.isEmpty else { return nil }
        let columnWidth = max(60, box.minX - rect.minX - 4)
        let maximumPerSide = max(1, Int(rect.height / 24))
        var leftSide = callouts.filter { $0.anchor.x < box.midX }
        var rightSide = callouts.filter { $0.anchor.x >= box.midX }
        // Rebalance when one side is too crowded: the part closest to the middle crosses over.
        while leftSide.count > maximumPerSide || leftSide.count > rightSide.count + 3 {
            leftSide.sort { $0.anchor.x < $1.anchor.x }
            rightSide.append(leftSide.removeLast())
        }
        while rightSide.count > maximumPerSide || rightSide.count > leftSide.count + 3 {
            rightSide.sort { $0.anchor.x > $1.anchor.x }
            leftSide.append(rightSide.removeLast())
        }
        var ordered: [(text: String, anchor: CGPoint, labelY: CGFloat, isLeft: Bool)] = []
        for (isLeft, side) in [(true, leftSide), (false, rightSide)] {
            let sorted = side.sorted { $0.anchor.y < $1.anchor.y }
            var positions = sorted.map { max(rect.minY + 11, min(rect.maxY - 11, $0.anchor.y)) }
            let spacing: CGFloat = 24
            // Push down to clear each other, then back up if they ran off the bottom.
            for index in positions.indices.dropFirst() where positions[index] < positions[index - 1] + spacing {
                positions[index] = positions[index - 1] + spacing
            }
            if let last = positions.last, last > rect.maxY - 11 {
                positions[positions.count - 1] = rect.maxY - 11
                for index in positions.indices.dropLast().reversed() where positions[index] > positions[index + 1] - spacing {
                    positions[index] = positions[index + 1] - spacing
                }
            }
            for (index, item) in sorted.enumerated() {
                ordered.append((item.text, item.anchor, positions[index], isLeft))
            }
        }
        var pen: CGPoint?
        for (index, callout) in ordered.enumerated() {
            let share = min(1, max(0, progress * Double(ordered.count) - Double(index)))
            guard share > 0 else { break }
            let fontSize = fittingFontSize(callout.text, width: columnWidth - 6, base: 17)
            let resolved = context.resolve(Text(callout.text).font(WhiteboardInk.font(fontSize, for: callout.text)).foregroundColor(WhiteboardInk.ink))
            let textSize = resolved.measure(in: CGSize(width: columnWidth, height: 30))
            let edgeX = callout.isLeft ? rect.minX + textSize.width + 4 : rect.maxX - textSize.width - 4
            var line = Path()
            line.move(to: CGPoint(x: edgeX, y: callout.labelY))
            line.addLine(to: callout.anchor)
            context.stroke(line.trimmedPath(from: 0, to: min(1, share * 1.5)), with: .color(WhiteboardInk.ink.opacity(0.55)), style: StrokeStyle(lineWidth: 1, lineCap: .round))
            if share > 0.6 {
                let dot = CGRect(x: callout.anchor.x - 2.5, y: callout.anchor.y - 2.5, width: 5, height: 5)
                context.fill(Path(ellipseIn: dot), with: .color(WhiteboardInk.ink.opacity((share - 0.6) / 0.4)))
            }
            var labelContext = context
            labelContext.opacity = min(1, share * 2)
            labelContext.draw(resolved, at: CGPoint(x: callout.isLeft ? rect.minX + 2 : rect.maxX - 2, y: callout.labelY), anchor: callout.isLeft ? .leading : .trailing)
            pen = line.trimmedPath(from: 0, to: min(1, share * 1.5)).currentPoint
        }
        return pen
    }

    // MARK: Pieces

    private static func stroke(_ name: String) -> Color { WhiteboardInk.stroke(name) }

    private static func persianDigitsIfNeeded(_ number: Int, isPersian: Bool) -> String {
        guard isPersian else { return "\(number)" }
        let digits = Array("۰۱۲۳۴۵۶۷۸۹")
        return String("\(number)".compactMap { $0.wholeNumberValue.map { digits[$0] } })
    }

    private static func drawShape(points: [CGPoint], isClosed: Bool, isSmooth: Bool, color: String, fill: String, width: CGFloat, progress: Double, random: inout SeededRandom, context: inout GraphicsContext) -> CGPoint? {
        guard points.count >= 2 else { return nil }
        let path = isSmooth ? smoothPath(points, isClosed: isClosed) : wobblyPolyline(points, isClosed: isClosed, random: &random)
        if isClosed, let fillColor = WhiteboardInk.fill(fill) {
            context.fill(path, with: .color(fillColor.opacity(min(1, progress * 1.4))))
        }
        let trimmed = path.trimmedPath(from: 0, to: progress)
        context.stroke(trimmed, with: .color(WhiteboardInk.stroke(color)), style: StrokeStyle(lineWidth: width, lineCap: .round, lineJoin: .round))
        return trimmed.currentPoint
    }

    /// A curve through every point (Catmull-Rom), for organic shapes like a heart.
    private static func smoothPath(_ points: [CGPoint], isClosed: Bool) -> Path {
        var path = Path()
        let count = points.count
        path.move(to: points[0])
        let segmentCount = isClosed ? count : count - 1
        for index in 0..<segmentCount {
            let p0 = isClosed ? points[(index - 1 + count) % count] : points[max(index - 1, 0)]
            let p1 = points[index % count]
            let p2 = points[(index + 1) % count]
            let p3 = isClosed ? points[(index + 2) % count] : points[min(index + 2, count - 1)]
            path.addCurve(to: p2,
                          control1: CGPoint(x: p1.x + (p2.x - p0.x) / 6, y: p1.y + (p2.y - p0.y) / 6),
                          control2: CGPoint(x: p2.x - (p3.x - p1.x) / 6, y: p2.y - (p3.y - p1.y) / 6))
        }
        if isClosed { path.closeSubpath() }
        return path
    }

    private static func wobblyPolyline(_ points: [CGPoint], isClosed: Bool, random: inout SeededRandom) -> Path {
        var path = Path()
        let jittered = points.map { CGPoint(x: $0.x + random.next(in: -0.5...0.5), y: $0.y + random.next(in: -0.5...0.5)) }
        path.move(to: jittered[0])
        for point in jittered.dropFirst() { path.addLine(to: point) }
        if isClosed { path.closeSubpath() }
        return path
    }

    @discardableResult
    private static func drawBox(_ rect: CGRect, text: String, color: String, progress: Double, random: inout SeededRandom, context: inout GraphicsContext) -> CGPoint? {
        let outline = wobblyRect(rect, random: &random)
        if let fillColor = WhiteboardInk.fill(color) {
            context.fill(Path(roundedRect: rect, cornerRadius: 4), with: .color(fillColor.opacity(progress)))
        }
        let strokeColor = color == "none" ? WhiteboardInk.ink.opacity(0.55) : WhiteboardInk.stroke(color)
        context.stroke(outline.trimmedPath(from: 0, to: progress), with: .color(strokeColor), style: StrokeStyle(lineWidth: 1.8, lineCap: .round, lineJoin: .round))
        if progress > 0.6 {
            drawLabel(text, at: CGPoint(x: rect.midX, y: rect.midY), size: fittingFontSize(text, width: rect.width - 10, base: 21), color: WhiteboardInk.ink, opacity: (progress - 0.6) / 0.4, context: &context)
        }
        return outline.trimmedPath(from: 0, to: progress).currentPoint
    }

    private static func drawArrow(from start: CGPoint, to end: CGPoint, control: CGPoint?, color: String, label: String, progress: Double, random: inout SeededRandom, context: inout GraphicsContext) -> CGPoint? {
        let strokeColor = WhiteboardInk.stroke(color)
        var line = Path()
        line.move(to: start)
        let curveControl = control ?? CGPoint(x: (start.x + end.x) / 2 + random.next(in: -2...2), y: (start.y + end.y) / 2 + random.next(in: -2...2))
        line.addQuadCurve(to: end, control: curveControl)
        let lineProgress = min(1, progress / 0.85)
        context.stroke(line.trimmedPath(from: 0, to: lineProgress), with: .color(strokeColor), style: StrokeStyle(lineWidth: 1.6, lineCap: .round))
        if progress > 0.85 {
            let angle = atan2(end.y - curveControl.y, end.x - curveControl.x)
            var head = Path()
            for side in [-1.0, 1.0] {
                head.move(to: end)
                head.addLine(to: CGPoint(x: end.x - 9 * cos(angle + side * 0.45), y: end.y - 9 * sin(angle + side * 0.45)))
            }
            context.stroke(head, with: .color(strokeColor.opacity((progress - 0.85) / 0.15)), style: StrokeStyle(lineWidth: 1.6, lineCap: .round))
        }
        if !label.isEmpty, progress > 0.6 {
            let labelPoint = CGPoint(x: (start.x + end.x) / 2, y: (start.y + end.y) / 2 - 13)
            drawLabel(label, at: labelPoint, size: 16, color: WhiteboardInk.gray, opacity: (progress - 0.6) / 0.4, context: &context)
        }
        return line.trimmedPath(from: 0, to: lineProgress).currentPoint
    }

    /// The yellow pen that does the drawing.
    static func drawPen(at point: CGPoint, context: inout GraphicsContext) {
        var pen = Path()
        pen.move(to: point)
        pen.addLine(to: CGPoint(x: point.x + 13, y: point.y + 5))
        pen.addLine(to: CGPoint(x: point.x + 5, y: point.y + 13))
        pen.closeSubpath()
        context.fill(pen, with: .color(WhiteboardInk.pen))
        context.stroke(pen, with: .color(Color(hex: "#B8901A")), lineWidth: 0.8)
    }

    private static func drawLabel(_ text: String, at center: CGPoint, size: CGFloat, color: Color, opacity: Double, context: inout GraphicsContext) {
        guard !text.isEmpty else { return }
        var labelContext = context
        labelContext.opacity = max(0, min(1, opacity))
        labelContext.draw(Text(text).font(WhiteboardInk.font(size, for: text)).foregroundColor(color), at: center, anchor: .center)
    }

    private static func textWidth(_ text: String, size: CGFloat) -> CGFloat { CGFloat(text.count) * size * 0.45 }

    private static func fittingFontSize(_ text: String, width: CGFloat, base: CGFloat) -> CGFloat {
        let estimatedWidth = textWidth(text, size: base)
        return estimatedWidth > width && width > 0 ? max(11, base * width / estimatedWidth) : base
    }

    private static func wobblyRect(_ rect: CGRect, random: inout SeededRandom) -> Path {
        let corners = [CGPoint(x: rect.minX, y: rect.minY), CGPoint(x: rect.maxX, y: rect.minY), CGPoint(x: rect.maxX, y: rect.maxY), CGPoint(x: rect.minX, y: rect.maxY), CGPoint(x: rect.minX, y: rect.minY)]
        var path = Path()
        path.move(to: corners[0])
        for corner in corners.dropFirst() {
            let current = path.currentPoint ?? corner
            let middle = CGPoint(x: (current.x + corner.x) / 2 + random.next(in: -1.2...1.2), y: (current.y + corner.y) / 2 + random.next(in: -1.2...1.2))
            path.addQuadCurve(to: CGPoint(x: corner.x + random.next(in: -0.7...0.7), y: corner.y + random.next(in: -0.7...0.7)), control: middle)
        }
        return path
    }
}

/// Deterministic randomness so each row keeps the same hand-drawn wobble every frame.
struct SeededRandom {
    private var state: UInt64
    init(seed: UInt64) { state = seed == 0 ? 0x9E3779B97F4A7C15 : seed }
    mutating func next(in range: ClosedRange<Double>) -> Double {
        state = state &* 6364136223846793005 &+ 1442695040888963407
        let unit = Double(state >> 11) / Double(1 << 53)
        return range.lowerBound + unit * (range.upperBound - range.lowerBound)
    }
}
