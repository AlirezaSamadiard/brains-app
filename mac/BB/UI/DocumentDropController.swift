//
//  DocumentDropController.swift
//  BB
//
//  Drop a file on Brains. Start dragging any file and a drop zone opens under
//  the notch; let go over it and Brains reads the file (with a real progress
//  bar), then asks what to do with it: ask about it, summarize it, solve it
//  (exams and worksheets), fill it in, or email it. Answers stream right in the
//  panel. Nothing runs while no file is being dragged.
//

import AppKit
import Combine
import SwiftUI

@MainActor
final class DocumentDropSession: ObservableObject {
    enum Stage: Equatable {
        case hidden
        case waiting(isOver: Bool)
        case reading(name: String, progress: Double)
        case ready
        case asking
        case answering
        case working(String)
        case finished(String)
        case failed(String)
    }

    @Published var stage: Stage = .hidden
    @Published var fileURL: URL?
    @Published var documentText = ""
    @Published var question = ""
    @Published var answer = ""
    @Published var outputURL: URL?
    var isPersian: Bool { SpokenLanguage.prefersPersianUI }

    var fileName: String { fileURL?.lastPathComponent ?? "" }
    /// Numbered questions and question words: an exam or a worksheet.
    var looksLikeExam: Bool {
        let numbered = documentText.components(separatedBy: "\n").filter { $0.trimmingCharacters(in: .whitespaces).range(of: #"^(\(?\d{1,2}[.)]|[۰-۹]{1,2}[.)-]|q\d|question\s*\d|سوال\s*\d)"#, options: [.regularExpression, .caseInsensitive]) != nil }.count
        return numbered >= 2 || documentText.lowercased().range(of: #"\b(exam|quiz|test|worksheet|homework|points|marks)\b|امتحان|آزمون|نمره|تمرین"#, options: .regularExpression) != nil
    }
    var canFill: Bool { fileURL.map(DocumentKit.canFill) ?? false }
}

private final class DropPanel: NSPanel {
    init() {
        super.init(contentRect: .zero, styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        isFloatingPanel = true
        isOpaque = false
        backgroundColor = .clear
        hasShadow = true
        level = .mainMenu + 4
        collectionBehavior = [.canJoinAllSpaces, .stationary, .fullScreenAuxiliary, .ignoresCycle]
        isMovable = false
        hidesOnDeactivate = false
    }

    // Can take typing for "Ask about it" without making Brains the active app.
    override var canBecomeKey: Bool { true }
    override var canBecomeMain: Bool { false }
}

/// Takes the dropped file.
private final class DropHostingView<Content: View>: NSHostingView<Content> {
    var onEntered: (() -> Void)?
    var onExited: (() -> Void)?
    var onDrop: ((URL) -> Void)?

    required init(rootView: Content) {
        super.init(rootView: rootView)
        registerForDraggedTypes([.fileURL])
    }

    @available(*, unavailable) required init?(coder: NSCoder) { fatalError() }
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }

    override func draggingEntered(_ sender: NSDraggingInfo) -> NSDragOperation {
        onEntered?()
        return .copy
    }

    override func draggingExited(_ sender: NSDraggingInfo?) { onExited?() }

    override func performDragOperation(_ sender: NSDraggingInfo) -> Bool {
        guard let url = (sender.draggingPasteboard.readObjects(forClasses: [NSURL.self], options: [.urlReadingFileURLsOnly: true]) as? [URL])?.first else { return false }
        onDrop?(url)
        return true
    }
}

@MainActor
final class DocumentDropController {
    static let width: CGFloat = 460
    private let panel = DropPanel()
    let session = DocumentDropSession()
    private var monitors: [Any] = []
    private var dragChangeCount = NSPasteboard(name: .drag).changeCount
    private var cancellables: Set<AnyCancellable> = []
    private var workTask: Task<Void, Never>?

    init() {
        let view = DropHostingView(rootView: DocumentDropView(session: session, actions: DocumentDropActions(
            ask: { [weak self] in self?.startAsking() },
            send: { [weak self] in self?.sendQuestion() },
            summarize: { [weak self] in self?.answer(self?.session.isPersian == true ? "این فایل رو کامل و دقیق خلاصه کن: نکته‌های اصلی، عددها و نتیجه‌ها." : "Summarize this file precisely: the key points, the numbers that matter, and the conclusions.") },
            solve: { [weak self] in self?.solve() },
            fill: { [weak self] in self?.fill() },
            email: { [weak self] in self?.email() },
            openOutput: { [weak self] in if let url = self?.session.outputURL { NSWorkspace.shared.open(url) } },
            revealOutput: { [weak self] in if let url = self?.session.outputURL { NSWorkspace.shared.activateFileViewerSelecting([url]) } },
            close: { [weak self] in self?.close() }
        )))
        view.onEntered = { [weak self] in if case .waiting = self?.session.stage { self?.session.stage = .waiting(isOver: true) } }
        view.onExited = { [weak self] in if case .waiting = self?.session.stage { self?.session.stage = .waiting(isOver: false) } }
        view.onDrop = { [weak self] url in self?.receive(url) }
        panel.contentView = view

        // Only a drag of files (watched cheaply through the drag pasteboard) opens the drop zone.
        monitors.append(NSEvent.addGlobalMonitorForEvents(matching: [.leftMouseDragged]) { [weak self] _ in
            Task { @MainActor in self?.dragMoved() }
        } as Any)
        monitors.append(NSEvent.addGlobalMonitorForEvents(matching: [.leftMouseUp]) { [weak self] _ in
            Task { @MainActor in self?.dragEnded() }
        } as Any)
        session.$stage.sink { [weak self] _ in DispatchQueue.main.async { self?.layout() } }.store(in: &cancellables)
        session.$answer.throttle(for: .milliseconds(200), scheduler: DispatchQueue.main, latest: true).sink { [weak self] _ in self?.layout() }.store(in: &cancellables)
    }

    // MARK: Dragging

    func dragMoved() {
        guard session.stage == .hidden || isIdleResult else { return }
        let pasteboard = NSPasteboard(name: .drag)
        guard pasteboard.changeCount != dragChangeCount else { return }
        dragChangeCount = pasteboard.changeCount
        guard pasteboard.canReadObject(forClasses: [NSURL.self], options: [.urlReadingFileURLsOnly: true]) else { return }
        session.stage = .waiting(isOver: false)
    }

    private var isIdleResult: Bool {
        switch session.stage {
        case .finished, .failed: return true
        default: return false
        }
    }

    private func dragEnded() {
        guard case .waiting = session.stage else { return }
        // A drop lands just after the mouse goes up.
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.35) { [weak self] in
            guard let self, case .waiting = self.session.stage else { return }
            self.session.stage = .hidden
        }
    }

    // MARK: Reading

    func receive(_ url: URL) {
        workTask?.cancel()
        session.fileURL = url
        session.documentText = ""
        session.answer = ""
        session.question = ""
        session.outputURL = nil
        session.stage = .reading(name: url.lastPathComponent, progress: 0.04)
        workTask = Task { [weak self] in
            let reading = Task.detached(priority: .userInitiated) { DocumentKit.read(url) }
            // The bar moves while the file is read and lands at the end.
            var progress = 0.04
            while !Task.isCancelled {
                try? await Task.sleep(nanoseconds: 60_000_000)
                if await Self.isDone(reading) { break }
                progress += (0.9 - progress) * 0.06
                self?.session.stage = .reading(name: url.lastPathComponent, progress: progress)
            }
            let text = await reading.value
            guard let self, !Task.isCancelled else { return }
            self.session.documentText = text
            self.session.stage = .reading(name: url.lastPathComponent, progress: 1)
            try? await Task.sleep(nanoseconds: 450_000_000)
            if text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty && DocumentKit.kind(of: url) != .image {
                self.session.stage = .failed(self.session.isPersian ? "متنی در این فایل پیدا نشد." : "Brains couldn't find any text in this file.")
            } else {
                self.session.stage = .ready
                await self.describeFigures(of: url)
            }
        }
    }

    /// A file that talks about a figure, diagram or graph: the model that can see describes
    /// them, so answers can use what the text alone doesn't say.
    private func describeFigures(of url: URL) async {
        guard DocumentKit.kind(of: url) == .pdf || DocumentKit.kind(of: url) == .image, let apiKey = APIKeyStore.unlockedValue(for: .zai) else { return }
        let mentionsFigure = session.documentText.lowercased().range(of: #"\b(shown|figure|fig\.|diagram|graph|chart|picture|image|table below|circuit)\b|شکل|نمودار|تصویر|جدول زیر"#, options: .regularExpression) != nil
        guard mentionsFigure || DocumentKit.kind(of: url) == .image else { return }
        let pages = await Task.detached(priority: .utility) { ExamSolver.readPages(url).prefix(8).enumerated().map { ($0.offset + 1, $0.element.jpeg) } }.value
        for (number, jpeg) in pages {
            guard let jpeg, !Task.isCancelled else { continue }
            let reply = await ExamSolver.ask(model: "glm-4.6v-flash", messages: [["role": "user", "content": [
                ["type": "image_url", "image_url": ["url": "data:image/jpeg;base64,\(jpeg.base64EncodedString())"]],
                ["type": "text", "text": "describe every figure, diagram, graph, chart, table and picture on this page precisely: what it shows, every label, number, length, angle, axis and value on it, and where things are. if there are none, reply NONE. no other text."]
            ]]], apiKey: apiKey, maxTokens: 2000, thinks: false, timeout: 90, attempts: 3)
            guard let reply, !reply.uppercased().hasPrefix("NONE"), !Task.isCancelled else { continue }
            session.documentText += "\n\n[figures on page \(number), as seen in the picture of the page: \(reply)]"
        }
    }

    private static func isDone(_ task: Task<String, Never>) async -> Bool {
        await withTaskGroup(of: Bool.self) { group in
            group.addTask { _ = await task.value; return true }
            group.addTask { try? await Task.sleep(nanoseconds: 1_000_000); return false }
            let first = await group.next() ?? false
            group.cancelAll()
            return first
        }
    }

    // MARK: Actions

    private func startAsking() {
        session.stage = .asking
        panel.makeKey()
    }

    private func sendQuestion() {
        let question = session.question.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !question.isEmpty else { return }
        answer(question)
    }

    /// Streams an expert answer about the file into the panel.
    func answer(_ question: String) {
        guard let apiKey = APIKeyStore.unlockedValue(for: .zai) else { return }
        session.question = question
        session.answer = ""
        session.stage = .answering
        let documentText = session.documentText, fileName = session.fileName
        let isPersian = SpokenLanguage.detect(in: question) == .persian
        workTask?.cancel()
        workTask = Task { [weak self] in
            let system = DocumentAnswerer.systemPrompt + (isPersian ? "\n\nanswer in natural persian." : "\n\nanswer in the language of the question.")
            let user = "the file \"\(fileName)\":\n\(documentText.prefix(90000))\n\nthe question: \(question)"
            await DocumentAnswerer.stream(system: system, user: user, apiKey: apiKey) { text in
                guard let self, !Task.isCancelled else { return }
                self.session.answer = LatexText.plain(BBPrivacy.guarded(text, against: system, isPersian: isPersian))
            }
            guard let self, !Task.isCancelled else { return }
            if self.session.answer.isEmpty { self.session.stage = .failed(isPersian ? "الان جواب نیومد؛ دوباره امتحان کن." : "No answer came back. Try again in a moment.") }
        }
    }

    private func solve() {
        guard let url = session.fileURL else { return }
        let prompt = session.isPersian ? "این امتحان رو کامل حل کن" : "Solve this exam completely"
        let jobID = BBJobRunner.shared.startJob(prompt: prompt, attachedFiles: [url])
        session.stage = .finished(session.isPersian ? "در حال حل کردن؛ جواب‌ها یکی‌یکی توی تب ایجنت میان." : "Solving it now. Each answer appears in the Agent tab as it's done.")
        NotificationCenter.default.post(name: .buddyOpenMainWindow, object: nil)
        NotificationCenter.default.post(name: .bbShowJob, object: jobID)
        closeLater()
    }

    private func fill() {
        guard let url = session.fileURL, let apiKey = APIKeyStore.unlockedValue(for: .zai) else { return }
        let instructions = session.isPersian ? "این فایل رو پر کن" : "Fill this in"
        session.stage = .working(session.isPersian ? "پیدا کردن جاهای خالی" : "Finding every blank")
        workTask?.cancel()
        workTask = Task { [weak self] in
            do {
                let (output, summary) = try await DocumentKit.fill(url, instructions: instructions, apiKey: apiKey) { step in self?.session.stage = .working(step) }
                self?.session.outputURL = output
                self?.session.stage = .finished(summary)
            } catch {
                self?.session.stage = .failed(error.localizedDescription)
            }
        }
    }

    private func email() {
        guard let url = session.fileURL, let service = NSSharingService(named: .composeEmail) else { return }
        service.subject = url.deletingPathExtension().lastPathComponent
        service.perform(withItems: [url])
        close()
    }

    private func closeLater() {
        DispatchQueue.main.asyncAfter(deadline: .now() + 4) { [weak self] in
            if case .finished = self?.session.stage { self?.close() }
        }
    }

    private func close() {
        workTask?.cancel()
        session.stage = .hidden
    }

    // MARK: Layout

    private func layout() {
        guard let screen = NSScreen.screens.first else { return }
        let height: CGFloat
        switch session.stage {
        case .hidden:
            if panel.isVisible { panel.orderOut(nil) }
            return
        case .waiting: height = 150
        case .reading: height = 120
        case .ready: height = 142
        case .asking: height = 176
        case .answering: height = min(520, 150 + CGFloat(session.answer.count) / 2.2)
        case .working: height = 120
        case .finished: height = session.outputURL == nil ? 120 : 150
        case .failed: height = 120
        }
        let notch = max(screen.safeAreaInsets.top, NSStatusBar.system.thickness)
        let frame = NSRect(x: screen.frame.midX - Self.width / 2, y: screen.frame.maxY - notch - height, width: Self.width, height: height + notch)
        panel.setFrame(frame, display: true, animate: panel.isVisible)
        if !panel.isVisible { panel.orderFrontRegardless() }
    }
}

struct DocumentDropActions {
    let ask: () -> Void
    let send: () -> Void
    let summarize: () -> Void
    let solve: () -> Void
    let fill: () -> Void
    let email: () -> Void
    let openOutput: () -> Void
    let revealOutput: () -> Void
    let close: () -> Void
}

// MARK: - View

private struct DocumentDropView: View {
    @ObservedObject var session: DocumentDropSession
    let actions: DocumentDropActions
    @FocusState private var isQuestionFocused: Bool

    private var persian: Bool { session.isPersian }
    private func text(_ english: String, _ persian: String) -> String { self.persian ? persian : english }

    var body: some View {
        ZStack(alignment: .top) {
            DropNotchShape().fill(Color.black)
            VStack(alignment: .leading, spacing: 12) {
                content
            }
            .padding(.horizontal, 20)
            .padding(.top, max(NSScreen.screens.first?.safeAreaInsets.top ?? 0, NSStatusBar.system.thickness) + 12)
            .padding(.bottom, 16)
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .top)
        }
        .environment(\.layoutDirection, persian ? .rightToLeft : .leftToRight)
        .animation(.spring(response: 0.32, dampingFraction: 0.82), value: session.stage)
    }

    @ViewBuilder private var content: some View {
        switch session.stage {
        case .hidden:
            EmptyView()
        case .waiting(let isOver):
            ZStack {
                RoundedRectangle(cornerRadius: 14)
                    .strokeBorder(style: StrokeStyle(lineWidth: 1.4, dash: [6, 5]))
                    .foregroundColor(isOver ? BuddyMascotPalette.glow : .white.opacity(0.28))
                    .background(RoundedRectangle(cornerRadius: 14).fill(BuddyMascotPalette.glow.opacity(isOver ? 0.16 : 0.05)))
                VStack(spacing: 8) {
                    avatar(size: isOver ? 40 : 34)
                    Text(isOver ? text("Let go, I've got it", "ولش کن، گرفتمش") : text("Drop a file for Brains", "فایل رو اینجا بنداز"))
                        .font(BBFonts.font(size: 13, weight: .semibold)).foregroundColor(.white)
                    HStack(spacing: 6) {
                        ForEach(["PDF", "Word", "Excel", text("Images", "عکس"), text("Text", "متن")], id: \.self) { chip($0) }
                    }
                }
            }
            .frame(height: 108)
        case .reading(let name, let progress):
            HStack(spacing: 12) {
                avatar(size: 30)
                VStack(alignment: .leading, spacing: 8) {
                    HStack {
                        Text(text("Reading \(name)", "خواندن \(name)")).font(BBFonts.font(size: 12.5, weight: .medium)).foregroundColor(.white.opacity(0.9)).lineLimit(1)
                        Spacer()
                        if progress >= 1 {
                            Image(systemName: "checkmark.circle.fill").foregroundColor(BuddyMascotPalette.glow)
                        } else {
                            Text("\(Int(progress * 100))%").font(BBFonts.font(size: 11, weight: .medium)).foregroundColor(.white.opacity(0.5))
                        }
                    }
                    GeometryReader { geometry in
                        ZStack(alignment: .leading) {
                            Capsule().fill(Color.white.opacity(0.1))
                            Capsule()
                                .fill(LinearGradient(colors: [BuddyMascotPalette.bodyTop, BuddyMascotPalette.bodyBottom], startPoint: .leading, endPoint: .trailing))
                                .frame(width: geometry.size.width * progress)
                                .shadow(color: BuddyMascotPalette.glow.opacity(0.8), radius: 8)
                        }
                    }
                    .frame(height: 5)
                }
            }
            .frame(height: 70)
        case .ready:
            HStack(spacing: 12) {
                avatar(size: 34)
                VStack(alignment: .leading, spacing: 2) {
                    Text(text("\(session.fileName) is ready.", "\(session.fileName) آماده‌ست.")).font(BBFonts.font(size: 13, weight: .semibold)).foregroundColor(.white).lineLimit(1)
                    Text(text("What do you want to do with it?", "باهاش چیکار کنم؟")).font(BBFonts.font(size: 11.5)).foregroundColor(.white.opacity(0.55))
                }
                Spacer()
                closeButton
            }
            // Wraps onto a second line when there are many choices.
            FlowRow(spacing: 6) {
                action(text("Ask about it", "سوال بپرس"), "bubble.left.and.text.bubble.right", isPrimary: true, actions.ask)
                action(text("Summarize", "خلاصه کن"), "text.alignleft", actions.summarize)
                if session.looksLikeExam { action(text("Solve it", "حلش کن"), "checkmark.seal", isPrimary: !session.canFill, actions.solve) }
                if session.canFill { action(text("Fill it in", "پرش کن"), "square.and.pencil", actions.fill) }
                action(text("Email it", "ایمیلش کن"), "envelope", actions.email)
            }
        case .asking:
            header(text("Ask about \(session.fileName)", "درباره \(session.fileName) بپرس"))
            HStack(spacing: 8) {
                TextField(text("What do you want to know?", "چی می‌خوای بدونی؟"), text: $session.question)
                    .textFieldStyle(.plain)
                    .font(BBFonts.font(size: 13))
                    .foregroundColor(.white)
                    .padding(.horizontal, 12)
                    .frame(height: 34)
                    .background(RoundedRectangle(cornerRadius: 9).fill(Color.white.opacity(0.08)))
                    .focused($isQuestionFocused)
                    .onSubmit(actions.send)
                action(text("Ask", "بپرس"), "arrow.up", isPrimary: true, actions.send)
            }
            .onAppear { isQuestionFocused = true }
        case .answering:
            header(session.question)
            ScrollView {
                Text(session.answer.isEmpty ? text("Reading it closely…", "دارم دقیق می‌خونمش…") : session.answer)
                    .font(BBFonts.font(size: 13))
                    .foregroundColor(.white.opacity(session.answer.isEmpty ? 0.5 : 0.92))
                    .textSelection(.enabled)
                    .frame(maxWidth: .infinity, alignment: persian ? .trailing : .leading)
                    .multilineTextAlignment(persian ? .trailing : .leading)
            }
            HStack(spacing: 6) {
                action(text("Ask another", "سوال دیگه"), "bubble.left", actions.ask)
                action(text("Copy", "کپی"), "doc.on.doc") {
                    NSPasteboard.general.clearContents()
                    NSPasteboard.general.setString(session.answer, forType: .string)
                }
            }
        case .working(let step):
            HStack(spacing: 12) {
                avatar(size: 30)
                Text(step).font(BBFonts.font(size: 12.5, weight: .medium)).foregroundColor(.white.opacity(0.9))
                Spacer()
                ProgressView().controlSize(.small).colorScheme(.dark)
            }
            .frame(height: 70)
        case .finished(let message):
            HStack(spacing: 12) {
                avatar(size: 30)
                Text(message).font(BBFonts.font(size: 12.5, weight: .medium)).foregroundColor(.white).lineLimit(3)
                Spacer()
                closeButton
            }
            if session.outputURL != nil {
                HStack(spacing: 6) {
                    action(text("Open", "باز کن"), "doc.text", isPrimary: true, actions.openOutput)
                    action(text("Show in Finder", "نشونم بده"), "folder", actions.revealOutput)
                }
            }
        case .failed(let message):
            HStack(spacing: 12) {
                avatar(size: 30)
                Text(message).font(BBFonts.font(size: 12.5, weight: .medium)).foregroundColor(.white.opacity(0.85)).lineLimit(3)
                Spacer()
                closeButton
            }
        }
    }

    private func header(_ title: String) -> some View {
        HStack(spacing: 10) {
            avatar(size: 24)
            Text(title).font(BBFonts.font(size: 12.5, weight: .semibold)).foregroundColor(.white).lineLimit(1)
            Spacer()
            closeButton
        }
    }

    private func avatar(size: CGFloat) -> some View {
        Group {
            if let face = BBCharacter.face {
                Image(nsImage: face).resizable().scaledToFill()
            } else {
                BuddyMascotView(size: size * 0.7, mood: .idle, showsPointer: false)
            }
        }
        .frame(width: size, height: size)
        .clipShape(Circle())
        .overlay(Circle().stroke(BuddyMascotPalette.glow.opacity(0.7), lineWidth: 1.2))
        .shadow(color: BuddyMascotPalette.glow.opacity(0.5), radius: 6)
    }

    private func chip(_ title: String) -> some View {
        Text(title).font(BBFonts.font(size: 10, weight: .medium)).foregroundColor(.white.opacity(0.65))
            .padding(.horizontal, 7).padding(.vertical, 2)
            .background(Capsule().fill(Color.white.opacity(0.08)))
    }

    private var closeButton: some View {
        Button(action: actions.close) {
            Image(systemName: "xmark").font(.system(size: 10, weight: .bold)).foregroundColor(.white.opacity(0.55))
                .frame(width: 22, height: 22).background(Circle().fill(Color.white.opacity(0.08)))
        }
        .buttonStyle(.plain)
    }

    private func action(_ title: String, _ systemImage: String, isPrimary: Bool = false, _ perform: @escaping () -> Void) -> some View {
        Button(action: perform) {
            HStack(spacing: 5) {
                Image(systemName: systemImage).font(.system(size: 10.5, weight: .semibold))
                Text(title).font(BBFonts.font(size: 12, weight: .semibold))
            }
            .foregroundColor(isPrimary ? .black : .white)
            .padding(.horizontal, 11)
            .frame(height: 28)
            .background(Capsule().fill(isPrimary ? AnyShapeStyle(Color.white) : AnyShapeStyle(Color.white.opacity(0.1))))
        }
        .buttonStyle(.plain)
    }
}

/// Lays its children out left to right, wrapping onto new lines.
private struct FlowRow: Layout {
    var spacing: CGFloat = 6

    func sizeThatFits(proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) -> CGSize {
        let width = proposal.width ?? 420
        var x: CGFloat = 0, y: CGFloat = 0, rowHeight: CGFloat = 0
        for subview in subviews {
            let size = subview.sizeThatFits(.unspecified)
            if x + size.width > width, x > 0 { x = 0; y += rowHeight + spacing; rowHeight = 0 }
            x += size.width + spacing
            rowHeight = max(rowHeight, size.height)
        }
        return CGSize(width: width, height: y + rowHeight)
    }

    func placeSubviews(in bounds: CGRect, proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) {
        var x = bounds.minX, y = bounds.minY, rowHeight: CGFloat = 0
        for subview in subviews {
            let size = subview.sizeThatFits(.unspecified)
            if x + size.width > bounds.maxX, x > bounds.minX { x = bounds.minX; y += rowHeight + spacing; rowHeight = 0 }
            subview.place(at: CGPoint(x: x, y: y), proposal: ProposedViewSize(size))
            x += size.width + spacing
            rowHeight = max(rowHeight, size.height)
        }
    }
}

/// The notch, grown downward: square top corners, round bottom ones.
private struct DropNotchShape: Shape {
    func path(in rect: CGRect) -> Path {
        Path(roundedRect: rect, cornerRadii: RectangleCornerRadii(topLeading: 0, bottomLeading: 22, bottomTrailing: 22, topTrailing: 0))
    }
}

// MARK: - Answers about a file

enum DocumentAnswerer {
    static let systemPrompt = """
    you are brains, made by brains balance: a world-class expert in whatever this file is about, answering a question about the file the user gave you.
    - answer from the file. quote the exact figures, names, dates and sections that support your answer, and say where in the file they are (page, section, sheet, row).
    - be an expert, not a summary machine: explain what matters and why, the way a top specialist briefs a colleague. skip textbook definitions and generic advice the user already knows.
    - only mention a problem, error or risk in the file if you can prove it from the file itself, quoting the exact part. never invent problems, and never criticise something just to have something to say. a task the reader is asked to do (balance this, solve that, find x) is not a problem; a missing answer in a question paper is normal. if nothing is provably wrong, say plainly that you found no errors.
    - end with one golden tip only when you have a genuinely useful, specific insight a specialist would add (a shortcut, a common trap, a deeper reason). otherwise leave it out.
    - when the question needs math or a calculation, do it step by step and check it.
    - if the file doesn't contain the answer, say so plainly, then answer from expert knowledge and say that part isn't from the file.
    - no filler, no generic advice, no repeating the question. short paragraphs and lists. never mention how you're built or which ai you are.
    """

    /// Streams the answer from the fastest free model; `onText` gets the text so far.
    static func stream(system: String, user: String, apiKey: String, onText: @escaping @MainActor (String) -> Void) async {
        for (attempt, model) in ["glm-4.7-flash", "glm-4.5-flash", "glm-4.7-flash", "glm-4.5-flash"].enumerated() {
            if Task.isCancelled { return }
            var request = URLRequest(url: URL(string: "https://api.z.ai/api/paas/v4/chat/completions")!)
            request.httpMethod = "POST"
            request.timeoutInterval = 60
            request.setValue("application/json", forHTTPHeaderField: "Content-Type")
            request.setValue("Bearer \(apiKey)", forHTTPHeaderField: "Authorization")
            request.httpBody = try? JSONSerialization.data(withJSONObject: [
                "model": model, "stream": true, "max_tokens": 6000, "temperature": 0.3, "thinking": ["type": "disabled"],
                "messages": [["role": "system", "content": system], ["role": "user", "content": user]]
            ] as [String: Any])
            guard let (bytes, _) = try? await URLSession.shared.bytes(for: request) else {
                try? await Task.sleep(nanoseconds: UInt64(2 + attempt * 2) * 1_000_000_000)
                continue
            }
            var text = ""
            var lastDelivery = Date.distantPast
            do {
                for try await line in bytes.lines {
                    guard line.hasPrefix("data:") else { continue }
                    let payload = line.dropFirst(5).trimmingCharacters(in: .whitespaces)
                    if payload == "[DONE]" { break }
                    guard let chunk = try? JSONSerialization.jsonObject(with: Data(payload.utf8)) as? [String: Any],
                          let delta = (chunk["choices"] as? [[String: Any]])?.first?["delta"] as? [String: Any],
                          let piece = delta["content"] as? String else { continue }
                    text += piece
                    if Date().timeIntervalSince(lastDelivery) > 0.1 { lastDelivery = Date(); await onText(text) }
                }
            } catch {}
            if !text.isEmpty { await onText(text); return }
            try? await Task.sleep(nanoseconds: UInt64(2 + attempt * 2) * 1_000_000_000)
        }
    }
}

// MARK: - Math for plain text

/// LaTeX turned into readable plain text for places that can't typeset it
/// (the notch, the job list): \frac{a}{b} → a/b, x^{2} → x², \sqrt{2} → √2.
enum LatexText {
    private static let superscripts: [Character: Character] = ["0": "⁰", "1": "¹", "2": "²", "3": "³", "4": "⁴", "5": "⁵", "6": "⁶", "7": "⁷", "8": "⁸", "9": "⁹", "+": "⁺", "-": "⁻", "n": "ⁿ", "i": "ⁱ", "x": "ˣ"]
    private static let subscripts: [Character: Character] = ["0": "₀", "1": "₁", "2": "₂", "3": "₃", "4": "₄", "5": "₅", "6": "₆", "7": "₇", "8": "₈", "9": "₉", "+": "₊", "-": "₋"]
    private static let symbols: [(String, String)] = [
        ("\\times", "×"), ("\\cdot", "·"), ("\\div", "÷"), ("\\pm", "±"), ("\\le", "≤"), ("\\leq", "≤"), ("\\ge", "≥"), ("\\geq", "≥"), ("\\neq", "≠"), ("\\ne", "≠"),
        ("\\approx", "≈"), ("\\infty", "∞"), ("\\pi", "π"), ("\\theta", "θ"), ("\\alpha", "α"), ("\\beta", "β"), ("\\gamma", "γ"), ("\\delta", "δ"), ("\\Delta", "Δ"),
        ("\\lambda", "λ"), ("\\mu", "μ"), ("\\sigma", "σ"), ("\\omega", "ω"), ("\\Omega", "Ω"), ("\\phi", "φ"), ("\\rightarrow", "→"), ("\\to", "→"), ("\\Rightarrow", "⇒"),
        ("\\implies", "⇒"), ("\\leftarrow", "←"), ("\\int", "∫"), ("\\sum", "∑"), ("\\degree", "°"), ("^\\circ", "°"), ("\\circ", "°"), ("\\quad", "  "), ("\\,", " "), ("\\;", " "),
        ("\\left", ""), ("\\right", ""), ("\\displaystyle", ""), ("\\ln", "ln"), ("\\log", "log"), ("\\sin", "sin"), ("\\cos", "cos"), ("\\tan", "tan"), ("\\%", "%"), ("\\in", "∈"),
    ]

    static func plain(_ text: String) -> String {
        var result = text
        result = result.replacingOccurrences(of: #"\$\$|\\\[|\\\]|\\\(|\\\)"#, with: "", options: .regularExpression)
        result = result.replacingOccurrences(of: #"(?<!\\)\$"#, with: "", options: .regularExpression)
        for _ in 0..<3 {
            result = result.replacingOccurrences(of: #"\\[dt]?frac\{([^{}]*)\}\{([^{}]*)\}"#, with: "($1)/($2)", options: .regularExpression)
            result = result.replacingOccurrences(of: #"\\sqrt\{([^{}]*)\}"#, with: "√($1)", options: .regularExpression)
            result = result.replacingOccurrences(of: #"\\(?:text|mathrm|mathbf|operatorname|boxed)\{([^{}]*)\}"#, with: "$1", options: .regularExpression)
        }
        result = result.replacingOccurrences(of: #"\((\w)\)/\((\w)\)"#, with: "$1/$2", options: .regularExpression)
        for (latex, symbol) in symbols.sorted(by: { $0.0.count > $1.0.count }) { result = result.replacingOccurrences(of: latex, with: symbol) }
        result = mapScripts(in: result, marker: "^", table: superscripts)
        result = mapScripts(in: result, marker: "_", table: subscripts)
        return result.replacingOccurrences(of: #"\*\*(.+?)\*\*"#, with: "$1", options: .regularExpression)
    }

    /// x^{2} and x^2 → x² when every character has a small form; otherwise it stays as is.
    private static func mapScripts(in text: String, marker: Character, table: [Character: Character]) -> String {
        var output = ""
        var index = text.startIndex
        while index < text.endIndex {
            let character = text[index]
            guard character == marker else { output.append(character); index = text.index(after: index); continue }
            let next = text.index(after: index)
            var content = "", end = next
            if next < text.endIndex, text[next] == "{" {
                if let close = text[next...].firstIndex(of: "}") { content = String(text[text.index(after: next)..<close]); end = text.index(after: close) }
            } else if next < text.endIndex {
                content = String(text[next]); end = text.index(after: next)
            }
            if !content.isEmpty, content.allSatisfy({ table[$0] != nil }) {
                output += String(content.map { table[$0]! })
            } else {
                output.append(character)
                output += content.isEmpty ? "" : (content.count > 1 ? "(\(content))" : content)
            }
            index = end
        }
        return output
    }
}

extension SpokenLanguage {
    /// Persian wording for Brains' own panels when the Mac's language is Persian.
    static var prefersPersianUI: Bool { Locale.preferredLanguages.first?.lowercased().hasPrefix("fa") ?? false }
}
