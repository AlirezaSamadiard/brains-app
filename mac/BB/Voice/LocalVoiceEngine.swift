//
//  LocalVoiceEngine.swift
//  BB
//
//  BB's natural, free, on-device English voice. Uses sherpa-onnx (Apache-2.0)
//  to run Kokoro-82M (Apache-2.0) — one of the most human-sounding open
//  voices; ~2.3s to make 6s of speech on an M2, so with sentence streaming the
//  first words start in under a second.
//  Persian speaks with Microsoft's Dilara / Farid through Azure (see
//  PersianVoice). When the user has no Azure key, a small on-device backup
//  voice — Piper "Gyro" int8 (MIT, ~19 MB download) — speaks Persian instead,
//  so BB is never silent.
//  The voice files (~370 MB) are downloaded once, on request, into
//  ~/Library/Application Support/BB/voices. Nothing is sent online to speak.
//

import AVFoundation
import Combine
import Foundation

@MainActor
final class LocalVoiceEngine: NSObject, ObservableObject {
    static let shared = LocalVoiceEngine()

    enum PackState: Equatable {
        case notInstalled
        case downloading(progress: Double, stepDescription: String)
        case loading
        case ready
        case unavailable(reason: String)
    }

    private struct VoiceModelDownload {
        let sourceURL: String
        /// Folder the archive unpacks to — or, for a single file, its name.
        let installedName: String
        let isArchive: Bool
    }

    nonisolated private static let releaseBaseURL = "https://github.com/k2-fsa/sherpa-onnx/releases/download/"
    nonisolated private static let englishModel = VoiceModelDownload(sourceURL: releaseBaseURL + "tts-models/kokoro-en-v0_19.tar.bz2", installedName: "kokoro-en-v0_19", isArchive: true)
    /// Persian backup voice, used only when there's no Azure key.
    nonisolated private static let persianBackupModel = VoiceModelDownload(sourceURL: releaseBaseURL + "tts-models/vits-piper-fa_IR-gyro-medium-int8.tar.bz2", installedName: "vits-piper-fa_IR-gyro-medium-int8", isArchive: true)
    nonisolated private static let persianBackupModelFileName = "fa_IR-gyro-medium.onnx"
    nonisolated private static let allVoiceDownloads = [englishModel, persianBackupModel]
    static let approximatePackSizeDescription = "370 MB"

    @Published private(set) var packState: PackState = .notInstalled {
        didSet { Self.isReadyForSynthesis = packState == .ready }
    }

    /// Readable off the main actor by the speech engine.
    nonisolated(unsafe) static var isReadyForSynthesis = false

    /// All synthesis runs on one background queue: the engines aren't thread-safe
    /// and it keeps the UI smooth.
    private nonisolated static let synthesisQueue = DispatchQueue(label: "com.brainsbalance.bb.local-voice", qos: .userInitiated)
    nonisolated(unsafe) private static var englishEngine: OpaquePointer?
    nonisolated(unsafe) private static var persianBackupEngine: OpaquePointer?
    /// C strings handed to sherpa-onnx must outlive the engines.
    nonisolated(unsafe) private static var retainedCStrings: [UnsafeMutablePointer<CChar>] = []

    /// The "full" edition of BB ships the voices inside the app (no download).
    nonisolated static var bundledVoicesDirectoryURL: URL? {
        guard let voicesURL = Bundle.main.resourceURL?.appendingPathComponent("Voices", isDirectory: true),
              FileManager.default.fileExists(atPath: voicesURL.appendingPathComponent("kokoro-en-v0_19/voices.bin").path) else { return nil }
        return voicesURL
    }

    /// Where downloaded voices go (the app bundle itself is read-only).
    nonisolated static var voicesDirectoryURL: URL {
        let applicationSupportURL = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        return applicationSupportURL.appendingPathComponent("BB/voices", isDirectory: true)
    }

