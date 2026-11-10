//
//  BBSettingsView.swift
//  BB
//
//  Settings, laid out like a pro Mac app: a section list on the left (with a
//  Back button) and grouped cards on the right. Shown inside BB's window in
//  place of the chat, in both light and dark themes.
//

import AVFoundation
import ServiceManagement
import SwiftUI

enum BBSettingsSection: String, CaseIterable, Identifiable {
    case general
    case brain
    case voice
    case microphone
    case shortcuts
    case cursor
    case screen
    case skills
    case agent
    case privacy

    var id: String { rawValue }

    var title: String {
        switch self {
        case .general: return "General"
        case .brain: return "AI"
        case .voice: return "Voice"
        case .microphone: return "Microphone"
        case .shortcuts: return "Shortcuts"
        case .cursor: return "Cursor"
        case .screen: return "Screen"
        case .skills: return "Skills"
        case .agent: return "Agent & memory"
        case .privacy: return "Privacy"
        }
    }

    var subtitle: String {
        switch self {
        case .general: return "Theme, startup and app info."
        case .brain: return "The AI model Brains thinks with."
        case .voice: return "How Brains sounds when it talks back."
        case .microphone: return "How Brains listens to you."
        case .shortcuts: return "Hold the keys, speak, let go."
        case .cursor: return "The Brains pointer that lives on your screen."
        case .screen: return "What Brains can see, and where it looks."
        case .skills: return "Teach Brains how to write in different apps."
        case .agent: return "Background jobs, routines and what Brains remembers about you."
        case .privacy: return "Your keys, your history, your control."
        }
    }

    var symbolName: String {
        switch self {
        case .general: return "gearshape.fill"
        case .brain: return "brain"
        case .voice: return "waveform"
        case .microphone: return "mic.fill"
        case .shortcuts: return "command"
        case .cursor: return "cursorarrow"
        case .screen: return "rectangle.dashed"
        case .skills: return "sparkles"
        case .agent: return "wand.and.stars"
        case .privacy: return "lock.fill"
        }
    }

    /// Groups in the sidebar.
    static let appSections: [BBSettingsSection] = [.general, .brain]
    static let buddySections: [BBSettingsSection] = [.voice, .microphone, .shortcuts, .cursor, .screen]
    static let workSections: [BBSettingsSection] = [.agent, .skills, .privacy]
}

struct BBSettingsView: View {
    @ObservedObject var companionManager: CompanionManager
    let onBack: () -> Void
    @State private var selectedSection: BBSettingsSection

    init(companionManager: CompanionManager, initialSection: BBSettingsSection = .general, onBack: @escaping () -> Void) {
        self.companionManager = companionManager
        self.onBack = onBack
        _selectedSection = State(initialValue: initialSection)
    }

    var body: some View {
        HStack(spacing: 0) {
            sidebar
                .frame(width: 230)
                .background(BuddyWindowPalette.sidebarBackground)
                .overlay(Rectangle().fill(BuddyWindowPalette.hairline).frame(width: 1), alignment: .trailing)

            ScrollView {
                VStack(alignment: .leading, spacing: 22) {
                    VStack(alignment: .leading, spacing: 4) {
                        Text(selectedSection.title)
                            .font(.system(size: 22, weight: .bold))
                            .foregroundColor(BuddyWindowPalette.textPrimary)
                        Text(selectedSection.subtitle)
                            .font(.system(size: 13))
                            .foregroundColor(BuddyWindowPalette.textTertiary)
                    }
                    BBSettingsSectionContent(section: selectedSection, companionManager: companionManager)
                }
                .padding(.horizontal, 32)
                .padding(.top, 44)
                .padding(.bottom, 32)
                .frame(maxWidth: 680, alignment: .leading)
                .frame(maxWidth: .infinity, alignment: .leading)
            }
            .background(BuddyWindowPalette.windowBackground)
        }
    }

    private var sidebar: some View {
        VStack(alignment: .leading, spacing: 2) {
            HStack(spacing: 10) {
                Button(action: onBack) {
                    HStack(spacing: 4) {
                        Image(systemName: "chevron.left").font(.system(size: 11, weight: .semibold))
                        Text("Back").font(.system(size: 13, weight: .medium))
                    }
                    .foregroundColor(BuddyWindowPalette.textSecondary)
                    .padding(.horizontal, 10)
                    .frame(height: 28)
                    .background(Capsule().fill(BuddyWindowPalette.subtleFill))
                }
                .buttonStyle(.plain)
                .pointerCursor()
                .keyboardShortcut(.cancelAction)

                Text("Settings")
                    .font(.system(size: 17, weight: .bold))
                    .foregroundColor(BuddyWindowPalette.textPrimary)
            }
            .padding(.top, 40)
            .padding(.horizontal, 14)
            .padding(.bottom, 16)

            sidebarGroup(title: nil, sections: BBSettingsSection.appSections)
            sidebarGroup(title: "Brains", sections: BBSettingsSection.buddySections)
            sidebarGroup(title: "WORK", sections: BBSettingsSection.workSections)

            Spacer()

            Text("Brains \(Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "") · BrainsBalance")
                .font(.system(size: 11))
                .foregroundColor(BuddyWindowPalette.textTertiary)
                .padding(.horizontal, 18)
                .padding(.bottom, 14)
        }
    }

