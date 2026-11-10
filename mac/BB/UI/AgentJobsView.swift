//
//  AgentJobsView.swift
//  BB
//
//  The Agent side of BB's main window: give BB a job, watch its steps live,
//  read the result, open the files it saved, follow up, and manage routines.
//

import AppKit
import SwiftUI
import UniformTypeIdentifiers

struct AgentJobsView: View {
    @ObservedObject var companionManager: CompanionManager
    @ObservedObject private var jobStore = BBJobStore.shared
    @ObservedObject private var conversationStore = ConversationStore.shared

    var body: some View {
        HStack(spacing: 0) {
            JobListColumn(jobStore: jobStore)
                .frame(width: 280)
            Rectangle().fill(BuddyWindowPalette.hairline).frame(width: 1)
            Group {
                if let selectedJobID = jobStore.selectedJobID, let job = jobStore.job(id: selectedJobID) {
                    JobDetailView(job: job)
                        .id(job.id)
                } else {
                    NewJobView(agent: conversationStore.activeAgent)
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
        }
        .padding(.top, 44)
        .onReceive(NotificationCenter.default.publisher(for: .bbShowJob)) { notification in
            if let jobID = notification.object as? UUID { jobStore.selectedJobID = jobID }
        }
    }
}

// MARK: - Job list

private struct JobListColumn: View {
    @ObservedObject var jobStore: BBJobStore

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            Button(action: { jobStore.selectedJobID = nil }) {
                HStack(spacing: 8) {
                    Image(systemName: "plus").font(.system(size: 12, weight: .bold))
                    Text("New job").font(.system(size: 13, weight: .semibold))
                    Spacer()
                }
                .foregroundColor(BuddyWindowPalette.buttonLabel)
                .padding(.horizontal, 14)
                .frame(height: 36)
                .background(RoundedRectangle(cornerRadius: 12, style: .continuous).fill(BuddyWindowPalette.pillBottom))
            }
            .buttonStyle(.plain)
            .pointerCursor()
            .padding(.horizontal, 12)
            .padding(.bottom, 10)

            ScrollView {
                LazyVStack(alignment: .leading, spacing: 2) {
                    if !jobStore.routines.isEmpty {
                        SectionLabel(text: "Routines")
                        ForEach(jobStore.routines) { routine in
                            RoutineRow(routine: routine, jobStore: jobStore)
                        }
                    }
                    SectionLabel(text: jobStore.jobs.isEmpty ? "No jobs yet" : "Jobs")
                    ForEach(jobStore.jobs) { job in
                        JobRow(job: job, isSelected: jobStore.selectedJobID == job.id) {
                            jobStore.selectedJobID = job.id
                            jobStore.markRead(job.id)
                        }
                    }
                }
                .padding(.horizontal, 8)
            }

            if jobStore.jobs.contains(where: { !$0.isActive }) {
                Button("Clear finished jobs") { jobStore.clearFinishedJobs() }
                    .buttonStyle(.plain)
                    .font(.system(size: 11, weight: .medium))
                    .foregroundColor(BuddyWindowPalette.textTertiary)
                    .pointerCursor()
                    .padding(12)
            }
        }
    }
}

private struct SectionLabel: View {
    let text: String
    var body: some View {
        Text(text.uppercased())
            .font(.system(size: 10, weight: .bold))
            .tracking(0.6)
            .foregroundColor(BuddyWindowPalette.textTertiary)
            .padding(.horizontal, 8)
            .padding(.top, 10)
            .padding(.bottom, 4)
    }
}

struct JobStatusDot: View {
    let status: BBJob.Status
    @Environment(\.bbAnimationsActive) private var animationsActive
    @State private var isPulsing = false

    var body: some View {
        Circle()
            .fill(color)
            .frame(width: 8, height: 8)
            .opacity(status == .running && isPulsing ? 0.35 : 1)
            .onAppear {
                guard status == .running, animationsActive else { return }
                withAnimation(.easeInOut(duration: 0.8).repeatForever(autoreverses: true)) { isPulsing = true }
            }
    }

    private var color: Color {
        switch status {
        case .queued: return BuddyWindowPalette.textTertiary
        case .running: return Color(hex: "#FFB224")
        case .done: return Color(hex: "#34D399")
        case .failed: return Color(hex: "#E5484D")
        case .cancelled: return BuddyWindowPalette.textTertiary
        }
    }
}

