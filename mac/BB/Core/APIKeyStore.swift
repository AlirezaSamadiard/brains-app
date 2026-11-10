//
//  APIKeyStore.swift
//  BB
//
//  Stores the user's own provider API keys. BB talks to each provider
//  directly with these keys, so nothing secret ships inside the app.
//
//  Keys live in an owner-only file (permissions 0600) in BB's Application
//  Support folder and are unlocked once per launch with Touch ID (or the Mac
//  password as a fallback). We deliberately don't use the login Keychain: BB
//  is ad-hoc signed, so macOS treats every update as a new app and asks for
//  the login password for each key — which is exactly what users hated.
//

import Combine
import Foundation
import LocalAuthentication

/// Single place for the app's user-facing name so it can be rebranded easily.
enum AppBranding {
    static let displayName = "Brains"
    static let assistantTagline = "BrainsBalance buddy"
}

enum APIKeyKind: String, CaseIterable {
    /// Powers responses when a Claude model is selected.
    case anthropic = "anthropic-api-key"
    /// Powers responses when a GLM (Z.ai) model is selected (free fallback brain).
    case zai = "zai-api-key"
    /// FreeModel (freemodel.dev) — Claude models through an Anthropic-format endpoint. The default.
    case freeModel = "freemodel-api-key"
    /// OpenRouter: the free coding model (Nemotron).
    case openRouter = "openrouter-api-key"
    /// Optional — official Microsoft neural voices (Persian + English), free F0 tier.
    case azureSpeech = "azure-speech-key"
    /// Azure resource region for the Speech key, e.g. "eastus" or "westeurope".
    case azureSpeechRegion = "azure-speech-region"
    /// Optional — natural ElevenLabs voice.
    case elevenLabs = "elevenlabs-api-key"
    /// Optional — ElevenLabs voice ID to speak with.
    case elevenLabsVoiceID = "elevenlabs-voice-id"
    /// Optional — AssemblyAI streaming transcription. Falls back to Whisper / Apple Speech.
    case assemblyAI = "assemblyai-api-key"
}

@MainActor
final class APIKeyStore: ObservableObject {
    static let shared = APIKeyStore()

    /// Bumped whenever a key changes so SwiftUI views re-read stored values.
    @Published private(set) var revision: Int = 0
    /// False until the user passes Touch ID (when the lock is on and keys exist).
    @Published private(set) var isUnlocked = false

    @Published var isTouchIDLockEnabled: Bool = UserDefaults.standard.object(forKey: "isTouchIDLockEnabled") as? Bool ?? true {
        didSet { UserDefaults.standard.set(isTouchIDLockEnabled, forKey: "isTouchIDLockEnabled") }
    }

    /// Which keys exist (names only, not secrets) — readable while locked so
    /// the app knows setup is done without asking for Touch ID.
    private var savedKeyKindNames: Set<String> {
        get { Set(UserDefaults.standard.stringArray(forKey: "savedAPIKeyKinds") ?? []) }
        set { UserDefaults.standard.set(Array(newValue), forKey: "savedAPIKeyKinds") }
    }

    /// Secrets, readable from any thread by the API clients once unlocked.
    nonisolated(unsafe) private static var unlockedValuesByKindName: [String: String] = [:]
    private nonisolated static let unlockedValuesLock = NSLock()

    private static var storageFileURL: URL {
        let applicationSupportURL = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        return applicationSupportURL.appendingPathComponent("BB/keys.json")
    }

    private init() {
        if savedKeyKindNames.isEmpty {
            isUnlocked = true
        }
    }

    // MARK: - Unlock

    /// Asks for Touch ID (or the Mac password) once, then loads the keys.
    @discardableResult
    func unlockIfNeeded() async -> Bool {
        if isUnlocked { return true }
        guard !savedKeyKindNames.isEmpty else {
            isUnlocked = true
            return true
        }

        if isTouchIDLockEnabled {
            let authenticationContext = LAContext()
            authenticationContext.localizedFallbackTitle = "Use Password"
            do {
                let didAuthenticate = try await authenticationContext.evaluatePolicy(
                    .deviceOwnerAuthentication,
                    localizedReason: "unlock your Brains API keys"
                )
                guard didAuthenticate else { return false }
            } catch {
                print("🔒 Brains unlock cancelled: \(error.localizedDescription)")
                return false
            }
        }

        loadKeysFromDisk()
        isUnlocked = true
        revision += 1
        return true
    }

    // MARK: - Reading / Writing

    func value(for keyKind: APIKeyKind) -> String? {
        Self.unlockedValue(for: keyKind)
    }

    /// True when a key is saved, even if BB is still locked.
    func hasValue(for keyKind: APIKeyKind) -> Bool {
        savedKeyKindNames.contains(keyKind.rawValue) || BuiltInKeys.value(for: keyKind) != nil
    }

    func setValue(_ newValue: String, for keyKind: APIKeyKind) {
        let trimmedValue = newValue.trimmingCharacters(in: .whitespacesAndNewlines)
        Self.unlockedValuesLock.lock()
        if trimmedValue.isEmpty {
            Self.unlockedValuesByKindName[keyKind.rawValue] = nil
        } else {
            Self.unlockedValuesByKindName[keyKind.rawValue] = trimmedValue
        }
        let valuesToSave = Self.unlockedValuesByKindName
        Self.unlockedValuesLock.unlock()

        var updatedKindNames = savedKeyKindNames
        if trimmedValue.isEmpty { updatedKindNames.remove(keyKind.rawValue) } else { updatedKindNames.insert(keyKind.rawValue) }
        savedKeyKindNames = updatedKindNames

        Self.writeKeysToDisk(valuesToSave)
        isUnlocked = true
        revision += 1
    }

    /// Thread-safe read used by the API clients (they run off the main actor).
    nonisolated static func unlockedValue(for keyKind: APIKeyKind) -> String? {
        unlockedValuesLock.lock()
        defer { unlockedValuesLock.unlock() }
        // The user's own key wins; otherwise the key that came with the app.
        guard let storedValue = unlockedValuesByKindName[keyKind.rawValue], !storedValue.isEmpty else { return BuiltInKeys.value(for: keyKind) }
        return storedValue
    }

    // MARK: - Disk

    private func loadKeysFromDisk() {
        guard let storedData = try? Data(contentsOf: Self.storageFileURL),
              let storedValues = try? JSONDecoder().decode([String: String].self, from: storedData) else { return }
        Self.unlockedValuesLock.lock()
        Self.unlockedValuesByKindName = storedValues
        Self.unlockedValuesLock.unlock()
        savedKeyKindNames = Set(storedValues.filter { !$0.value.isEmpty }.keys)
    }

    private static func writeKeysToDisk(_ valuesByKindName: [String: String]) {
        let fileManager = FileManager.default
        let directoryURL = storageFileURL.deletingLastPathComponent()
        try? fileManager.createDirectory(at: directoryURL, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
        guard let encodedData = try? JSONEncoder().encode(valuesByKindName) else { return }
        // Create the file owner-only *before* writing secrets into it.
        if !fileManager.fileExists(atPath: storageFileURL.path) {
            fileManager.createFile(atPath: storageFileURL.path, contents: nil, attributes: [.posixPermissions: 0o600])
        }
        try? encodedData.write(to: storageFileURL, options: [.atomic])
        try? fileManager.setAttributes([.posixPermissions: 0o600], ofItemAtPath: storageFileURL.path)
    }
}
