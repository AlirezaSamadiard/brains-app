//
//  WhiteboardMath.swift
//  BB
//
//  Correct math on the whiteboard card. Plots are computed here from the real
//  function, never drawn from points the model guesses: the curve, its true
//  minimum, maximum, roots and y-intercept. Formulas are typeset with the
//  bundled KaTeX, the same as the exam answer sheets.
//

import AppKit
import SwiftUI
import WebKit

/// A math expression in x: + - * / ^, brackets, implicit multiplication (2x, 3(x+1)),
/// sin cos tan asin acos atan sqrt abs ln log exp, pi and e.
struct MathExpression {
    private indirect enum Node {
        case number(Double), variable, unary(String, Node), binary(Character, Node, Node), function(String, Node)
    }
    private let root: Node

    init?(_ text: String) {
        var source = text.lowercased().replacingOccurrences(of: "×", with: "*").replacingOccurrences(of: "·", with: "*").replacingOccurrences(of: "−", with: "-")
            .replacingOccurrences(of: "π", with: "pi").replacingOccurrences(of: "√", with: "sqrt").replacingOccurrences(of: "**", with: "^")
        if let equals = source.firstIndex(of: "="), source[..<equals].trimmingCharacters(in: .whitespaces).range(of: #"^(y|f\(x\)|[a-z]\(x\))$"#, options: .regularExpression) != nil {
            source = String(source[source.index(after: equals)...])
        }
        guard let tokens = Self.tokenize(source) else { return nil }
        var position = 0
        guard let node = Self.parseSum(tokens, &position), position == tokens.count else { return nil }
        root = node
    }

    func value(at x: Double) -> Double { Self.evaluate(root, x) }

    private enum Token: Equatable { case number(Double), name(String), symbol(Character) }

    private static func tokenize(_ text: String) -> [Token]? {
        var tokens: [Token] = []
        let characters = Array(text)
        var index = 0
        while index < characters.count {
            let character = characters[index]
            if character.isWhitespace { index += 1; continue }
            if character.isNumber || character == "." {
                var end = index
                while end < characters.count, characters[end].isNumber || characters[end] == "." { end += 1 }
                guard let value = Double(String(characters[index..<end])) else { return nil }
                tokens.append(.number(value))
                index = end
            } else if character.isLetter {
                var end = index
                while end < characters.count, characters[end].isLetter { end += 1 }
                var word = String(characters[index..<end])
                // "2xsin" style runs: split known names off the front.
                while !word.isEmpty {
                    if let name = ["asin", "acos", "atan", "sqrt", "sin", "cos", "tan", "abs", "exp", "log", "ln", "pi"].first(where: { word.hasPrefix($0) }) {
                        tokens.append(.name(name)); word.removeFirst(name.count)
                    } else if word.first == "x" || word.first == "e" {
                        tokens.append(.name(String(word.removeFirst())))
                    } else { return nil }
                }
                index = end
            } else if "+-*/^(),".contains(character) {
                tokens.append(.symbol(character))
                index += 1
            } else if character == "[" || character == "{" { tokens.append(.symbol("(")); index += 1 }
            else if character == "]" || character == "}" { tokens.append(.symbol(")")); index += 1 }
            else { return nil }
        }
        // Implicit multiplication: 2x, 2(x), x(x), )(, )x.
        var result: [Token] = []
        for token in tokens {
            if let last = result.last {
                let lastEnds: Bool = { if case .number = last { return true }; if case .name(let n) = last, ["x", "e", "pi"].contains(n) { return true }; return last == .symbol(")") }()
                let nextStarts: Bool = { if case .number = token { return true }; if case .name = token { return true }; return token == .symbol("(") }()
                if lastEnds && nextStarts { result.append(.symbol("*")) }
            }
            result.append(token)
        }
        return result
    }

    private static func parseSum(_ tokens: [Token], _ position: inout Int) -> Node? {
        guard var left = parseProduct(tokens, &position) else { return nil }
        while position < tokens.count, case .symbol(let op) = tokens[position], op == "+" || op == "-" {
            position += 1
            guard let right = parseProduct(tokens, &position) else { return nil }
            left = .binary(op, left, right)
        }
        return left
    }