    /// A voice bundled in the app wins; otherwise the downloaded copy.
    private nonisolated static func modelFolderURL(_ model: VoiceModelDownload) -> URL {
        if let bundledVoicesDirectoryURL {
            let bundledURL = bundledVoicesDirectoryURL.appendingPathComponent(model.installedName, isDirectory: model.isArchive)
            if FileManager.default.fileExists(atPath: bundledURL.path) { return bundledURL }
        }
        return voicesDirectoryURL.appendingPathComponent(model.installedName, isDirectory: model.isArchive)
    }

    private static var isPackInstalled: Bool {
        let fileManager = FileManager.default
        return isEnglishVoiceInstalled
            && fileManager.fileExists(atPath: modelFolderURL(persianBackupModel).appendingPathComponent(persianBackupModelFileName).path)
    }

    private static var isEnglishVoiceInstalled: Bool {
        FileManager.default.fileExists(atPath: modelFolderURL(englishModel).appendingPathComponent("voices.bin").path)
    }

    // MARK: - Lifecycle

    /// Voices take ~400 MB of memory once loaded, so they load only when BB is
    /// about to speak (a voice shortcut press starts loading in the background)
    /// and unload after this long without speaking.
    private static let idleUnloadDelaySeconds: UInt64 = 2 * 60
    private var idleUnloadTask: Task<Void, Never>?

    /// Marks the voices available if they're downloaded — doesn't load them yet.
    func loadIfInstalled() {
        if Self.isPackInstalled {
            packState = .ready
        } else if Self.isEnglishVoiceInstalled {
            // Installed before the Persian backup voice existed: fetch just
            // that small piece now.
            downloadAndInstall()
        } else {
            packState = .notInstalled
        }
    }

    /// Called when a voice shortcut is pressed: load the voices while the
    /// user is still talking so the reply isn't delayed.
    func preloadVoices() {
        guard packState == .ready else { return }
        scheduleIdleUnload()
        // Warm up only the voice used last time; the other loads if it's ever needed.
        let lastLanguage: SpokenLanguage = UserDefaults.standard.bool(forKey: "bbLastSpokePersian") ? .persian : .english
        Self.synthesisQueue.async {
            Self.loadEngineIfNeeded(for: lastLanguage)
        }
    }

    private func scheduleIdleUnload() {
        idleUnloadTask?.cancel()
        idleUnloadTask = Task { @MainActor in
            try? await Task.sleep(nanoseconds: Self.idleUnloadDelaySeconds * 1_000_000_000)
            guard !Task.isCancelled else { return }
            Self.synthesisQueue.async {
                Self.unloadEngines()
            }
        }
    }

    /// Runs on synthesisQueue. Creates the engines that aren't loaded yet.
    /// Loads only the voice this sentence needs: most people use one language,
    /// and each voice holds hundreds of MB of memory.
    private nonisolated static func loadEngineIfNeeded(for language: SpokenLanguage) {
        let loadStartTime = Date()
        switch language {
        case .english:
            guard englishEngine == nil else { return }
            englishEngine = createKokoroEngine(folderPath: modelFolderURL(englishModel).path)
        case .persian:
            guard persianBackupEngine == nil else { return }
            persianBackupEngine = createPiperEngine(folderPath: modelFolderURL(persianBackupModel).path, modelFileName: persianBackupModelFileName)
        }
        print("🗣️ Local voice (\(language == .english ? "English" : "Persian")) loaded in \(String(format: "%.1f", Date().timeIntervalSince(loadStartTime)))s")
    }

    /// Runs on synthesisQueue. Frees the voices' memory.
    private nonisolated static func unloadEngines() {
        guard englishEngine != nil || persianBackupEngine != nil else { return }
        if let englishEngine { SherpaOnnxDestroyOfflineTts(englishEngine) }
        if let persianBackupEngine { SherpaOnnxDestroyOfflineTts(persianBackupEngine) }
        englishEngine = nil
        persianBackupEngine = nil
        retainedCStrings.forEach { free($0) }
        retainedCStrings.removeAll()
        print("💤 Local voices unloaded to free memory")
    }