    private func sidebarGroup(title: String?, sections: [BBSettingsSection]) -> some View {
        VStack(alignment: .leading, spacing: 2) {
            if let title {
                Text(title)
                    .font(.system(size: 10, weight: .semibold))
                    .tracking(0.8)
                    .foregroundColor(BuddyWindowPalette.textTertiary)
                    .padding(.horizontal, 18)
                    .padding(.top, 14)
                    .padding(.bottom, 4)
            }
            ForEach(sections) { section in
                SettingsSidebarRow(section: section, isSelected: section == selectedSection) {
                    selectedSection = section
                }
            }
        }
    }
}

private struct SettingsSidebarRow: View {
    let section: BBSettingsSection
    let isSelected: Bool
    let action: () -> Void
    @State private var isHovered = false

    var body: some View {
        Button(action: action) {
            HStack(spacing: 10) {
                Image(systemName: section.symbolName)
                    .font(.system(size: 12, weight: .medium))
                    .frame(width: 18)
                Text(section.title)
                    .font(.system(size: 13, weight: .medium))
                Spacer()
            }
            .foregroundColor(isSelected ? BuddyWindowPalette.textPrimary : BuddyWindowPalette.textSecondary)
            .padding(.horizontal, 12)
            .frame(height: 34)
            .background(
                RoundedRectangle(cornerRadius: 9, style: .continuous)
                    .fill(isSelected ? BuddyWindowPalette.rowSelected : (isHovered ? BuddyWindowPalette.rowHover : .clear))
            )
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .pointerCursor()
        .onHover { isHovered = $0 }
        .padding(.horizontal, 8)
    }
}

// MARK: - Building Blocks

/// Small uppercase label above a card.
struct SettingsGroupLabel: View {
    let title: String

    var body: some View {
        Text(title.uppercased())
            .font(.system(size: 10, weight: .semibold))
            .tracking(0.8)
            .foregroundColor(BuddyWindowPalette.textTertiary)
            .padding(.leading, 4)
    }
}

/// A rounded card holding rows separated by hairlines.
struct SettingsCard<Content: View>: View {
    @ViewBuilder var content: Content

    var body: some View {
        VStack(spacing: 0) {
            content
        }
        .background(RoundedRectangle(cornerRadius: 12, style: .continuous).fill(BuddyWindowPalette.cardBackground))
        .overlay(RoundedRectangle(cornerRadius: 12, style: .continuous).stroke(BuddyWindowPalette.hairline, lineWidth: 1))
    }
}

/// One row: title + optional subtitle on the left, a control on the right.
struct SettingsRow<Trailing: View>: View {
    let title: String
    var subtitle: String?
    var showsDivider = true
    @ViewBuilder var trailing: Trailing

    var body: some View {
        VStack(spacing: 0) {
            HStack(spacing: 14) {
                VStack(alignment: .leading, spacing: 2) {
                    Text(title)
                        .font(.system(size: 13, weight: .semibold))
                        .foregroundColor(BuddyWindowPalette.textPrimary)
                    if let subtitle {
                        Text(subtitle)
                            .font(.system(size: 11))
                            .foregroundColor(BuddyWindowPalette.textTertiary)
                            .fixedSize(horizontal: false, vertical: true)
                    }
                }
                Spacer(minLength: 8)
                trailing
            }
            .padding(.horizontal, 16)
            .padding(.vertical, 12)
            if showsDivider {
                Rectangle().fill(BuddyWindowPalette.hairline).frame(height: 1).padding(.leading, 16)
            }
        }
    }
}

/// Pill-shaped secondary button used inside settings rows.
struct SettingsPillButton: View {
    let title: String
    var isProminent = false
    let action: () -> Void

