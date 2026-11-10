//
//  WhiteboardDrawing.swift
//  BB
//
//  Pictures for things that have no hand-drawn diagram: the bundled icon set
//  (Resources/icons.json, 1,100+ professionally drawn icons) or a real photo.
//  The AI never draws anything by itself: it can't, not well enough.
//

import AppKit
import SwiftUI

/// A picture on a square canvas, ready to draw.
struct WhiteboardDrawing: Equatable {
    struct Stroke: Equatable { let path: Path; let fill: Color?; let width: CGFloat }
    var canvasSize: CGFloat
    var strokes: [Stroke]
    /// Icons are outlines, so they get a soft color blob behind them.
    var isIcon = false
}

enum WhiteboardPathReader {
    /// Reads an SVG path: move, line and curve commands, absolute or relative.
    static func path(from text: String) -> Path? {
        var path = Path()
        var tokens: [Substring] = []
        var rest = Substring(text)
        let pattern = #/[MmLlHhVvCcQqZz]|[-+]?(?:\d*\.\d+|\d+\.?)(?:[eE][-+]?\d+)?/#
        while let match = rest.firstMatch(of: pattern) {
            tokens.append(match.output)
            rest = rest[match.range.upperBound...]
        }
        var index = 0
        var command: Character = "M"
        var current = CGPoint.zero, start = CGPoint.zero
        func isNumber(_ at: Int) -> Bool { at < tokens.count && Double(tokens[at]) != nil }
        func number() -> CGFloat? {
            guard isNumber(index) else { return nil }
            defer { index += 1 }
            return CGFloat(Double(tokens[index]) ?? 0)
        }
        var didDraw = false
        while index < tokens.count {
            if !isNumber(index), let letter = tokens[index].first { command = letter; index += 1 }
            let isRelative = command.isLowercase
            let base = isRelative ? current : .zero
            func point() -> CGPoint? {
                guard let x = number(), let y = number() else { return nil }
                return CGPoint(x: x + base.x, y: y + base.y)
            }
            switch command.uppercased() {
            case "M":
                guard let target = point() else { return didDraw ? path : nil }
                path.move(to: target); current = target; start = target
                command = isRelative ? "l" : "L"
            case "L":
                guard let target = point() else { return didDraw ? path : nil }
                if path.isEmpty { path.move(to: current) }
                path.addLine(to: target); current = target; didDraw = true
            case "H":
                guard let x = number() else { return didDraw ? path : nil }
                current = CGPoint(x: x + base.x, y: current.y); path.addLine(to: current); didDraw = true
            case "V":
                guard let y = number() else { return didDraw ? path : nil }
                current = CGPoint(x: current.x, y: y + base.y); path.addLine(to: current); didDraw = true
            case "C":
                guard let first = point(), let second = point(), let target = point() else { return didDraw ? path : nil }
                path.addCurve(to: target, control1: first, control2: second); current = target; didDraw = true
            case "Q":
                guard let control = point(), let target = point() else { return didDraw ? path : nil }
                path.addQuadCurve(to: target, control: control); current = target; didDraw = true
            case "Z":
                path.closeSubpath(); current = start; didDraw = true
            default:
                return didDraw ? path : nil
            }
        }
        return didDraw ? path : nil
    }
}

enum WhiteboardIcons {
    private static let store: (icons: [String: [String]], aliases: [String: String]) = {
        var fileURL = Bundle.main.url(forResource: "icons", withExtension: "json")
        if fileURL == nil, let previewFolder = ProcessInfo.processInfo.environment["BB_PREVIEW_RESOURCES"] {
            fileURL = URL(fileURLWithPath: previewFolder).appendingPathComponent("icons.json")
        }
        guard let fileURL, let data = try? Data(contentsOf: fileURL),
              let json = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else { return ([:], [:]) }
        return (json["icons"] as? [String: [String]] ?? [:], json["aliases"] as? [String: String] ?? [:])
    }()

    /// The best icon's name for a word: exact, a known synonym, the singular,
    /// or the plainest icon named after that word ("tree" → "tree-deciduous").
    static func bestName(for rawWord: String) -> String? {
        let word = rawWord.lowercased().trimmingCharacters(in: .whitespacesAndNewlines)
        guard !word.isEmpty else { return nil }
        let dashed = word.replacingOccurrences(of: " ", with: "-")
        if let alias = store.aliases[word], store.icons[alias] != nil { return alias }
        if store.icons[dashed] != nil { return dashed }
        if word.hasSuffix("s") {
            let singular = String(word.dropLast())
            if let alias = store.aliases[singular], store.icons[alias] != nil { return alias }
            if store.icons[singular] != nil { return singular }
        }
        return store.icons.keys.filter { $0.hasPrefix(dashed + "-") }.min { ($0.count, $0) < ($1.count, $1) }
    }

    /// Tries each word in order; the first word that has an icon wins.
    static func drawing(for words: [String]) -> WhiteboardDrawing? {
        for word in words {
            if let name = bestName(for: word), let drawing = drawing(named: name) { return drawing }
        }
        return nil
    }

    /// An icon as a big picture, so it can be given depth when there's nothing better.
    static func picture(for words: [String]) -> CGImage? {
        guard let drawing = drawing(for: words) else { return nil }
        let size = 720
        guard let context = CGContext(data: nil, width: size, height: size, bitsPerComponent: 8, bytesPerRow: 0, space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else { return nil }
        context.setFillColor(CGColor(red: 1, green: 1, blue: 1, alpha: 1))
        context.fill(CGRect(x: 0, y: 0, width: size, height: size))
        let scale = CGFloat(size) / drawing.canvasSize * 0.9
        context.translateBy(x: CGFloat(size) * 0.05, y: CGFloat(size) * 0.95)
        context.scaleBy(x: scale, y: -scale)
        context.setStrokeColor(CGColor(red: 0.24, green: 0.45, blue: 0.78, alpha: 1))
        context.setLineWidth(2.1)
        context.setLineCap(.round)
        context.setLineJoin(.round)
        for stroke in drawing.strokes {
            context.addPath(stroke.path.cgPath)
            context.strokePath()
        }
        return context.makeImage()
    }

    static func drawing(named name: String) -> WhiteboardDrawing? {
        guard let paths = store.icons[name] else { return nil }
        let strokes = paths.compactMap { WhiteboardPathReader.path(from: $0) }.map { WhiteboardDrawing.Stroke(path: $0, fill: nil, width: 1.5) }
        return strokes.isEmpty ? nil : WhiteboardDrawing(canvasSize: 24, strokes: strokes, isIcon: true)
    }
}
