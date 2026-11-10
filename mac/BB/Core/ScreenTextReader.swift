//
//  ScreenTextReader.swift
//  BB
//
//  Lets text-only models (like Z.ai's free glm-4.5-flash) "see" the screen.
//  Apple's on-device text recognition reads every visible word, button label
//  and menu item from the screenshot, with its position on a 0–1000 grid.
//  That list is sent as plain text, so the model can answer about the screen
//  and still point at things with [POINT:x,y] — nothing leaves the Mac except
//  the recognized text.
//

import AppKit
import Vision

enum ScreenTextReader {
    /// Keeps prompts small and fast; a busy screen rarely has more useful text.
    private static let maximumTextItemCount = 220

    /// Runs a tiny recognition once at launch. The first recognition on a Mac
    /// loads the model (can take ~45s); doing it early keeps the first question fast.
    static func prewarm() {
        DispatchQueue.global(qos: .utility).async {
            let warmupImage = NSImage(size: NSSize(width: 64, height: 32), flipped: false) { rect in
                NSColor.white.setFill()
                rect.fill()
                ("BB" as NSString).draw(at: CGPoint(x: 8, y: 6), withAttributes: [.font: NSFont.systemFont(ofSize: 16)])
                return true
            }
            if let cgImage = warmupImage.cgImage(forProposedRect: nil, context: nil, hints: nil) {
                _ = recognizedTextItems(in: cgImage)
            }
        }
    }

    /// Describes one screenshot as text: "label" @ (x,y) per line, top to bottom.
    /// A piece of text on screen; positions on the 0–1000 grid.
    struct TextItem {
        let text: String
        let centerX: Int, centerY: Int, width: Int, height: Int
    }

    /// The last few readings, so racing models, the sketch and the labels share
    /// one pass of text recognition instead of each reading the screen again.
    /// The lock also makes a second caller wait for the first reading rather
    /// than running a duplicate one in parallel.
    private static let readingLock = NSLock()
    nonisolated(unsafe) private static var recentReadings: [(key: Int, items: [TextItem], didRead: Bool)] = []

    private static func cacheKey(for imageData: Data) -> Int {
        var hasher = Hasher()
        hasher.combine(imageData.count)
        imageData.prefix(4096).withUnsafeBytes { hasher.combine(bytes: $0) }
        imageData.suffix(4096).withUnsafeBytes { hasher.combine(bytes: $0) }
        return hasher.finalize()
    }

    /// Every piece of text on this screenshot (read once, then cached).
    static func textItems(imageData: Data) -> [TextItem] {
        let key = cacheKey(for: imageData)
        readingLock.lock()
        defer { readingLock.unlock() }
        if let cached = recentReadings.first(where: { $0.key == key }) { return cached.items }
        var items: [TextItem] = []
        var didRead = false
        if let image = NSImage(data: imageData), let cgImage = image.cgImage(forProposedRect: nil, context: nil, hints: nil) {
            items = recognizedTextItems(in: cgImage)
            didRead = true
        }
        recentReadings.append((key, items, didRead))
        if recentReadings.count > 4 { recentReadings.removeFirst() }
        return items
    }

    /// The reading if it's already done; never waits (safe while a reply streams).
    static func cachedTextItems(imageData: Data) -> [TextItem]? {
        guard readingLock.try() else { return nil }
        defer { readingLock.unlock() }
        let key = cacheKey(for: imageData)
        return recentReadings.first(where: { $0.key == key })?.items
    }

    static func describeScreenshot(imageData: Data, label: String) -> String {
        let items = textItems(imageData: imageData)
        guard !items.isEmpty else {
            return "\(label): no readable text on screen."
        }
        let lines = items.map { item -> String in
            let escapedText = item.text.replacingOccurrences(of: "\"", with: "'")
            return "\"\(escapedText)\" @ (\(item.centerX),\(item.centerY)) size \(item.width)x\(item.height)"
        }
        return "\(label) — text visible on screen, with positions on a 0-1000 grid (x from left, y from top):\n" + lines.joined(separator: "\n")
    }

    private static func recognizedTextItems(in cgImage: CGImage) -> [TextItem] {
        let request = VNRecognizeTextRequest()
        request.recognitionLevel = .accurate
        request.usesLanguageCorrection = true
        // English plus Arabic script, which also covers Persian letters.
        request.recognitionLanguages = ["en-US", "ar-SA"]
        request.automaticallyDetectsLanguage = true

        do {
            try VNImageRequestHandler(cgImage: cgImage).perform([request])
        } catch {
            return []
        }

        let observations = (request.results ?? []).filter { ($0.topCandidates(1).first?.confidence ?? 0) > 0.3 }

        // Vision's boxes are normalized with a bottom-left origin; convert to a
        // top-left 0–1000 grid to match how BB's pointing coordinates work.
        let textItems: [(text: String, centerX: Int, centerY: Int, width: Int, height: Int)] = observations.compactMap { observation in
            guard let text = observation.topCandidates(1).first?.string.trimmingCharacters(in: .whitespacesAndNewlines),
                  !text.isEmpty else { return nil }
            let box = observation.boundingBox
            return (
                text: text,
                centerX: Int((box.midX * 1000).rounded()),
                centerY: Int(((1 - box.midY) * 1000).rounded()),
                width: Int((box.width * 1000).rounded()),
                height: Int((box.height * 1000).rounded())
            )
        }

        // Reading order: rows top to bottom, then left to right within a row.
        let sortedItems = textItems.sorted { firstItem, secondItem in
            if abs(firstItem.centerY - secondItem.centerY) > 8 { return firstItem.centerY < secondItem.centerY }
            return firstItem.centerX < secondItem.centerX
        }

        return sortedItems.prefix(maximumTextItemCount).map { item in
            TextItem(text: item.text, centerX: item.centerX, centerY: item.centerY, width: item.width, height: item.height)
        }
    }
}