    var body: some View {
        Button(action: action) {
            Text(title)
                .font(.system(size: 12, weight: .semibold))
                .foregroundColor(isProminent ? BuddyWindowPalette.buttonLabel : BuddyWindowPalette.textPrimary)
                .padding(.horizontal, 14)
                .frame(height: 28)
                .background(Capsule().fill(isProminent ? BuddyWindowPalette.pillBottom : BuddyWindowPalette.subtleFill))
                .overlay(Capsule().stroke(BuddyWindowPalette.hairline, lineWidth: isProminent ? 0 : 1))
        }
        .buttonStyle(.plain)
        .pointerCursor()
    }
}

// MARK: - Section Content

private struct BBSettingsSectionContent: View {
    let section: BBSettingsSection
    @ObservedObject var companionManager: CompanionManager
    @ObservedObject private var apiKeyStore = APIKeyStore.shared
    @ObservedObject private var conversationStore = ConversationStore.shared
    @ObservedObject private var skillStore = SkillStore.shared
    @ObservedObject private var whisperEngineManager = WhisperEngineManager.shared
    @ObservedObject private var localVoiceEngine = LocalVoiceEngine.shared

    @AppStorage("bbAppearance") private var appearanceRawValue = BBAppearance.system.rawValue
    @AppStorage("bbCursorColor") private var cursorColorRawValue = BBCursorColor.blue.rawValue
    @AppStorage("buddyListeningLanguage") private var listeningLanguageRawValue = BuddyListeningLanguage.automatic.rawValue
    @AppStorage("buddyVoiceGender") private var voiceGenderRawValue = BuddyVoiceGender.female.rawValue
    @AppStorage("isDictateShortcutEnabled") private var isDictateShortcutEnabled = true
    @AppStorage("isOpenAtLoginEnabled") private var isOpenAtLoginEnabled = true

    @State private var isConfirmingDeleteAll = false
    @State private var voiceSpeed = BBVoicePreferences.speedMultiplier
    @State private var showsCaptions = BBVoicePreferences.showsCaptions
    @State private var isMemoryEnabled = BBMemory.isEnabled
    @State private var rememberedFacts = BBMemory.facts()
    @State private var isQuickPeekEnabled = NotchPeekState.isQuickPeekEnabled
    @State private var areJobNotificationsEnabled = BBNotificationPoster.isEnabled
    @State private var isRealtimeGraphicsEnabled = RealtimeGraphics.isEnabled
    @State private var isRunningScreenTest = false
    @State private var screenTestResult: String?

    var body: some View {
        VStack(alignment: .leading, spacing: 18) {
            switch section {
            case .general: generalSection
            case .brain: brainSection
            case .voice: voiceSection
            case .microphone: microphoneSection
            case .shortcuts: shortcutsSection
            case .cursor: cursorSection
            case .screen: screenSection
            case .skills: skillsSection
            case .agent: agentSection
            case .privacy: privacySection
            }
        }
    }

    // MARK: General

    private var generalSection: some View {
        VStack(alignment: .leading, spacing: 18) {
            SettingsGroupLabel(title: "Appearance")
            SettingsCard {
                SettingsRow(title: "Theme", subtitle: "Auto follows your Mac's light or dark mode.", showsDivider: false) {
                    Picker("", selection: Binding(
                        get: { BBAppearance(rawValue: appearanceRawValue) ?? .system },
                        set: { BBAppearance.apply($0); appearanceRawValue = $0.rawValue }
                    )) {
                        ForEach(BBAppearance.allCases, id: \.rawValue) { appearance in
                            Text(appearance.displayName).tag(appearance)
                        }
                    }
                    .pickerStyle(.segmented)
                    .labelsHidden()
                    .frame(width: 220)
                }
            }

            SettingsGroupLabel(title: "App")
            SettingsCard {
                SettingsRow(title: "Open Brains when I log in", subtitle: "So Brains is always one shortcut away.") {
                    Toggle("", isOn: Binding(
                        get: { isOpenAtLoginEnabled },
                        set: { isEnabled in
                            isOpenAtLoginEnabled = isEnabled
                            if isEnabled { try? SMAppService.mainApp.register() } else { try? SMAppService.mainApp.unregister() }
                        }
                    ))
                    .toggleStyle(.switch)
                    .labelsHidden()
                }
                SettingsRow(title: "Version", subtitle: "Brains \(Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "") · © 2026 BrainsBalance") {
                    EmptyView()
                }
                SettingsRow(title: "Replay the welcome tour", subtitle: "See Brains introduce itself again.") {
                    SettingsPillButton(title: "Replay") { companionManager.replayOnboarding() }
                }
                SettingsRow(title: "Diagnostics log", subtitle: "Helpful when something doesn't work. Stays on your Mac.", showsDivider: false) {
                    SettingsPillButton(title: "Show") { NSWorkspace.shared.activateFileViewerSelecting([BBLog.logFileURL]) }
                }
            }

            SettingsCard {
                SettingsRow(title: "Quit Brains", subtitle: "Stops Brains and its speech engines.", showsDivider: false) {
                    SettingsPillButton(title: "Quit") { NSApp.terminate(nil) }
                }
            }
        }
    }

    // MARK: AI

