//
//  BBApp.swift
//  BB
//
//  BB — the BrainsBalance buddy. A Dock + menu bar app with a main
//  window, a cursor companion, a notch status island, and three system-wide
//  hold-to-talk modes. The AppDelegate wires everything together.
//

import ServiceManagement
import SwiftUI

@main
struct BBApp: App {
    @NSApplicationDelegateAdaptor(BBAppDelegate.self) var appDelegate

    var body: some Scene {
        // Everything is AppKit-managed by the delegate; SwiftUI needs one scene.
        Settings {
            EmptyView()
        }
    }
}

@MainActor
final class BBAppDelegate: NSObject, NSApplicationDelegate {
    private let companionManager = CompanionManager()
    private var mainWindowManager: BuddyMainWindowManager?
    private var statusItemController: StatusItemController?
    private var notchIslandController: NotchIslandController?
    private var documentDropController: DocumentDropController?
    /// SIGTERM (e.g. `kill`, logout) skips applicationWillTerminate, which
    /// would orphan the Whisper engine — route it through a normal quit.
    private var terminationSignalSource: DispatchSourceSignal?

    func applicationDidFinishLaunching(_ notification: Notification) {
        UserDefaults.standard.register(defaults: ["NSInitialToolTipDelay": 0])
        BBAppearance.apply(BBAppearance.current)
        BBFonts.registerBundledFonts()
        installTerminationSignalHandler()
        installMainMenu()

        let mainWindowManager = BuddyMainWindowManager(companionManager: companionManager)
        self.mainWindowManager = mainWindowManager
        statusItemController = StatusItemController(
            companionManager: companionManager,
            onToggleMainWindow: { [weak mainWindowManager] in mainWindowManager?.toggleWindow() },
            onOpenSettings: { [weak mainWindowManager] in mainWindowManager?.showSettings() }
        )
        notchIslandController = NotchIslandController(companionManager: companionManager)
        documentDropController = DocumentDropController()
        companionManager.start()
        _ = SkillStore.shared
        // Load the on-device text recognizer early so the first question is fast.
        ScreenTextReader.prewarm()
        LocalVoiceEngine.shared.loadIfInstalled()
        // One Touch ID check per launch unlocks the saved API keys.
        Task { await APIKeyStore.shared.unlockIfNeeded() }

        let needsSetup = !companionManager.hasCompletedOnboarding
            || !companionManager.hasRequiredAPIKey
            || !companionManager.allPermissionsGranted
        if needsSetup {
            mainWindowManager.showWindow()
        }
        registerAsLoginItemIfNeeded()
    }

    func applicationWillTerminate(_ notification: Notification) {
        companionManager.stop()
        LocalVoiceEngine.shutDownForTermination()
    }

    /// Reopening BB from Finder/Spotlight while it's running shows the window.
    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows flag: Bool) -> Bool {
        mainWindowManager?.showWindow()
        return true
    }

    private func installTerminationSignalHandler() {
        signal(SIGTERM, SIG_IGN)
        let signalSource = DispatchSource.makeSignalSource(signal: SIGTERM, queue: .main)
        signalSource.setEventHandler { NSApp.terminate(nil) }
        signalSource.resume()
        terminationSignalSource = signalSource
    }

    /// BB's menu bar (shown while BB is the active app): the standard
    /// ⌘Q / ⌘W / ⌘, / copy-paste shortcuts for its window.
    private func installMainMenu() {
        let mainMenu = NSMenu()

        let appMenuItem = NSMenuItem()
        let appMenu = NSMenu()
        appMenu.addItem(withTitle: "Settings…", action: #selector(openSettingsFromMenu), keyEquivalent: ",").target = self
        appMenu.addItem(.separator())
        appMenu.addItem(withTitle: "Quit Brains", action: #selector(NSApplication.terminate(_:)), keyEquivalent: "q")
        appMenuItem.submenu = appMenu
        mainMenu.addItem(appMenuItem)

        let editMenuItem = NSMenuItem()
        let editMenu = NSMenu(title: "Edit")
        editMenu.addItem(withTitle: "Undo", action: Selector(("undo:")), keyEquivalent: "z")
        editMenu.addItem(withTitle: "Redo", action: Selector(("redo:")), keyEquivalent: "Z")
        editMenu.addItem(.separator())
        editMenu.addItem(withTitle: "Cut", action: #selector(NSText.cut(_:)), keyEquivalent: "x")
        editMenu.addItem(withTitle: "Copy", action: #selector(NSText.copy(_:)), keyEquivalent: "c")
        editMenu.addItem(withTitle: "Paste", action: #selector(NSText.paste(_:)), keyEquivalent: "v")
        editMenu.addItem(withTitle: "Select All", action: #selector(NSText.selectAll(_:)), keyEquivalent: "a")
        editMenuItem.submenu = editMenu
        mainMenu.addItem(editMenuItem)

        let windowMenuItem = NSMenuItem()
        let windowMenu = NSMenu(title: "Window")
        windowMenu.addItem(withTitle: "Close", action: #selector(NSWindow.performClose(_:)), keyEquivalent: "w")
        windowMenu.addItem(withTitle: "Minimize", action: #selector(NSWindow.performMiniaturize(_:)), keyEquivalent: "m")
        windowMenuItem.submenu = windowMenu
        mainMenu.addItem(windowMenuItem)

        NSApp.mainMenu = mainMenu
    }

    @objc private func openSettingsFromMenu() {
        mainWindowManager?.showSettings()
    }

    /// Launch at login so BB is always ready (users can turn it off in
    /// System Settings › General › Login Items).
    private func registerAsLoginItemIfNeeded() {
        // Users can turn this off in BB's Settings › App.
        guard UserDefaults.standard.object(forKey: "isOpenAtLoginEnabled") as? Bool ?? true else { return }
        let loginItemService = SMAppService.mainApp
        if loginItemService.status != .enabled {
            try? loginItemService.register()
        }
    }
}