private struct JobRow: View {
    let job: BBJob
    let isSelected: Bool
    let action: () -> Void
    @State private var isHovered = false

    var body: some View {
        Button(action: action) {
            HStack(alignment: .top, spacing: 10) {
                BBAgentAvatarView(agent: job.agent, size: 26)
                VStack(alignment: .leading, spacing: 3) {
                    HStack(spacing: 6) {
                        Text(job.title)
                            .font(BBFonts.font(size: 13, weight: job.isUnread && !job.isActive ? .bold : .medium))
                            .foregroundColor(BuddyWindowPalette.textPrimary)
                            .lineLimit(1)
                        Spacer(minLength: 2)
                        JobStatusDot(status: job.status)
                    }
                    Text(subtitle)
                        .font(.system(size: 11))
                        .foregroundColor(BuddyWindowPalette.textTertiary)
                        .lineLimit(1)
                }
            }
            .padding(.horizontal, 8)
            .padding(.vertical, 8)
            .background(RoundedRectangle(cornerRadius: 10, style: .continuous).fill(isSelected ? BuddyWindowPalette.rowSelected : (isHovered ? BuddyWindowPalette.rowHover : Color.clear)))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .pointerCursor()
        .onHover { isHovered = $0 }
    }

    private var subtitle: String {
        switch job.status {
        case .queued: return "Waiting…"
        case .running: return job.steps.last?.text ?? "Starting…"
        case .done: return (job.createdFiles.isEmpty ? "" : "\(job.createdFiles.count) file\(job.createdFiles.count == 1 ? "" : "s") · ") + RelativeTimeFormatter.shortString(for: job.updatedAt)
        case .failed: return "Couldn't finish · " + RelativeTimeFormatter.shortString(for: job.updatedAt)
        case .cancelled: return "Stopped · " + RelativeTimeFormatter.shortString(for: job.updatedAt)
        }
    }
}

private struct RoutineRow: View {
    let routine: BBRoutine
    let jobStore: BBJobStore

    var body: some View {
        HStack(spacing: 10) {
            Image(systemName: "repeat")
                .font(.system(size: 11, weight: .bold))
                .foregroundColor(BuddyWindowPalette.textSecondary)
                .frame(width: 26, height: 26)
                .background(Circle().fill(BuddyWindowPalette.subtleFill))
            VStack(alignment: .leading, spacing: 2) {
                Text(routine.title).font(.system(size: 13, weight: .medium)).foregroundColor(BuddyWindowPalette.textPrimary).lineLimit(1)
                Text(routine.isPaused ? "Paused" : routine.scheduleText).font(.system(size: 11)).foregroundColor(BuddyWindowPalette.textTertiary).lineLimit(1)
            }
            Spacer(minLength: 2)
            Menu {
                Button(routine.isPaused ? "Resume" : "Pause") { jobStore.setRoutinePaused(routine.id, !routine.isPaused) }
                Button("Run now") { NotificationCenter.default.post(name: .bbRoutineDue, object: routine) }
                Divider()
                Button("Delete", role: .destructive) { jobStore.deleteRoutine(routine.id) }
            } label: {
                Image(systemName: "ellipsis").font(.system(size: 12, weight: .bold)).foregroundColor(BuddyWindowPalette.textTertiary)
            }
            .menuStyle(.borderlessButton)
            .menuIndicator(.hidden)
            .frame(width: 22)
        }
        .padding(.horizontal, 8)
        .padding(.vertical, 6)
    }
}

// MARK: - New job

private struct NewJobView: View {
    let agent: BBAgent
    @State private var draftText = ""
    @State private var composerHeight: CGFloat = BBComposerTextEditor.minimumHeight
    @State private var attachedFileURLs: [URL] = []

    private let examples: [(icon: String, text: String)] = [
        ("magnifyingglass", "Research the top 5 AI screen assistants and compare their prices in a table"),
        ("doc.text", "Write a one-page launch plan for Brains and save it as a file"),
        ("sun.max", "Every morning at 8:30, brief me on the weather in Tehran and the top tech news"),
        ("globe", "یه برنامه سفر سه روزه برای اصفهان بنویس و ذخیره‌ش کن"),
    ]

