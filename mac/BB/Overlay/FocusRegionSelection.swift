//
//  FocusRegionSelection.swift
//  leanring-buddy
//
//  Drag-to-select: the user draws a box on screen and Buddy only looks at
//  that area for the next questions (sharper detail, faster upload, and no
//  distractions). Triggered from the main window or with Option+Shift+S.
//  A dashed outline stays on screen while a region is active so it's always
//  obvious what Buddy can see.
//

import AppKit
import Carbon.HIToolbox
import SwiftUI

@MainActor
final class FocusRegionSelectionController {
    private var selectionWindows: [NSWindow] = []
    private var indicatorWindow: NSWindow?
    private var onRegionSelected: ((CGRect?) -> Void)?
    private var escapeKeyMonitor: Any?

    /// Shows the crosshair overlay on every screen. `completion` receives the
    /// selected rect in AppKit global coordinates, or nil if cancelled.
    func beginSelection(completion: @escaping (CGRect?) -> Void) {
        endSelection()
        onRegionSelected = completion
        print("🔲 Area selection started on \(NSScreen.screens.count) screen(s)")

        for screen in NSScreen.screens {
            let window = RegionSelectionWindow(screen: screen) { [weak self] selectedRect in
                self?.finishSelection(with: selectedRect)
            }
            window.orderFrontRegardless()
            selectionWindows.append(window)
        }
        NSApp.activate(ignoringOtherApps: true)
        selectionWindows.first?.makeKey()

        escapeKeyMonitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { [weak self] event in
            if event.keyCode == UInt16(kVK_Escape) {
                self?.finishSelection(with: nil)
                return nil
            }
            return event
        }
    }

    private func finishSelection(with selectedRect: CGRect?) {
        print("🔲 Area selection finished: \(selectedRect.map { "\(Int($0.width))×\(Int($0.height))" } ?? "cancelled")")
        let completion = onRegionSelected
        endSelection()
        // Ignore accidental clicks — a real selection is at least 24×24pt.
        if let selectedRect, selectedRect.width >= 24, selectedRect.height >= 24 {
            completion?(selectedRect)
        } else {
            completion?(nil)
        }
    }

    private func endSelection() {
        selectionWindows.forEach { $0.orderOut(nil) }
        selectionWindows.removeAll()
        if let escapeKeyMonitor {
            NSEvent.removeMonitor(escapeKeyMonitor)
        }
        escapeKeyMonitor = nil
        onRegionSelected = nil
    }

    // MARK: - Active Region Indicator

    func showIndicator(for region: CGRect) {
        hideIndicator()
        let outlineInset: CGFloat = 4
        let window = NSWindow(
            contentRect: region.insetBy(dx: -outlineInset, dy: -outlineInset - 12),
            styleMask: .borderless,
            backing: .buffered,
            defer: false
        )
        window.isOpaque = false
        window.backgroundColor = .clear
        window.ignoresMouseEvents = true
        window.level = .statusBar
        window.hasShadow = false
        window.collectionBehavior = [.canJoinAllSpaces, .stationary, .fullScreenAuxiliary]
        window.contentView = NSHostingView(rootView: FocusRegionIndicatorView())
        window.orderFrontRegardless()
        indicatorWindow = window
    }

    func hideIndicator() {
        indicatorWindow?.orderOut(nil)
        indicatorWindow = nil
    }
}

private struct FocusRegionIndicatorView: View {
    var body: some View {
        ZStack(alignment: .topLeading) {
            RoundedRectangle(cornerRadius: 10, style: .continuous)
                .strokeBorder(BBCursorColor.current.color, style: StrokeStyle(lineWidth: 2, dash: [7, 5]))
                .padding(.top, 12)
                .shadow(color: BBCursorColor.current.glowColor.opacity(0.7), radius: 6)

            Text("Brains is looking here")
                .font(.system(size: 10, weight: .semibold))
                .foregroundColor(.white)
                .padding(.horizontal, 7)
                .padding(.vertical, 3)
                .background(Capsule().fill(BBCursorColor.current.color))
                .offset(x: 12, y: 2)
        }
    }
}

// MARK: - Selection Window

private final class RegionSelectionWindow: NSWindow {
    init(screen: NSScreen, onFinished: @escaping (CGRect?) -> Void) {
        super.init(contentRect: screen.frame, styleMask: .borderless, backing: .buffered, defer: false)
        isOpaque = false
        backgroundColor = .clear
        level = .screenSaver
        hasShadow = false
        collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        acceptsMouseMovedEvents = true
        contentView = RegionSelectionView(screenFrame: screen.frame, onFinished: onFinished)
    }

    override var canBecomeKey: Bool { true }
}

private final class RegionSelectionView: NSView {
    private let screenFrame: CGRect
    private let onFinished: (CGRect?) -> Void
    private var dragStartPoint: CGPoint?
    private var currentDragPoint: CGPoint?

    init(screenFrame: CGRect, onFinished: @escaping (CGRect?) -> Void) {
        self.screenFrame = screenFrame
        self.onFinished = onFinished
        super.init(frame: CGRect(origin: .zero, size: screenFrame.size))
    }

    required init?(coder: NSCoder) { fatalError("init(coder:) has not been implemented") }

