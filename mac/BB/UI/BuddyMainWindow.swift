//
//  BuddyMainWindow.swift
//  leanring-buddy
//
//  Buddy's home window: a chat sidebar on the left and, on the right,
//  either the mascot hero ("Afternoon, Alireza.") with a click-to-talk pill
//  or the selected conversation. Voice turns from the global hotkey land
//  in the same conversation, and a composer allows typed questions.
//

import AppKit
import ServiceManagement
import Combine
import SwiftUI

// MARK: - Window Manager

/// Whether BB's window is on screen and not fully covered — drives the
/// brain animations so they cost nothing while you can't see them.
@MainActor
final class MainWindowVisibilityState: ObservableObject {
    static let shared = MainWindowVisibilityState()
    @Published var isVisibleOnScreen = false
}

@MainActor
final class BuddyMainWindowManager: NSObject, NSWindowDelegate {
    private var window: NSWindow?

    private func refreshVisibilityState() {
        let isVisibleOnScreen = window.map { $0.isVisible && $0.occlusionState.contains(.visible) && !$0.isMiniaturized } ?? false
        if MainWindowVisibilityState.shared.isVisibleOnScreen != isVisibleOnScreen {
            MainWindowVisibilityState.shared.isVisibleOnScreen = isVisibleOnScreen
        }
    }

    func windowDidChangeOcclusionState(_ notification: Notification) { refreshVisibilityState() }
    func windowDidMiniaturize(_ notification: Notification) { refreshVisibilityState() }
    func windowDidDeminiaturize(_ notification: Notification) { refreshVisibilityState() }
    func windowWillClose(_ notification: Notification) {
        MainWindowVisibilityState.shared.isVisibleOnScreen = false
    }
    private let companionManager: CompanionManager
    private var wasVisibleBeforeSelection = false
    private var notificationObservers: [NSObjectProtocol] = []

    init(companionManager: CompanionManager) {
        self.companionManager = companionManager
        super.init()

        let notificationCenter = NotificationCenter.default
        notificationObservers.append(notificationCenter.addObserver(forName: .buddyHideMainWindowForSelection, object: nil, queue: .main) { [weak self] _ in
            Task { @MainActor in
                guard let self else { return }
                self.wasVisibleBeforeSelection = self.window?.isVisible ?? false
                self.window?.orderOut(nil)
                self.refreshVisibilityState()
            }
        })
        notificationObservers.append(notificationCenter.addObserver(forName: .buddyRestoreMainWindowAfterSelection, object: nil, queue: .main) { [weak self] _ in
            Task { @MainActor in
                guard let self, self.wasVisibleBeforeSelection else { return }
                self.showWindow()
            }
        })
        notificationObservers.append(notificationCenter.addObserver(forName: .buddyOpenMainWindow, object: nil, queue: .main) { [weak self] _ in
            Task { @MainActor in self?.showWindow() }
        })
    }

    var isWindowVisible: Bool { window?.isVisible ?? false }

    func toggleWindow() {
        if let window, window.isVisible, window.isKeyWindow {
            window.orderOut(nil)
            refreshVisibilityState()
        } else {
            showWindow()
        }
    }

    func showSettings() {
        showWindow()
        NotificationCenter.default.post(name: .bbShowSettings, object: nil)
    }

    func showWindow() {
        if window == nil {
            createWindow()
        }
        NSApp.activate(ignoringOtherApps: true)
        window?.makeKeyAndOrderFront(nil)
        refreshVisibilityState()
    }

    private func createWindow() {
        let newWindow = NSWindow(
            contentRect: NSRect(x: 0, y: 0, width: 1020, height: 660),
            styleMask: [.titled, .closable, .miniaturizable, .resizable, .fullSizeContentView],
            backing: .buffered,
            defer: false
        )
        newWindow.titlebarAppearsTransparent = true
        newWindow.titleVisibility = .hidden
        newWindow.isMovableByWindowBackground = true
        newWindow.appearance = nil // follows BB's Light / Dark / Auto setting
        let darkWindowBackground = NSColor(bbHex: "#0E0E10")
        let lightWindowBackground = NSColor(bbHex: "#F6F6F8")
        newWindow.backgroundColor = NSColor(name: nil) { $0.bestMatch(from: [.darkAqua, .aqua]) == .darkAqua ? darkWindowBackground : lightWindowBackground }
        newWindow.minSize = NSSize(width: 780, height: 520)
        newWindow.isReleasedWhenClosed = false
        newWindow.delegate = self
        newWindow.title = AppBranding.displayName
        newWindow.contentView = NSHostingView(rootView: BuddyMainWindowView(companionManager: companionManager))
        newWindow.center()
        newWindow.setFrameAutosaveName("BBMainWindow")
        window = newWindow
    }
}

// MARK: - Palette

// MARK: - Root View

struct BuddyMainWindowView: View {
    @ObservedObject var companionManager: CompanionManager
    @ObservedObject private var conversationStore = ConversationStore.shared
    @ObservedObject private var whisperEngineManager = WhisperEngineManager.shared
    @ObservedObject private var apiKeyStore = APIKeyStore.shared
    @ObservedObject private var windowVisibilityState = MainWindowVisibilityState.shared
    @State private var isSidebarVisible = true
    @State private var isSettingsPresented = false
    @State private var settingsInitialSection: BBSettingsSection = .general
    /// The two sides of BB: Chat (the MVP) and Agent (coming soon).
    @State private var isAgentSideSelected = false
    @State private var searchText = ""

    /// Lets offscreen design previews render the main screen without permissions.
    static var forcesMainLayoutForPreview = false

    private var needsSetup: Bool {
        _ = apiKeyStore.revision
        if Self.forcesMainLayoutForPreview { return false }
        return !companionManager.hasCompletedOnboarding
            || !companionManager.hasRequiredAPIKey
            || !companionManager.hasMicrophonePermission
            || !companionManager.hasAccessibilityPermission
            || !companionManager.hasScreenRecordingPermission
    }

