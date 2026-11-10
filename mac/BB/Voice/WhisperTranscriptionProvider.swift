//
//  WhisperTranscriptionProvider.swift
//  leanring-buddy
//
//  On-device Persian + English speech recognition. A bundled whisper.cpp
//  server (Metal-accelerated) runs on 127.0.0.1 with the model kept loaded,
//  so each push-to-talk clip transcribes in a fraction of a second, fully
//  offline and free. macOS's own speech APIs don't support Persian at all.
//

import AVFoundation
import Combine
import Foundation

/// Which language the user speaks to the buddy.
enum BuddyListeningLanguage: String, CaseIterable {
    case automatic = "auto"
    case english = "en"
    case persian = "fa"

    static var current: BuddyListeningLanguage {
        BuddyListeningLanguage(rawValue: UserDefaults.standard.string(forKey: "buddyListeningLanguage") ?? "") ?? .automatic
    }

    var displayName: String {
        switch self {
        case .automatic: return "Auto"
        case .english: return "English"
        case .persian: return "فارسی"
        }
    }
}

// MARK: - Model + Server Manager

@MainActor
final class WhisperEngineManager: NSObject, ObservableObject {
    static let shared = WhisperEngineManager()

    static let modelFileName = "ggml-large-v3-turbo-q5_0.bin"
    static let modelDownloadURL = URL(string: "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-large-v3-turbo-q5_0.bin")!
    static let approximateModelSizeDescription = "574 MB"

    enum EngineState: Equatable {
        case modelMissing
        case downloading(progress: Double)
        case starting
        case ready
        case unavailable(reason: String)
    }

    @Published private(set) var engineState: EngineState = .modelMissing {
        didSet { Self.isReadyForTranscription = engineState == .ready }
    }

    /// Mirror of `engineState == .ready` readable from any thread, so the
    /// transcription provider selector can check it synchronously.
    nonisolated(unsafe) static var isReadyForTranscription = false

    private var serverProcess: Process?
    private(set) var serverPort: Int = 0
    private var downloadTask: URLSessionDownloadTask?
    private var downloadProgressObservation: NSKeyValueObservation?

    static var modelsDirectoryURL: URL {
        let applicationSupportURL = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        return applicationSupportURL.appendingPathComponent("BB/models", isDirectory: true)
    }

    /// The "full" edition of BB ships the model inside the app (no download).
    static var bundledModelFileURL: URL? {
        Bundle.main.url(forResource: "ggml-large-v3-turbo-q5_0", withExtension: "bin", subdirectory: "Models")
    }

    /// Where a downloaded model is stored (standard edition).
    static var downloadedModelFileURL: URL {
        modelsDirectoryURL.appendingPathComponent(modelFileName)
    }

    static var modelFileURL: URL {
        bundledModelFileURL ?? downloadedModelFileURL
    }

    static var serverBinaryURL: URL? {
        Bundle.main.url(forResource: "whisper-server", withExtension: nil)
    }

    var isReady: Bool { engineState == .ready }

    /// The engine (~650 MB of memory) only runs while it's needed: it starts the
    /// moment a voice shortcut is pressed (it's ready before you finish
    /// speaking) and shuts down after this long without use.
    private static let idleShutdownDelaySeconds: UInt64 = 2 * 60
    private var isServerResponding = false
    private var isStoppingServerIntentionally = false
    private var idleShutdownTask: Task<Void, Never>?

    /// Marks the engine available if the model is on disk. Doesn't start it —
    /// that happens on the first voice shortcut press.
    func startIfModelAvailable() {
        guard let serverBinaryURL = Self.serverBinaryURL else {
            engineState = .unavailable(reason: "Persian listening needs an Apple Silicon Mac.")
            return
        }
        Self.killOrphanedServerProcesses(binaryPath: serverBinaryURL.path)
        engineState = FileManager.default.fileExists(atPath: Self.modelFileURL.path) ? .ready : .modelMissing
    }

    /// Called when a voice shortcut is pressed: warm the engine up in the
    /// background while the user is still speaking.
    func ensureServerRunning() {
        guard engineState == .ready else { return }
        scheduleIdleShutdown()
        if serverProcess == nil {
            startServer()
        }
    }

