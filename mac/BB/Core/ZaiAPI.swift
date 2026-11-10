//
//  ZaiAPI.swift
//  leanring-buddy
//
//  Z.ai (GLM) vision client with streaming. Same call shape as ClaudeAPI so
//  CompanionManager can swap providers. GLM vision models answer with
//  coordinates on a 0–1000 normalized grid, not image pixels — the prompt and
//  the pointing math account for that via `usesNormalizedThousandCoordinates`.
//

import Foundation

/// Shared surface for the vision + chat providers the companion can use.
protocol CompanionVisionAPI: AnyObject {
    var model: String { get set }
    /// True when the model reports points on a 0–1000 grid instead of pixels.
    var usesNormalizedThousandCoordinates: Bool { get }

    func analyzeImageStreaming(
        images: [(data: Data, label: String)],
        systemPrompt: String,
        conversationHistory: [(userPlaceholder: String, assistantResponse: String)],
        userPrompt: String,
        onTextChunk: @MainActor @Sendable (String) -> Void
    ) async throws -> (text: String, duration: TimeInterval)
}

extension ClaudeAPI: CompanionVisionAPI {
    var usesNormalizedThousandCoordinates: Bool { false }
}

final class ZaiAPI: CompanionVisionAPI {
    private static let chatCompletionsURL = URL(string: "https://api.z.ai/api/paas/v4/chat/completions")!

    /// Z.ai error code for "service temporarily overloaded" — common on the
    /// free flash model, and worth retrying a few times before giving up.
    private static let overloadedErrorCode = "1305"
    private static let maximumOverloadRetryCount = 5
    /// Z.ai error code for "insufficient balance".
    private static let insufficientBalanceErrorCode = "1113"
    /// Free model used automatically when the paid one has no balance.
    static let freeFallbackModel = "glm-4.6v-flash"

    var model: String
    let usesNormalizedThousandCoordinates = true
    private let session: URLSession

