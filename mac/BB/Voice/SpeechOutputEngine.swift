//
//  SpeechOutputEngine.swift
//  leanring-buddy
//
//  Speaks the companion's responses in Persian or English. Text arrives
//  sentence-by-sentence while the AI is still streaming, and each sentence is
//  synthesized immediately (prefetching the next ones in parallel) so the
//  buddy starts talking as soon as the first sentence exists instead of after
//  the whole answer is generated.
//
//  Persian is spoken by Microsoft's Dilara / Farid (Azure Speech, the user's
//  free F0 key). Without a key, BB's small on-device backup voice speaks it.
//
//  English voice providers, in order of preference:
//    1. Azure Speech (en-US-AvaMultilingualNeural / en-US-AndrewMultilingualNeural)
//    2. BB's on-device Kokoro voice (Bella / Michael), unless an ElevenLabs key is set
//    3. ElevenLabs (if the user added a key)
//    4. macOS system voice
//

import AVFoundation
import Foundation

enum BuddyVoiceGender: String, CaseIterable {
    case female
    case male

    static var current: BuddyVoiceGender {
        BuddyVoiceGender(rawValue: UserDefaults.standard.string(forKey: "buddyVoiceGender") ?? "") ?? .female
    }
}

/// Settings → Voice: how fast BB talks (0.5× – 1.5×) and whether the spoken
/// words also show as captions in the notch.
enum BBVoicePreferences {
    static var speedMultiplier: Double {
        get {
            let stored = UserDefaults.standard.double(forKey: "bbVoiceSpeed")
            return stored == 0 ? 1.0 : min(1.5, max(0.5, stored))
        }
        set { UserDefaults.standard.set(min(1.5, max(0.5, newValue)), forKey: "bbVoiceSpeed") }
    }

    static var showsCaptions: Bool {
        get { UserDefaults.standard.bool(forKey: "bbVoiceCaptions") }
        set { UserDefaults.standard.set(newValue, forKey: "bbVoiceCaptions") }
    }
}

enum SpokenLanguage {
    case persian
    case english

    /// Persian is detected by its script — any Arabic-script letter means Persian.
    static func detect(in text: String) -> SpokenLanguage {
        let persianScalarCount = text.unicodeScalars.filter { (0x0600...0x06FF).contains($0.value) || (0xFB50...0xFDFF).contains($0.value) }.count
        let latinLetterCount = text.unicodeScalars.filter { CharacterSet.letters.contains($0) && $0.value < 0x0250 }.count
        return persianScalarCount > latinLetterCount / 3 && persianScalarCount > 0 ? .persian : .english
    }
}

@MainActor
final class SpeechOutputEngine: NSObject {
    private struct QueuedSpeechSegment {
        let text: String
        let language: SpokenLanguage
        /// Synthesized MP3 audio, started as soon as the segment is queued.
        /// Nil for system-voice segments (AVSpeechSynthesizer queues natively).
        let synthesizedAudioTask: Task<Data?, Never>?
    }

    private let session: URLSession
    private var queuedSegments: [QueuedSpeechSegment] = []
    private var currentAudioPlayer: AVAudioPlayer?
    private var isPlaybackLoopRunning = false
    /// Incremented on every stop so stale synthesis results are discarded.
    private var playbackGeneration = 0
    private let systemSpeechSynthesizer = AVSpeechSynthesizer()
    /// Plays BB's on-device voice sentences back-to-back with no pauses.
    private let gaplessSpeechPlayer = GaplessSpeechPlayer()

    /// The sentence being heard right now and how long it lasts (for captions); nil when quiet.
    var onCaptionChanged: ((String?, TimeInterval) -> Void)?

    /// Called once per utterance, when the first audio actually starts.
    var onFirstAudioStarted: (() -> Void)?
    private var hasReportedFirstAudioForCurrentUtterance = false

    override init() {
        let configuration = URLSessionConfiguration.default
        configuration.timeoutIntervalForRequest = 20
        configuration.timeoutIntervalForResource = 45
        configuration.httpMaximumConnectionsPerHost = 4
        self.session = URLSession(configuration: configuration)
        super.init()
        systemSpeechSynthesizer.delegate = self
    }

