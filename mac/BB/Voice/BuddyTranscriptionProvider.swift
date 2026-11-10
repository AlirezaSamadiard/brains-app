//
//  BuddyTranscriptionProvider.swift
//  leanring-buddy
//
//  Shared protocol surface for voice transcription backends.
//

import AVFoundation
import Foundation

protocol BuddyStreamingTranscriptionSession: AnyObject {
    var finalTranscriptFallbackDelaySeconds: TimeInterval { get }
    func appendAudioBuffer(_ audioBuffer: AVAudioPCMBuffer)
    func requestFinalTranscript()
    func cancel()
}

protocol BuddyTranscriptionProvider {
    var displayName: String { get }
    var requiresSpeechRecognitionPermission: Bool { get }
    var isConfigured: Bool { get }
    var unavailableExplanation: String? { get }

    func startStreamingSession(
        keyterms: [String],
        onTranscriptUpdate: @escaping (String) -> Void,
        onFinalTranscriptReady: @escaping (String) -> Void,
        onError: @escaping (Error) -> Void
    ) async throws -> any BuddyStreamingTranscriptionSession
}

enum BuddyTranscriptionProviderFactory {
    static func makeDefaultProvider() -> any BuddyTranscriptionProvider {
        return AutoSelectingTranscriptionProvider()
    }
}

/// Picks the transcription backend per push-to-talk session so settings
/// changes take effect immediately:
///   - Auto / Persian → on-device Whisper (the only engine here that hears Persian)
///   - English → AssemblyAI if the user has a key, else Apple's live on-device Speech
///   - Whisper not downloaded yet → falls back to the English engines
final class AutoSelectingTranscriptionProvider: BuddyTranscriptionProvider {
    private let assemblyAIProvider = AssemblyAIStreamingTranscriptionProvider()
    private let appleSpeechProvider = AppleSpeechTranscriptionProvider()
    private let whisperProvider = WhisperTranscriptionProvider()

    private var activeProvider: any BuddyTranscriptionProvider {
        let listeningLanguage = BuddyListeningLanguage.current
        if listeningLanguage != .english && WhisperEngineManager.isReadyForTranscription {
            return whisperProvider
        }
        if listeningLanguage == .english && WhisperEngineManager.isReadyForTranscription && !assemblyAIProvider.isConfigured {
            // Whisper is more accurate than Apple Speech once it's loaded.
            return whisperProvider
        }
        return assemblyAIProvider.isConfigured ? assemblyAIProvider : appleSpeechProvider
    }

    var displayName: String { activeProvider.displayName }
    var requiresSpeechRecognitionPermission: Bool { activeProvider.requiresSpeechRecognitionPermission }
    var isConfigured: Bool { activeProvider.isConfigured }
    var unavailableExplanation: String? { activeProvider.unavailableExplanation }

    func startStreamingSession(
        keyterms: [String],
        onTranscriptUpdate: @escaping (String) -> Void,
        onFinalTranscriptReady: @escaping (String) -> Void,
        onError: @escaping (Error) -> Void
    ) async throws -> any BuddyStreamingTranscriptionSession {
        let selectedProvider = activeProvider
        print("🎙️ Transcription: using \(selectedProvider.displayName)")
        return try await selectedProvider.startStreamingSession(
            keyterms: keyterms,
            onTranscriptUpdate: onTranscriptUpdate,
            onFinalTranscriptReady: onFinalTranscriptReady,
            onError: onError
        )
    }
}