    var body: some View {
        Group {
            if needsSetup {
                OnboardingView(companionManager: companionManager)
            } else if isSettingsPresented {
                BBSettingsView(companionManager: companionManager, initialSection: settingsInitialSection) {
                    withAnimation(.easeOut(duration: 0.15)) { isSettingsPresented = false }
                }
                .transition(.opacity)
            } else {
                mainLayout
            }
        }
        .background(BuddyWindowPalette.windowBackground)
        .onReceive(NotificationCenter.default.publisher(for: .bbShowSettings)) { notification in
            settingsInitialSection = (notification.object as? BBSettingsSection) ?? .general
            if !needsSetup { isSettingsPresented = true }
        }
        .environment(\.bbAnimationsActive, windowVisibilityState.isVisibleOnScreen || Self.forcesMainLayoutForPreview)

    }

    private var mainLayout: some View {
        HStack(spacing: 0) {
            if isSidebarVisible {
                BuddySidebarView(
                    companionManager: companionManager,
                    conversationStore: conversationStore,
                    searchText: $searchText,
                    isSidebarVisible: $isSidebarVisible,
                    isSettingsPresented: $isSettingsPresented
                )
                .frame(width: 272)
                .transition(.move(edge: .leading))
            }

            ZStack(alignment: .topLeading) {
                if isAgentSideSelected {
                    AgentJobsView(companionManager: companionManager)
                } else if let activeConversation = conversationStore.activeConversation {
                    BuddyConversationView(companionManager: companionManager, conversation: activeConversation)
                } else {
                    BuddyHomeHeroView(companionManager: companionManager, whisperEngineManager: whisperEngineManager)
                }

                if !isSidebarVisible {
                    Button(action: { withAnimation(.easeOut(duration: 0.18)) { isSidebarVisible = true } }) {
                        Image(systemName: "sidebar.left")
                            .font(.system(size: 14, weight: .medium))
                            .foregroundColor(BuddyWindowPalette.textSecondary)
                            .frame(width: 30, height: 30)
                    }
                    .buttonStyle(.plain)
                    .pointerCursor()
                    .padding(.top, 34)
                    .padding(.leading, 14)
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .overlay(alignment: .top) {
                ChatAgentSwitch(isAgentSideSelected: $isAgentSideSelected)
                    .padding(.top, 8)
            }
            // Picking a chat in the sidebar goes back to the Chat side.
            .onChange(of: conversationStore.activeConversationID) { _ in isAgentSideSelected = false }
            .onReceive(NotificationCenter.default.publisher(for: .bbShowJob)) { notification in
                isSettingsPresented = false
                isAgentSideSelected = true
                if let jobID = notification.object as? UUID {
                    BBJobStore.shared.selectedJobID = jobID
                    BBJobStore.shared.markRead(jobID)
                } else {
                    BBJobStore.shared.selectedJobID = nil
                }
            }
            .onReceive(NotificationCenter.default.publisher(for: .bbShowChat)) { _ in
                isSettingsPresented = false
                isAgentSideSelected = false
            }
        }
    }
}

// MARK: - Chat | Agent

/// The two sides of BB: Chat (talk and ask) and Agent (background jobs).
private struct ChatAgentSwitch: View {
    @Binding var isAgentSideSelected: Bool
    @ObservedObject private var jobStore = BBJobStore.shared

    private var agentBadge: String? {
        let activeCount = jobStore.activeJobs.count
        if activeCount > 0 { return "\(activeCount)" }
        let unreadCount = jobStore.unreadFinishedCount
        return unreadCount > 0 ? "\(unreadCount) new" : nil
    }

    var body: some View {
        HStack(spacing: 2) {
            segment(title: "Chat", systemImage: "bubble.left.and.bubble.right.fill", isSelected: !isAgentSideSelected) { isAgentSideSelected = false }
            segment(title: "Agent", systemImage: "wand.and.stars", isSelected: isAgentSideSelected, badge: agentBadge) { isAgentSideSelected = true }
        }
        .padding(2)
        .background(Capsule().fill(BuddyWindowPalette.subtleFill))
        .overlay(Capsule().stroke(BuddyWindowPalette.hairline, lineWidth: 1))
    }

    private func segment(title: String, systemImage: String, isSelected: Bool, badge: String? = nil, action: @escaping () -> Void) -> some View {
        Button(action: { withAnimation(.easeOut(duration: 0.15)) { action() } }) {
            HStack(spacing: 5) {
                Image(systemName: systemImage).font(.system(size: 10, weight: .semibold))
                Text(title).font(.system(size: 12, weight: .semibold))
                if let badge {
                    Text(badge)
                        .font(.system(size: 9, weight: .bold))
                        .padding(.horizontal, 5)
                        .frame(height: 15)
                        .background(Capsule().fill(isSelected ? BuddyWindowPalette.buttonLabel.opacity(0.2) : BuddyWindowPalette.subtleFillStrong))
                }
            }
            .foregroundColor(isSelected ? BuddyWindowPalette.buttonLabel : BuddyWindowPalette.textSecondary)
            .padding(.horizontal, 12)
            .frame(height: 26)
            .background(Capsule().fill(isSelected ? BuddyWindowPalette.pillBottom : Color.clear))
        }
        .buttonStyle(.plain)
        .pointerCursor()
    }
}

// MARK: - Sidebar

private struct BuddySidebarView: View {
    @ObservedObject var companionManager: CompanionManager
    @ObservedObject var conversationStore: ConversationStore
    @Binding var searchText: String
    @Binding var isSidebarVisible: Bool
    @Binding var isSettingsPresented: Bool

    private var filteredConversations: [BuddyConversation] {
        let trimmedSearch = searchText.trimmingCharacters(in: .whitespaces)
        guard !trimmedSearch.isEmpty else { return conversationStore.conversations }
        return conversationStore.conversations.filter { conversation in
            conversation.title.localizedCaseInsensitiveContains(trimmedSearch)
                || conversation.messages.contains { $0.text.localizedCaseInsensitiveContains(trimmedSearch) }
        }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            // Logo row (sits under the traffic lights)
            HStack(spacing: 8) {
                Image(nsImage: NSApp.applicationIconImage)
                    .resizable()
                    .frame(width: 30, height: 30)
                Text(AppBranding.displayName)
                    .font(.system(size: 15, weight: .bold))
                    .foregroundColor(BuddyWindowPalette.textPrimary)
                Spacer()
                GlowPill(title: "BrainsBalance", systemImage: "sparkles")
            }
            .padding(.top, 40)
            .padding(.horizontal, 16)

            // Search row
            HStack(spacing: 8) {
                Button(action: { withAnimation(.easeOut(duration: 0.18)) { isSidebarVisible = false } }) {
                    Image(systemName: "sidebar.left")
                        .font(.system(size: 13, weight: .medium))
                        .foregroundColor(BuddyWindowPalette.textSecondary)
                        .frame(width: 30, height: 30)
                }
                .buttonStyle(.plain)
                .pointerCursor()
                .help("Hide sidebar")

                HStack(spacing: 6) {
                    Image(systemName: "magnifyingglass")
                        .font(.system(size: 12))
                        .foregroundColor(BuddyWindowPalette.textTertiary)
                    TextField("Search", text: $searchText)
                        .textFieldStyle(.plain)
                        .font(.system(size: 13))
                }
                .padding(.horizontal, 10)
                .frame(height: 30)
                .background(RoundedRectangle(cornerRadius: 8, style: .continuous).fill(BuddyWindowPalette.subtleFill))

                Menu {
                    ForEach(BBAgent.allCases) { agent in
                        Button(action: { conversationStore.startNewConversation(with: agent) }) {
                            Label("New chat with \(agent.displayName)", systemImage: agent.symbolName)
                        }
                    }
                } label: {
                    Image(systemName: "plus")
                        .font(.system(size: 13, weight: .semibold))
                        .foregroundColor(BuddyWindowPalette.textPrimary)
                        .frame(width: 30, height: 30)
                        .background(RoundedRectangle(cornerRadius: 8, style: .continuous).fill(BuddyWindowPalette.subtleFill))
                }
                .menuStyle(.borderlessButton)
                .menuIndicator(.hidden)
                .fixedSize()
                .pointerCursor()
                .help("New chat with a buddy")
            }
            .padding(.horizontal, 12)
            .padding(.top, 14)
            .padding(.bottom, 10)

            // Conversation list
            ScrollView {
                LazyVStack(spacing: 2) {
                    if filteredConversations.isEmpty {
                        Text(searchText.isEmpty ? "No chats yet.\nHold Control + Option to start talking." : "No matches.")
                            .font(.system(size: 12))
                            .foregroundColor(BuddyWindowPalette.textTertiary)
                            .multilineTextAlignment(.center)
                            .frame(maxWidth: .infinity)
                            .padding(.top, 30)
                    }
                    ForEach(filteredConversations) { conversation in
                        ConversationRowView(
                            conversation: conversation,
                            isSelected: conversation.id == conversationStore.activeConversationID,
                            onSelect: { conversationStore.activeConversationID = conversation.id },
                            onDelete: { conversationStore.deleteConversation(id: conversation.id) }
                        )
                        .equatable()
                    }
                }
                .padding(.horizontal, 8)
            }

            // Tool pills
            HStack(spacing: 8) {
                SidebarToolPill(title: companionManager.focusRegion == nil ? "Select area" : "Area on", systemImage: "viewfinder") {
                    companionManager.beginFocusRegionSelection()
                }
                .help("Drag a box on screen for Brains to focus on (⌥⇧S)")
                SidebarToolPill(title: "Settings", systemImage: "slider.horizontal.3") {
                    isSettingsPresented = true
                }
            }
            .padding(.horizontal, 12)
            .padding(.vertical, 10)

            Rectangle().fill(BuddyWindowPalette.hairline).frame(height: 1)

            // User row
            HStack(spacing: 10) {
                Circle()
                    .fill(LinearGradient(colors: [BuddyMascotPalette.bodyTop, BuddyMascotPalette.bodyBottom], startPoint: .topLeading, endPoint: .bottomTrailing))
                    .frame(width: 30, height: 30)
                    .overlay(Text(UserIdentity.initials).font(.system(size: 12, weight: .bold)).foregroundColor(.white))
                VStack(alignment: .leading, spacing: 1) {
                    Text(UserIdentity.fullName)
                        .font(.system(size: 13, weight: .semibold))
                        .foregroundColor(BuddyWindowPalette.textPrimary)
                        .lineLimit(1)
                    Text("BrainsBalance")
                        .font(.system(size: 11))
                        .foregroundColor(BuddyWindowPalette.textTertiary)
                }
                Spacer()
                ThemeToggleButton()
                Button(action: { isSettingsPresented = true }) {
                    Image(systemName: "gearshape.fill")
                        .font(.system(size: 14))
                        .foregroundColor(BuddyWindowPalette.textSecondary)
                }
                .buttonStyle(.plain)
                .pointerCursor()
            }
            .padding(.horizontal, 16)
            .padding(.vertical, 12)
        }
        .background(BuddyWindowPalette.sidebarBackground)
        .overlay(Rectangle().fill(BuddyWindowPalette.hairline).frame(width: 1), alignment: .trailing)
    }
}

/// One tap cycles Auto → Light → Dark.
private struct ThemeToggleButton: View {
    @AppStorage("bbAppearance") private var appearanceRawValue = BBAppearance.system.rawValue