    @ViewBuilder
    private var brainSection: some View {
        if BuiltInKeys.hasBrain {
            VStack(alignment: .leading, spacing: 18) {
                SettingsGroupLabel(title: "Brain")
                SettingsCard {
                    Text("Brains' brain is built in and ready. Nothing to set up.")
                        .font(.system(size: 13))
                        .foregroundColor(BuddyWindowPalette.textSecondary)
                        .padding(16)
                }
                if BuiltInKeys.value(for: .openRouter) == nil { codingKeyCard }
            }
        } else {
            ownKeySection
        }
    }

    /// The free key for the coding brain, until one is built in.
    private var codingKeyCard: some View {
        SettingsCard {
            VStack(alignment: .leading, spacing: 8) {
                APIKeySettingsField(title: "Coding key", apiKeyKind: .openRouter, apiKeyStore: apiKeyStore)
                HStack(spacing: 4) {
                    Text("Free, for the coding brain:")
                        .foregroundColor(BuddyWindowPalette.textTertiary)
                    Link("Get your free key →", destination: URL(string: "https://openrouter.ai/keys")!)
                        .foregroundColor(BuddyWindowPalette.accentText)
                }
                .font(.system(size: 11, weight: .medium))
            }
            .padding(16)
        }
    }

    private var ownKeySection: some View {
        VStack(alignment: .leading, spacing: 18) {
            SettingsGroupLabel(title: "API key")
            SettingsCard {
                VStack(alignment: .leading, spacing: 8) {
                    APIKeySettingsField(title: "Brains key", apiKeyKind: .zai, apiKeyStore: apiKeyStore)
                    HStack(spacing: 4) {
                        Text("Need one? It's free:")
                            .foregroundColor(BuddyWindowPalette.textTertiary)
                        Link("Get your free key →", destination: URL(string: "https://z.ai/manage-apikey/apikey-list")!)
                            .foregroundColor(BuddyWindowPalette.accentText)
                    }
                    .font(.system(size: 11, weight: .medium))
                }
                .padding(16)
            }
            codingKeyCard
        }
    }

    // MARK: Voice

    private var voiceSection: some View {
        VStack(alignment: .leading, spacing: 18) {
            SettingsGroupLabel(title: "How Brains talks")
            SettingsCard {
                SettingsRow(title: "Speed", subtitle: "From relaxed (0.5×) to quick (1.5×).") {
                    HStack(spacing: 10) {
                        Slider(value: $voiceSpeed, in: 0.5...1.5, step: 0.1)
                            .frame(width: 150)
                            .onChange(of: voiceSpeed) { newValue in BBVoicePreferences.speedMultiplier = newValue }
                        Text(String(format: "%.1f×", voiceSpeed))
                            .font(.system(size: 12, weight: .semibold, design: .rounded))
                            .foregroundColor(BuddyWindowPalette.textSecondary)
                            .frame(width: 34, alignment: .trailing)
                    }
                }
                SettingsRow(title: "Real-time graphics", subtitle: "While Brains explains something out loud, it sketches it on a whiteboard card next to what you're looking at, and circles or labels things on your screen.") {
                    Toggle("", isOn: $isRealtimeGraphicsEnabled)
                        .toggleStyle(.switch)
                        .labelsHidden()
                        .onChange(of: isRealtimeGraphicsEnabled) { newValue in RealtimeGraphics.isEnabled = newValue }
                }
                SettingsRow(title: "Captions", subtitle: "Show what Brains says as text in the notch while it talks.", showsDivider: false) {
                    Toggle("", isOn: $showsCaptions)
                        .toggleStyle(.switch)
                        .labelsHidden()
                        .onChange(of: showsCaptions) { newValue in BBVoicePreferences.showsCaptions = newValue }
                }
            }

            SettingsGroupLabel(title: "Built-in voice")
            SettingsCard {
                SettingsRow(title: "English voice", subtitle: "Natural voices that run on this Mac — free and private.") {
                    Picker("", selection: $voiceGenderRawValue) {
                        Text("Bella").tag(BuddyVoiceGender.female.rawValue)
                        Text("Michael").tag(BuddyVoiceGender.male.rawValue)
                    }
                    .pickerStyle(.segmented)
                    .labelsHidden()
                    .frame(width: 160)
                }
                SettingsRow(title: "Voice pack", showsDivider: false) {
                    VoicePackStatusView(localVoiceEngine: localVoiceEngine)
                }
            }

            SettingsGroupLabel(title: "Persian voice · صدای فارسی")
            PersianVoicePickerView(apiKeyStore: apiKeyStore)
            SettingsCard {
                VStack(alignment: .leading, spacing: 10) {
                    Text("Dilara and Farid are Microsoft's neural Persian voices. They speak through your own free Azure Speech key (F0 tier: 500,000 characters a month — plenty for daily use). Without a key, Brains speaks Persian with a small built-in backup voice.")
                        .font(.system(size: 11))
                        .foregroundColor(BuddyWindowPalette.textTertiary)
                        .fixedSize(horizontal: false, vertical: true)
                    APIKeySettingsField(title: "Azure Speech key", apiKeyKind: .azureSpeech, apiKeyStore: apiKeyStore)
                    APIKeySettingsField(title: "Azure region (e.g. eastus)", apiKeyKind: .azureSpeechRegion, apiKeyStore: apiKeyStore, isSecret: false)
                    HStack(spacing: 4) {
                        Text("Need one? It's free:")
                            .foregroundColor(BuddyWindowPalette.textTertiary)
                        Link("Create an Azure Speech key →", destination: URL(string: "https://portal.azure.com/#create/Microsoft.CognitiveServicesSpeechServices")!)
                            .foregroundColor(BuddyWindowPalette.accentText)
                    }
                    .font(.system(size: 11, weight: .medium))
                }
                .padding(16)
            }

            SettingsGroupLabel(title: "Premium English voice (optional)")
            SettingsCard {
                VStack(alignment: .leading, spacing: 10) {
                    Text("ElevenLabs gives Brains a premium English voice.")
                        .font(.system(size: 11))
                        .foregroundColor(BuddyWindowPalette.textTertiary)
                    APIKeySettingsField(title: "ElevenLabs key", apiKeyKind: .elevenLabs, apiKeyStore: apiKeyStore)
                }
                .padding(16)
            }
        }
    }