    func downloadAndInstall() {
        if case .downloading = packState { return }
        Task {
            do {
                try FileManager.default.createDirectory(at: Self.voicesDirectoryURL, withIntermediateDirectories: true)
                let modelsToDownload = Self.allVoiceDownloads.filter {
                    !FileManager.default.fileExists(atPath: Self.modelFolderURL($0).path)
                }
                for (modelIndex, model) in modelsToDownload.enumerated() {
                    let stepDescription = model.installedName == Self.persianBackupModel.installedName ? "Persian backup voice" : "English voice"
                    let stepLabel = "\(stepDescription) (\(modelIndex + 1)/\(modelsToDownload.count))"
                    packState = .downloading(progress: 0, stepDescription: stepLabel)
                    try await downloadAndExtract(model) { fractionCompleted in
                        if case .downloading = LocalVoiceEngine.shared.packState {
                            LocalVoiceEngine.shared.packState = .downloading(progress: fractionCompleted, stepDescription: stepLabel)
                        }
                    }
                }
                packState = .ready
            } catch {
                packState = .unavailable(reason: "Voice download failed: \(error.localizedDescription)")
            }
        }
    }

    private func downloadAndExtract(_ model: VoiceModelDownload, onProgress: @escaping @MainActor (Double) -> Void) async throws {
        let archiveURL = URL(string: model.sourceURL)!
        let temporaryArchiveURL: URL = try await withCheckedThrowingContinuation { continuation in
            let downloadTask = URLSession.shared.downloadTask(with: archiveURL) { temporaryFileURL, response, error in
                let statusCode = (response as? HTTPURLResponse)?.statusCode ?? -1
                guard let temporaryFileURL, error == nil, (200...299).contains(statusCode) else {
                    continuation.resume(throwing: error ?? NSError(domain: "LocalVoice", code: statusCode, userInfo: [NSLocalizedDescriptionKey: "HTTP \(statusCode)"]))
                    return
                }
                // The temp file disappears when this block returns — move it first.
                let keptArchiveURL = FileManager.default.temporaryDirectory.appendingPathComponent(archiveURL.lastPathComponent)
                try? FileManager.default.removeItem(at: keptArchiveURL)
                do {
                    try FileManager.default.moveItem(at: temporaryFileURL, to: keptArchiveURL)
                    continuation.resume(returning: keptArchiveURL)
                } catch {
                    continuation.resume(throwing: error)
                }
            }
            let progressObservation = downloadTask.progress.observe(\.fractionCompleted) { progress, _ in
                let fractionCompleted = progress.fractionCompleted
                Task { @MainActor in onProgress(fractionCompleted) }
            }
            objc_setAssociatedObject(downloadTask, "progressObservation", progressObservation, .OBJC_ASSOCIATION_RETAIN)
            downloadTask.resume()
        }

        // bsdtar (built into macOS) unpacks .tar.bz2 into the voices folder.
        let extractProcess = Process()
        extractProcess.executableURL = URL(fileURLWithPath: "/usr/bin/tar")
        extractProcess.arguments = ["-xjf", temporaryArchiveURL.path, "-C", Self.voicesDirectoryURL.path]
        try extractProcess.run()
        await withCheckedContinuation { continuation in
            DispatchQueue.global().async {
                extractProcess.waitUntilExit()
                continuation.resume()
            }
        }
        try? FileManager.default.removeItem(at: temporaryArchiveURL)
        guard extractProcess.terminationStatus == 0 else {
            throw NSError(domain: "LocalVoice", code: Int(extractProcess.terminationStatus), userInfo: [NSLocalizedDescriptionKey: "Couldn't unpack \(model.installedName)"])
        }
    }

    // MARK: - Engines (call only on synthesisQueue)

    private nonisolated static func retainedCString(_ text: String) -> UnsafePointer<CChar> {
        let cString = strdup(text)!
        retainedCStrings.append(cString)
        return UnsafePointer(cString)
    }

