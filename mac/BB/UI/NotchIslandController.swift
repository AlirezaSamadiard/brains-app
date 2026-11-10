//
//  NotchIslandController.swift
//  BB
//
//  BB's home in the notch, wrapping the camera notch on
//  MacBooks that have one. It shows what BB is doing — listening, thinking,
//  speaking (with optional captions), running jobs — and short confirmations
//  like "Typed into Notes". Hovering the notch opens a quick peek with Talk,
//  Chat, New job and recent jobs. The window is resized to exactly the pill
//  so it never blocks clicks on the menu bar.
//  Notch shape idea adapted from Glide (MIT, github.com/shujanshaikh/glide).
//

import AppKit
import Combine
import SwiftUI

private final class NotchIslandPanel: NSPanel {
    init() {
        super.init(contentRect: .zero, styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        isFloatingPanel = true
        isOpaque = false
        backgroundColor = .clear
        hasShadow = false
        level = .mainMenu + 3
        collectionBehavior = [.canJoinAllSpaces, .stationary, .fullScreenAuxiliary, .ignoresCycle]
        isMovable = false
        hidesOnDeactivate = false
    }

    override var canBecomeKey: Bool { false }
    override var canBecomeMain: Bool { false }
}

/// Lets the very first click on the pill press its button, even though BB
/// isn't the active app.
private final class FirstClickHostingView<Content: View>: NSHostingView<Content> {
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
}

/// Hover state for the notch's "quick peek".
@MainActor
final class NotchPeekState: ObservableObject {
    static let shared = NotchPeekState()
    @Published var isOpen = false

    static var isQuickPeekEnabled: Bool {
        get { UserDefaults.standard.object(forKey: "bbNotchQuickPeek") as? Bool ?? true }
        set { UserDefaults.standard.set(newValue, forKey: "bbNotchQuickPeek") }
    }
}

/// Reports the mouse entering and leaving, even while BB isn't the active app.
private final class HoverTrackingHostingView<Content: View>: NSHostingView<Content> {
    var onHoverChanged: ((Bool) -> Void)?
    private var hoverTrackingArea: NSTrackingArea?

    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }

    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        if let hoverTrackingArea { removeTrackingArea(hoverTrackingArea) }
        let trackingArea = NSTrackingArea(rect: bounds, options: [.mouseEnteredAndExited, .activeAlways, .inVisibleRect], owner: self, userInfo: nil)
        addTrackingArea(trackingArea)
        hoverTrackingArea = trackingArea
    }

    override func mouseEntered(with event: NSEvent) { super.mouseEntered(with: event); onHoverChanged?(true) }
    override func mouseExited(with event: NSEvent) { super.mouseExited(with: event); onHoverChanged?(false) }
}

/// An invisible strip over the notch: hovering opens the quick peek, clicking opens BB.
private final class NotchHoverStripView: NSView {
    var onHoverChanged: ((Bool) -> Void)?
    var onClick: (() -> Void)?

    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }

    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        trackingAreas.forEach(removeTrackingArea)
        addTrackingArea(NSTrackingArea(rect: bounds, options: [.mouseEnteredAndExited, .activeAlways, .inVisibleRect], owner: self, userInfo: nil))
    }

    override func mouseEntered(with event: NSEvent) { onHoverChanged?(true) }
    override func mouseExited(with event: NSEvent) { onHoverChanged?(false) }
    override func mouseDown(with event: NSEvent) { onClick?() }
}

@MainActor
final class NotchIslandController {
    private let panel = NotchIslandPanel()
    private let hoverStripPanel = NotchIslandPanel()
    private let companionManager: CompanionManager
    private let peekState = NotchPeekState.shared
    private var stateCancellables: Set<AnyCancellable> = []
    private var currentPillSize: CGSize = .zero
    private var peekCloseWorkItem: DispatchWorkItem?
    private var peekOpenWorkItem: DispatchWorkItem?