    /// Waits (up to ~20s) until the engine answers, starting it if needed.
    func waitForRunningServerPort() async -> Int? {
        ensureServerRunning()
        for _ in 0..<200 {
            if isServerResponding, serverProcess != nil { return serverPort }
            if case .unavailable = engineState { return nil }
            try? await Task.sleep(nanoseconds: 100_000_000)
        }
        return nil
    }

    private func scheduleIdleShutdown() {
        idleShutdownTask?.cancel()
        idleShutdownTask = Task { @MainActor in
            try? await Task.sleep(nanoseconds: Self.idleShutdownDelaySeconds * 1_000_000_000)
            guard !Task.isCancelled, serverProcess != nil else { return }
            print("💤 Whisper engine idle — shutting down to free memory")
            stopServer()
        }
    }

    /// Downloads the Whisper model once, then starts the server.
    func downloadModelAndStart() {
        guard downloadTask == nil else { return }
        try? FileManager.default.createDirectory(at: Self.modelsDirectoryURL, withIntermediateDirectories: true)
        engineState = .downloading(progress: 0)

        let task = URLSession.shared.downloadTask(with: Self.modelDownloadURL) { [weak self] temporaryFileURL, response, error in
            let statusCode = (response as? HTTPURLResponse)?.statusCode ?? -1
            var failureReason: String?
            if let temporaryFileURL, error == nil, (200...299).contains(statusCode) {
                do {
                    try? FileManager.default.removeItem(at: Self.downloadedModelFileURL)
                    try FileManager.default.moveItem(at: temporaryFileURL, to: Self.downloadedModelFileURL)
                } catch {
                    failureReason = error.localizedDescription
                }
            } else {
                failureReason = error?.localizedDescription ?? "HTTP \(statusCode)"
            }
            Task { @MainActor [weak self] in
                guard let self else { return }
                self.downloadTask = nil
                self.downloadProgressObservation = nil
                if let failureReason {
                    self.engineState = .unavailable(reason: "Download failed: \(failureReason)")
                } else {
                    self.engineState = .ready
                }
            }
        }
        downloadProgressObservation = task.progress.observe(\.fractionCompleted) { [weak self] progress, _ in
            let fractionCompleted = progress.fractionCompleted
            Task { @MainActor [weak self] in
                if case .downloading = self?.engineState {
                    self?.engineState = .downloading(progress: fractionCompleted)
                }
            }
        }
        downloadTask = task
        task.resume()
    }

    func stopServer() {
        isStoppingServerIntentionally = true
        isServerResponding = false
        serverProcess?.terminate()
        serverProcess = nil
    }

    private func startServer() {
        guard let serverBinaryURL = Self.serverBinaryURL else { return }
        stopServer()
        Self.killOrphanedServerProcesses(binaryPath: serverBinaryURL.path)
        isStoppingServerIntentionally = false
        isServerResponding = false
        let startTime = Date()

        let port = Self.findFreeLocalPort()
        let process = Process()
        process.executableURL = serverBinaryURL
        process.arguments = [
            "-m", Self.modelFileURL.path,
            "--host", "127.0.0.1",
            "--port", String(port),
            "-l", "auto",
            "-nt",
            // The heavy work runs on the GPU; more CPU threads only add heat, not speed.
            "-t", "2"
        ]
        process.standardOutput = FileHandle.nullDevice
        process.standardError = FileHandle.nullDevice
        process.terminationHandler = { [weak self] _ in
            Task { @MainActor [weak self] in
                guard let self, self.serverProcess === process, !self.isStoppingServerIntentionally else { return }
                // Crashed — it will simply be started again on the next use.
                self.serverProcess = nil
                self.isServerResponding = false
                print("⚠️ Whisper engine exited unexpectedly; will restart on next use")
            }
        }

        do {
            try process.run()
        } catch {
            engineState = .unavailable(reason: "Couldn't start speech engine: \(error.localizedDescription)")
            return
        }
        serverProcess = process
        serverPort = port

        // Poll until the model has loaded and the HTTP server answers.
        Task { @MainActor in
            for _ in 0..<120 {
                try? await Task.sleep(nanoseconds: 250_000_000)
                guard serverProcess === process else { return }
                if await Self.isServerResponding(port: port) {
                    isServerResponding = true
                    print("🎙️ Whisper engine ready on port \(port) in \(String(format: "%.1f", Date().timeIntervalSince(startTime)))s")
                    return
                }
            }
            print("⚠️ Whisper engine took too long to start")
            stopServer()
        }
    }