    /// GLM vision models have a "v" right after the version ("glm-4.6v",
    /// "glm-4.6v-flash"). Text-only models like "glm-4.5-flash" get the screen
    /// as recognized text instead (see ScreenTextReader).
    var acceptsImages: Bool {
        if isCodingBrain { return model.lowercased().contains("vl") }
        return model.range(of: #"glm-\d+(\.\d+)?v"#, options: .regularExpression) != nil
    }

    /// "openrouter:<id>": the free coding brain, through OpenRouter.
    private var isCodingBrain: Bool { model.hasPrefix("openrouter:") }

    init(model: String = "glm-4.5-flash") {
        self.model = model
        let configuration = URLSessionConfiguration.default
        configuration.timeoutIntervalForRequest = 120
        configuration.timeoutIntervalForResource = 300
        configuration.urlCache = nil
        configuration.httpCookieStorage = nil
        self.session = URLSession(configuration: configuration)
    }

    func analyzeImageStreaming(
        images: [(data: Data, label: String)],
        systemPrompt: String,
        conversationHistory: [(userPlaceholder: String, assistantResponse: String)] = [],
        userPrompt: String,
        onTextChunk: @MainActor @Sendable (String) -> Void
    ) async throws -> (text: String, duration: TimeInterval) {
        let startTime = Date()

        guard let zaiAPIKey = APIKeyStore.unlockedValue(for: isCodingBrain ? .openRouter : .zai) else {
            throw NSError(
                domain: "ZaiAPI",
                code: 401,
                userInfo: [NSLocalizedDescriptionKey: "No key yet. Add one in Brains' Settings."]
            )
        }

        let modelAcceptsImages = acceptsImages
        let effectiveSystemPrompt = modelAcceptsImages ? systemPrompt : systemPrompt + """


        HOW YOU SEE THE SCREEN: you don't receive images. instead you get a list of the text visible on the user's screen (read on-device), each with its center position on a 0-1000 grid (x from the left, y from the top). treat that list as what you see. buttons, menus, tabs and links usually show up as their labels. to point at or draw on something, use those coordinates directly. if the thing they ask about has no text (an icon, a picture), say you can't make it out instead of guessing, and never point at, circle or label something that isn't in the list. to [LABEL] or [CIRCLE] something, use the exact coordinates of its text from the list.
        """
        var messages: [[String: Any]] = [["role": "system", "content": effectiveSystemPrompt]]
        for (userPlaceholder, assistantResponse) in conversationHistory {
            messages.append(["role": "user", "content": userPlaceholder])
            messages.append(["role": "assistant", "content": assistantResponse])
        }

        if modelAcceptsImages {
            var contentBlocks: [[String: Any]] = []
            for image in images {
                contentBlocks.append([
                    "type": "image_url",
                    "image_url": ["url": "data:\(Self.detectImageMediaType(for: image.data));base64,\(image.data.base64EncodedString())"]
                ])
                contentBlocks.append(["type": "text", "text": image.label])
            }
            contentBlocks.append(["type": "text", "text": userPrompt])
            messages.append(["role": "user", "content": contentBlocks])
        } else {
            // Text-only model: read the screenshots on-device and send the text.
            let readingStartTime = Date()
            let screenDescriptions = images.map { ScreenTextReader.describeScreenshot(imageData: $0.data, label: $0.label) }
            let readTextItemCount = screenDescriptions.reduce(0) { $0 + $1.split(separator: "\n").count - 1 }
            print("📖 Read \(readTextItemCount) text items from \(images.count) screen(s) in \(String(format: "%.2f", Date().timeIntervalSince(readingStartTime)))s")
            let combinedPrompt = (screenDescriptions + ["the user says: \(userPrompt)"]).joined(separator: "\n\n")
            messages.append(["role": "user", "content": combinedPrompt])
        }

        var body: [String: Any] = [
            "model": isCodingBrain ? String(model.dropFirst("openrouter:".count)) : model,
            "max_tokens": isCodingBrain ? 8192 : 4096,
            "stream": true,
            "messages": messages
        ]
        // Voice turns need to be fast; reasoning would add seconds of silence.
        if !isCodingBrain { body["thinking"] = ["type": "disabled"] }
        let bodyData = try JSONSerialization.data(withJSONObject: body)
        print("🌐 Brains streaming request : \(String(format: "%.1f", Double(bodyData.count) / 1_048_576.0))MB, \(images.count) image(s)")

        var request = URLRequest(url: isCodingBrain ? CodingBrain.chatURL : Self.chatCompletionsURL)
        request.httpMethod = "POST"
        if isCodingBrain { request.setValue("Brains Balance", forHTTPHeaderField: "X-Title") }
        // Time allowed without any new data: a stalled free queue fails fast and is retried.
        request.timeoutInterval = 30
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.setValue("Bearer \(zaiAPIKey)", forHTTPHeaderField: "Authorization")
        request.httpBody = bodyData

        var overloadRetryCount = 0
        var hasFallenBackToFreeModel = false
        while true {
            try Task.checkCancellation()
            let (byteStream, response) = try await session.bytes(for: request)
            guard let httpResponse = response as? HTTPURLResponse else {
                throw NSError(domain: "ZaiAPI", code: -1, userInfo: [NSLocalizedDescriptionKey: "Invalid HTTP response"])
            }

            // Z.ai sometimes returns errors as a 200 JSON body instead of an SSE
            // stream, so collect any non-"data:" lines to inspect afterwards.
            var accumulatedResponseText = ""
            var nonStreamBodyLines: [String] = []

            for try await line in byteStream.lines {
                guard line.hasPrefix("data:") else {
                    nonStreamBodyLines.append(line)
                    continue
                }
                let jsonString = line.dropFirst(5).trimmingCharacters(in: .whitespaces)
                guard jsonString != "[DONE]" else { break }

                guard let jsonData = jsonString.data(using: .utf8),
                      let chunkPayload = try? JSONSerialization.jsonObject(with: jsonData) as? [String: Any],
                      let choices = chunkPayload["choices"] as? [[String: Any]],
                      let delta = choices.first?["delta"] as? [String: Any],
                      let textChunk = delta["content"] as? String,
                      !textChunk.isEmpty else {
                    continue
                }
                accumulatedResponseText += textChunk
                let currentAccumulatedText = accumulatedResponseText
                await onTextChunk(currentAccumulatedText)
            }

            if !accumulatedResponseText.isEmpty {
                return (text: accumulatedResponseText, duration: Date().timeIntervalSince(startTime))
            }

            let errorBody = nonStreamBodyLines.joined(separator: "\n")

            // Paid model with an empty balance → transparently use the free model.
            let isOutOfBalance = errorBody.contains("\"\(Self.insufficientBalanceErrorCode)\"")
            if isOutOfBalance && !hasFallenBackToFreeModel && (body["model"] as? String) != Self.freeFallbackModel {
                hasFallenBackToFreeModel = true
                body["model"] = Self.freeFallbackModel
                request.httpBody = try JSONSerialization.data(withJSONObject: body)
                print("💸 Brains balance empty — falling back to \(Self.freeFallbackModel)")
                continue
            }

            let isOverloaded = errorBody.contains("\"\(Self.overloadedErrorCode)\"")
            if isOverloaded && overloadRetryCount < Self.maximumOverloadRetryCount {
                overloadRetryCount += 1
                print("⏳ Brains overloaded, retrying (\(overloadRetryCount)/\(Self.maximumOverloadRetryCount))…")
                try await Task.sleep(nanoseconds: UInt64(overloadRetryCount) * 1_500_000_000)
                continue
            }

            throw NSError(
                domain: "ZaiAPI",
                code: httpResponse.statusCode,
                userInfo: [NSLocalizedDescriptionKey: "Brains error (\(httpResponse.statusCode)): \(errorBody.isEmpty ? "empty response" : errorBody)"]
            )
        }
    }

    private static func detectImageMediaType(for imageData: Data) -> String {
        let pngSignature: [UInt8] = [0x89, 0x50, 0x4E, 0x47]
        if imageData.count >= 4 && [UInt8](imageData.prefix(4)) == pngSignature {
            return "image/png"
        }
        return "image/jpeg"
    }
}

/// The free coding brain: the newest free Nemotron on OpenRouter, preferring the
/// "super" and vision ("vl") versions. Chosen once a day, so new releases are picked up.
enum CodingBrain {
    static let chatURL = URL(string: "https://openrouter.ai/api/v1/chat/completions")!
    private static let modelsURL = URL(string: "https://openrouter.ai/api/v1/models")!