    var body: some View {
        ScrollView {
            VStack(spacing: 0) {
                BuddyMascotView(size: 90, mood: .idle, showsPointer: false)
                    .frame(width: 140, height: 130)
                    .padding(.top, 24)
                Text("Give \(agent.displayName) a job")
                    .font(.system(size: 26, weight: .bold))
                    .foregroundColor(BuddyWindowPalette.textPrimary)
                    .padding(.top, 6)
                Text("It works in the background: searches the web, reads pages and your files, writes reports and tables, and sets up routines. You'll get a ping when it's done.")
                    .font(.system(size: 13))
                    .foregroundColor(BuddyWindowPalette.textSecondary)
                    .multilineTextAlignment(.center)
                    .frame(maxWidth: 480)
                    .padding(.top, 6)

                composer
                    .frame(maxWidth: 620)
                    .padding(.top, 22)

                Text("Tip: hold ⌃⌥ and say “Brains agent, …” to start a job by voice.")
                    .font(.system(size: 11))
                    .foregroundColor(BuddyWindowPalette.textTertiary)
                    .padding(.top, 8)

                VStack(spacing: 8) {
                    ForEach(examples, id: \.text) { example in
                        Button(action: { draftText = example.text }) {
                            HStack(spacing: 10) {
                                Image(systemName: example.icon)
                                    .font(.system(size: 12, weight: .semibold))
                                    .foregroundColor(BuddyWindowPalette.textSecondary)
                                    .frame(width: 18)
                                Text(example.text)
                                    .font(BBFonts.font(size: 13))
                                    .foregroundColor(BuddyWindowPalette.textPrimary)
                                    .multilineTextAlignment(.leading)
                                Spacer()
                            }
                            .padding(.horizontal, 14)
                            .padding(.vertical, 10)
                            .background(RoundedRectangle(cornerRadius: 12, style: .continuous).fill(BuddyWindowPalette.subtleFill))
                        }
                        .buttonStyle(.plain)
                        .pointerCursor()
                    }
                }
                .frame(maxWidth: 620)
                .padding(.top, 22)
                .padding(.bottom, 30)
            }
            .padding(.horizontal, 28)
            .frame(maxWidth: .infinity)
        }
    }

    private var composer: some View {
        VStack(alignment: .leading, spacing: 8) {
            if !attachedFileURLs.isEmpty {
                ScrollView(.horizontal, showsIndicators: false) {
                    HStack(spacing: 6) {
                        ForEach(attachedFileURLs, id: \.self) { fileURL in
                            HStack(spacing: 4) {
                                Image(systemName: "doc").font(.system(size: 10, weight: .semibold))
                                Text(fileURL.lastPathComponent).font(.system(size: 11, weight: .medium)).lineLimit(1)
                                Button(action: { attachedFileURLs.removeAll { $0 == fileURL } }) {
                                    Image(systemName: "xmark").font(.system(size: 8, weight: .bold))
                                }
                                .buttonStyle(.plain)
                            }
                            .foregroundColor(BuddyWindowPalette.textSecondary)
                            .padding(.horizontal, 8)
                            .frame(height: 22)
                            .background(Capsule().fill(BuddyWindowPalette.subtleFill))
                        }
                    }
                }
            }
            HStack(alignment: .bottom, spacing: 8) {
                Button(action: pickFiles) {
                    Image(systemName: "paperclip")
                        .font(.system(size: 13, weight: .semibold))
                        .foregroundColor(BuddyWindowPalette.textSecondary)
                        .frame(width: 30, height: 30)
                }
                .buttonStyle(.plain)
                .pointerCursor()
                .help("Attach files (PDF, text, Word, CSV…)")

                ZStack(alignment: .topLeading) {
                    if draftText.isEmpty {
                        Text("Describe the job… · کاری که باید انجام بشه رو بنویس")
                            .font(BBFonts.font(size: 14))
                            .foregroundColor(BuddyWindowPalette.textTertiary)
                            .padding(.leading, 4)
                            .padding(.top, 2)
                            .allowsHitTesting(false)
                    }
                    BBComposerTextEditor(text: $draftText, measuredHeight: $composerHeight, onSubmit: start)
                        .frame(height: composerHeight)
                }
                .padding(.bottom, 4)

                Button(action: start) {
                    HStack(spacing: 5) {
                        Image(systemName: "wand.and.stars").font(.system(size: 11, weight: .bold))
                        Text("Start").font(.system(size: 13, weight: .semibold))
                    }
                    .foregroundColor(BuddyWindowPalette.buttonLabel)
                    .padding(.horizontal, 12)
                    .frame(height: 30)
                    .background(Capsule().fill(isDraftEmpty ? BuddyWindowPalette.subtleFillStrong : BuddyWindowPalette.pillBottom))
                }
                .buttonStyle(.plain)
                .pointerCursor()
                .disabled(isDraftEmpty)
            }
        }
        .padding(.leading, 8)
        .padding(.trailing, 8)
        .padding(.vertical, 8)
        .background(RoundedRectangle(cornerRadius: 18, style: .continuous).fill(BuddyWindowPalette.cardBackground))
        .overlay(RoundedRectangle(cornerRadius: 18, style: .continuous).stroke(BuddyWindowPalette.hairline, lineWidth: 1))
        .onDrop(of: [.fileURL], isTargeted: nil) { providers in
            for provider in providers {
                _ = provider.loadObject(ofClass: URL.self) { url, _ in
                    guard let url else { return }
                    DispatchQueue.main.async { if !attachedFileURLs.contains(url) { attachedFileURLs.append(url) } }
                }
            }
            return true
        }
    }