    init(companionManager: CompanionManager) {
        self.companionManager = companionManager
        let hostingView = HoverTrackingHostingView(rootView: NotchIslandView(companionManager: companionManager, notchHeight: Self.notchHeight))
        hostingView.onHoverChanged = { [weak self] isHovering in self?.islandHoverChanged(isHovering) }
        panel.contentView = hostingView

        let hoverStripView = NotchHoverStripView()
        hoverStripView.onHoverChanged = { [weak self] isHovering in self?.stripHoverChanged(isHovering) }
        hoverStripView.onClick = { [weak self] in
            self?.closePeek()
            NotificationCenter.default.post(name: .buddyOpenMainWindow, object: nil)
        }
        hoverStripPanel.contentView = hoverStripView

        // Re-evaluate size/visibility whenever anything the pill shows changes.
        let refresh: () -> Void = { [weak self] in DispatchQueue.main.async { self?.updatePanelFrame() } }
        companionManager.objectWillChange.sink { _ in refresh() }.store(in: &stateCancellables)
        BBJobStore.shared.objectWillChange.sink { _ in refresh() }.store(in: &stateCancellables)
        peekState.objectWillChange.sink { _ in refresh() }.store(in: &stateCancellables)
        NotificationCenter.default.publisher(for: NSApplication.didChangeScreenParametersNotification)
            .sink { _ in refresh() }
            .store(in: &stateCancellables)
        updatePanelFrame()
    }

    /// Height of the hardware notch on the built-in display (0 when there isn't one).
    private static var notchHeight: CGFloat {
        guard let mainScreen = NSScreen.screens.first else { return 0 }
        return mainScreen.safeAreaInsets.top
    }

    // MARK: - Quick peek

    private var isBusy: Bool { companionManager.voiceState != .idle }

    private func stripHoverChanged(_ isHovering: Bool) {
        peekOpenWorkItem?.cancel()
        guard isHovering, NotchPeekState.isQuickPeekEnabled, !isBusy else { return }
        // A short delay so passing the mouse over the menu bar doesn't pop it open.
        let workItem = DispatchWorkItem { [weak self] in
            guard let self, !self.isBusy else { return }
            self.peekCloseWorkItem?.cancel()
            self.peekState.isOpen = true
        }
        peekOpenWorkItem = workItem
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.18, execute: workItem)
    }

    private func islandHoverChanged(_ isHovering: Bool) {
        if isHovering {
            peekCloseWorkItem?.cancel()
        } else if peekState.isOpen {
            let workItem = DispatchWorkItem { [weak self] in self?.peekState.isOpen = false }
            peekCloseWorkItem = workItem
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.35, execute: workItem)
        }
    }

    private func closePeek() {
        peekOpenWorkItem?.cancel()
        peekState.isOpen = false
    }

    // MARK: - Layout

    private func updatePanelFrame() {
        guard let menuBarScreen = NSScreen.screens.first else { return }
        if isBusy && peekState.isOpen { peekState.isOpen = false }

        // The hover strip sits over the notch (or the middle of the menu bar).
        let menuBarHeight = max(Self.notchHeight, NSStatusBar.system.thickness)
        let stripWidth: CGFloat = Self.notchHeight > 0 ? 200 : 160
        let stripFrame = NSRect(x: menuBarScreen.frame.midX - stripWidth / 2, y: menuBarScreen.frame.maxY - menuBarHeight, width: stripWidth, height: menuBarHeight)
        if NotchPeekState.isQuickPeekEnabled {
            if hoverStripPanel.frame != stripFrame { hoverStripPanel.setFrame(stripFrame, display: false) }
            if !hoverStripPanel.isVisible { hoverStripPanel.orderFrontRegardless() }
        } else if hoverStripPanel.isVisible {
            hoverStripPanel.orderOut(nil)
        }

        let pillSize = NotchIslandView.pillSize(for: companionManager, notchHeight: Self.notchHeight)
        if pillSize == .zero {
            if panel.isVisible { panel.orderOut(nil) }
            currentPillSize = .zero
            return
        }

        let pillFrame = NSRect(
            x: menuBarScreen.frame.midX - pillSize.width / 2,
            y: menuBarScreen.frame.maxY - pillSize.height,
            width: pillSize.width,
            height: pillSize.height
        )
        if pillSize != currentPillSize || !panel.isVisible {
            panel.setFrame(pillFrame, display: true, animate: panel.isVisible)
            currentPillSize = pillSize
        }
        if !panel.isVisible {
            panel.orderFrontRegardless()
        }
    }
}