    private static func parseProduct(_ tokens: [Token], _ position: inout Int) -> Node? {
        guard var left = parseUnary(tokens, &position) else { return nil }
        while position < tokens.count, case .symbol(let op) = tokens[position], op == "*" || op == "/" {
            position += 1
            guard let right = parseUnary(tokens, &position) else { return nil }
            left = .binary(op, left, right)
        }
        return left
    }

    private static func parseUnary(_ tokens: [Token], _ position: inout Int) -> Node? {
        if position < tokens.count, case .symbol(let op) = tokens[position], op == "-" || op == "+" {
            position += 1
            guard let operand = parseUnary(tokens, &position) else { return nil }
            return op == "-" ? .unary("-", operand) : operand
        }
        return parsePower(tokens, &position)
    }

    private static func parsePower(_ tokens: [Token], _ position: inout Int) -> Node? {
        guard let base = parseAtom(tokens, &position) else { return nil }
        if position < tokens.count, tokens[position] == .symbol("^") {
            position += 1
            guard let exponent = parseUnary(tokens, &position) else { return nil }
            return .binary("^", base, exponent)
        }
        return base
    }

    private static func parseAtom(_ tokens: [Token], _ position: inout Int) -> Node? {
        guard position < tokens.count else { return nil }
        let token = tokens[position]
        position += 1
        switch token {
        case .number(let value): return .number(value)
        case .name("x"): return .variable
        case .name("e"): return .number(M_E)
        case .name("pi"): return .number(.pi)
        case .name(let function):
            guard let argument = parseAtom(tokens, &position) else { return nil }
            // sin x^2 means sin(x^2) only with brackets; keep the simple reading.
            return .function(function, argument)
        case .symbol("("):
            guard let inner = parseSum(tokens, &position), position < tokens.count, tokens[position] == .symbol(")") else { return nil }
            position += 1
            return inner
        default: return nil
        }
    }

    private static func evaluate(_ node: Node, _ x: Double) -> Double {
        switch node {
        case .number(let value): return value
        case .variable: return x
        case .unary(_, let operand): return -evaluate(operand, x)
        case .binary(let op, let left, let right):
            let a = evaluate(left, x), b = evaluate(right, x)
            switch op {
            case "+": return a + b
            case "-": return a - b
            case "*": return a * b
            case "/": return a / b
            default: return pow(a, b)
            }
        case .function(let name, let argument):
            let a = evaluate(argument, x)
            switch name {
            case "sin": return sin(a)
            case "cos": return cos(a)
            case "tan": return tan(a)
            case "asin": return asin(a)
            case "acos": return acos(a)
            case "atan": return atan(a)
            case "sqrt": return a.squareRoot()
            case "abs": return abs(a)
            case "exp": return exp(a)
            case "ln": return log(a)
            case "log": return log10(a)
            default: return .nan
            }
        }
    }
}

/// A function's curve and its key points, found numerically.
struct PlotAnalysis {
    struct KeyPoint { let x: Double; let y: Double; let kind: String }
    let samples: [(x: Double, y: Double)]
    let yRange: ClosedRange<Double>
    let keyPoints: [KeyPoint]

    init?(expression: MathExpression, x range: ClosedRange<Double>, marks: Set<String>) {
        let count = 400
        let step = (range.upperBound - range.lowerBound) / Double(count)
        let points = (0...count).map { index -> (x: Double, y: Double) in
            let x = range.lowerBound + Double(index) * step
            return (x, expression.value(at: x))
        }
        let finite = points.map(\.y).filter(\.isFinite).sorted()
        guard finite.count > 10 else { return nil }
        // Ignore spikes near asymptotes when choosing the visible height.
        var low = finite[finite.count / 50], high = finite[finite.count * 49 / 50]
        if high - low < 1e-9 { low -= 1; high += 1 }
        let padding = (high - low) * 0.12
        samples = points
        yRange = (low - padding)...(high + padding)
        var found: [KeyPoint] = []
        func refine(_ a: Double, _ b: Double, _ f: (Double) -> Double) -> Double {
            var a = a, b = b
            for _ in 0..<60 { let m = (a + b) / 2; if (f(a) < 0) == (f(m) < 0) { a = m } else { b = m } }
            return (a + b) / 2
        }
        func value(_ x: Double) -> Double { expression.value(at: x) }
        func slope(_ x: Double) -> Double { (value(x + 1e-6) - value(x - 1e-6)) / 2e-6 }
        for index in 1..<points.count {
            let (x0, y0) = points[index - 1], (x1, y1) = points[index]
            guard y0.isFinite, y1.isFinite, abs(y1 - y0) < (high - low) * 2 + 1 else { continue }
            if marks.contains("roots"), (y0 < 0) != (y1 < 0) || y1 == 0 {
                let root = y1 == 0 ? x1 : refine(x0, x1, value)
                found.append(KeyPoint(x: root, y: 0, kind: "root"))
            }
            if marks.contains("min") || marks.contains("max"), index + 1 < points.count {
                let s0 = slope(x0), s1 = slope(x1)
                if (s0 < 0) != (s1 < 0) {
                    let turn = refine(x0, x1, slope)
                    let isMinimum = s0 < 0
                    if marks.contains(isMinimum ? "min" : "max") { found.append(KeyPoint(x: turn, y: value(turn), kind: isMinimum ? "min" : "max")) }
                }
            }
        }
        if marks.contains("y-intercept"), range.contains(0), value(0).isFinite { found.append(KeyPoint(x: 0, y: value(0), kind: "y-intercept")) }
        // One label per spot.
        var unique: [KeyPoint] = []
        for point in found where !unique.contains(where: { abs($0.x - point.x) < step * 2 && $0.kind == point.kind }) { unique.append(point) }
        keyPoints = Array(unique.prefix(8))
    }