    private var isDraftEmpty: Bool { draftText.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty }

    private func pickFiles() {
        let openPanel = NSOpenPanel()
        openPanel.allowsMultipleSelection = true
        openPanel.canChooseDirectories = false
        openPanel.prompt = "Attach"
        if openPanel.runModal() == .OK {
            for url in openPanel.urls where !attachedFileURLs.contains(url) { attachedFileURLs.append(url) }
        }
    }

    private func start() {
        guard !isDraftEmpty else { return }
        let jobID = BBJobRunner.shared.startJob(prompt: draftText.trimmingCharacters(in: .whitespacesAndNewlines), agent: agent, attachedFiles: attachedFileURLs)
        draftText = ""
        attachedFileURLs = []
        BBJobStore.shared.selectedJobID = jobID
    }
}

// MARK: - Job detail

private struct JobDetailView: View {
    let job: BBJob
    @ObservedObject private var jobRunner = BBJobRunner.shared
    @State private var followUpText = ""
    @State private var followUpHeight: CGFloat = BBComposerTextEditor.minimumHeight
    @State private var showsAllSteps = false

    var body: some View {
        VStack(spacing: 0) {
            header
            Rectangle().fill(BuddyWindowPalette.hairline).frame(height: 1)
            ScrollView {
                VStack(alignment: .leading, spacing: 18) {
                    Text(job.prompt)
                        .font(BBFonts.font(size: 14))
                        .foregroundColor(BuddyWindowPalette.userBubbleText)
                        .textSelection(.enabled)
                        .padding(.horizontal, 14)
                        .padding(.vertical, 10)
                        .background(RoundedRectangle(cornerRadius: 16, style: .continuous).fill(BuddyWindowPalette.userBubble))
                        .frame(maxWidth: .infinity, alignment: .trailing)

                    stepsCard

                    if !job.result.isEmpty && !job.isActive {
                        JobMarkdownView(markdown: job.result)
                    } else if job.isActive, let liveAnswer = jobRunner.liveAnswers[job.id], !liveAnswer.isEmpty {
                        // The answer as it's being written.
                        JobMarkdownView(markdown: liveAnswer)
                    }

                    if !job.createdFiles.isEmpty {
                        filesCard
                    }
                }
                .padding(24)
                .frame(maxWidth: 760)
                .frame(maxWidth: .infinity)
            }
            if !job.isActive {
                followUpComposer
                    .frame(maxWidth: 760)
                    .padding(.horizontal, 24)
                    .padding(.bottom, 16)
            }
        }
    }

    private var header: some View {
        HStack(spacing: 10) {
            BBAgentAvatarView(agent: job.agent, size: 30)
            VStack(alignment: .leading, spacing: 2) {
                Text(job.title).font(BBFonts.font(size: 15, weight: .semibold)).foregroundColor(BuddyWindowPalette.textPrimary).lineLimit(1)
                HStack(spacing: 6) {
                    JobStatusDot(status: job.status)
                    Text(statusText).font(.system(size: 11)).foregroundColor(BuddyWindowPalette.textTertiary)
                }
            }
            Spacer()
            if job.isActive {
                headerButton("Stop", systemImage: "stop.fill") { BBJobRunner.shared.cancel(job.id) }
            } else {
                if job.status != .done {
                    headerButton("Retry", systemImage: "arrow.clockwise") { BBJobRunner.shared.retry(job.id) }
                }
                headerButton("Copy", systemImage: "doc.on.doc") {
                    NSPasteboard.general.clearContents()
                    NSPasteboard.general.setString(job.result, forType: .string)
                }
                headerButton("Delete", systemImage: "trash") { BBJobStore.shared.deleteJob(job.id) }
            }
        }
        .padding(.horizontal, 20)
        .padding(.vertical, 12)
    }