    // MARK: - Public API

    /// Whether any audio is playing or still queued.
    var isPlaying: Bool {
        (currentAudioPlayer?.isPlaying ?? false) || systemSpeechSynthesizer.isSpeaking || gaplessSpeechPlayer.isPlaying || !queuedSegments.isEmpty || isPlaybackLoopRunning
    }

    /// Speaks one complete piece of text (convenience for non-streamed speech).
    func speakText(_ text: String) {
        stopPlayback()
        enqueueSentence(text)
    }

    /// Queues one sentence. Synthesis starts right away in the background.
    func enqueueSentence(_ rawText: String) {
        let text = rawText.trimmingCharacters(in: .whitespacesAndNewlines)
        guard text.rangeOfCharacter(from: .letters) != nil else { return }

        let language = SpokenLanguage.detect(in: text)
        let synthesizedAudioTask = makeCloudSynthesisTaskIfAvailable(text: text, language: language)

        if synthesizedAudioTask == nil {
            // macOS has no Persian voice; without a cloud voice we can only show the text.
            guard language == .english else {
                print("🔇 No Persian voice — the backup voice isn't downloaded and there's no Azure key")
                return
            }
        }

        queuedSegments.append(QueuedSpeechSegment(text: text, language: language, synthesizedAudioTask: synthesizedAudioTask))
        runPlaybackLoopIfNeeded()
    }

    /// Stops playback immediately and drops anything queued.
    func stopPlayback() {
        playbackGeneration += 1
        for segment in queuedSegments {
            segment.synthesizedAudioTask?.cancel()
        }
        queuedSegments.removeAll()
        currentAudioPlayer?.stop()
        currentAudioPlayer = nil
        gaplessSpeechPlayer.stop()
        systemSpeechSynthesizer.stopSpeaking(at: .immediate)
        isPlaybackLoopRunning = false
        hasReportedFirstAudioForCurrentUtterance = false
    }

    // MARK: - Playback Loop

    private func runPlaybackLoopIfNeeded() {
        guard !isPlaybackLoopRunning else { return }
        isPlaybackLoopRunning = true
        let generationAtStart = playbackGeneration

        Task { @MainActor in
            repeat {
                while generationAtStart == playbackGeneration, !queuedSegments.isEmpty {
                    let segment = queuedSegments.removeFirst()

                    guard let synthesizedAudioTask = segment.synthesizedAudioTask else {
                        if segment.language == .english {
                            await waitForGaplessPlaybackToFinish(generationAtStart: generationAtStart, stopsForNewSegments: false)
                            await speakWithSystemVoiceAndWait(segment.text, generationAtStart: generationAtStart)
                        }
                        continue
                    }

                    // While this sentence is still being synthesized, the previous
                    // ones keep playing — nothing waits on them.
                    guard let audioData = await synthesizedAudioTask.value, generationAtStart == playbackGeneration else {
                        if generationAtStart == playbackGeneration, segment.language == .english {
                            await waitForGaplessPlaybackToFinish(generationAtStart: generationAtStart, stopsForNewSegments: false)
                            await speakWithSystemVoiceAndWait(segment.text, generationAtStart: generationAtStart)
                        }
                        continue
                    }

                    // On-device voice: queue it straight behind the current sentence.
                    if GaplessSpeechPlayer.isLocalVoiceWAV(audioData) {
                        if gaplessSpeechPlayer.needsToDrainBeforeScheduling(audioData) {
                            await waitForGaplessPlaybackToFinish(generationAtStart: generationAtStart, stopsForNewSegments: false)
                        }
                        let sentenceDuration = GaplessSpeechPlayer.duration(ofWAV: audioData)
                        let didSchedule = generationAtStart == playbackGeneration && gaplessSpeechPlayer.schedule(wavData: audioData, onStart: { [weak self] in
                            guard let self, generationAtStart == self.playbackGeneration else { return }
                            self.onCaptionChanged?(segment.text, sentenceDuration)
                        })
                        if didSchedule {
                            reportFirstAudioIfNeeded()
                            continue
                        }
                    }

                    // Cloud voices (MP3): play after the on-device queue empties.
                    await waitForGaplessPlaybackToFinish(generationAtStart: generationAtStart, stopsForNewSegments: false)
                    guard generationAtStart == playbackGeneration, let audioPlayer = try? AVAudioPlayer(data: audioData) else { continue }
                    currentAudioPlayer = audioPlayer
                    audioPlayer.prepareToPlay()
                    audioPlayer.play()
                    reportFirstAudioIfNeeded()
                    onCaptionChanged?(segment.text, audioPlayer.duration)
                    while audioPlayer.isPlaying && generationAtStart == playbackGeneration {
                        try? await Task.sleep(nanoseconds: 50_000_000)
                    }
                }
                // Let queued audio finish — but jump back in the moment the AI
                // streams another sentence, so there's no gap waiting for it.
                await waitForGaplessPlaybackToFinish(generationAtStart: generationAtStart, stopsForNewSegments: true)
            } while generationAtStart == playbackGeneration && !queuedSegments.isEmpty

            if generationAtStart == playbackGeneration {
                currentAudioPlayer = nil
                gaplessSpeechPlayer.pauseWhenIdle()
                isPlaybackLoopRunning = false
                onCaptionChanged?(nil, 0)
            }
        }
    }