    /// If Buddy was force-quit, its speech engine may still be running and
    /// holding ~600 MB of memory. Clean those up before starting a new one.
    private static func killOrphanedServerProcesses(binaryPath: String) {
        let pkillProcess = Process()
        pkillProcess.executableURL = URL(fileURLWithPath: "/usr/bin/pkill")
        pkillProcess.arguments = ["-f", binaryPath]
        pkillProcess.standardOutput = FileHandle.nullDevice
        pkillProcess.standardError = FileHandle.nullDevice
        try? pkillProcess.run()
        pkillProcess.waitUntilExit()
    }

    nonisolated private static func isServerResponding(port: Int) async -> Bool {
        var request = URLRequest(url: URL(string: "http://127.0.0.1:\(port)/")!)
        request.timeoutInterval = 1
        guard let (_, response) = try? await URLSession.shared.data(for: request) else { return false }
        return (response as? HTTPURLResponse) != nil
    }

    private static func findFreeLocalPort() -> Int {
        let socketDescriptor = socket(AF_INET, SOCK_STREAM, 0)
        defer { close(socketDescriptor) }
        var address = sockaddr_in()
        address.sin_family = sa_family_t(AF_INET)
        address.sin_addr.s_addr = inet_addr("127.0.0.1")
        address.sin_port = 0
        var addressLength = socklen_t(MemoryLayout<sockaddr_in>.size)
        _ = withUnsafeMutablePointer(to: &address) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { Darwin.bind(socketDescriptor, $0, addressLength) }
        }
        _ = withUnsafeMutablePointer(to: &address) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { getsockname(socketDescriptor, $0, &addressLength) }
        }
        let port = Int(UInt16(bigEndian: address.sin_port))
        return port > 0 ? port : 52_417
    }
}

// MARK: - Transcription Provider

final class WhisperTranscriptionProvider: BuddyTranscriptionProvider {
    let displayName = "Whisper (on-device)"
    let requiresSpeechRecognitionPermission = false

    /// Read from the main actor by the selector before each session.
    var isConfigured: Bool { true }
    var unavailableExplanation: String? { nil }

    func startStreamingSession(
        keyterms: [String],
        onTranscriptUpdate: @escaping (String) -> Void,
        onFinalTranscriptReady: @escaping (String) -> Void,
        onError: @escaping (Error) -> Void
    ) async throws -> any BuddyStreamingTranscriptionSession {
        let listeningLanguage = BuddyListeningLanguage.current
        return WhisperTranscriptionSession(
            languageCode: listeningLanguage.rawValue,
            onFinalTranscriptReady: onFinalTranscriptReady,
            onError: onError
        )
    }
}

private final class WhisperTranscriptionSession: BuddyStreamingTranscriptionSession {
    let finalTranscriptFallbackDelaySeconds: TimeInterval = 10.0

    private static let targetSampleRate = 16_000

    private let languageCode: String
    private let onFinalTranscriptReady: (String) -> Void
    private let onError: (Error) -> Void
    private let stateQueue = DispatchQueue(label: "com.buddy.whisper.transcription")
    private let audioPCM16Converter = BuddyPCM16AudioConverter(targetSampleRate: Double(targetSampleRate))

    private var bufferedPCM16AudioData = Data()
    private var hasRequestedFinalTranscript = false
    private var isCancelled = false
    private var transcriptionTask: Task<Void, Never>?

    init(languageCode: String, onFinalTranscriptReady: @escaping (String) -> Void, onError: @escaping (Error) -> Void) {
        self.languageCode = languageCode
        self.onFinalTranscriptReady = onFinalTranscriptReady
        self.onError = onError
    }

    func appendAudioBuffer(_ audioBuffer: AVAudioPCMBuffer) {
        guard let audioPCM16Data = audioPCM16Converter.convertToPCM16Data(from: audioBuffer), !audioPCM16Data.isEmpty else { return }
        stateQueue.async {
            guard !self.hasRequestedFinalTranscript, !self.isCancelled else { return }
            self.bufferedPCM16AudioData.append(audioPCM16Data)
        }
    }

    func requestFinalTranscript() {
        stateQueue.async {
            guard !self.hasRequestedFinalTranscript, !self.isCancelled else { return }
            self.hasRequestedFinalTranscript = true
            let bufferedPCM16AudioData = self.bufferedPCM16AudioData
            self.transcriptionTask = Task { [weak self] in
                await self?.transcribe(bufferedPCM16AudioData)
            }
        }
    }