    var body: some View {
        let appearance = BBAppearance(rawValue: appearanceRawValue) ?? .system
        Button(action: { BBAppearance.apply(appearance.next) }) {
            Image(systemName: appearance.symbolName)
                .font(.system(size: 13))
                .foregroundColor(BuddyWindowPalette.textSecondary)
                .frame(width: 26, height: 26)
        }
        .buttonStyle(.plain)
        .pointerCursor()
        .help("Theme: \(appearance.displayName) — click to change")
    }
}

private struct ConversationRowView: View, Equatable {
    let conversation: BuddyConversation
    let isSelected: Bool
    let onSelect: () -> Void
    let onDelete: () -> Void
    @State private var isHovered = false

    /// Rows redraw only when what they show changes — not on every streamed word.
    static func == (lhs: ConversationRowView, rhs: ConversationRowView) -> Bool {
        lhs.isSelected == rhs.isSelected
            && lhs.conversation.id == rhs.conversation.id
            && lhs.conversation.title == rhs.conversation.title
            && lhs.conversation.messages.count == rhs.conversation.messages.count
            && lhs.conversation.previewText == rhs.conversation.previewText
    }

    var body: some View {
        Button(action: onSelect) {
            HStack(spacing: 10) {
                BBAgentAvatarView(agent: conversation.agent)
                VStack(alignment: .leading, spacing: 3) {
                    HStack {
                        Text(conversation.title)
                            .font(BBFonts.font(size: 13, weight: .semibold))
                            .foregroundColor(BuddyWindowPalette.textPrimary)
                            .lineLimit(1)
                        Spacer(minLength: 6)
                        Text(RelativeTimeFormatter.shortString(for: conversation.updatedAt))
                            .font(.system(size: 11))
                            .foregroundColor(BuddyWindowPalette.textTertiary)
                    }
                    Text(conversation.previewText.isEmpty ? "…" : conversation.previewText)
                        .font(BBFonts.font(size: 12))
                        .foregroundColor(BuddyWindowPalette.textSecondary)
                        .lineLimit(1)
                }
            }
            .padding(.horizontal, 8)
            .padding(.vertical, 8)
            .background(
                RoundedRectangle(cornerRadius: 10, style: .continuous)
                    .fill(isSelected ? BuddyWindowPalette.rowSelected : (isHovered ? BuddyWindowPalette.rowHover : .clear))
            )
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .pointerCursor()
        .onHover { isHovered = $0 }
        .contextMenu {
            Button("Delete chat", role: .destructive, action: onDelete)
        }
    }
}

private struct SidebarToolPill: View {
    let title: String
    let systemImage: String
    let action: () -> Void
    @State private var isHovered = false

