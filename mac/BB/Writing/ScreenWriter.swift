//
//  ScreenWriter.swift
//  BB
//
//  "Write with screen": the user holds ⌥⌘ and says what they want written
//  ("reply saying I'll join on Friday"). BB looks at the screen, applies any
//  matching skills, writes the finished text, and types it at the cursor in
//  the app they were in.
//

import Foundation

@MainActor
enum ScreenWriter {
    static let systemPrompt = """
    you are brains, the brains balance buddy, writing text on behalf of the user. you can see their screen. the user just told you, out loud, what they want written. your output will be pasted exactly as-is at their text cursor.

    rules:
    - output ONLY the final text to insert. no preamble, no "here's your reply", no quotes around it, no explanations, no [POINT] tags.
    - write in the first person as the user.
    - use what's on screen: reply to the actual message shown, use real names, details and context you can read.
    - language: if the user spoke persian, or the content they're replying to is persian, write in natural persian. otherwise match the language of the conversation on screen.
    - no markdown formatting unless the app on screen clearly renders markdown (like a code editor or chat that supports it).
    - keep it as short as the situation allows.
    """

    /// Returns the text to insert. Throws on network/model errors.
    static func writeText(
        instruction: String,
        appContext: FrontmostAppContext?,
        screenCaptures: [CompanionScreenCapture],
        analyze: (_ images: [(data: Data, label: String)], _ systemPrompt: String, _ userPrompt: String) async throws -> String
    ) async throws -> String {
        let labeledImages = screenCaptures.map { capture in
            (data: capture.imageData, label: capture.label + " (image dimensions: \(capture.screenshotWidthInPixels)x\(capture.screenshotHeightInPixels) pixels)")
        }

        var contextLines: [String] = []
        if let appContext {
            contextLines.append("the user is typing in: \(appContext.applicationName)")
            if let windowTitle = appContext.windowTitle, !windowTitle.isEmpty {
                contextLines.append("window title: \(windowTitle)")
            }
        }
        contextLines.append("what the user said they want written: \(instruction)")

        let fullText = try await analyze(
            labeledImages,
            systemPrompt + SkillStore.shared.promptSection(for: appContext),
            contextLines.joined(separator: "\n")
        )

        return cleanedModelOutput(fullText)
    }

    /// Models sometimes wrap answers in quotes or code fences despite instructions.
    private static func cleanedModelOutput(_ text: String) -> String {
        var cleanedText = StreamingSentenceSplitter.removingPointTags(from: text, isFinal: true)
            .trimmingCharacters(in: .whitespacesAndNewlines)
        if cleanedText.hasPrefix("```") {
            cleanedText = cleanedText
                .replacingOccurrences(of: #"^```[a-zA-Z]*\n?"#, with: "", options: .regularExpression)
                .replacingOccurrences(of: #"\n?```$"#, with: "", options: .regularExpression)
        }
        let wrappingQuotePairs: [(String, String)] = [("\"", "\""), ("“", "”"), ("«", "»")]
        for (openingQuote, closingQuote) in wrappingQuotePairs where cleanedText.hasPrefix(openingQuote) && cleanedText.hasSuffix(closingQuote) && cleanedText.count > 2 {
            cleanedText = String(cleanedText.dropFirst().dropLast())
        }
        return cleanedText.trimmingCharacters(in: .whitespacesAndNewlines)
    }
}