// MARK: - View

private struct NotchIslandView: View {
    @ObservedObject var companionManager: CompanionManager
    @ObservedObject private var jobStore = BBJobStore.shared
    @ObservedObject private var peekState = NotchPeekState.shared
    let notchHeight: CGFloat

    private enum IslandContent: Equatable {
        case hidden
        case listening(mode: BBVoiceMode)
        case working(text: String)
        case speaking
        case caption(text: String)
        case status(text: String)
        case job(title: String, step: String, count: Int)
        case peek
    }

    private static func content(for companionManager: CompanionManager) -> IslandContent {
        if let activeVoiceMode = companionManager.activeVoiceMode, companionManager.voiceState == .listening {
            return .listening(mode: activeVoiceMode)
        }
        switch companionManager.voiceState {
        case .listening:
            return .listening(mode: companionManager.activeVoiceMode ?? .talk)
        case .processing:
            return .working(text: companionManager.activeVoiceMode == .dictate ? "Typing…" : "Thinking…")
        case .responding:
            if BBVoicePreferences.showsCaptions, let caption = companionManager.currentCaption { return .caption(text: caption) }
            return .speaking
        case .idle:
            if NotchPeekState.shared.isOpen { return .peek }
            if let statusMessage = companionManager.statusMessage { return .status(text: statusMessage) }
            if BBVoicePreferences.showsCaptions, let caption = companionManager.currentCaption { return .caption(text: caption) }
            let activeJobs = BBJobStore.shared.activeJobs
            if let firstJob = activeJobs.first {
                return .job(title: firstJob.title, step: firstJob.steps.last(where: { $0.kind == .tool })?.text ?? "Starting…", count: activeJobs.count)
            }
            return .hidden
        }
    }

    /// The pill grows downward from the top edge; on notched Macs the
    /// content sits in a band just below the notch.
    static func pillSize(for companionManager: CompanionManager, notchHeight: CGFloat) -> CGSize {
        let contentBandHeight: CGFloat = 34
        switch content(for: companionManager) {
        case .hidden:
            return .zero
        case .status(let text):
            let estimatedWidth = min(460, max(240, CGFloat(text.count) * 7.4 + 80))
            return CGSize(width: estimatedWidth, height: notchHeight + contentBandHeight)
        case .caption(let text):
            let lineCount: CGFloat = text.count > 62 ? 2 : 1
            return CGSize(width: 520, height: notchHeight + 18 + lineCount * 18)
        case .job:
            return CGSize(width: 420, height: notchHeight + 48)
        case .peek:
            let recentJobCount = CGFloat(min(3, BBJobStore.shared.jobs.count))
            let listHeight = recentJobCount == 0 ? 34 : recentJobCount * 38
            return CGSize(width: 420, height: notchHeight + 14 + 34 + 44 + listHeight + 18)
        default:
            return CGSize(width: 300, height: notchHeight + contentBandHeight)
        }
    }