    var body: some View {
        Button(action: action) {
            HStack(spacing: 6) {
                Image(systemName: systemImage).font(.system(size: 11, weight: .semibold))
                Text(title).font(.system(size: 12, weight: .semibold))
            }
            .foregroundColor(BuddyWindowPalette.textSecondary)
            .padding(.horizontal, 12)
            .frame(height: 30)
            .background(Capsule().fill(isHovered ? BuddyWindowPalette.subtleFillStrong : BuddyWindowPalette.subtleFill))
        }
        .buttonStyle(.plain)
        .pointerCursor()
        .onHover { isHovered = $0 }
    }
}

private struct GlowPill: View {
    let title: String
    let systemImage: String

    var body: some View {
        HStack(spacing: 5) {
            Image(systemName: systemImage).font(.system(size: 10, weight: .bold))
            Text(title).font(.system(size: 11, weight: .bold))
        }
        .foregroundColor(BuddyWindowPalette.buttonLabel)
        .padding(.horizontal, 10)
        .frame(height: 24)
        .background(
            Capsule()
                .fill(LinearGradient(colors: [BuddyWindowPalette.pillTop, BuddyWindowPalette.pillBottom], startPoint: .top, endPoint: .bottom))
                .shadow(color: BuddyWindowPalette.buttonGlow, radius: 6)
        )
        .overlay(Capsule().stroke(BuddyWindowPalette.subtleStroke, lineWidth: 1))
    }
}

// MARK: - Buddy picker

/// "Who do you want to talk to?" — picks the buddy for the next new chat.
private struct AgentPickerRow: View {
    @ObservedObject var conversationStore: ConversationStore

    var body: some View {
        HStack(spacing: 10) {
            ForEach(BBAgent.allCases) { agent in
                AgentPickerCard(agent: agent, isSelected: conversationStore.agentForNewConversation == agent) {
                    withAnimation(.easeOut(duration: 0.15)) { conversationStore.agentForNewConversation = agent }
                }
            }
        }
    }
}

private struct AgentPickerCard: View {
    let agent: BBAgent
    let isSelected: Bool
    let action: () -> Void
    @State private var isHovered = false

    var body: some View {
        Button(action: action) {
            HStack(spacing: 8) {
                BBAgentAvatarView(agent: agent, size: 26)
                Text(agent.displayName)
                    .font(.system(size: 12, weight: .semibold))
                    .foregroundColor(BuddyWindowPalette.textPrimary)
            }
            .padding(.leading, 6)
            .padding(.trailing, 12)
            .frame(height: 36)
            .background(Capsule().fill(isSelected ? agent.accentColor.opacity(0.18) : (isHovered ? BuddyWindowPalette.subtleFillStrong : BuddyWindowPalette.subtleFill)))
            .overlay(Capsule().stroke(isSelected ? agent.accentColor : Color.clear, lineWidth: 1.5))
        }
        .buttonStyle(.plain)
        .pointerCursor()
        .onHover { isHovered = $0 }
        .help(agent.tagline)
    }
}

// MARK: - Home Hero

private struct BuddyHomeHeroView: View {
    @ObservedObject var companionManager: CompanionManager
    @ObservedObject var whisperEngineManager: WhisperEngineManager
    @ObservedObject private var conversationStore = ConversationStore.shared

    private var selectedAgent: BBAgent { conversationStore.agentForNewConversation }