    static func format(_ value: Double) -> String {
        let rounded = (value * 1000).rounded() / 1000
        if abs(rounded - rounded.rounded()) < 1e-9 { return String(Int(rounded.rounded())) }
        return String(format: "%.3g", rounded)
    }
}

/// Typesets LaTeX into a picture with the bundled KaTeX.
@MainActor
enum FormulaRenderer {
    private static var cache: [String: CGImage] = [:]

    static func image(for latex: String) async -> CGImage? {
        if let cached = cache[latex] { return cached }
        var folder = Bundle.main.url(forResource: "katex", withExtension: nil)
        if folder == nil, let preview = ProcessInfo.processInfo.environment["BB_PREVIEW_RESOURCES"] { folder = URL(fileURLWithPath: preview).appendingPathComponent("katex") }
        guard let folder else { return nil }
        let escaped = latex.replacingOccurrences(of: "\\", with: "\\\\").replacingOccurrences(of: "`", with: "\\`").replacingOccurrences(of: "$", with: "\\$")
        let html = """
        <!doctype html><html><head><meta charset="utf-8"><link rel="stylesheet" href="katex.min.css"><script src="katex.min.js"></script>
        <style>html,body{margin:0;background:transparent}#m{display:inline-block;padding:4px 6px;color:#2B2B2B;font-size:30px;white-space:nowrap}#m .katex-display{margin:0}</style></head>
        <body><span id="m"></span><script>katex.render(`\(escaped)`, document.getElementById('m'), {displayMode: true, throwOnError: false});
        document.fonts.ready.then(() => setTimeout(() => { const e = document.getElementById('m'); const r = e.getBoundingClientRect(); window.brainsSize = [Math.ceil(Math.max(r.width, e.scrollWidth)) + 8, Math.ceil(Math.max(r.height, e.scrollHeight)) + 4]; }, 30));</script></body></html>
        """
        let page = folder.appendingPathComponent("formula-\(UUID().uuidString).html")
        guard (try? html.write(to: page, atomically: true, encoding: .utf8)) != nil else { return nil }
        defer { try? FileManager.default.removeItem(at: page) }
        let webView = WKWebView(frame: NSRect(x: 0, y: 0, width: 1400, height: 400))
        webView.setValue(false, forKey: "drawsBackground")
        webView.loadFileURL(page, allowingReadAccessTo: folder)
        var size: [Int] = []
        for _ in 0..<50 {
            try? await Task.sleep(nanoseconds: 60_000_000)
            if let measured = try? await webView.evaluateJavaScript("window.brainsSize") as? [Int], measured.count == 2, measured[0] > 0 { size = measured; break }
        }
        guard size.count == 2 else { return nil }
        let configuration = WKSnapshotConfiguration()
        configuration.rect = CGRect(x: 0, y: 0, width: min(1400, size[0]), height: min(400, size[1]))
        guard let snapshot = try? await webView.takeSnapshot(configuration: configuration),
              let image = snapshot.cgImage(forProposedRect: nil, context: nil, hints: nil) else { return nil }
        cache[latex] = image
        return image
    }
}