    var body: some View {
        let islandContent = Self.content(for: companionManager)
        ZStack(alignment: .bottom) {
            NotchShape()
                .fill(Color.black)
            switch islandContent {
            case .peek:
                NotchPeekView(companionManager: companionManager, jobStore: jobStore)
                    .padding(.top, notchHeight + 6)
                    .padding(.horizontal, 22)
                    .padding(.bottom, 12)
                    .frame(maxHeight: .infinity, alignment: .top)
            case .job(let title, let step, let count):
                jobBand(title: title, step: step, count: count)
            case .caption(let text):
                HStack(alignment: .center, spacing: 10) {
                    BuddyMascotView(size: 16, mood: .talking, showsPointer: false, audioLevel: companionManager.currentAudioPowerLevel)
                        .frame(width: 24, height: 24)
                    Text(text)
                        .font(BBFonts.font(size: 13, weight: .medium))
                        .foregroundColor(.white)
                        .lineLimit(2)
                        .multilineTextAlignment(SpokenLanguage.detect(in: text) == .persian ? .trailing : .leading)
                        .frame(maxWidth: .infinity, alignment: SpokenLanguage.detect(in: text) == .persian ? .trailing : .leading)
                    IslandStopButton { companionManager.stopCurrentResponse() }
                }
                .padding(.horizontal, 18)
                .padding(.bottom, 8)
            default:
                HStack(spacing: 10) {
                    BuddyMascotView(size: 16, mood: mascotMood(for: islandContent), showsPointer: false, audioLevel: companionManager.currentAudioPowerLevel)
                        .frame(width: 24, height: 24)
                    contentLabel(for: islandContent)
                    Spacer(minLength: 4)
                    trailingAccessory(for: islandContent)
                }
                .padding(.horizontal, 16)
                .frame(height: 34)
            }
        }
        .animation(.spring(response: 0.3, dampingFraction: 0.8), value: islandContent)
    }

    private func jobBand(title: String, step: String, count: Int) -> some View {
        HStack(spacing: 10) {
            BuddyMascotView(size: 16, mood: .thinking, showsPointer: false)
                .frame(width: 24, height: 24)
            VStack(alignment: .leading, spacing: 1) {
                Text(count > 1 ? "\(title)  +\(count - 1)" : title)
                    .font(BBFonts.font(size: 12, weight: .semibold))
                    .foregroundColor(.white)
                    .lineLimit(1)
                Text(step)
                    .font(BBFonts.font(size: 10.5))
                    .foregroundColor(.white.opacity(0.6))
                    .lineLimit(1)
            }
            Spacer(minLength: 4)
            ProgressView().controlSize(.small).colorScheme(.dark)
        }
        .padding(.horizontal, 18)
        .frame(height: 44)
        .contentShape(Rectangle())
        .onTapGesture {
            NotificationCenter.default.post(name: .buddyOpenMainWindow, object: nil)
            NotificationCenter.default.post(name: .bbShowJob, object: BBJobStore.shared.activeJobs.first?.id)
        }
    }

    private func mascotMood(for islandContent: IslandContent) -> BuddyMascotMood {
        switch islandContent {
        case .listening: return .listening
        case .working, .job: return .thinking
        case .speaking, .caption: return .talking
        default: return .idle
        }
    }

    @ViewBuilder
    private func contentLabel(for islandContent: IslandContent) -> some View {
        switch islandContent {
        case .listening(let mode):
            HStack(spacing: 6) {
                Text(listeningTitle(for: mode))
                    .font(.system(size: 12, weight: .semibold))
                    .foregroundColor(.white)
                IslandWaveformView(audioLevel: companionManager.currentAudioPowerLevel)
            }
        case .working(let text):
            Text(text).font(.system(size: 12, weight: .semibold)).foregroundColor(.white.opacity(0.9))
        case .speaking:
            Text("Speaking").font(.system(size: 12, weight: .semibold)).foregroundColor(.white.opacity(0.9))
        case .status(let text):
            Text(text).font(BBFonts.font(size: 12, weight: .semibold)).foregroundColor(.white).lineLimit(1)
        default:
            EmptyView()
        }
    }

    private func listeningTitle(for mode: BBVoiceMode) -> String {
        switch mode {
        case .talk: return "Listening"
        case .dictate: return "Dictating"
        case .write: return "What should I write?"
        }
    }

