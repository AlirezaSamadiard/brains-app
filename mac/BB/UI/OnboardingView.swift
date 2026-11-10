//
//  OnboardingView.swift
//  BB
//
//  First-run setup shown inside the BB window: meet BB → grant permissions →
//  connect the AI → learn the three shortcuts. Each step explains why BB
//  needs something, and every permission has a clear recovery path.
//

import AVFoundation
import SwiftUI

struct OnboardingView: View {
    @ObservedObject var companionManager: CompanionManager
    @ObservedObject private var apiKeyStore = APIKeyStore.shared
    @ObservedObject private var whisperEngineManager = WhisperEngineManager.shared
    @State private var currentStep: OnboardingStep

    init(companionManager: CompanionManager) {
        self.companionManager = companionManager
        // Returning users jump straight to whatever is missing.
        let isMissingPermission = !companionManager.hasMicrophonePermission
            || !companionManager.hasAccessibilityPermission
            || !companionManager.hasScreenRecordingPermission
        if !companionManager.hasCompletedOnboarding {
            _currentStep = State(initialValue: .welcome)
        } else if isMissingPermission {
            _currentStep = State(initialValue: .permissions)
        } else {
            _currentStep = State(initialValue: .connectAI)
        }
    }
    @State private var apiKeyDraft = ""

    enum OnboardingStep: Int, CaseIterable {
        case welcome
        case permissions
        case connectAI
        case shortcuts
    }

    var body: some View {
        VStack(spacing: 0) {
            HStack(spacing: 6) {
                ForEach(OnboardingStep.allCases, id: \.rawValue) { step in
                    Capsule()
                        .fill(step.rawValue <= currentStep.rawValue ? BuddyWindowPalette.pillTop : BuddyWindowPalette.subtleFillStrong)
                        .frame(width: step == currentStep ? 28 : 8, height: 6)
                }
            }
            .padding(.top, 44)
            .animation(.spring(response: 0.3), value: currentStep)

            Spacer()

            Group {
                switch currentStep {
                case .welcome: welcomeStep
                case .permissions: permissionsStep
                case .connectAI: connectAIStep
                case .shortcuts: shortcutsStep
                }
            }
            .frame(maxWidth: 520)
            .transition(.asymmetric(insertion: .move(edge: .trailing).combined(with: .opacity), removal: .opacity))

            Spacer()
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .background(BuddyWindowPalette.windowBackground)
    }

    // MARK: - Steps

    private var welcomeStep: some View {
        VStack(spacing: 18) {
            BuddyMascotView(size: 110, mood: .talking, showsPointer: true)
                .frame(width: 170, height: 160)
            Text("Hi, I'm Brains.")
                .font(.system(size: 30, weight: .bold))
            Text("Your BrainsBalance buddy. I live next to your cursor, see your screen when you ask, talk back in English or فارسی, point at things, and write for you.")
                .font(.system(size: 15))
                .foregroundColor(BuddyWindowPalette.textSecondary)
                .multilineTextAlignment(.center)
            Text("I only look at your screen when you press a shortcut. Screenshots are never stored.")
                .font(.system(size: 12))
                .foregroundColor(BuddyWindowPalette.textTertiary)
            primaryButton("Let's set up") { advance() }
                .padding(.top, 8)
        }
    }

    private var permissionsStep: some View {
        VStack(alignment: .leading, spacing: 16) {
            stepTitle("A few permissions", subtitle: "macOS asks you to approve each one. Brains uses them only while you hold a shortcut.")

            permissionRow(
                icon: "mic.fill", title: "Microphone", detail: "so you can talk to Brains",
                isGranted: companionManager.hasMicrophonePermission
            ) {
                if AVCaptureDevice.authorizationStatus(for: .audio) == .notDetermined {
                    AVCaptureDevice.requestAccess(for: .audio) { _ in }
                } else if let settingsURL = URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_Microphone") {
                    NSWorkspace.shared.open(settingsURL)
                }
            }
            permissionRow(
                icon: "keyboard", title: "Accessibility", detail: "for the shortcuts and typing text for you",
                isGranted: companionManager.hasAccessibilityPermission
            ) {
                _ = WindowPositionManager.requestAccessibilityPermission()
            }
            permissionRow(
                icon: "rectangle.dashed.badge.record", title: "Screen Recording", detail: "to see your screen when you ask (reopen Brains after granting)",
                isGranted: companionManager.hasScreenRecordingPermission
            ) {
                _ = WindowPositionManager.requestScreenRecordingPermission()
            }
            if companionManager.hasScreenRecordingPermission {
                permissionRow(
                    icon: "eye", title: "Screen Content", detail: "one-time confirmation from macOS",
                    isGranted: companionManager.hasScreenContentPermission
                ) {
                    companionManager.requestScreenContentPermission()
                }
            }

            if !companionManager.hasAccessibilityPermission || !companionManager.hasScreenRecordingPermission {
                VStack(alignment: .leading, spacing: 6) {
                    Text("Brains already looks switched on in System Settings but still says “Grant”?")
                        .font(.system(size: 12, weight: .semibold))
                    Text("That entry belongs to an older version of Brains. In System Settings › Privacy & Security, select Brains, click −, then click + and add Brains from Applications again. This is a one-time fix — updates keep the permission from now on.")
                        .font(.system(size: 12))
                        .foregroundColor(BuddyWindowPalette.textSecondary)
                        .fixedSize(horizontal: false, vertical: true)
                    Button("Show Brains in Finder") { WindowPositionManager.revealAppInFinder() }
                }
                .padding(12)
                .background(RoundedRectangle(cornerRadius: 12).fill(BuddyWindowPalette.subtleFill))
            }

            HStack {
                Button("Back") { goBack() }.buttonStyle(.plain).foregroundColor(BuddyWindowPalette.textSecondary).pointerCursor()
                Spacer()
                primaryButton(companionManager.allPermissionsGranted ? "Continue" : "Continue anyway") { advance() }
            }
            .padding(.top, 8)
        }
    }

