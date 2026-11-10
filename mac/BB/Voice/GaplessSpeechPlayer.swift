//
//  GaplessSpeechPlayer.swift
//  BB
//
//  Plays BB's on-device voice sentence after sentence with no gaps. Each
//  sentence's audio is queued straight behind the one that's playing on a
//  single audio stream (like an album playing without pauses), instead of
//  starting a new player only after the previous one has finished.
//

import AVFoundation

@MainActor
final class GaplessSpeechPlayer {
    private let audioEngine = AVAudioEngine()
    private let playerNode = AVAudioPlayerNode()
    private var connectedFormat: AVAudioFormat?
    /// Buffers scheduled but not yet heard to the end.
    private(set) var scheduledBufferCount = 0
    /// Bumped on stop so late "finished" callbacks from old buffers are ignored.
    private var scheduleGeneration = 0
    /// What to do when each queued sentence actually starts being heard.
    private var pendingStartCallbacks: [() -> Void] = []

    init() {
        audioEngine.attach(playerNode)
    }

    var isPlaying: Bool { scheduledBufferCount > 0 }

    /// True when the audio is the 16-bit mono WAV produced by BB's local voices.
    static func isLocalVoiceWAV(_ audioData: Data) -> Bool {
        audioData.count > 44 && audioData.prefix(4) == Data("RIFF".utf8)
    }

    /// The sample rate of a WAV (22,050 Hz for Persian, 24,000 Hz for English).
    static func sampleRate(ofWAV wavData: Data) -> Double {
        let sampleRateBytes = wavData.subdata(in: 24..<28)
        let sampleRateValue = sampleRateBytes.withUnsafeBytes { $0.loadUnaligned(as: UInt32.self) }
        return Double(UInt32(littleEndian: sampleRateValue))
    }

    /// Switching sample rate needs a reconnect, which is only safe when idle.
    func needsToDrainBeforeScheduling(_ wavData: Data) -> Bool {
        guard let connectedFormat else { return false }
        return connectedFormat.sampleRate != Self.sampleRate(ofWAV: wavData) && isPlaying
    }

    /// How long a WAV from BB's local voices plays, in seconds.
    static func duration(ofWAV wavData: Data) -> TimeInterval {
        let rate = sampleRate(ofWAV: wavData)
        return rate > 0 ? Double((wavData.count - 44) / 2) / rate : 0
    }

    /// Queues one sentence behind whatever is playing. `onStart` runs when this
    /// sentence's audio actually begins to be heard, not when it's queued.
    /// Returns false if the audio couldn't be decoded (caller falls back to a
    /// regular player).
    func schedule(wavData: Data, onStart: (() -> Void)? = nil) -> Bool {
        let sampleRate = Self.sampleRate(ofWAV: wavData)
        let pcmByteCount = wavData.count - 44
        let frameCount = pcmByteCount / 2
        guard sampleRate > 0, frameCount > 0,
              let format = AVAudioFormat(commonFormat: .pcmFormatFloat32, sampleRate: sampleRate, channels: 1, interleaved: false),
              let buffer = AVAudioPCMBuffer(pcmFormat: format, frameCapacity: AVAudioFrameCount(frameCount)),
              let floatChannel = buffer.floatChannelData?[0] else { return false }

        wavData.withUnsafeBytes { rawBuffer in
            let pcmSamples = rawBuffer.baseAddress!.advanced(by: 44).assumingMemoryBound(to: Int16.self)
            for frameIndex in 0..<frameCount {
                floatChannel[frameIndex] = Float(Int16(littleEndian: pcmSamples[frameIndex])) / Float(Int16.max)
            }
        }
        buffer.frameLength = AVAudioFrameCount(frameCount)

        if connectedFormat?.sampleRate != sampleRate {
            playerNode.stop()
            audioEngine.disconnectNodeOutput(playerNode)
            audioEngine.connect(playerNode, to: audioEngine.mainMixerNode, format: format)
            connectedFormat = format
        }
        if !audioEngine.isRunning {
            do {
                try audioEngine.start()
            } catch {
                print("⚠️ Gapless player couldn't start: \(error.localizedDescription)")
                return false
            }
        }

        let isFirstInQueue = scheduledBufferCount == 0
        scheduledBufferCount += 1
        if !isFirstInQueue { pendingStartCallbacks.append(onStart ?? {}) }
        let generationAtSchedule = scheduleGeneration
        playerNode.scheduleBuffer(buffer, completionCallbackType: .dataPlayedBack) { [weak self] _ in
            DispatchQueue.main.async {
                guard let self, self.scheduleGeneration == generationAtSchedule else { return }
                self.scheduledBufferCount = max(0, self.scheduledBufferCount - 1)
                // This sentence just finished, so the next one is starting now.
                if !self.pendingStartCallbacks.isEmpty { self.pendingStartCallbacks.removeFirst()() }
            }
        }
        if isFirstInQueue { onStart?() }
        if !playerNode.isPlaying {
            playerNode.play()
        }
        return true
    }

    func stop() {
        scheduleGeneration += 1
        scheduledBufferCount = 0
        pendingStartCallbacks.removeAll()
        playerNode.stop()
        audioEngine.stop()
    }

    /// Frees the audio hardware once BB has finished talking.
    func pauseWhenIdle() {
        guard !isPlaying, audioEngine.isRunning else { return }
        audioEngine.stop()
    }
}