    private func headerButton(_ title: String, systemImage: String, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Label(title, systemImage: systemImage)
                .font(.system(size: 12, weight: .semibold))
                .foregroundColor(BuddyWindowPalette.textSecondary)
                .padding(.horizontal, 10)
                .frame(height: 28)
                .background(Capsule().fill(BuddyWindowPalette.subtleFill))
        }
        .buttonStyle(.plain)
        .pointerCursor()
    }

    private var statusText: String {
        switch job.status {
        case .queued: return "Waiting for a free slot…"
        case .running: return "Working… \(job.steps.filter { $0.kind == .tool }.count) steps so far"
        case .done: return "Done · " + RelativeTimeFormatter.shortString(for: job.updatedAt)
        case .failed: return "Couldn't finish"
        case .cancelled: return "Stopped"
        }
    }

    private var visibleSteps: [BBJobStep] {
        let steps = job.steps.filter { $0.kind != .result }
        return showsAllSteps || job.isActive || steps.count <= 6 ? steps : Array(steps.suffix(6))
    }

    private var stepsCard: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack {
                Text(job.isActive ? "Working on it" : "What Brains did")
                    .font(.system(size: 12, weight: .bold))
                    .foregroundColor(BuddyWindowPalette.textSecondary)
                Spacer()
                if !job.isActive && job.steps.count > 7 {
                    Button(showsAllSteps ? "Show less" : "Show all \(job.steps.count) steps") { showsAllSteps.toggle() }
                        .buttonStyle(.plain)
                        .font(.system(size: 11, weight: .medium))
                        .foregroundColor(BuddyWindowPalette.textTertiary)
                        .pointerCursor()
                }
            }
            if visibleSteps.isEmpty {
                HStack(spacing: 8) {
                    ProgressView().controlSize(.small)
                    Text("Planning…").font(.system(size: 12)).foregroundColor(BuddyWindowPalette.textSecondary)
                }
            }
            ForEach(visibleSteps) { step in
                HStack(alignment: .top, spacing: 8) {
                    Image(systemName: icon(for: step))
                        .font(.system(size: 10, weight: .bold))
                        .foregroundColor(step.kind == .error ? Color(hex: "#E5484D") : BuddyWindowPalette.textTertiary)
                        .frame(width: 14, height: 16)
                    Text(step.text)
                        .font(BBFonts.font(size: 12))
                        .foregroundColor(step.kind == .thought ? BuddyWindowPalette.textSecondary : BuddyWindowPalette.textPrimary)
                        .italic(step.kind == .thought)
                        .textSelection(.enabled)
                }
            }
            if job.status == .running, !visibleSteps.isEmpty {
                HStack(spacing: 8) {
                    ProgressView().controlSize(.small)
                    Text("Thinking…").font(.system(size: 12)).foregroundColor(BuddyWindowPalette.textTertiary)
                }
            }
        }
        .padding(14)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(RoundedRectangle(cornerRadius: 14, style: .continuous).fill(BuddyWindowPalette.subtleFill))
    }

    private func icon(for step: BBJobStep) -> String {
        switch step.kind {
        case .thought: return "text.bubble"
        case .tool:
            if step.text.hasPrefix("Searching") { return "magnifyingglass" }
            if step.text.hasPrefix("Reading") { return "doc.text.magnifyingglass" }
            if step.text.hasPrefix("Saving") { return "square.and.arrow.down" }
            if step.text.hasPrefix("Checking the weather") { return "cloud.sun" }
            if step.text.hasPrefix("Remembering") { return "brain" }
            if step.text.hasPrefix("Setting up the routine") { return "repeat" }
            return "bolt"
        case .result: return "checkmark"
        case .error: return "exclamationmark.triangle.fill"
        }
    }

    private var filesCard: some View {
        VStack(alignment: .leading, spacing: 8) {
            Text("Files").font(.system(size: 12, weight: .bold)).foregroundColor(BuddyWindowPalette.textSecondary)
            ForEach(job.createdFiles, id: \.self) { filePath in
                HStack(spacing: 10) {
                    Image(nsImage: NSWorkspace.shared.icon(forFile: filePath))
                        .resizable()
                        .frame(width: 26, height: 26)
                    Text((filePath as NSString).lastPathComponent)
                        .font(.system(size: 13, weight: .medium))
                        .foregroundColor(BuddyWindowPalette.textPrimary)
                        .lineLimit(1)
                    Spacer()
                    Button("Open") { NSWorkspace.shared.open(URL(fileURLWithPath: filePath)) }
                        .buttonStyle(.plain).font(.system(size: 12, weight: .semibold)).foregroundColor(BuddyWindowPalette.accentText).pointerCursor()
                    Button("Show in Finder") { NSWorkspace.shared.activateFileViewerSelecting([URL(fileURLWithPath: filePath)]) }
                        .buttonStyle(.plain).font(.system(size: 12, weight: .medium)).foregroundColor(BuddyWindowPalette.textTertiary).pointerCursor()
                }
                .padding(.horizontal, 12)
                .padding(.vertical, 8)
                .background(RoundedRectangle(cornerRadius: 12, style: .continuous).fill(BuddyWindowPalette.cardBackground))
                .overlay(RoundedRectangle(cornerRadius: 12, style: .continuous).stroke(BuddyWindowPalette.hairline, lineWidth: 1))
            }
        }
    }

    private var followUpComposer: some View {
        HStack(alignment: .bottom, spacing: 10) {
            ZStack(alignment: .topLeading) {
                if followUpText.isEmpty {
                    Text("Follow up on this job…")
                        .font(BBFonts.font(size: 14))
                        .foregroundColor(BuddyWindowPalette.textTertiary)
                        .padding(.leading, 4)
                        .padding(.top, 2)
                        .allowsHitTesting(false)
                }
                BBComposerTextEditor(text: $followUpText, measuredHeight: $followUpHeight, onSubmit: sendFollowUp)
                    .frame(height: followUpHeight)
            }
            .padding(.bottom, 4)
            Button(action: sendFollowUp) {
                Image(systemName: "arrow.up")
                    .font(.system(size: 13, weight: .bold))
                    .foregroundColor(BuddyWindowPalette.buttonLabel)
                    .frame(width: 30, height: 30)
                    .background(Circle().fill(followUpText.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty ? BuddyWindowPalette.subtleFillStrong : BuddyWindowPalette.pillBottom))
            }
            .buttonStyle(.plain)
            .pointerCursor()
        }
        .padding(.leading, 16)
        .padding(.trailing, 8)
        .padding(.vertical, 8)
        .background(RoundedRectangle(cornerRadius: 18, style: .continuous).fill(BuddyWindowPalette.cardBackground))
        .overlay(RoundedRectangle(cornerRadius: 18, style: .continuous).stroke(BuddyWindowPalette.hairline, lineWidth: 1))
    }

    private func sendFollowUp() {
        let text = followUpText
        followUpText = ""
        BBJobRunner.shared.sendFollowUp(text, to: job.id)
    }
}