    private func waitForGaplessPlaybackToFinish(generationAtStart: Int, stopsForNewSegments: Bool) async {
        while gaplessSpeechPlayer.isPlaying && generationAtStart == playbackGeneration {
            if stopsForNewSegments && !queuedSegments.isEmpty { return }
            try? await Task.sleep(nanoseconds: 50_000_000)
        }
    }

    private func reportFirstAudioIfNeeded() {
        guard !hasReportedFirstAudioForCurrentUtterance else { return }
        hasReportedFirstAudioForCurrentUtterance = true
        onFirstAudioStarted?()
    }

    private func speakWithSystemVoiceAndWait(_ text: String, generationAtStart: Int) async {
        let utterance = AVSpeechUtterance(string: text)
        utterance.voice = Self.bestAvailableEnglishSystemVoice()
        utterance.rate = min(AVSpeechUtteranceMaximumSpeechRate, AVSpeechUtteranceDefaultSpeechRate * 1.05 * Float(BBVoicePreferences.speedMultiplier))
        systemSpeechSynthesizer.speak(utterance)
        reportFirstAudioIfNeeded()
        onCaptionChanged?(text, Double(text.count) * 0.07 / BBVoicePreferences.speedMultiplier)
        // It takes a moment for speech to begin; don't mistake that for being done.
        var startupWaits = 0
        while !systemSpeechSynthesizer.isSpeaking && startupWaits < 20 && generationAtStart == playbackGeneration {
            startupWaits += 1
            try? await Task.sleep(nanoseconds: 50_000_000)
        }
        while systemSpeechSynthesizer.isSpeaking && generationAtStart == playbackGeneration {
            try? await Task.sleep(nanoseconds: 50_000_000)
        }
    }

    private static func bestAvailableEnglishSystemVoice() -> AVSpeechSynthesisVoice? {
        let englishVoices = AVSpeechSynthesisVoice.speechVoices().filter { $0.language.hasPrefix("en") }
        if let premiumVoice = englishVoices.first(where: { $0.quality == .premium }) { return premiumVoice }
        if let enhancedVoice = englishVoices.first(where: { $0.quality == .enhanced }) { return enhancedVoice }
        return AVSpeechSynthesisVoice(language: "en-US")
    }

    // MARK: - Cloud Synthesis