    var body: some View {
        VStack(spacing: 0) {
            Spacer()

            ZStack(alignment: .bottom) {
                BuddyMascotView(size: 140, mood: heroMascotMood, showsPointer: false, audioLevel: companionManager.currentAudioPowerLevel)
                    .frame(width: 210, height: 220)
                    .offset(y: -44)

                MicrophonePillButton(companionManager: companionManager)
            }

            Text("\(TimeOfDayGreeting.current), \(UserIdentity.firstName).")
                .font(.system(size: 24, weight: .bold))
                .foregroundColor(BuddyWindowPalette.textPrimary)
                .padding(.top, 26)

            Text(selectedAgent == .bb ? "Hold Control + Option and tell me what to take off your plate." : "\(selectedAgent.displayName) is ready — \(selectedAgent.tagline.lowercased()). Type below or hold Control + Option.")
                .font(.system(size: 14))
                .foregroundColor(BuddyWindowPalette.textSecondary)
                .multilineTextAlignment(.center)
                .padding(.top, 8)

            AgentPickerRow(conversationStore: conversationStore)
                .padding(.top, 18)

            HStack(spacing: 10) {
                ModeChip(keys: "⌃⌥", title: "Talk", systemImage: "bubble.left.and.text.bubble.right.fill")
                ModeChip(keys: "fn", title: "Dictate", systemImage: "mic.fill")
                ModeChip(keys: "⌥⌘", title: "Write", systemImage: "pencil.and.scribble")
            }
            .padding(.top, 22)

            // Minimal home screen: only show a line when the user needs to act (a download).
            PersianEngineStatusView(whisperEngineManager: whisperEngineManager, hidesReadyState: true)
                .padding(.top, 16)

            VoicePackStatusView(localVoiceEngine: LocalVoiceEngine.shared, isCompact: true)
                .padding(.top, 8)


            LockedBannerView()
                .padding(.top, 12)

            Spacer()

            ComposerView(companionManager: companionManager)
                .frame(maxWidth: 620)
                .padding(.horizontal, 28)
                .padding(.bottom, 24)
        }
        .frame(maxWidth: .infinity)
    }

    private var heroMascotMood: BuddyMascotMood {
        switch companionManager.voiceState {
        case .idle: return .idle
        case .listening: return .listening
        case .processing: return .thinking
        case .responding: return .talking
        }
    }
}

/// Status / download button for BB's on-device natural voices.
struct VoicePackStatusView: View {
    @ObservedObject var localVoiceEngine: LocalVoiceEngine
    var isCompact = false

    var body: some View {
        switch localVoiceEngine.packState {
        case .ready:
            if !isCompact {
                Label("Natural voices ready (on-device)", systemImage: "waveform.circle.fill")
                    .font(.system(size: 12, weight: .medium))
                    .foregroundColor(DS.Colors.success.opacity(0.85))
            }
        case .notInstalled:
            Button(action: { localVoiceEngine.downloadAndInstall() }) {
                Label("Give Brains a natural voice · \(LocalVoiceEngine.approximatePackSizeDescription) one-time download", systemImage: "waveform.badge.plus")
                    .font(.system(size: 12, weight: .semibold))
                    .foregroundColor(BuddyWindowPalette.accentText)
            }
            .buttonStyle(.plain)
            .pointerCursor()
        case .downloading(let progress, let stepDescription):
            HStack(spacing: 8) {
                ProgressView(value: progress).frame(width: 160)
                Text("Downloading \(stepDescription)… \(Int(progress * 100))%")
                    .font(.system(size: 12))
                    .foregroundColor(BuddyWindowPalette.textSecondary)
            }
        case .loading:
            HStack(spacing: 6) {
                ProgressView().controlSize(.small)
                Text("Loading voices…").font(.system(size: 12)).foregroundColor(BuddyWindowPalette.textSecondary)
            }
        case .unavailable(let reason):
            HStack(spacing: 8) {
                Text(reason).font(.system(size: 12)).foregroundColor(DS.Colors.warningText)
                Button("Retry") { localVoiceEngine.downloadAndInstall() }
            }
        }
    }
}

private struct LockedBannerView: View {
    @ObservedObject private var apiKeyStore = APIKeyStore.shared

    var body: some View {
        if !apiKeyStore.isUnlocked {
            Button(action: { Task { await apiKeyStore.unlockIfNeeded() } }) {
                Label("Brains is locked — click to unlock with Touch ID", systemImage: "touchid")
                    .font(.system(size: 12, weight: .semibold))
                    .foregroundColor(BuddyWindowPalette.accentText)
            }
            .buttonStyle(.plain)
            .pointerCursor()
        }
    }
}

private struct ModeChip: View {
    let keys: String
    let title: String
    let systemImage: String

    var body: some View {
        HStack(spacing: 7) {
            Image(systemName: systemImage)
                .font(.system(size: 11, weight: .semibold))
                .foregroundColor(BuddyWindowPalette.accentText)
            Text(title)
                .font(.system(size: 12, weight: .semibold))
                .foregroundColor(BuddyWindowPalette.textPrimary)
            Text(keys)
                .font(.system(size: 11, weight: .bold, design: .rounded))
                .foregroundColor(BuddyWindowPalette.textTertiary)
                .padding(.horizontal, 6)
                .frame(height: 20)
                .background(RoundedRectangle(cornerRadius: 5).fill(BuddyWindowPalette.subtleFill))
        }
        .padding(.horizontal, 12)
        .frame(height: 32)
        .background(Capsule().fill(BuddyWindowPalette.cardBackground))
        .overlay(Capsule().stroke(BuddyWindowPalette.hairline, lineWidth: 1))
    }
}

private struct MicrophonePillButton: View {
    @ObservedObject var companionManager: CompanionManager
    @State private var isHovered = false