// MARK: - Markdown

/// Renders a job's Markdown answer: headings, bullets, numbered lists,
/// tables (as monospaced blocks), code blocks and inline links/bold.
struct JobMarkdownView: View {
    let markdown: String

    private enum Block: Hashable {
        case heading(String, level: Int)
        case bullet(String)
        case numbered(String, number: String)
        case paragraph(String)
        case code(String)
        case table(String)
    }

    private var blocks: [Block] {
        var result: [Block] = []
        let parts = markdown.components(separatedBy: "```")
        for (index, part) in parts.enumerated() {
            if index % 2 == 1 {
                var codeLines = part.components(separatedBy: "\n")
                if let firstLine = codeLines.first, !firstLine.contains(" "), codeLines.count > 1 { codeLines.removeFirst() }
                result.append(.code(codeLines.joined(separator: "\n").trimmingCharacters(in: .newlines)))
                continue
            }
            var tableLines: [String] = []
            func flushTable() {
                if !tableLines.isEmpty { result.append(.table(tableLines.joined(separator: "\n"))); tableLines = [] }
            }
            for rawLine in part.components(separatedBy: "\n") {
                let line = rawLine.trimmingCharacters(in: .whitespaces)
                if line.hasPrefix("|") {
                    if line.range(of: #"^\|[\s:|-]+\|$"#, options: .regularExpression) == nil { tableLines.append(line) }
                    continue
                }
                flushTable()
                guard !line.isEmpty, line != "---", line != "***" else { continue }
                if let headingMatch = line.range(of: #"^#{1,6}\s+"#, options: .regularExpression) {
                    let level = line[headingMatch].filter { $0 == "#" }.count
                    result.append(.heading(String(line[headingMatch.upperBound...]), level: level))
                } else if line.hasPrefix("- ") || line.hasPrefix("* ") || line.hasPrefix("• ") {
                    result.append(.bullet(String(line.dropFirst(2))))
                } else if let numberMatch = line.range(of: #"^\d+[.)]\s+"#, options: .regularExpression) {
                    result.append(.numbered(String(line[numberMatch.upperBound...]), number: String(line[numberMatch].filter(\.isNumber))))
                } else {
                    result.append(.paragraph(line))
                }
            }
            flushTable()
        }
        return result
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 7) {
            ForEach(Array(blocks.enumerated()), id: \.offset) { _, block in
                switch block {
                case .heading(let text, let level):
                    Text(Self.inline(text))
                        .font(BBFonts.font(size: level <= 1 ? 19 : (level == 2 ? 16 : 14), weight: .bold))
                        .foregroundColor(BuddyWindowPalette.textPrimary)
                        .padding(.top, 6)
                case .bullet(let text):
                    HStack(alignment: .firstTextBaseline, spacing: 8) {
                        Text("•").foregroundColor(BuddyWindowPalette.textTertiary)
                        Text(Self.inline(text)).font(BBFonts.font(size: 14)).foregroundColor(BuddyWindowPalette.textPrimary)
                    }
                case .numbered(let text, let number):
                    HStack(alignment: .firstTextBaseline, spacing: 8) {
                        Text("\(number).").font(.system(size: 13, weight: .semibold)).foregroundColor(BuddyWindowPalette.textTertiary)
                        Text(Self.inline(text)).font(BBFonts.font(size: 14)).foregroundColor(BuddyWindowPalette.textPrimary)
                    }
                case .paragraph(let text):
                    Text(Self.inline(text)).font(BBFonts.font(size: 14)).lineSpacing(3).foregroundColor(BuddyWindowPalette.textPrimary)
                case .code(let code):
                    CodeBlockView(code: code)
                case .table(let table):
                    MarkdownTableView(rows: Self.tableRows(table))
                }
            }
        }
        .textSelection(.enabled)
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    fileprivate static func inline(_ text: String) -> AttributedString {
        (try? AttributedString(markdown: text, options: .init(interpretedSyntax: .inlineOnlyPreservingWhitespace))) ?? AttributedString(text)
    }

    private static func tableRows(_ table: String) -> [[String]] {
        table.split(separator: "\n").map { line in
            line.trimmingCharacters(in: .whitespaces)
                .trimmingCharacters(in: CharacterSet(charactersIn: "|"))
                .components(separatedBy: "|")
                .map { $0.trimmingCharacters(in: .whitespaces) }
        }
    }
}

/// A Markdown table drawn as a real grid; the first row is the header.
private struct MarkdownTableView: View {
    let rows: [[String]]