    // MARK: Agent & memory

    private var agentSection: some View {
        VStack(alignment: .leading, spacing: 18) {
            SettingsGroupLabel(title: "Jobs")
            SettingsCard {
                SettingsRow(title: "Start a job", subtitle: "Hold ⌃⌥ and say “Brains agent, …”, ask Brains for research or a file in chat, or use the Agent tab. Jobs use free tools: web search, web pages, Wikipedia, weather and files.") {
                    EmptyView()
                }
                SettingsRow(title: "Job files", subtitle: BBJobStore.workspaceURL.path) {
                    SettingsPillButton(title: "Open folder") {
                        try? FileManager.default.createDirectory(at: BBJobStore.workspaceURL, withIntermediateDirectories: true)
                        NSWorkspace.shared.open(BBJobStore.workspaceURL)
                    }
                }
                SettingsRow(title: "Notify me when a job is done", subtitle: "A banner when Brains finishes a job or a routine.") {
                    Toggle("", isOn: $areJobNotificationsEnabled)
                        .toggleStyle(.switch)
                        .labelsHidden()
                        .onChange(of: areJobNotificationsEnabled) { newValue in BBNotificationPoster.isEnabled = newValue }
                }
                SettingsRow(title: "Quick peek on notch hover", subtitle: "Point at the notch to see Talk, Chat, New job and recent jobs.", showsDivider: false) {
                    Toggle("", isOn: $isQuickPeekEnabled)
                        .toggleStyle(.switch)
                        .labelsHidden()
                        .onChange(of: isQuickPeekEnabled) { newValue in NotchPeekState.isQuickPeekEnabled = newValue }
                }
            }

            SettingsGroupLabel(title: "Memory")
            SettingsCard {
                SettingsRow(title: "Remember things about me", subtitle: "Brains keeps short notes (your name, work, preferences) in a file on this Mac and uses them in every chat. Say “remember …” to add one.") {
                    Toggle("", isOn: $isMemoryEnabled)
                        .toggleStyle(.switch)
                        .labelsHidden()
                        .onChange(of: isMemoryEnabled) { newValue in BBMemory.isEnabled = newValue }
                }
                if rememberedFacts.isEmpty {
                    SettingsRow(title: "Nothing remembered yet", showsDivider: false) { EmptyView() }
                } else {
                    ForEach(Array(rememberedFacts.enumerated()), id: \.offset) { index, fact in
                        SettingsRow(title: fact, showsDivider: index < rememberedFacts.count - 1) {
                            Button(action: {
                                BBMemory.forget(fact)
                                rememberedFacts = BBMemory.facts()
                            }) {
                                Image(systemName: "xmark.circle.fill").foregroundColor(BuddyWindowPalette.textTertiary)
                            }
                            .buttonStyle(.plain)
                            .pointerCursor()
                            .help("Forget this")
                        }
                    }
                }
            }
            HStack(spacing: 8) {
                SettingsPillButton(title: "Edit memory file") { BBMemory.openInEditor() }
                SettingsPillButton(title: "Refresh") { rememberedFacts = BBMemory.facts() }
                SettingsPillButton(title: "Forget everything") {
                    BBMemory.forgetEverything()
                    rememberedFacts = []
                }
            }
        }
        .onAppear { rememberedFacts = BBMemory.facts() }
    }