    private func makeCloudSynthesisTaskIfAvailable(text: String, language: SpokenLanguage) -> Task<Data?, Never>? {
        let keyStore = APIKeyStore.shared
        let voiceGender = BuddyVoiceGender.current
        let persianVoice = PersianVoice.current
        let urlSession = session

        if let azureSpeechKey = keyStore.value(for: .azureSpeech) {
            let azureRegion = keyStore.value(for: .azureSpeechRegion) ?? "eastus"
            return Task.detached {
                do {
                    return try await Self.synthesizeWithAzure(text: text, language: language, voiceGender: voiceGender,
                                                             persianVoice: persianVoice, azureSpeechKey: azureSpeechKey, azureRegion: azureRegion, urlSession: urlSession)
                } catch {
                    print("⚠️ Azure TTS error: \(error.localizedDescription)")
                    return nil
                }
            }
        }

        // No Azure key: Persian falls back to BB's on-device backup voice.
        if language == .persian {
            guard LocalVoiceEngine.isReadyForSynthesis else { return nil }
            return Task.detached {
                await LocalVoiceEngine.synthesizeWAV(text: text, language: language, voiceGender: voiceGender)
            }
        }

        if keyStore.value(for: .elevenLabs) == nil && LocalVoiceEngine.isReadyForSynthesis {
            // Free, natural, on-device English voice (Kokoro).
            return Task.detached {
                await LocalVoiceEngine.synthesizeWAV(text: text, language: language, voiceGender: voiceGender)
            }
        }

        if let elevenLabsAPIKey = keyStore.value(for: .elevenLabs) {
            let voiceID = keyStore.value(for: .elevenLabsVoiceID) ?? "21m00Tcm4TlvDq8EAoQx"
            return Task.detached {
                do {
                    return try await Self.synthesizeWithElevenLabs(text: text, language: language, voiceID: voiceID,
                                                                  elevenLabsAPIKey: elevenLabsAPIKey, urlSession: urlSession)
                } catch {
                    print("⚠️ ElevenLabs TTS error: \(error.localizedDescription)")
                    return nil
                }
            }
        }

        return nil
    }

    nonisolated private static func azureVoiceName(language: SpokenLanguage, voiceGender: BuddyVoiceGender, persianVoice: PersianVoice) -> (voiceName: String, localeIdentifier: String) {
        if language == .persian {
            return (persianVoice.azureVoiceName, "fa-IR")
        }
        switch (language, voiceGender) {
        case (.persian, .female): return ("fa-IR-DilaraNeural", "fa-IR")
        case (.persian, .male): return ("fa-IR-FaridNeural", "fa-IR")
        case (.english, .female): return ("en-US-AvaMultilingualNeural", "en-US")
        case (.english, .male): return ("en-US-AndrewMultilingualNeural", "en-US")
        }
    }

    /// BB's natural pace is a touch faster than Azure's default (+6%), scaled by the user's speed.
    nonisolated private static var azureRatePercentText: String {
        let percent = Int(((1.06 * BBVoicePreferences.speedMultiplier) - 1) * 100)
        return percent >= 0 ? "+\(percent)%" : "\(percent)%"
    }

    nonisolated private static func synthesizeWithAzure(
        text: String,
        language: SpokenLanguage,
        voiceGender: BuddyVoiceGender,
        persianVoice: PersianVoice,
        azureSpeechKey: String,
        azureRegion: String,
        urlSession: URLSession
    ) async throws -> Data {
        let (voiceName, localeIdentifier) = azureVoiceName(language: language, voiceGender: voiceGender, persianVoice: persianVoice)
        let escapedText = text
            .replacingOccurrences(of: "&", with: "&amp;")
            .replacingOccurrences(of: "<", with: "&lt;")
            .replacingOccurrences(of: ">", with: "&gt;")
        let ssml = "<speak version='1.0' xml:lang='\(localeIdentifier)'><voice name='\(voiceName)'><prosody rate='\(Self.azureRatePercentText)'>\(escapedText)</prosody></voice></speak>"

        var request = URLRequest(url: URL(string: "https://\(azureRegion).tts.speech.microsoft.com/cognitiveservices/v1")!)
        request.httpMethod = "POST"
        request.setValue(azureSpeechKey, forHTTPHeaderField: "Ocp-Apim-Subscription-Key")
        request.setValue("application/ssml+xml", forHTTPHeaderField: "Content-Type")
        request.setValue("audio-24khz-48kbitrate-mono-mp3", forHTTPHeaderField: "X-Microsoft-OutputFormat")
        request.setValue("BB", forHTTPHeaderField: "User-Agent")
        request.httpBody = Data(ssml.utf8)

        let (data, response) = try await urlSession.data(for: request)
        guard let httpResponse = response as? HTTPURLResponse, (200...299).contains(httpResponse.statusCode), !data.isEmpty else {
            let statusCode = (response as? HTTPURLResponse)?.statusCode ?? -1
            throw NSError(domain: "AzureTTS", code: statusCode,
                          userInfo: [NSLocalizedDescriptionKey: "Azure TTS HTTP \(statusCode): \(String(data: data, encoding: .utf8) ?? "")"])
        }
        return data
    }

