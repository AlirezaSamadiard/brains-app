//
//  TextInsertionService.swift
//  BB
//
//  Puts dictated / written text at the user's cursor in whatever app they're
//  in, by briefly placing it on the clipboard and sending ⌘V, then restoring
//  their clipboard. If the user switched apps while BB was working, the text
//  is only copied (never pasted into the wrong place).
//

import AppKit
import ApplicationServices

/// The app and field the user was in when they started talking, so the
/// result goes back to the same place.
struct FrontmostAppContext {
    let processIdentifier: pid_t
    let applicationName: String
    let bundleIdentifier: String
    let windowTitle: String?

    @MainActor
    static func current() -> FrontmostAppContext? {
        guard let frontmostApplication = NSWorkspace.shared.frontmostApplication,
              frontmostApplication.bundleIdentifier != Bundle.main.bundleIdentifier else {
            return nil
        }
        return FrontmostAppContext(
            processIdentifier: frontmostApplication.processIdentifier,
            applicationName: frontmostApplication.localizedName ?? "this app",
            bundleIdentifier: frontmostApplication.bundleIdentifier ?? "",
            windowTitle: focusedWindowTitle(processIdentifier: frontmostApplication.processIdentifier)
        )
    }

    private static func focusedWindowTitle(processIdentifier: pid_t) -> String? {
        let applicationElement = AXUIElementCreateApplication(processIdentifier)
        var focusedWindowValue: CFTypeRef?
        guard AXUIElementCopyAttributeValue(applicationElement, kAXFocusedWindowAttribute as CFString, &focusedWindowValue) == .success,
              let focusedWindowValue else { return nil }
        var titleValue: CFTypeRef?
        // swiftlint:disable:next force_cast
        let focusedWindowElement = focusedWindowValue as! AXUIElement
        guard AXUIElementCopyAttributeValue(focusedWindowElement, kAXTitleAttribute as CFString, &titleValue) == .success else { return nil }
        return titleValue as? String
    }
}

@MainActor
enum TextInsertionService {
    enum InsertionOutcome {
        case pasted(applicationName: String)
        case copiedBecauseAppChanged(originalApplicationName: String)
        case nothingToInsert
    }

    static func insert(_ text: String, into originalContext: FrontmostAppContext?) async -> InsertionOutcome {
        let trimmedText = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmedText.isEmpty else { return .nothingToInsert }

        let currentFrontmostProcessIdentifier = NSWorkspace.shared.frontmostApplication?.processIdentifier
        if let originalContext, currentFrontmostProcessIdentifier != originalContext.processIdentifier {
            // Focus moved — never paste into a different app. Leave it on the clipboard.
            NSPasteboard.general.clearContents()
            NSPasteboard.general.setString(trimmedText, forType: .string)
            return .copiedBecauseAppChanged(originalApplicationName: originalContext.applicationName)
        }

        let pasteboard = NSPasteboard.general
        let savedPasteboardItems = snapshotPasteboardItems(pasteboard)

        pasteboard.clearContents()
        pasteboard.setString(trimmedText, forType: .string)
        let changeCountAfterOurWrite = pasteboard.changeCount

        sendCommandV()

        // Give the target app time to read the clipboard before restoring it.
        try? await Task.sleep(nanoseconds: 450_000_000)
        if pasteboard.changeCount == changeCountAfterOurWrite {
            restorePasteboardItems(savedPasteboardItems, to: pasteboard)
        }

        return .pasted(applicationName: originalContext?.applicationName ?? "the focused app")
    }

    private static func sendCommandV() {
        let eventSource = CGEventSource(stateID: .combinedSessionState)
        let vKeyCode: CGKeyCode = 9
        let keyDownEvent = CGEvent(keyboardEventSource: eventSource, virtualKey: vKeyCode, keyDown: true)
        let keyUpEvent = CGEvent(keyboardEventSource: eventSource, virtualKey: vKeyCode, keyDown: false)
        keyDownEvent?.flags = .maskCommand
        keyUpEvent?.flags = .maskCommand
        keyDownEvent?.post(tap: .cghidEventTap)
        keyUpEvent?.post(tap: .cghidEventTap)
    }

    private static func snapshotPasteboardItems(_ pasteboard: NSPasteboard) -> [[NSPasteboard.PasteboardType: Data]] {
        (pasteboard.pasteboardItems ?? []).map { pasteboardItem in
            var dataByType: [NSPasteboard.PasteboardType: Data] = [:]
            for pasteboardType in pasteboardItem.types {
                if let data = pasteboardItem.data(forType: pasteboardType) {
                    dataByType[pasteboardType] = data
                }
            }
            return dataByType
        }
    }

    private static func restorePasteboardItems(_ savedItems: [[NSPasteboard.PasteboardType: Data]], to pasteboard: NSPasteboard) {
        pasteboard.clearContents()
        guard !savedItems.isEmpty else { return }
        let restoredItems = savedItems.map { dataByType -> NSPasteboardItem in
            let pasteboardItem = NSPasteboardItem()
            for (pasteboardType, data) in dataByType {
                pasteboardItem.setData(data, forType: pasteboardType)
            }
            return pasteboardItem
        }
        pasteboard.writeObjects(restoredItems)
    }
}