    // MARK: Microphone

    private var microphoneSection: some View {
        VStack(alignment: .leading, spacing: 18) {
            SettingsGroupLabel(title: "Input")
            SettingsCard {
                SettingsRow(title: "Microphone", subtitle: AVCaptureDevice.default(for: .audio)?.localizedName ?? "No microphone found") {
                    SettingsPillButton(title: "Sound Settings") {
                        if let soundSettingsURL = URL(string: "x-apple.systempreferences:com.apple.Sound-Settings.extension") {
                            NSWorkspace.shared.open(soundSettingsURL)
                        }
                    }
                }
                SettingsRow(title: "Permission", subtitle: companionManager.hasMicrophonePermission ? "Allowed" : "Not allowed yet", showsDivider: false) {
                    Image(systemName: companionManager.hasMicrophonePermission ? "checkmark.circle.fill" : "exclamationmark.circle.fill")
                        .foregroundColor(companionManager.hasMicrophonePermission ? DS.Colors.success : DS.Colors.warning)
                }
            }

            SettingsGroupLabel(title: "Language")
            SettingsCard {
                SettingsRow(title: "I speak", subtitle: "Auto understands both but adds about a second. Pick one for the fastest replies.") {
                    Picker("", selection: $listeningLanguageRawValue) {
                        ForEach(BuddyListeningLanguage.allCases, id: \.rawValue) { language in
                            Text(language.displayName).tag(language.rawValue)
                        }
                    }
                    .pickerStyle(.segmented)
                    .labelsHidden()
                    .frame(width: 220)
                }
                SettingsRow(title: "Speech engine", subtitle: "Runs on this Mac. Loads when you press a shortcut and sleeps after 3 idle minutes.", showsDivider: false) {
                    PersianEngineStatusView(whisperEngineManager: whisperEngineManager)
                }
            }
        }
    }

    // MARK: Shortcuts

    private var shortcutsSection: some View {
        VStack(alignment: .leading, spacing: 18) {
            SettingsCard {
                shortcutRow("Talk to Brains", "Ask about your screen; Brains answers and points.", "⌃ control", "⌥ option")
                shortcutRow("Circle to ask", "Hold ⌃⌥ and draw around something.", "⌃⌥", "+ draw")
                shortcutRow("Dictate", "Type what you say, anywhere.", "fn 🌐")
                shortcutRow("Write with screen", "Brains writes the text for you.", "⌥ option", "⌘ command")
                shortcutRow("Focus on an area", "Drag a box; press again to clear.", "⌥ option", "⇧ shift", "S")
                shortcutRow("Stop Brains", "Cancels thinking and speaking.", "esc", showsDivider: false)
            }
            SettingsCard {
                SettingsRow(title: "Use fn for dictation", subtitle: "Turn off if you use 🌐 for emoji. Or set System Settings › Keyboard › “Press 🌐 key to” › Do Nothing.", showsDivider: false) {
                    Toggle("", isOn: $isDictateShortcutEnabled).toggleStyle(.switch).labelsHidden()
                }
            }
        }
    }

    private func shortcutRow(_ title: String, _ subtitle: String, _ keys: String..., showsDivider: Bool = true) -> some View {
        SettingsRow(title: title, subtitle: subtitle, showsDivider: showsDivider) {
            HStack(spacing: 4) {
                ForEach(keys, id: \.self) { key in
                    Text(key)
                        .font(.system(size: 11, weight: .semibold, design: .rounded))
                        .foregroundColor(BuddyWindowPalette.textPrimary)
                        .padding(.horizontal, 7)
                        .frame(height: 24)
                        .background(RoundedRectangle(cornerRadius: 6).fill(BuddyWindowPalette.subtleFill))
                        .overlay(RoundedRectangle(cornerRadius: 6).stroke(BuddyWindowPalette.hairline, lineWidth: 1))
                }
            }
        }
    }

    // MARK: Cursor

    private var cursorSection: some View {
        VStack(alignment: .leading, spacing: 18) {
            SettingsGroupLabel(title: "Color")
            LazyVGrid(columns: Array(repeating: GridItem(.flexible(), spacing: 12), count: 3), spacing: 12) {
                ForEach(BBCursorColor.allCases, id: \.rawValue) { cursorColor in
                    CursorColorSwatch(cursorColor: cursorColor, isSelected: cursorColor.rawValue == cursorColorRawValue) {
                        cursorColorRawValue = cursorColor.rawValue
                    }
                }
            }

            SettingsGroupLabel(title: "Visibility")
            SettingsCard {
                SettingsRow(title: "Hide floating cursor", subtitle: "Hides the pointer and stops it following you. It still appears while Brains is helping.", showsDivider: false) {
                    Toggle("", isOn: Binding(
                        get: { !companionManager.isBuddyCursorEnabled },
                        set: { isHidden in companionManager.setBuddyCursorEnabled(!isHidden) }
                    ))
                    .toggleStyle(.switch)
                    .labelsHidden()
                }
            }
        }
    }