    func cancel() {
        stateQueue.async {
            self.isCancelled = true
            self.bufferedPCM16AudioData.removeAll()
        }
        transcriptionTask?.cancel()
    }

    private func transcribe(_ pcm16AudioData: Data) async {
        // Less than ~0.3s of audio is an accidental tap — return empty.
        guard pcm16AudioData.count > Self.targetSampleRate * 2 * 3 / 10 else {
            onFinalTranscriptReady("")
            return
        }

        let wavData = BuddyWAVFileBuilder.buildWAVData(fromPCM16MonoAudio: pcm16AudioData, sampleRate: Self.targetSampleRate)
        let boundary = "BBBoundary\(UUID().uuidString)"
        var body = Data()
        func appendFormField(_ name: String, _ value: String) {
            body.append(Data("--\(boundary)\r\nContent-Disposition: form-data; name=\"\(name)\"\r\n\r\n\(value)\r\n".utf8))
        }
        appendFormField("response_format", "json")
        appendFormField("language", languageCode)
        // Speed: greedy decoding, and an encoder window sized to the clip
        // instead of Whisper's fixed 30s (measured ~3x faster on an M2).
        // Below ~768 the turbo model intermittently garbles output (measured),
        // so that's the floor; 768 still covers clips up to ~15s.
        let clipDurationSeconds = Double(pcm16AudioData.count) / Double(Self.targetSampleRate * 2)
        let audioContextSize = min(1500, max(768, Int(clipDurationSeconds * 50) + 300))
        appendFormField("audio_ctx", String(audioContextSize))
        appendFormField("beam_size", "1")
        appendFormField("best_of", "1")
        body.append(Data("--\(boundary)\r\nContent-Disposition: form-data; name=\"file\"; filename=\"speech.wav\"\r\nContent-Type: audio/wav\r\n\r\n".utf8))
        body.append(wavData)
        body.append(Data("\r\n--\(boundary)--\r\n".utf8))

        // The engine may still be warming up (it starts when the shortcut is pressed).
        guard let serverPort = await WhisperEngineManager.shared.waitForRunningServerPort() else {
            onError(NSError(domain: "Whisper", code: -2, userInfo: [NSLocalizedDescriptionKey: "The on-device speech engine couldn't start."]))
            return
        }
        var request = URLRequest(url: URL(string: "http://127.0.0.1:\(serverPort)/inference")!)
        request.httpMethod = "POST"
        request.timeoutInterval = 30
        request.setValue("multipart/form-data; boundary=\(boundary)", forHTTPHeaderField: "Content-Type")
        request.httpBody = body

        do {
            let startTime = Date()
            let (data, response) = try await URLSession.shared.data(for: request)
            guard !Task.isCancelled else { return }
            guard let httpResponse = response as? HTTPURLResponse, (200...299).contains(httpResponse.statusCode),
                  let json = try JSONSerialization.jsonObject(with: data) as? [String: Any] else {
                throw NSError(domain: "Whisper", code: -1, userInfo: [NSLocalizedDescriptionKey: "Whisper server error: \(String(data: data, encoding: .utf8) ?? "")"])
            }
            let transcript = (json["text"] as? String ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
            print("🎙️ Whisper transcribed \(pcm16AudioData.count / (Self.targetSampleRate * 2))s audio in \(String(format: "%.2f", Date().timeIntervalSince(startTime)))s")
            onFinalTranscriptReady(Self.isHallucinatedSilence(transcript) ? "" : transcript)
        } catch {
            guard !Task.isCancelled else { return }
            onError(error)
        }
    }

    /// Whisper invents filler like "Thank you." or "[BLANK_AUDIO]" on silence.
    private static func isHallucinatedSilence(_ transcript: String) -> Bool {
        let normalizedTranscript = transcript.lowercased().trimmingCharacters(in: .punctuationCharacters.union(.whitespaces))
        let knownSilencePhrases: Set<String> = ["", "thank you", "thanks for watching", "you", "[blank_audio]", "blank_audio", "(silence)", "[silence]"]
        return knownSilencePhrases.contains(normalizedTranscript) || normalizedTranscript.hasPrefix("[") && normalizedTranscript.hasSuffix("]")
    }
}