    private nonisolated static func createKokoroEngine(folderPath: String) -> OpaquePointer? {
        var config = SherpaOnnxOfflineTtsConfig()
        config.model.kokoro.model = retainedCString(folderPath + "/model.onnx")
        config.model.kokoro.voices = retainedCString(folderPath + "/voices.bin")
        config.model.kokoro.tokens = retainedCString(folderPath + "/tokens.txt")
        config.model.kokoro.data_dir = retainedCString(folderPath + "/espeak-ng-data")
        config.model.kokoro.length_scale = 1.0
        config.model.num_threads = 3
        config.model.provider = retainedCString("cpu")
        config.max_num_sentences = 1
        config.silence_scale = 0.2
        return SherpaOnnxCreateOfflineTts(&config)
    }

    private nonisolated static func createPiperEngine(folderPath: String, modelFileName: String) -> OpaquePointer? {
        var config = SherpaOnnxOfflineTtsConfig()
        config.model.vits.model = retainedCString(folderPath + "/" + modelFileName)
        config.model.vits.tokens = retainedCString(folderPath + "/tokens.txt")
        config.model.vits.data_dir = retainedCString(folderPath + "/espeak-ng-data")
        config.model.vits.noise_scale = 0.667
        config.model.vits.noise_scale_w = 0.8
        config.model.vits.length_scale = 1.0
        config.model.num_threads = 2
        config.model.provider = retainedCString("cpu")
        config.max_num_sentences = 1
        config.silence_scale = 0.2
        return SherpaOnnxCreateOfflineTts(&config)
    }

    // MARK: - Synthesis

    /// Kokoro v0.19 speakers: 1 = af_bella (warm female), 6 = am_michael (male).
    private nonisolated static func kokoroSpeakerID(for voiceGender: BuddyVoiceGender) -> Int32 {
        voiceGender == .female ? 1 : 6
    }

    /// Returns 16-bit WAV audio for one sentence, or nil if the voices aren't loaded.
    /// English uses Kokoro; Persian uses the backup voice (Dilara / Farid via
    /// Azure are preferred whenever the user has a key).
    nonisolated static func synthesizeWAV(text: String, language: SpokenLanguage, voiceGender: BuddyVoiceGender) async -> Data? {
        await MainActor.run { LocalVoiceEngine.shared.scheduleIdleUnload() }
        return await withCheckedContinuation { (continuation: CheckedContinuation<Data?, Never>) in
            synthesisQueue.async {
                UserDefaults.standard.set(language == .persian, forKey: "bbLastSpokePersian")
                loadEngineIfNeeded(for: language)
                guard let engine = language == .persian ? persianBackupEngine : englishEngine else {
                    continuation.resume(returning: nil)
                    return
                }
                let speakableText = pronunciationFriendlyText(text, language: language)
                let speakerID: Int32 = language == .persian ? 0 : kokoroSpeakerID(for: voiceGender)
                let speakingSpeed: Float = (language == .persian ? 1.0 : 1.05) * Float(BBVoicePreferences.speedMultiplier)
                let generationStartTime = Date()

                // The voice models crash (uncatchable C++ abort) on over-long
                // input, so long sentences are spoken in safe-sized pieces.
                var combinedSamples: [Float] = []
                var outputSampleRate = 0
                for textChunk in safeSynthesisChunks(speakableText) {
                    guard let generatedAudio = SherpaOnnxOfflineTtsGenerate(engine, textChunk, speakerID, speakingSpeed) else { continue }
                    let sampleCount = Int(generatedAudio.pointee.n)
                    if sampleCount > 0, let samples = generatedAudio.pointee.samples {
                        combinedSamples.append(contentsOf: UnsafeBufferPointer(start: samples, count: sampleCount))
                        outputSampleRate = Int(generatedAudio.pointee.sample_rate)
                    }
                    SherpaOnnxDestroyOfflineTtsGeneratedAudio(generatedAudio)
                }
                guard !combinedSamples.isEmpty, outputSampleRate > 0 else {
                    continuation.resume(returning: nil)
                    return
                }
                combinedSamples = trimmingEdgeSilence(combinedSamples, sampleRate: outputSampleRate)
                let wavData = combinedSamples.withUnsafeBufferPointer { makeWAVData(samples: $0, sampleRate: outputSampleRate) }
                print("🗣️ Local voice: \(String(format: "%.2f", Double(combinedSamples.count) / Double(outputSampleRate)))s audio in \(String(format: "%.2f", Date().timeIntervalSince(generationStartTime)))s")
                continuation.resume(returning: wavData)
            }
        }
    }