    // MARK: Screen

    private var screenSection: some View {
        VStack(alignment: .leading, spacing: 18) {
            SettingsGroupLabel(title: "Screen reading")
            SettingsCard {
                SettingsRow(title: "Test screen reading", subtitle: "Checks that Brains can see and read your screen right now.") {
                    SettingsPillButton(title: isRunningScreenTest ? "Testing…" : "Run test", isProminent: true) {
                        guard !isRunningScreenTest else { return }
                        isRunningScreenTest = true
                        Task {
                            screenTestResult = await companionManager.runScreenReadingTest()
                            isRunningScreenTest = false
                        }
                    }
                }
                if let screenTestResult {
                    Text(screenTestResult)
                        .font(.system(size: 12))
                        .foregroundColor(BuddyWindowPalette.textSecondary)
                        .fixedSize(horizontal: false, vertical: true)
                        .textSelection(.enabled)
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .padding(.horizontal, 16)
                        .padding(.bottom, 12)
                    Rectangle().fill(BuddyWindowPalette.hairline).frame(height: 1).padding(.leading, 16)
                }
                SettingsRow(title: "Screen Recording permission", subtitle: companionManager.hasScreenRecordingPermission ? "Allowed" : "Not allowed — Brains can't see your screen", showsDivider: false) {
                    SettingsPillButton(title: "Open Settings") { WindowPositionManager.openScreenRecordingSettings() }
                }
            }

            SettingsGroupLabel(title: "Focus area")
            SettingsCard {
                SettingsRow(
                    title: companionManager.focusRegion == nil ? "Whole screen" : "Focused on a selected area",
                    subtitle: "Drag a box and Brains looks only there, in sharper detail. Shortcut: ⌥⇧S.",
                    showsDivider: false
                ) {
                    HStack(spacing: 8) {
                        if companionManager.focusRegion != nil {
                            SettingsPillButton(title: "Clear") { companionManager.clearFocusRegion() }
                        }
                        SettingsPillButton(title: "Select area", isProminent: true) { companionManager.beginFocusRegionSelection() }
                    }
                }
            }
        }
    }

    // MARK: Skills

    private var skillsSection: some View {
        VStack(alignment: .leading, spacing: 18) {
            SettingsCard {
                ForEach(Array(skillStore.skills.enumerated()), id: \.element.id) { skillIndex, skill in
                    SettingsRow(
                        title: skill.name,
                        subtitle: skill.appKeywords.isEmpty ? "All apps" : skill.appKeywords.joined(separator: ", "),
                        showsDivider: skillIndex < skillStore.skills.count - 1
                    ) {
                        Toggle("", isOn: Binding(get: { skillStore.isEnabled(skill) }, set: { skillStore.setEnabled($0, for: skill) }))
                            .toggleStyle(.switch)
                            .labelsHidden()
                    }
                }
            }
            HStack(spacing: 8) {
                SettingsPillButton(title: "Open Skills Folder") { skillStore.openSkillsFolder() }
                SettingsPillButton(title: "Reload") { skillStore.reload() }
            }
        }
    }

    // MARK: Privacy