    private var pillTitle: String {
        if companionManager.isClickToTalkActive || companionManager.voiceState == .listening { return "Listening… click to send" }
        switch companionManager.voiceState {
        case .processing: return "Thinking…"
        case .responding: return "Talking — click to stop"
        default: return "Hi, how can I help ^_^?"
        }
    }

    var body: some View {
        Button(action: {
            if companionManager.voiceState == .responding || companionManager.voiceState == .processing {
                companionManager.stopCurrentResponse()
            } else {
                companionManager.toggleClickToTalk()
            }
        }) {
            HStack(spacing: 8) {
                Image(systemName: companionManager.voiceState == .listening ? "waveform" : "mic.fill")
                    .font(.system(size: 13, weight: .semibold))
                Text(pillTitle)
                    .font(.system(size: 14, weight: .semibold))
            }
            .foregroundColor(BuddyWindowPalette.buttonLabel)
            .padding(.horizontal, 22)
            .frame(height: 44)
            .background(
                Capsule()
                    .fill(LinearGradient(colors: [BuddyWindowPalette.pillTop, BuddyWindowPalette.pillBottom], startPoint: .top, endPoint: .bottom))
                    .shadow(color: BuddyWindowPalette.buttonGlow, radius: isHovered ? 16 : 10)
            )
            .overlay(Capsule().stroke(BuddyWindowPalette.subtleStroke, lineWidth: 1.5))
            .scaleEffect(isHovered ? 1.03 : 1)
            .animation(.easeOut(duration: 0.15), value: isHovered)
        }
        .buttonStyle(.plain)
        .pointerCursor()
        .onHover { isHovered = $0 }
    }
}

struct PersianEngineStatusView: View {
    @ObservedObject var whisperEngineManager: WhisperEngineManager
    /// The home screen stays quiet once everything works; Settings shows the "ready" line.
    var hidesReadyState = false

    var body: some View {
        switch whisperEngineManager.engineState {
        case .ready where hidesReadyState:
            EmptyView()
        case .ready:
            Label("English + فارسی listening ready (on-device)", systemImage: "checkmark.seal.fill")
                .font(.system(size: 12, weight: .medium))
                .foregroundColor(DS.Colors.success.opacity(0.85))
        case .modelMissing:
            Button(action: { whisperEngineManager.downloadModelAndStart() }) {
                Label("Enable Persian listening · \(WhisperEngineManager.approximateModelSizeDescription) one-time download", systemImage: "arrow.down.circle")
                    .font(.system(size: 12, weight: .semibold))
                    .foregroundColor(BuddyWindowPalette.accentText)
            }
            .buttonStyle(.plain)
            .pointerCursor()
        case .downloading(let progress):
            HStack(spacing: 8) {
                ProgressView(value: progress).frame(width: 160)
                Text("Downloading speech engine… \(Int(progress * 100))%")
                    .font(.system(size: 12))
                    .foregroundColor(BuddyWindowPalette.textSecondary)
            }
        case .starting:
            HStack(spacing: 6) {
                ProgressView().controlSize(.small)
                Text("Loading speech engine…").font(.system(size: 12)).foregroundColor(BuddyWindowPalette.textSecondary)
            }
        case .unavailable(let reason):
            Text(reason)
                .font(.system(size: 12))
                .foregroundColor(DS.Colors.warningText)
        }
    }
}

// MARK: - Composer

private struct ComposerView: View {
    @ObservedObject var companionManager: CompanionManager
    @ObservedObject private var conversationStore = ConversationStore.shared
    @State private var draftText = ""
    @State private var composerHeight: CGFloat = BBComposerTextEditor.minimumHeight

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            if companionManager.focusRegion != nil {
                HStack(spacing: 6) {
                    Image(systemName: "viewfinder").font(.system(size: 11, weight: .semibold))
                    Text("Looking at your selected area").font(.system(size: 11, weight: .semibold))
                    Button(action: { companionManager.clearFocusRegion() }) {
                        Image(systemName: "xmark").font(.system(size: 9, weight: .bold))
                    }
                    .buttonStyle(.plain)
                    .pointerCursor()
                    .help("Look at the whole screen again")
                }
                .foregroundColor(BuddyWindowPalette.accentText)
                .padding(.horizontal, 10)
                .frame(height: 24)
                .background(Capsule().fill(BuddyWindowPalette.pillTop.opacity(0.12)))
            }

            HStack(spacing: 10) {
                ZStack(alignment: .topLeading) {
                    if draftText.isEmpty {
                        Text("Ask \(conversationStore.activeAgent.displayName) anything… · هر سوالی داری بپرس")
                            .font(BBFonts.font(size: 14))
                            .foregroundColor(BuddyWindowPalette.textTertiary)
                            .padding(.leading, 4)
                            .padding(.top, 2)
                            .allowsHitTesting(false)
                    }
                    BBComposerTextEditor(text: $draftText, measuredHeight: $composerHeight, onSubmit: send)
                        .frame(height: composerHeight)
                }

                Button(action: send) {
                    Image(systemName: "arrow.up")
                        .font(.system(size: 13, weight: .bold))
                        .foregroundColor(BuddyWindowPalette.buttonLabel)
                        .frame(width: 30, height: 30)
                        .background(Circle().fill(draftText.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty ? BuddyWindowPalette.subtleFillStrong : BuddyWindowPalette.pillBottom))
                }
                .buttonStyle(.plain)
                .pointerCursor()
                .disabled(draftText.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
            }
            .padding(.leading, 16)
            .padding(.trailing, 8)
            .padding(.vertical, 8)
            .background(
                RoundedRectangle(cornerRadius: 18, style: .continuous)
                    .fill(BuddyWindowPalette.cardBackground)
            )
            .overlay(RoundedRectangle(cornerRadius: 18, style: .continuous).stroke(BuddyWindowPalette.hairline, lineWidth: 1))
        }
    }