    override func resetCursorRects() {
        addCursorRect(bounds, cursor: .crosshair)
    }

    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }

    private var selectionRectInView: CGRect? {
        guard let dragStartPoint, let currentDragPoint else { return nil }
        return CGRect(
            x: min(dragStartPoint.x, currentDragPoint.x),
            y: min(dragStartPoint.y, currentDragPoint.y),
            width: abs(currentDragPoint.x - dragStartPoint.x),
            height: abs(currentDragPoint.y - dragStartPoint.y)
        )
    }

    override func mouseDown(with event: NSEvent) {
        dragStartPoint = convert(event.locationInWindow, from: nil)
        currentDragPoint = dragStartPoint
        needsDisplay = true
    }

    override func mouseDragged(with event: NSEvent) {
        let dragLocation = convert(event.locationInWindow, from: nil)
        // If the first click only activated the window, start the box here.
        if dragStartPoint == nil {
            dragStartPoint = dragLocation
        }
        currentDragPoint = dragLocation
        needsDisplay = true
    }

    override func mouseUp(with event: NSEvent) {
        if dragStartPoint != nil {
            currentDragPoint = convert(event.locationInWindow, from: nil)
        }
        // A click (or a tiny box) doesn't cancel — keep waiting for a real
        // drag. Only Esc cancels.
        guard let selectionRectInView, selectionRectInView.width >= 24, selectionRectInView.height >= 24 else {
            dragStartPoint = nil
            currentDragPoint = nil
            needsDisplay = true
            return
        }
        // View coords share the window's bottom-left origin, so offsetting by
        // the screen origin yields AppKit global coordinates.
        onFinished(selectionRectInView.offsetBy(dx: screenFrame.minX, dy: screenFrame.minY))
    }

    override func draw(_ dirtyRect: NSRect) {
        // Dim everything except the selection so the chosen area pops.
        let dimPath = NSBezierPath(rect: bounds)
        if let selectionRectInView {
            dimPath.append(NSBezierPath(roundedRect: selectionRectInView, xRadius: 6, yRadius: 6).reversed)
        }
        NSColor.black.withAlphaComponent(0.35).setFill()
        dimPath.fill()

        if let selectionRectInView {
            let outline = NSBezierPath(roundedRect: selectionRectInView, xRadius: 6, yRadius: 6)
            outline.lineWidth = 2
            outline.setLineDash([7, 5], count: 2, phase: 0)
            NSColor(BBCursorColor.current.color).setStroke()
            outline.stroke()

            let sizeLabel = "\(Int(selectionRectInView.width)) × \(Int(selectionRectInView.height))" as NSString
            sizeLabel.draw(
                at: CGPoint(x: selectionRectInView.minX + 4, y: selectionRectInView.minY - 18),
                withAttributes: [.font: NSFont.systemFont(ofSize: 11, weight: .semibold), .foregroundColor: NSColor.white]
            )
        } else {
            let hint = "Drag a box around the area Brains should focus on  ·  Esc to cancel" as NSString
            let attributes: [NSAttributedString.Key: Any] = [.font: NSFont.systemFont(ofSize: 15, weight: .semibold), .foregroundColor: NSColor.white]
            let hintSize = hint.size(withAttributes: attributes)
            hint.draw(at: CGPoint(x: bounds.midX - hintSize.width / 2, y: bounds.midY - hintSize.height / 2), withAttributes: attributes)
        }
    }
}

// MARK: - Global Hotkey (Option+Shift+S)

/// Registers a system-wide hotkey via Carbon so the keystroke is swallowed
/// (it won't type "Í" into the focused app) and no extra permission is needed.
final class GlobalHotKey {
    private var hotKeyReference: EventHotKeyRef?
    private var eventHandlerReference: EventHandlerRef?
    private let onPressed: () -> Void

    init(keyCode: UInt32, modifiers: UInt32, onPressed: @escaping () -> Void) {
        self.onPressed = onPressed

        var eventType = EventTypeSpec(eventClass: OSType(kEventClassKeyboard), eventKind: UInt32(kEventHotKeyPressed))
        let selfPointer = Unmanaged.passUnretained(self).toOpaque()
        InstallEventHandler(GetApplicationEventTarget(), { _, _, userData in
            guard let userData else { return noErr }
            let hotKey = Unmanaged<GlobalHotKey>.fromOpaque(userData).takeUnretainedValue()
            DispatchQueue.main.async { hotKey.onPressed() }
            return noErr
        }, 1, &eventType, selfPointer, &eventHandlerReference)

        let hotKeyID = EventHotKeyID(signature: OSType(0x42554459), id: 1) // "BUDY"
        let registrationStatus = RegisterEventHotKey(keyCode, modifiers, hotKeyID, GetApplicationEventTarget(), 0, &hotKeyReference)
        print(registrationStatus == noErr ? "⌨️ Select-area shortcut ⌥⇧S registered" : "⚠️ Select-area shortcut ⌥⇧S failed to register (status \(registrationStatus)) — another app may own it")
    }

    deinit {
        if let hotKeyReference { UnregisterEventHotKey(hotKeyReference) }
        if let eventHandlerReference { RemoveEventHandler(eventHandlerReference) }
    }
}