    var body: some View {
        let columnCount = rows.map(\.count).max() ?? 0
        ScrollView(.horizontal, showsIndicators: false) {
            Grid(alignment: .leading, horizontalSpacing: 0, verticalSpacing: 0) {
                ForEach(Array(rows.enumerated()), id: \.offset) { rowIndex, row in
                    GridRow {
                        ForEach(0..<columnCount, id: \.self) { columnIndex in
                            Text(JobMarkdownView.inline(columnIndex < row.count ? row[columnIndex] : ""))
                                .font(BBFonts.font(size: 13, weight: rowIndex == 0 ? .semibold : .regular))
                                .foregroundColor(BuddyWindowPalette.textPrimary)
                                .padding(.horizontal, 12)
                                .padding(.vertical, 8)
                                .frame(minWidth: 70, alignment: .leading)
                        }
                    }
                    .background(rowIndex == 0 ? BuddyWindowPalette.subtleFillStrong : (rowIndex % 2 == 0 ? BuddyWindowPalette.subtleFill : Color.clear))
                }
            }
        }
        .clipShape(RoundedRectangle(cornerRadius: 10, style: .continuous))
        .overlay(RoundedRectangle(cornerRadius: 10, style: .continuous).stroke(BuddyWindowPalette.hairline, lineWidth: 1))
    }
}