    private func send() {
        let textToSend = draftText
        draftText = ""
        companionManager.sendTypedMessage(textToSend)
    }
}

// MARK: - Conversation

private struct BuddyConversationView: View {
    @ObservedObject var companionManager: CompanionManager
    let conversation: BuddyConversation

    var body: some View {
        VStack(spacing: 0) {
            HStack(spacing: 10) {
                BBAgentAvatarView(agent: conversation.agent, size: 30)
                VStack(alignment: .leading, spacing: 1) {
                    Text(conversation.agent.displayName)
                        .font(.system(size: 14, weight: .semibold))
                        .foregroundColor(BuddyWindowPalette.textPrimary)
                    Text(conversation.title)
                        .font(BBFonts.font(size: 11))
                        .foregroundColor(BuddyWindowPalette.textTertiary)
                        .lineLimit(1)
                }
                Spacer()
                if companionManager.voiceState == .processing || companionManager.voiceState == .responding {
                    Button(action: { companionManager.stopCurrentResponse() }) {
                        Label("Stop", systemImage: "stop.fill")
                            .font(.system(size: 12, weight: .semibold))
                            .foregroundColor(BuddyWindowPalette.textPrimary)
                            .padding(.horizontal, 10)
                            .frame(height: 26)
                            .background(Capsule().fill(BuddyWindowPalette.subtleFill))
                    }
                    .buttonStyle(.plain)
                    .pointerCursor()
                }
            }
            .padding(.horizontal, 24)
            .padding(.top, 36)
            .padding(.bottom, 12)

            Rectangle().fill(BuddyWindowPalette.hairline).frame(height: 1)

            ScrollViewReader { scrollProxy in
                ScrollView {
                    LazyVStack(alignment: .leading, spacing: 14) {
                        AgentGreetingView(agent: conversation.agent)
                        ForEach(conversation.messages) { message in
                            ChatMessageRowView(message: message, agent: conversation.agent, isStreaming: isStreaming(message))
                                .id(message.id)
                        }
                    }
                    .padding(24)
                }
                .onChange(of: conversation.messages.last?.text) { _ in
                    if let lastMessageID = conversation.messages.last?.id {
                        scrollProxy.scrollTo(lastMessageID, anchor: .bottom)
                    }
                }
                .onAppear {
                    if let lastMessageID = conversation.messages.last?.id {
                        scrollProxy.scrollTo(lastMessageID, anchor: .bottom)
                    }
                }
            }

            ComposerView(companionManager: companionManager)
                .padding(.horizontal, 24)
                .padding(.bottom, 20)
        }
    }

    private func isStreaming(_ message: BuddyChatMessage) -> Bool {
        message.id == conversation.messages.last?.id && message.role == .assistant && companionManager.voiceState == .processing
    }
}

/// The buddy's opening bubbles at the top of every chat (not saved as messages).
private struct AgentGreetingView: View {
    let agent: BBAgent

    var body: some View {
        HStack(alignment: .top, spacing: 10) {
            BBAgentAvatarView(agent: agent, size: 28)
            VStack(alignment: .leading, spacing: 6) {
                ForEach(agent.greetingLines, id: \.self) { line in
                    Text(line)
                        .font(.system(size: 13))
                        .foregroundColor(BuddyWindowPalette.textSecondary)
                        .padding(.horizontal, 12)
                        .padding(.vertical, 8)
                        .background(RoundedRectangle(cornerRadius: 14, style: .continuous).fill(BuddyWindowPalette.cardBackground))
                }
            }
            Spacer(minLength: 80)
        }
    }
}

private struct ChatMessageRowView: View {
    let message: BuddyChatMessage
    let agent: BBAgent
    let isStreaming: Bool

    private var isPersian: Bool { SpokenLanguage.detect(in: message.text) == .persian }

    var body: some View {
        HStack(alignment: .top, spacing: 10) {
            if message.role == .user {
                Spacer(minLength: 80)
            } else {
                if agent == .bb {
                    BuddyMascotView(size: 18, mood: isStreaming ? .thinking : .idle, showsPointer: false)
                        .frame(width: 28, height: 28)
                } else {
                    BBAgentAvatarView(agent: agent, size: 28)
                }
            }

            VStack(alignment: message.role == .user ? .trailing : .leading, spacing: 4) {
                Group {
                    if message.text.isEmpty && isStreaming {
                        Text("thinking…").italic().foregroundColor(BuddyWindowPalette.textTertiary)
                    } else {
                        ChatMessageTextView(text: message.text, isUserMessage: message.role == .user)
                    }
                }
                .font(.system(size: 14))
                // In right-to-left layout "leading" is the right edge.
                .multilineTextAlignment(.leading)
                .environment(\.layoutDirection, isPersian ? .rightToLeft : .leftToRight)
                .padding(.horizontal, 14)
                .padding(.vertical, 10)
                .background(
                    RoundedRectangle(cornerRadius: 16, style: .continuous)
                        .fill(message.role == .user ? BuddyWindowPalette.userBubble : BuddyWindowPalette.cardBackground)
                )

                if message.isVoice {
                    Label("voice", systemImage: "waveform")
                        .font(.system(size: 10))
                        .foregroundColor(BuddyWindowPalette.textTertiary)
                }
            }

            if message.role == .assistant {
                Spacer(minLength: 80)
            }
        }
    }
}

/// Message text with light formatting: **bold**, `code` and links inline, and
/// ``` fenced code blocks shown in a monospaced box with a Copy button.
private struct ChatMessageTextView: View {
    let text: String
    let isUserMessage: Bool

    private enum Segment: Hashable {
        case prose(String)
        case code(String)
    }

