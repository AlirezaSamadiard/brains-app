//
//  StatusItemController.swift
//  BB
//
//  The menu bar icon. Left-click opens/closes the BB window; right-click
//  (or ⌃-click) shows a small menu with the common actions and Quit.
//

import AppKit

@MainActor
final class StatusItemController: NSObject {
    private let statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
    private let companionManager: CompanionManager
    private let onToggleMainWindow: () -> Void
    private let onOpenSettings: () -> Void

    init(companionManager: CompanionManager, onToggleMainWindow: @escaping () -> Void, onOpenSettings: @escaping () -> Void) {
        self.companionManager = companionManager
        self.onToggleMainWindow = onToggleMainWindow
        self.onOpenSettings = onOpenSettings
        super.init()

        guard let button = statusItem.button else { return }
        button.image = Self.makeMenuBarIcon()
        button.image?.isTemplate = true
        button.toolTip = "Brains — BrainsBalance buddy"
        button.target = self
        button.action = #selector(statusItemClicked)
        button.sendAction(on: [.leftMouseUp, .rightMouseUp])
    }

    @objc private func statusItemClicked() {
        let currentEvent = NSApp.currentEvent
        let isMenuClick = currentEvent?.type == .rightMouseUp || currentEvent?.modifierFlags.contains(.control) == true
        if isMenuClick {
            showMenu()
        } else {
            onToggleMainWindow()
        }
    }

    private func showMenu() {
        let menu = NSMenu()
        menu.addItem(withTitle: "Open Brains", action: #selector(openMainWindow), keyEquivalent: "").target = self
        menu.addItem(withTitle: "Select an Area to Focus On  ⌥⇧S", action: #selector(selectArea), keyEquivalent: "").target = self
        if companionManager.focusRegion != nil {
            menu.addItem(withTitle: "Look at the Whole Screen Again", action: #selector(clearArea), keyEquivalent: "").target = self
        }
        menu.addItem(withTitle: "Settings…", action: #selector(openSettings), keyEquivalent: ",").target = self
        menu.addItem(.separator())
        let shortcutsItem = NSMenuItem(title: "Talk ⌃⌥ · Dictate fn · Write ⌥⌘ · Stop Esc", action: nil, keyEquivalent: "")
        shortcutsItem.isEnabled = false
        menu.addItem(shortcutsItem)
        menu.addItem(.separator())
        menu.addItem(withTitle: "Quit Brains", action: #selector(quit), keyEquivalent: "q").target = self

        statusItem.menu = menu
        statusItem.button?.performClick(nil)
        // Detach so the next left-click toggles the window instead of the menu.
        DispatchQueue.main.async { self.statusItem.menu = nil }
    }

    @objc private func openMainWindow() { onToggleMainWindow() }
    @objc private func selectArea() { companionManager.beginFocusRegionSelection() }
    @objc private func clearArea() { companionManager.clearFocusRegion() }
    @objc private func openSettings() { onOpenSettings() }
    @objc private func quit() { NSApp.terminate(nil) }

    /// The BrainsBalance brain as a template image (adapts to light/dark menu bars).
    private static func makeMenuBarIcon() -> NSImage {
        let iconSize = NSSize(width: 18, height: 18)
        let menuBarImage = NSImage(size: iconSize, flipped: false) { rect in
            // A "B" badge — a solid circle with the letter cut out (template, so it
            // follows light and dark menu bars).
            guard let context = NSGraphicsContext.current?.cgContext else { return false }
            let circleRect = rect.insetBy(dx: 1, dy: 1)
            NSColor.black.setFill()
            NSBezierPath(ovalIn: circleRect).fill()
            let letterAttributes: [NSAttributedString.Key: Any] = [
                .font: NSFont.systemFont(ofSize: 12.5, weight: .heavy),
                .foregroundColor: NSColor.black,
            ]
            let letter = NSAttributedString(string: "B", attributes: letterAttributes)
            let letterSize = letter.size()
            context.setBlendMode(.destinationOut)
            letter.draw(at: NSPoint(x: circleRect.midX - letterSize.width / 2 + 0.3, y: circleRect.midY - letterSize.height / 2))
            context.setBlendMode(.normal)
            return true
        }
        menuBarImage.isTemplate = true
        return menuBarImage
    }
}