    // MARK: - Voice preview (Settings)

    private static var previewPlayer: AVAudioPlayer?

    /// Speaks a short sample in a Persian voice so the user can choose by ear.
    /// Returns an error message if the voice can't be played.
    static func previewPersianVoice(_ persianVoice: PersianVoice) async -> String? {
        guard let azureSpeechKey = APIKeyStore.shared.value(for: .azureSpeech) else {
            return "Add your free Azure Speech key below to hear this voice. Until then, Brains speaks Persian with its built-in backup voice."
        }
        let azureRegion = APIKeyStore.shared.value(for: .azureSpeechRegion) ?? "eastus"
        let audioData: Data
        do {
            audioData = try await synthesizeWithAzure(text: PersianVoice.previewSentence, language: .persian,
                                                     voiceGender: persianVoice.isFemale ? .female : .male,
                                                     persianVoice: persianVoice, azureSpeechKey: azureSpeechKey,
                                                     azureRegion: azureRegion, urlSession: .shared)
        } catch {
            return "Azure couldn't speak: \(error.localizedDescription)"
        }
        guard let player = try? AVAudioPlayer(data: audioData) else { return "Couldn't play the sample." }
        previewPlayer?.stop()
        previewPlayer = player
        player.play()
        return nil
    }

    nonisolated private static func synthesizeWithElevenLabs(
        text: String,
        language: SpokenLanguage,
        voiceID: String,
        elevenLabsAPIKey: String,
        urlSession: URLSession
    ) async throws -> Data {
        var request = URLRequest(url: URL(string: "https://api.elevenlabs.io/v1/text-to-speech/\(voiceID)")!)
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.setValue("audio/mpeg", forHTTPHeaderField: "Accept")
        request.setValue(elevenLabsAPIKey, forHTTPHeaderField: "xi-api-key")
        // Flash v2.5 is fastest but has no Persian; v3 speaks Persian.
        let modelID = language == .persian ? "eleven_v3" : "eleven_flash_v2_5"
        request.httpBody = try JSONSerialization.data(withJSONObject: [
            "text": text,
            "model_id": modelID,
            "voice_settings": ["stability": 0.5, "similarity_boost": 0.75]
        ])

        let (data, response) = try await urlSession.data(for: request)
        guard let httpResponse = response as? HTTPURLResponse, (200...299).contains(httpResponse.statusCode) else {
            let statusCode = (response as? HTTPURLResponse)?.statusCode ?? -1
            throw NSError(domain: "ElevenLabsTTS", code: statusCode,
                          userInfo: [NSLocalizedDescriptionKey: "ElevenLabs HTTP \(statusCode): \(String(data: data, encoding: .utf8) ?? "")"])
        }
        return data
    }
}

extension SpeechOutputEngine: AVSpeechSynthesizerDelegate {}

/// Splits streamed model output into speakable sentences as it arrives,
/// never speaking the [POINT:...] tag.
struct StreamingSentenceSplitter {
    private var consumedCharacterCount = 0