    private var segments: [Segment] {
        var result: [Segment] = []
        let parts = text.components(separatedBy: "```")
        for (index, part) in parts.enumerated() {
            if index % 2 == 1 {
                // Drop the language name on the fence line ("```swift").
                var codeLines = part.components(separatedBy: "\n")
                if let firstLine = codeLines.first, !firstLine.contains(" "), codeLines.count > 1 { codeLines.removeFirst() }
                let code = codeLines.joined(separator: "\n").trimmingCharacters(in: .newlines)
                if !code.isEmpty { result.append(.code(code)) }
            } else {
                let prose = part.trimmingCharacters(in: .whitespacesAndNewlines)
                if !prose.isEmpty { result.append(.prose(prose)) }
            }
        }
        return result
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            ForEach(segments, id: \.self) { segment in
                switch segment {
                case .prose(let prose):
                    Text(Self.attributed(prose))
                        .font(BBFonts.font(size: 14))
                        .lineSpacing(3)
                        .foregroundColor(isUserMessage ? BuddyWindowPalette.userBubbleText : BuddyWindowPalette.textPrimary)
                        .textSelection(.enabled)
                case .code(let code):
                    CodeBlockView(code: code)
                }
            }
        }
    }

    private static func attributed(_ prose: String) -> AttributedString {
        (try? AttributedString(markdown: prose, options: .init(interpretedSyntax: .inlineOnlyPreservingWhitespace))) ?? AttributedString(prose)
    }
}

struct CodeBlockView: View {
    let code: String
    @State private var didCopy = false

    var body: some View {
        VStack(alignment: .trailing, spacing: 0) {
            Button(action: {
                NSPasteboard.general.clearContents()
                NSPasteboard.general.setString(code, forType: .string)
                didCopy = true
                DispatchQueue.main.asyncAfter(deadline: .now() + 1.5) { didCopy = false }
            }) {
                Label(didCopy ? "Copied" : "Copy", systemImage: didCopy ? "checkmark" : "doc.on.doc")
                    .font(.system(size: 10, weight: .semibold))
                    .foregroundColor(Color.white.opacity(0.7))
            }
            .buttonStyle(.plain)
            .pointerCursor()
            .padding(.top, 6)
            .padding(.trailing, 8)
            ScrollView(.horizontal, showsIndicators: false) {
                Text(code)
                    .font(.system(size: 12, design: .monospaced))
                    .foregroundColor(Color(hex: "#E6E6EA"))
                    .textSelection(.enabled)
                    .fixedSize(horizontal: true, vertical: false)
                    .padding(.horizontal, 12)
                    .padding(.bottom, 10)
                    .padding(.top, 2)
            }
        }
        .environment(\.layoutDirection, .leftToRight)
        .background(RoundedRectangle(cornerRadius: 10, style: .continuous).fill(Color(hex: "#16161A")))
    }
}

// MARK: - Settings Fields

struct APIKeySettingsField: View {
    let title: String
    let apiKeyKind: APIKeyKind
    @ObservedObject var apiKeyStore: APIKeyStore
    var isSecret: Bool = true
    @State private var draftValue = ""

    var body: some View {
        let isSaved = apiKeyStore.hasValue(for: apiKeyKind)
        HStack(spacing: 8) {
            Text(title)
                .font(.system(size: 12))
                .frame(width: 170, alignment: .leading)
            Group {
                if isSecret {
                    SecureField(isSaved ? "Saved ✓ — paste to replace" : "Paste here", text: $draftValue)
                } else {
                    TextField(isSaved ? (apiKeyStore.value(for: apiKeyKind) ?? "") : "Type here", text: $draftValue)
                }
            }
            .textFieldStyle(.roundedBorder)
            .onSubmit(save)
            Button("Save", action: save)
                .disabled(draftValue.trimmingCharacters(in: .whitespaces).isEmpty)
            if isSaved {
                Button(action: { apiKeyStore.setValue("", for: apiKeyKind) }) {
                    Image(systemName: "trash")
                }
                .buttonStyle(.borderless)
                .help("Remove")
            }
        }
    }

    private func save() {
        apiKeyStore.setValue(draftValue, for: apiKeyKind)
        draftValue = ""
    }
}

// MARK: - Helpers

enum UserIdentity {
    static var fullName: String {
        let name = NSFullUserName().trimmingCharacters(in: .whitespaces)
        return (name.isEmpty ? NSUserName() : name).capitalized
    }

    static var firstName: String {
        fullName.split(separator: " ").first.map(String.init) ?? fullName
    }

    static var initials: String {
        let letters = fullName.split(separator: " ").prefix(2).compactMap { $0.first }
        return letters.isEmpty ? "B" : String(letters).uppercased()
    }
}

enum TimeOfDayGreeting {
    static var current: String {
        let hour = Calendar.current.component(.hour, from: Date())
        switch hour {
        case 5..<12: return "Morning"
        case 12..<17: return "Afternoon"
        case 17..<22: return "Evening"
        default: return "Late night"
        }
    }
}

enum ModelDisplayName {
    static func name(for modelID: String) -> String {
        switch modelID {
        case "glm-4.5-flash": return "GLM-4.5 Flash · free"
        case "freemodel:claude-opus-5-5": return "Claude Opus 5.5 · FreeModel"
        case "freemodel:claude-sonnet-5-5": return "Claude Sonnet 5.5 · FreeModel"
        case "glm-4.6v-flash": return "GLM-4.6V Flash · free"
        case "glm-4.6v": return "GLM-4.6V"
        case "claude-sonnet-5-5": return "Claude Sonnet 5.5"
        case "claude-opus-5-5": return "Claude Opus 5.5"
        default: return modelID
        }
    }
}

enum RelativeTimeFormatter {
    static func shortString(for date: Date) -> String {
        let secondsAgo = Date().timeIntervalSince(date)
        if secondsAgo < 60 { return "Now" }
        if secondsAgo < 3600 { return "\(Int(secondsAgo / 60))m" }
        if Calendar.current.isDateInToday(date) {
            return date.formatted(date: .omitted, time: .shortened)
        }
        return date.formatted(.dateTime.month(.abbreviated).day())
    }
}
