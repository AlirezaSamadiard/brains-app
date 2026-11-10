//
//  ConversationStore.swift
//  leanring-buddy
//
//  Chat history shared by voice (push-to-talk) and typed messages. Only text
//  is kept — never audio or screenshots — in a local JSON file the user can
//  wipe from the main window. Saving to disk can be turned off entirely.
//

import Combine
import Foundation

struct BuddyChatMessage: Codable, Identifiable, Equatable {
    enum Role: String, Codable {
        case user
        case assistant
    }

    let id: UUID
    let role: Role
    var text: String
    let createdAt: Date
    /// True when the message came from push-to-talk rather than typing.
    let isVoice: Bool
}

struct BuddyConversation: Codable, Identifiable, Equatable {
    let id: UUID
    var title: String
    let createdAt: Date
    var updatedAt: Date
    var messages: [BuddyChatMessage]
    /// Which buddy this chat belongs to (nil in chats saved before buddies existed = BB).
    var agentID: String?

    var agent: BBAgent { agentID.flatMap(BBAgent.init(rawValue:)) ?? .bb }

    var previewText: String {
        messages.last?.text.replacingOccurrences(of: "\n", with: " ") ?? ""
    }
}

@MainActor
final class ConversationStore: ObservableObject {
    static let shared = ConversationStore()

    @Published private(set) var conversations: [BuddyConversation] = []
    @Published var activeConversationID: UUID?
    /// The buddy a new chat will start with (picked on the home screen or from +).
    @Published var agentForNewConversation: BBAgent = BBAgent(rawValue: UserDefaults.standard.string(forKey: "bbLastAgent") ?? "") ?? .bb {
        didSet { UserDefaults.standard.set(agentForNewConversation.rawValue, forKey: "bbLastAgent") }
    }

    /// The buddy that answers the next message: the open chat's, or the one picked for a new chat.
    var activeAgent: BBAgent {
        activeConversation?.agent ?? agentForNewConversation
    }

    @Published var isHistorySavingEnabled: Bool = UserDefaults.standard.object(forKey: "isHistorySavingEnabled") as? Bool ?? true {
        didSet {
            UserDefaults.standard.set(isHistorySavingEnabled, forKey: "isHistorySavingEnabled")
            if isHistorySavingEnabled { scheduleSave() } else { try? FileManager.default.removeItem(at: Self.storageFileURL) }
        }
    }

    private var pendingSaveTask: Task<Void, Never>?

    private static var storageFileURL: URL {
        let applicationSupportURL = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        return applicationSupportURL.appendingPathComponent("BB/conversations.json")
    }

    private init() {
        if isHistorySavingEnabled,
           let storedData = try? Data(contentsOf: Self.storageFileURL),
           let storedConversations = try? JSONDecoder().decode([BuddyConversation].self, from: storedData) {
            conversations = storedConversations.sorted { $0.updatedAt > $1.updatedAt }
        }
    }

    var activeConversation: BuddyConversation? {
        guard let activeConversationID else { return nil }
        return conversations.first { $0.id == activeConversationID }
    }

    /// Clears the selection so the next message starts a fresh conversation.
    func startNewConversation(with agent: BBAgent? = nil) {
        if let agent { agentForNewConversation = agent }
        activeConversationID = nil
    }

    /// Appends a message to the active conversation, creating one if needed.
    @discardableResult
    func appendMessage(role: BuddyChatMessage.Role, text: String, isVoice: Bool) -> UUID {
        let message = BuddyChatMessage(id: UUID(), role: role, text: text, createdAt: Date(), isVoice: isVoice)

        if let activeConversationID, let conversationIndex = conversations.firstIndex(where: { $0.id == activeConversationID }) {
            conversations[conversationIndex].messages.append(message)
            conversations[conversationIndex].updatedAt = Date()
        } else {
            let conversation = BuddyConversation(
                id: UUID(),
                title: Self.makeTitle(fromFirstMessage: text),
                createdAt: Date(),
                updatedAt: Date(),
                messages: [message],
                agentID: agentForNewConversation.rawValue
            )
            conversations.append(conversation)
            activeConversationID = conversation.id
        }
        sortAndSave()
        return message.id
    }

    /// Replaces a message's text (used while an assistant reply streams in).
    func updateMessageText(messageID: UUID, text: String) {
        for conversationIndex in conversations.indices {
            if let messageIndex = conversations[conversationIndex].messages.firstIndex(where: { $0.id == messageID }) {
                conversations[conversationIndex].messages[messageIndex].text = text
                scheduleSave()
                return
            }
        }
    }

    /// The last exchanges of the active conversation, in the shape the AI clients expect.
    func recentExchangesForModel(maximumExchangeCount: Int = 10) -> [(userPlaceholder: String, assistantResponse: String)] {
        guard let activeConversation else { return [] }
        var exchanges: [(userPlaceholder: String, assistantResponse: String)] = []
        var pendingUserText: String?
        for message in activeConversation.messages {
            switch message.role {
            case .user:
                pendingUserText = message.text
            case .assistant:
                if let userText = pendingUserText, !message.text.isEmpty {
                    exchanges.append((userPlaceholder: userText, assistantResponse: message.text))
                }
                pendingUserText = nil
            }
        }
        return Array(exchanges.suffix(maximumExchangeCount))
    }

    func deleteConversation(id: UUID) {
        conversations.removeAll { $0.id == id }
        if activeConversationID == id { activeConversationID = nil }
        scheduleSave()
    }

    func deleteAllConversations() {
        conversations.removeAll()
        activeConversationID = nil
        try? FileManager.default.removeItem(at: Self.storageFileURL)
    }

    private static func makeTitle(fromFirstMessage text: String) -> String {
        let singleLineText = text.replacingOccurrences(of: "\n", with: " ").trimmingCharacters(in: .whitespaces)
        return singleLineText.count > 40 ? String(singleLineText.prefix(40)) + "…" : (singleLineText.isEmpty ? "New chat" : singleLineText)
    }

    private func sortAndSave() {
        conversations.sort { $0.updatedAt > $1.updatedAt }
        scheduleSave()
    }

    /// Debounced so a streaming reply doesn't rewrite the file 50 times a second.
    private func scheduleSave() {
        guard isHistorySavingEnabled else { return }
        pendingSaveTask?.cancel()
        let conversationsToSave = conversations
        pendingSaveTask = Task {
            try? await Task.sleep(nanoseconds: 800_000_000)
            guard !Task.isCancelled else { return }
            let storageFileURL = Self.storageFileURL
            try? FileManager.default.createDirectory(at: storageFileURL.deletingLastPathComponent(), withIntermediateDirectories: true)
            if let encodedData = try? JSONEncoder().encode(conversationsToSave) {
                try? encodedData.write(to: storageFileURL, options: .atomic)
            }
        }
    }
}