    /// Returns any newly completed sentences from the accumulated text so far.
    mutating func takeCompletedSentences(from accumulatedText: String, isFinal: Bool) -> [String] {
        let speakableText = Self.speakableText(from: accumulatedText, isFinal: isFinal)
        guard speakableText.count > consumedCharacterCount else { return [] }

        let pendingText = String(speakableText.dropFirst(consumedCharacterCount))
        var completedSentences: [String] = []
        var currentSentence = ""
        var charactersConsumedThisPass = 0

        // Persian intonation runs across a whole sentence (and across the
        // next one too), so cutting it into short pieces makes it sound
        // robotic. For Persian: never cut at commas, speak the first sentence
        // right away, then group following sentences into longer pieces.
        let isPersian = pendingText.unicodeScalars.contains { (0x0600...0x06FF).contains($0.value) }

        for character in pendingText {
            currentSentence.append(character)
            let isSentenceEnd = ".!?؟…\n".contains(character)
            let isFirstPiece = consumedCharacterCount == 0 && completedSentences.isEmpty
            let shouldBreak: Bool
            if isPersian {
                let minimumPieceLength = isFirstPiece ? 20 : 100
                shouldBreak = (isSentenceEnd && currentSentence.count >= minimumPieceLength)
                    || (character == "\n" && currentSentence.count > 1)
            } else {
                // Split English at commas too, so speech starts sooner — the
                // very first piece as early as possible. Playback is gapless,
                // so the joins aren't audible.
                let minimumClauseLength = isFirstPiece ? 18 : 60
                let isLongClauseBreak = (character == "," || character == ";") && currentSentence.count > minimumClauseLength
                shouldBreak = isSentenceEnd || isLongClauseBreak
            }
            if shouldBreak {
                if currentSentence.trimmingCharacters(in: .whitespacesAndNewlines).count > 1 {
                    completedSentences.append(currentSentence)
                    charactersConsumedThisPass += currentSentence.count
                    currentSentence = ""
                }
            }
        }

        if isFinal && !currentSentence.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            completedSentences.append(currentSentence)
            charactersConsumedThisPass += currentSentence.count
        }

        consumedCharacterCount += charactersConsumedThisPass
        return completedSentences
    }

    /// What BB actually says out loud: no drawing tags, and never code — code
    /// blocks and `inline code` stay in the chat but are skipped in speech
    /// (reading code aloud is useless and burns battery). Markdown emphasis
    /// marks are dropped and Arabic letter forms become Persian (ي→ی, ك→ک) so
    /// the voices pronounce Persian naturally. While streaming, an unfinished
    /// code block or inline code is held back until it closes.
    static func speakableText(from text: String, isFinal: Bool) -> String {
        var speakable = removingPointTags(from: text, isFinal: isFinal)
        // Fenced code blocks.
        speakable = speakable.replacingOccurrences(of: #"```[\s\S]*?```"#, with: " ", options: .regularExpression)
        if let openFence = speakable.range(of: "```") {
            speakable = String(speakable[..<openFence.lowerBound])
        }
        // Inline code.
        speakable = speakable.replacingOccurrences(of: #"`[^`\n]*`"#, with: "", options: .regularExpression)
        if let openTick = speakable.lastIndex(of: "`") {
            speakable = isFinal ? speakable.replacingOccurrences(of: "`", with: "") : String(speakable[..<openTick])
        }
        // Emphasis marks.
        speakable = speakable.replacingOccurrences(of: "*", with: "").replacingOccurrences(of: "__", with: "")
        // Persian letter forms.
        return speakable.replacingOccurrences(of: "ي", with: "ی").replacingOccurrences(of: "ك", with: "ک")
    }

    /// Strips complete [POINT:...] / [BOX:...] / [STEP:...] tags and, while streaming, holds back any
    /// trailing partial tag ("[POI...") so it is never read aloud.
    static func removingPointTags(from text: String, isFinal: Bool) -> String {
        var cleanedText = text.replacingOccurrences(of: #"\[(?:POINT|BOX|STEP|CIRCLE|LABEL|JOB|REMEMBER):[^\]]*\]"#, with: "", options: .regularExpression)
        if !isFinal, let lastOpenBracketIndex = cleanedText.lastIndex(of: "[") {
            cleanedText = String(cleanedText[..<lastOpenBracketIndex])
        }
        return cleanedText
    }
}