    /// Cuts the silence the voices put before and after each sentence (keeping
    /// a short natural pause) so sentences flow into each other.
    private nonisolated static func trimmingEdgeSilence(_ samples: [Float], sampleRate: Int) -> [Float] {
        let silenceThreshold: Float = 0.015
        guard let firstSoundIndex = samples.firstIndex(where: { abs($0) > silenceThreshold }),
              let lastSoundIndex = samples.lastIndex(where: { abs($0) > silenceThreshold }) else { return samples }
        let keptLeadingSamples = sampleRate * 30 / 1000
        let keptTrailingSamples = sampleRate * 90 / 1000
        let startIndex = max(0, firstSoundIndex - keptLeadingSamples)
        let endIndex = min(samples.count, lastSoundIndex + keptTrailingSamples)
        return Array(samples[startIndex..<endIndex])
    }

    /// Splits text into pieces of at most ~200 characters, at word boundaries,
    /// well under the voice models' input limit (~510 phoneme tokens).
    private nonisolated static func safeSynthesisChunks(_ text: String) -> [String] {
        let maximumChunkLength = 200
        let trimmedText = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard trimmedText.count > maximumChunkLength else { return trimmedText.isEmpty ? [] : [trimmedText] }
        var chunks: [String] = []
        var currentChunk = ""
        for word in trimmedText.split(separator: " ", omittingEmptySubsequences: true) {
            // A single enormous "word" (e.g. a URL) is cut hard.
            let wordText = word.count > maximumChunkLength ? String(word.prefix(maximumChunkLength)) : String(word)
            if currentChunk.count + wordText.count + 1 > maximumChunkLength, !currentChunk.isEmpty {
                chunks.append(currentChunk)
                currentChunk = ""
            }
            currentChunk += currentChunk.isEmpty ? wordText : " " + wordText
        }
        if !currentChunk.isEmpty { chunks.append(currentChunk) }
        return chunks
    }

    /// Called when BB quits: wait for any sentence being generated to finish,
    /// then free the engines — tearing them down mid-sentence crashes.
    nonisolated static func shutDownForTermination() {
        synthesisQueue.sync {
            unloadEngines()
        }
    }

    /// Spell out things the voices mispronounce (e.g. "BB" → "Bee Bee").
    private nonisolated static func pronunciationFriendlyText(_ text: String, language: SpokenLanguage) -> String {
        if language == .persian {
            return text.replacingOccurrences(of: #"\bBB\b"#, with: "برینز", options: [.regularExpression, .caseInsensitive])
        }
        return text.replacingOccurrences(of: #"\bBB\b"#, with: "Bee Bee", options: [.regularExpression, .caseInsensitive])
            .replacingOccurrences(of: "BrainsBalance", with: "Brains Balance", options: .caseInsensitive)
    }

    private nonisolated static func makeWAVData(samples: UnsafeBufferPointer<Float>, sampleRate: Int) -> Data {
        var pcm16Data = Data(capacity: samples.count * 2)
        for sample in samples {
            let clampedSample = max(-1, min(1, sample))
            var littleEndianSample = Int16(clampedSample * Float(Int16.max)).littleEndian
            withUnsafeBytes(of: &littleEndianSample) { pcm16Data.append(contentsOf: $0) }
        }
        return BuddyWAVFileBuilder.buildWAVData(fromPCM16MonoAudio: pcm16Data, sampleRate: sampleRate)
    }
}