    private var connectAIStep: some View {
        VStack(alignment: .leading, spacing: 16) {
            if BuiltInKeys.hasBrain {
                stepTitle("Brains is ready", subtitle: "Its brain is built in. Nothing to paste, nothing to set up.")
            } else {
                ownKeyFields
            }

            if case .modelMissing = whisperEngineManager.engineState {
                Divider().opacity(0.2)
                Text("Speak Persian? Brains can understand فارسی with an on-device speech engine (one-time \(WhisperEngineManager.approximateModelSizeDescription) download).")
                    .font(.system(size: 13))
                    .foregroundColor(BuddyWindowPalette.textSecondary)
                Button("Download Persian speech engine") { whisperEngineManager.downloadModelAndStart() }
            } else {
                PersianEngineStatusLine(whisperEngineManager: whisperEngineManager)
            }

            HStack {
                Button("Back") { goBack() }.buttonStyle(.plain).foregroundColor(BuddyWindowPalette.textSecondary).pointerCursor()
                Spacer()
                primaryButton("Continue") { advance() }
                    .opacity(companionManager.hasRequiredAPIKey ? 1 : 0.5)
                    .disabled(!companionManager.hasRequiredAPIKey)
            }
            .padding(.top, 8)
        }
    }

    private var shortcutsStep: some View {
        VStack(alignment: .leading, spacing: 14) {
            stepTitle("Three ways to use Brains", subtitle: "Hold the keys, speak, let go. Works in any app.")
            ShortcutExplainerRow(keys: ["⌃ control", "⌥ option"], title: "Talk", detail: "Ask anything about your screen. Brains answers out loud and points or draws on the screen.")
            ShortcutExplainerRow(keys: ["fn 🌐"], title: "Dictate", detail: "Speak and your words are typed where your cursor is.")
            ShortcutExplainerRow(keys: ["⌥ option", "⌘ command"], title: "Write", detail: "Say what you want (\"reply that I'll join Friday\") and Brains writes it using what's on screen.")
            ShortcutExplainerRow(keys: ["esc"], title: "Stop", detail: "Cancels anything Brains is doing.")

            HStack {
                Button("Back") { goBack() }.buttonStyle(.plain).foregroundColor(BuddyWindowPalette.textSecondary).pointerCursor()
                Spacer()
                primaryButton("Meet Brains") {
                    companionManager.triggerOnboarding()
                }
            }
            .padding(.top, 8)
        }
    }

    // MARK: - Pieces

    private var ownKeyFields: some View {
        VStack(alignment: .leading, spacing: 16) {
            stepTitle("Connect Brains' brain", subtitle: "Paste your \(companionManager.requiredProviderName) API key to switch Brains' brain on. It's stored privately on this Mac and used only to answer you.")
            HStack(spacing: 8) {
                SecureField(apiKeyStore.hasValue(for: companionManager.requiredAPIKeyKind) ? "Saved ✓ — paste to replace" : "\(companionManager.requiredProviderName) API key", text: $apiKeyDraft)
                    .textFieldStyle(.plain)
                    .font(.system(size: 14))
                    .padding(.horizontal, 12)
                    .frame(height: 38)
                    .background(RoundedRectangle(cornerRadius: 10).fill(BuddyWindowPalette.cardBackground))
                    .onSubmit(saveAPIKey)
                Button("Save", action: saveAPIKey)
                    .disabled(apiKeyDraft.trimmingCharacters(in: .whitespaces).isEmpty)
            }

            HStack(spacing: 6) {
                Text("Don't have one? It's free:")
                    .foregroundColor(BuddyWindowPalette.textSecondary)
                Link("Get your free key →", destination: URL(string: "https://z.ai/manage-apikey/apikey-list")!)
                    .foregroundColor(BuddyWindowPalette.accentText)
            }
            .font(.system(size: 13, weight: .medium))
            Text("Sign in, click “Create API Key”, copy it and paste it above.")
                .font(.system(size: 12))
                .foregroundColor(BuddyWindowPalette.textTertiary)

        }
    }