    @ViewBuilder
    private func trailingAccessory(for islandContent: IslandContent) -> some View {
        switch islandContent {
        case .speaking, .working:
            // Always-available Stop: cancels thinking and cuts speech instantly.
            IslandStopButton { companionManager.stopCurrentResponse() }
        case .listening(let mode):
            Text(mode == .talk ? "⌃⌥" : (mode == .write ? "⌥⌘" : "fn"))
                .font(.system(size: 10, weight: .bold, design: .rounded))
                .foregroundColor(.white.opacity(0.55))
        default:
            EmptyView()
        }
    }
}

// MARK: - Quick peek

/// BB's home in the notch: say hi, jump to talk / chat / a new job, and see recent jobs.
struct NotchPeekView: View {
    @ObservedObject var companionManager: CompanionManager
    @ObservedObject var jobStore: BBJobStore

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            HStack(spacing: 10) {
                BuddyMascotView(size: 18, mood: .idle, showsPointer: false)
                    .frame(width: 28, height: 28)
                VStack(alignment: .leading, spacing: 0) {
                    Text("\(TimeOfDayGreeting.current), \(UserIdentity.firstName)")
                        .font(.system(size: 13, weight: .bold))
                        .foregroundColor(.white)
                    Text("Hold ⌃⌥ to talk · say “Brains agent, …” for a job")
                        .font(.system(size: 10.5))
                        .foregroundColor(.white.opacity(0.55))
                }
                Spacer()
                peekIconButton("gearshape.fill", help: "Settings") {
                    NotchPeekState.shared.isOpen = false
                    NotificationCenter.default.post(name: .buddyOpenMainWindow, object: nil)
                    NotificationCenter.default.post(name: .bbShowSettings, object: nil)
                }
            }
            .frame(height: 34)

            HStack(spacing: 8) {
                peekActionButton("Talk", systemImage: "mic.fill") {
                    NotchPeekState.shared.isOpen = false
                    companionManager.toggleClickToTalk()
                }
                peekActionButton("Chat", systemImage: "bubble.left.and.bubble.right.fill") {
                    NotchPeekState.shared.isOpen = false
                    NotificationCenter.default.post(name: .buddyOpenMainWindow, object: nil)
                    NotificationCenter.default.post(name: .bbShowChat, object: nil)
                }
                peekActionButton("New job", systemImage: "wand.and.stars") {
                    NotchPeekState.shared.isOpen = false
                    NotificationCenter.default.post(name: .buddyOpenMainWindow, object: nil)
                    NotificationCenter.default.post(name: .bbShowJob, object: nil)
                }
            }
            .frame(height: 34)

            if jobStore.jobs.isEmpty {
                Text("No jobs yet. Brains can research, write files and run routines for you.")
                    .font(.system(size: 11))
                    .foregroundColor(.white.opacity(0.5))
                    .frame(height: 30)
            } else {
                VStack(spacing: 4) {
                    ForEach(jobStore.jobs.prefix(3)) { job in
                        Button(action: {
                            NotchPeekState.shared.isOpen = false
                            NotificationCenter.default.post(name: .buddyOpenMainWindow, object: nil)
                            NotificationCenter.default.post(name: .bbShowJob, object: job.id)
                        }) {
                            HStack(spacing: 8) {
                                JobStatusDot(status: job.status)
                                Text(job.title)
                                    .font(BBFonts.font(size: 12, weight: job.isUnread && !job.isActive ? .bold : .medium))
                                    .foregroundColor(.white)
                                    .lineLimit(1)
                                Spacer(minLength: 4)
                                Text(job.isActive ? "working" : RelativeTimeFormatter.shortString(for: job.updatedAt))
                                    .font(.system(size: 10.5))
                                    .foregroundColor(.white.opacity(0.45))
                            }
                            .padding(.horizontal, 10)
                            .frame(height: 34)
                            .background(RoundedRectangle(cornerRadius: 10, style: .continuous).fill(Color.white.opacity(0.07)))
                            .contentShape(Rectangle())
                        }
                        .buttonStyle(.plain)
                    }
                }
            }
        }
    }

    private func peekActionButton(_ title: String, systemImage: String, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            HStack(spacing: 6) {
                Image(systemName: systemImage).font(.system(size: 11, weight: .bold))
                Text(title).font(.system(size: 12, weight: .semibold))
            }
            .foregroundColor(.white)
            .frame(maxWidth: .infinity)
            .frame(height: 32)
            .background(RoundedRectangle(cornerRadius: 10, style: .continuous).fill(Color.white.opacity(0.13)))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
    }

    private func peekIconButton(_ systemImage: String, help: String, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Image(systemName: systemImage)
                .font(.system(size: 12, weight: .semibold))
                .foregroundColor(.white.opacity(0.7))
                .frame(width: 28, height: 28)
                .background(Circle().fill(Color.white.opacity(0.1)))
        }
        .buttonStyle(.plain)
        .help(help)
    }
}