    /// "openrouter:<id>" when a coding key is available and a free Nemotron was found.
    static var modelID: String? {
        guard APIKeyStore.unlockedValue(for: .openRouter) != nil, let id = UserDefaults.standard.string(forKey: "bbCodingModelID") else { return nil }
        return "openrouter:" + id
    }

    /// Questions about code, and anything the Engineer buddy is asked.
    static func isCodingQuestion(_ text: String) -> Bool {
        text.lowercased().range(of: #"\b(code|coding|program|programming|function|bug|error|exception|stack trace|compile|syntax|script|api|sql|regex|algorithm|refactor|debug|swift|python|javascript|typescript|java|kotlin|c\+\+|c#|rust|golang|php|html|css|react|node|git|terminal|json|class|method|variable)\b|کد|برنامه[\s\x{200C}]*نویس|باگ|ارور|خطا[\s\x{200C}]*ی\s*کد|تابع|اسکریپت"#, options: .regularExpression) != nil
    }

    /// Looks up the newest free Nemotron once a day.
    static func refreshIfNeeded() async {
        guard let key = APIKeyStore.unlockedValue(for: .openRouter) else { return }
        if let checked = UserDefaults.standard.object(forKey: "bbCodingModelChecked") as? Date, Date().timeIntervalSince(checked) < 86_400,
           UserDefaults.standard.string(forKey: "bbCodingModelID") != nil { return }
        var request = URLRequest(url: modelsURL)
        request.timeoutInterval = 20
        request.setValue("Bearer \(key)", forHTTPHeaderField: "Authorization")
        guard let (data, _) = try? await URLSession.shared.data(for: request),
              let models = (try? JSONSerialization.jsonObject(with: data) as? [String: Any])?["data"] as? [[String: Any]] else { return }
        func isFree(_ model: [String: Any]) -> Bool {
            let id = model["id"] as? String ?? ""
            let pricing = model["pricing"] as? [String: Any]
            return id.hasSuffix(":free") || ((pricing?["prompt"] as? String) == "0" && (pricing?["completion"] as? String) == "0")
        }
        let candidates = models.filter { ($0["id"] as? String ?? "").lowercased().contains("nemotron") && isFree($0) }
        func score(_ model: [String: Any]) -> Double {
            let id = (model["id"] as? String ?? "").lowercased()
            let inputs = ((model["architecture"] as? [String: Any])?["input_modalities"] as? [String]) ?? []
            var value = (model["created"] as? Double ?? 0) / 1e10
            if id.contains("super") { value += 4 }
            if id.contains("vl") || inputs.contains("image") { value += 2 }
            if id.contains("ultra") { value += 3 }
            return value
        }
        guard let best = candidates.max(by: { score($0) < score($1) })?["id"] as? String else { return }
        UserDefaults.standard.set(best, forKey: "bbCodingModelID")
        UserDefaults.standard.set(Date(), forKey: "bbCodingModelChecked")
        print("🧑‍💻 Coding brain: \(best)")
    }
}
