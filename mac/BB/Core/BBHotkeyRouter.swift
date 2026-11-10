//
//  BBHotkeyRouter.swift
//  BB
//
//  System-wide hold-to-talk shortcuts. One listen-only CGEvent tap watches
//  modifier keys and routes each press to a mode:
//
//    hold ⌃ Control + ⌥ Option  → Talk     (ask about the screen, BB answers + points)
//    hold fn / 🌐               → Dictate  (speech → text typed at the cursor)
//    hold ⌥ Option + ⌘ Command  → Write    (BB reads the screen and writes for you)
//
//  Pressing any regular key while holding a combo cancels it (you were typing
//  a shortcut like ⌥⌘Esc, not talking to BB). Esc cancels anything in flight.
//  Listen-only taps need Accessibility permission and never swallow keys.
//

import AppKit
import Combine
import Carbon.HIToolbox
import CoreGraphics

enum BBVoiceMode: String {
    case talk
    case dictate
    case write

    var displayName: String {
        switch self {
        case .talk: return "Talk"
        case .dictate: return "Dictate"
        case .write: return "Write"
        }
    }
}

enum BBHotkeyEvent {
    case pressed(BBVoiceMode)
    case released(BBVoiceMode)
    case cancelled(BBVoiceMode)
    /// Esc while nothing is being held — used to stop answers and agents.
    case escapePressed
}

final class BBHotkeyRouter {
    let eventPublisher = PassthroughSubject<BBHotkeyEvent, Never>()

    /// User can turn off the fn shortcut (some people use 🌐 for emoji/dictation).
    var isDictateShortcutEnabled: Bool {
        UserDefaults.standard.object(forKey: "isDictateShortcutEnabled") as? Bool ?? true
    }

    private var eventTap: CFMachPort?
    private var eventTapRunLoopSource: CFRunLoopSource?
    private(set) var activeMode: BBVoiceMode?
    private var isFunctionKeyDown = false

    deinit {
        stop()
    }

    var isRunning: Bool { eventTap != nil }

    func start() {
        guard eventTap == nil else { return }

        let monitoredEventTypes: [CGEventType] = [.flagsChanged, .keyDown]
        let eventMask = monitoredEventTypes.reduce(CGEventMask(0)) { mask, eventType in
            mask | (CGEventMask(1) << eventType.rawValue)
        }

        let eventTapCallback: CGEventTapCallBack = { _, eventType, event, userInfo in
            guard let userInfo else { return Unmanaged.passUnretained(event) }
            let router = Unmanaged<BBHotkeyRouter>.fromOpaque(userInfo).takeUnretainedValue()
            router.handle(eventType: eventType, event: event)
            return Unmanaged.passUnretained(event)
        }

        guard let createdEventTap = CGEvent.tapCreate(
            tap: .cgSessionEventTap,
            place: .headInsertEventTap,
            options: .listenOnly,
            eventsOfInterest: eventMask,
            callback: eventTapCallback,
            userInfo: Unmanaged.passUnretained(self).toOpaque()
        ) else {
            print("⚠️ Brains hotkeys: couldn't create event tap (Accessibility permission missing?)")
            return
        }

        guard let runLoopSource = CFMachPortCreateRunLoopSource(kCFAllocatorDefault, createdEventTap, 0) else {
            CFMachPortInvalidate(createdEventTap)
            return
        }

        eventTap = createdEventTap
        eventTapRunLoopSource = runLoopSource
        CFRunLoopAddSource(CFRunLoopGetMain(), runLoopSource, .commonModes)
        CGEvent.tapEnable(tap: createdEventTap, enable: true)
    }

    func stop() {
        if let eventTapRunLoopSource {
            CFRunLoopRemoveSource(CFRunLoopGetMain(), eventTapRunLoopSource, .commonModes)
        }
        if let eventTap {
            CFMachPortInvalidate(eventTap)
        }
        eventTap = nil
        eventTapRunLoopSource = nil
        activeMode = nil
        isFunctionKeyDown = false
    }

    /// Called when a UI control (e.g. the mic pill) ends a session the
    /// router didn't start, so state stays consistent.
    func resetActiveMode() {
        activeMode = nil
    }

    // MARK: - Event Handling (runs on the main run loop)

    private func handle(eventType: CGEventType, event: CGEvent) {
        if eventType == .tapDisabledByTimeout || eventType == .tapDisabledByUserInput {
            if let eventTap { CGEvent.tapEnable(tap: eventTap, enable: true) }
            return
        }

        let keyCode = Int(event.getIntegerValueField(.keyboardEventKeycode))

        if eventType == .keyDown {
            if keyCode == kVK_Escape {
                if let activeMode {
                    self.activeMode = nil
                    eventPublisher.send(.cancelled(activeMode))
                } else {
                    eventPublisher.send(.escapePressed)
                }
                return
            }
            // A regular key while holding the combo means the user is typing
            // a normal shortcut — abandon the voice session.
            if let activeMode {
                self.activeMode = nil
                eventPublisher.send(.cancelled(activeMode))
            }
            return
        }

        guard eventType == .flagsChanged else { return }
        let flags = event.flags

        // Only trust fn from the fn key's own flagsChanged event; arrow keys
        // and others also set the secondary-fn flag.
        if keyCode == kVK_Function {
            isFunctionKeyDown = flags.contains(.maskSecondaryFn)
        }

        let isControlDown = flags.contains(.maskControl)
        let isOptionDown = flags.contains(.maskAlternate)
        let isCommandDown = flags.contains(.maskCommand)
        let isShiftDown = flags.contains(.maskShift)

        if let activeMode {
            let isModeStillHeld: Bool
            switch activeMode {
            case .talk: isModeStillHeld = isControlDown && isOptionDown
            case .write: isModeStillHeld = isOptionDown && isCommandDown
            case .dictate: isModeStillHeld = isFunctionKeyDown
            }
            if !isModeStillHeld {
                self.activeMode = nil
                eventPublisher.send(.released(activeMode))
            }
            return
        }

        if isControlDown && isOptionDown && !isCommandDown && !isShiftDown {
            activeMode = .talk
        } else if isOptionDown && isCommandDown && !isControlDown && !isShiftDown {
            activeMode = .write
        } else if isDictateShortcutEnabled && isFunctionKeyDown && !isControlDown && !isOptionDown && !isCommandDown && !isShiftDown {
            activeMode = .dictate
        }

        if let activeMode {
            eventPublisher.send(.pressed(activeMode))
        }
    }
}