private struct IslandStopButton: View {
    let action: () -> Void
    @State private var isHovered = false

    var body: some View {
        Button(action: action) {
            HStack(spacing: 4) {
                Image(systemName: "stop.fill")
                    .font(.system(size: 8, weight: .bold))
                Text("Stop")
                    .font(.system(size: 11, weight: .semibold))
            }
            .foregroundColor(.white)
            .padding(.horizontal, 9)
            .frame(height: 22)
            .background(Capsule().fill(Color.white.opacity(isHovered ? 0.3 : 0.18)))
            .contentShape(Capsule())
        }
        .buttonStyle(.plain)
        .onHover { isHovered = $0 }
        .help("Stop Brains (or press Esc)")
    }
}

private struct IslandWaveformView: View {
    let audioLevel: CGFloat

    var body: some View {
        TimelineView(.animation(minimumInterval: 1.0 / 20.0)) { timeline in
            let time = timeline.date.timeIntervalSinceReferenceDate
            HStack(spacing: 2) {
                ForEach(0..<7, id: \.self) { barIndex in
                    let wobble = abs(sin(time * 9 + Double(barIndex) * 0.8))
                    Capsule()
                        .fill(LinearGradient(colors: [BuddyMascotPalette.bodyTop, BuddyMascotPalette.bodyBottom], startPoint: .top, endPoint: .bottom))
                        .frame(width: 2.5, height: 3 + min(1, audioLevel * 3) * 13 * wobble)
                }
            }
            .frame(height: 16)
        }
    }
}

/// Flat top (flush with the screen edge) with softly rounded bottom corners,
/// and small inward curves at the top so it melts into the menu bar like a notch.
private struct NotchShape: Shape {
    func path(in rect: CGRect) -> Path {
        let topCurveRadius: CGFloat = 8
        let bottomCornerRadius: CGFloat = 16
        var path = Path()
        path.move(to: CGPoint(x: rect.minX, y: rect.minY))
        path.addQuadCurve(to: CGPoint(x: rect.minX + topCurveRadius, y: rect.minY + topCurveRadius),
                          control: CGPoint(x: rect.minX + topCurveRadius, y: rect.minY))
        path.addLine(to: CGPoint(x: rect.minX + topCurveRadius, y: rect.maxY - bottomCornerRadius))
        path.addQuadCurve(to: CGPoint(x: rect.minX + topCurveRadius + bottomCornerRadius, y: rect.maxY),
                          control: CGPoint(x: rect.minX + topCurveRadius, y: rect.maxY))
        path.addLine(to: CGPoint(x: rect.maxX - topCurveRadius - bottomCornerRadius, y: rect.maxY))
        path.addQuadCurve(to: CGPoint(x: rect.maxX - topCurveRadius, y: rect.maxY - bottomCornerRadius),
                          control: CGPoint(x: rect.maxX - topCurveRadius, y: rect.maxY))
        path.addLine(to: CGPoint(x: rect.maxX - topCurveRadius, y: rect.minY + topCurveRadius))
        path.addQuadCurve(to: CGPoint(x: rect.maxX, y: rect.minY),
                          control: CGPoint(x: rect.maxX - topCurveRadius, y: rect.minY))
        path.closeSubpath()
        return path
    }
}