    private func advance() {
        guard let nextStep = OnboardingStep(rawValue: currentStep.rawValue + 1) else { return }
        withAnimation(.easeOut(duration: 0.22)) { currentStep = nextStep }
    }

    private func goBack() {
        guard let previousStep = OnboardingStep(rawValue: currentStep.rawValue - 1) else { return }
        withAnimation(.easeOut(duration: 0.22)) { currentStep = previousStep }
    }

    private func saveAPIKey() {
        apiKeyStore.setValue(apiKeyDraft, for: companionManager.requiredAPIKeyKind)
        apiKeyDraft = ""
    }

    private func stepTitle(_ title: String, subtitle: String) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(title).font(.system(size: 24, weight: .bold))
            Text(subtitle).font(.system(size: 14)).foregroundColor(BuddyWindowPalette.textSecondary)
                .fixedSize(horizontal: false, vertical: true)
        }
        .padding(.bottom, 6)
    }

    private func primaryButton(_ title: String, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Text(title)
                .font(.system(size: 14, weight: .semibold))
                .foregroundColor(BuddyWindowPalette.buttonLabel)
                .padding(.horizontal, 22)
                .frame(height: 40)
                .background(
                    Capsule()
                        .fill(LinearGradient(colors: [BuddyWindowPalette.pillTop, BuddyWindowPalette.pillBottom], startPoint: .top, endPoint: .bottom))
                        .shadow(color: BuddyWindowPalette.buttonGlow, radius: 10)
                )
        }
        .buttonStyle(.plain)
        .pointerCursor()
    }

    private func permissionRow(icon: String, title: String, detail: String, isGranted: Bool, onGrant: @escaping () -> Void) -> some View {
        HStack(spacing: 12) {
            Image(systemName: icon)
                .font(.system(size: 14, weight: .semibold))
                .foregroundColor(isGranted ? DS.Colors.success : BuddyWindowPalette.pillTop)
                .frame(width: 34, height: 34)
                .background(RoundedRectangle(cornerRadius: 9).fill(BuddyWindowPalette.subtleFill))
            VStack(alignment: .leading, spacing: 2) {
                Text(title).font(.system(size: 14, weight: .semibold))
                Text(detail).font(.system(size: 12)).foregroundColor(BuddyWindowPalette.textTertiary)
            }
            Spacer()
            if isGranted {
                Label("Granted", systemImage: "checkmark.circle.fill")
                    .font(.system(size: 12, weight: .semibold))
                    .foregroundColor(DS.Colors.success)
            } else {
                Button("Grant", action: onGrant)
            }
        }
        .padding(12)
        .background(RoundedRectangle(cornerRadius: 12).fill(BuddyWindowPalette.cardBackground))
    }
}

struct ShortcutExplainerRow: View {
    let keys: [String]
    let title: String
    let detail: String

    var body: some View {
        HStack(alignment: .top, spacing: 14) {
            HStack(spacing: 4) {
                ForEach(keys, id: \.self) { key in
                    Text(key)
                        .font(.system(size: 11, weight: .semibold, design: .rounded))
                        .foregroundColor(BuddyWindowPalette.textPrimary)
                        .padding(.horizontal, 7)
                        .frame(height: 24)
                        .background(RoundedRectangle(cornerRadius: 6).fill(BuddyWindowPalette.subtleFill))
                        .overlay(RoundedRectangle(cornerRadius: 6).stroke(BuddyWindowPalette.subtleStroke, lineWidth: 1))
                }
            }
            .frame(width: 170, alignment: .leading)
            VStack(alignment: .leading, spacing: 2) {
                Text(title).font(.system(size: 14, weight: .semibold))
                Text(detail).font(.system(size: 12)).foregroundColor(BuddyWindowPalette.textSecondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
        .padding(12)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(RoundedRectangle(cornerRadius: 12).fill(BuddyWindowPalette.cardBackground))
    }
}

/// One-line status of the on-device Persian speech engine.
struct PersianEngineStatusLine: View {
    @ObservedObject var whisperEngineManager: WhisperEngineManager

    var body: some View {
        switch whisperEngineManager.engineState {
        case .ready:
            Label("English + فارسی listening ready (on-device)", systemImage: "checkmark.seal.fill")
                .font(.system(size: 12, weight: .medium)).foregroundColor(DS.Colors.success.opacity(0.85))
        case .downloading(let progress):
            HStack(spacing: 8) {
                ProgressView(value: progress).frame(width: 160)
                Text("Downloading speech engine… \(Int(progress * 100))%").font(.system(size: 12)).foregroundColor(BuddyWindowPalette.textSecondary)
            }
        case .starting:
            Text("Loading speech engine…").font(.system(size: 12)).foregroundColor(BuddyWindowPalette.textSecondary)
        case .unavailable(let reason):
            Text(reason).font(.system(size: 12)).foregroundColor(DS.Colors.warningText)
        case .modelMissing:
            EmptyView()
        }
    }
}