    private var privacySection: some View {
        VStack(alignment: .leading, spacing: 18) {
            SettingsGroupLabel(title: "Keys")
            SettingsCard {
                SettingsRow(title: "Unlock Brains with Touch ID", subtitle: "API keys are stored in a private file only your Mac account can read.", showsDivider: false) {
                    Toggle("", isOn: $apiKeyStore.isTouchIDLockEnabled).toggleStyle(.switch).labelsHidden()
                }
            }
            SettingsGroupLabel(title: "History")
            SettingsCard {
                SettingsRow(title: "Keep chat history on this Mac", subtitle: "Only text is saved — never screenshots or audio. Screenshots are taken only when you use Brains.") {
                    Toggle("", isOn: $conversationStore.isHistorySavingEnabled).toggleStyle(.switch).labelsHidden()
                }
                SettingsRow(title: "Delete all chats", subtitle: "Can't be undone.", showsDivider: false) {
                    SettingsPillButton(title: "Delete…") { isConfirmingDeleteAll = true }
                        .confirmationDialog("Delete all chats? This can't be undone.", isPresented: $isConfirmingDeleteAll) {
                            Button("Delete all", role: .destructive) { conversationStore.deleteAllConversations() }
                        }
                }
            }
        }
    }
}

// MARK: - Cursor Color Swatch

// MARK: - Persian voice picker

/// Dilara (female) and Farid (male) side by side: tap a card to choose it,
/// ▶ to hear a sample.
private struct PersianVoicePickerView: View {
    @ObservedObject var apiKeyStore: APIKeyStore
    @AppStorage(PersianVoice.userDefaultsKey) private var selectedVoiceRawValue = PersianVoice.current.rawValue
    @State private var previewingVoice: PersianVoice?
    @State private var previewMessage: String?

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            HStack(spacing: 14) {
                ForEach(PersianVoice.allCases) { voice in
                    PersianVoiceCard(
                        voice: voice,
                        isSelected: selectedVoiceRawValue == voice.rawValue,
                        isPreviewing: previewingVoice == voice,
                        select: {
                            selectedVoiceRawValue = voice.rawValue
                            previewMessage = nil
                        },
                        preview: { preview(voice) }
                    )
                }
            }
            if let previewMessage {
                Text(previewMessage)
                    .font(.system(size: 11))
                    .foregroundColor(DS.Colors.warningText)
            }
        }
    }

    private func preview(_ voice: PersianVoice) {
        previewingVoice = voice
        previewMessage = nil
        Task {
            previewMessage = await SpeechOutputEngine.previewPersianVoice(voice)
            previewingVoice = nil
        }
    }
}

private struct PersianVoiceCard: View {
    let voice: PersianVoice
    let isSelected: Bool
    let isPreviewing: Bool
    let select: () -> Void
    let preview: () -> Void

    var body: some View {
        HStack(spacing: 10) {
            Image(systemName: isSelected ? "checkmark.circle.fill" : "circle")
                .font(.system(size: 16))
                .foregroundColor(isSelected ? BuddyWindowPalette.accentText : BuddyWindowPalette.textTertiary)
            VStack(alignment: .leading, spacing: 2) {
                Text(voice.displayName)
                    .font(BBFonts.font(size: 13, weight: .semibold))
                    .foregroundColor(BuddyWindowPalette.textPrimary)
                Text(voice.summary)
                    .font(.system(size: 11))
                    .foregroundColor(BuddyWindowPalette.textTertiary)
            }
            Spacer(minLength: 4)
            if isPreviewing {
                ProgressView().controlSize(.small)
            } else {
                Button(action: preview) {
                    Image(systemName: "play.circle")
                        .font(.system(size: 18))
                        .foregroundColor(BuddyWindowPalette.textSecondary)
                }
                .buttonStyle(.plain)
                .help("Hear a sample")
                .pointerCursor()
            }
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 12)
        .frame(maxWidth: .infinity)
        .background(RoundedRectangle(cornerRadius: 12, style: .continuous).fill(isSelected ? BuddyWindowPalette.subtleFill : BuddyWindowPalette.cardBackground))
        .overlay(RoundedRectangle(cornerRadius: 12, style: .continuous).stroke(isSelected ? BuddyWindowPalette.accentText.opacity(0.6) : BuddyWindowPalette.hairline, lineWidth: 1))
        .contentShape(Rectangle())
        .onTapGesture(perform: select)
        .pointerCursor()
    }
}

private struct CursorColorSwatch: View {
    let cursorColor: BBCursorColor
    let isSelected: Bool
    let action: () -> Void
    @State private var isHovered = false

    var body: some View {
        Button(action: action) {
            VStack(spacing: 8) {
                Triangle()
                    .fill(cursorColor.color)
                    .frame(width: 22, height: 22)
                    .rotationEffect(.degrees(-35))
                    .shadow(color: cursorColor.glowColor.opacity(0.8), radius: 7)
                Text(cursorColor.displayName)
                    .font(.system(size: 11, weight: .medium))
                    .foregroundColor(BuddyWindowPalette.textSecondary)
            }
            .frame(maxWidth: .infinity)
            .frame(height: 96)
            .background(
                RoundedRectangle(cornerRadius: 14, style: .continuous)
                    .fill(Color(hex: "#202024"))
            )
            .overlay(
                RoundedRectangle(cornerRadius: 14, style: .continuous)
                    .stroke(isSelected ? cursorColor.glowColor : (isHovered ? BuddyWindowPalette.subtleStroke : BuddyWindowPalette.hairline), lineWidth: isSelected ? 2 : 1)
            )
            .overlay(alignment: .topTrailing) {
                if isSelected {
                    Image(systemName: "checkmark.circle.fill")
                        .font(.system(size: 15))
                        .foregroundStyle(.white, Color(hex: "#3380FF"))
                        .padding(8)
                }
            }
        }
        .buttonStyle(.plain)
        .pointerCursor()
        .onHover { isHovered = $0 }
    }
}
