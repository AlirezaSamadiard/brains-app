//
//  BBNotifications.swift
//  BB
//
//  App-wide notifications used to coordinate windows that don't own each other.
//

import Foundation

extension Notification.Name {
    /// Asks any floating panel to close.
    static let buddyDismissPanel = Notification.Name("buddyDismissPanel")
    static let buddyHideMainWindowForSelection = Notification.Name("buddyHideMainWindowForSelection")
    static let buddyRestoreMainWindowAfterSelection = Notification.Name("buddyRestoreMainWindowAfterSelection")
    static let buddyOpenMainWindow = Notification.Name("buddyOpenMainWindow")
    static let bbShowSettings = Notification.Name("bbShowSettings")
    /// Opens the Chat side of the main window (from the notch quick peek).
    static let bbShowChat = Notification.Name("bbShowChat")
}

import UserNotifications

/// macOS banners for finished jobs ("Job done: …"). Permission is asked the
/// first time a job finishes, not at launch. Clicking a banner opens the job.
@MainActor
enum BBNotificationPoster {
    private final class Delegate: NSObject, UNUserNotificationCenterDelegate {
        func userNotificationCenter(_ center: UNUserNotificationCenter, didReceive response: UNNotificationResponse, withCompletionHandler completionHandler: @escaping () -> Void) {
            let jobIDText = response.notification.request.content.userInfo["jobID"] as? String
            DispatchQueue.main.async {
                NotificationCenter.default.post(name: .buddyOpenMainWindow, object: nil)
                if let jobIDText, let jobID = UUID(uuidString: jobIDText) {
                    NotificationCenter.default.post(name: .bbShowJob, object: jobID)
                }
            }
            completionHandler()
        }

        func userNotificationCenter(_ center: UNUserNotificationCenter, willPresent notification: UNNotification, withCompletionHandler completionHandler: @escaping (UNNotificationPresentationOptions) -> Void) {
            completionHandler([.banner, .sound])
        }
    }

    private static let delegate = Delegate()
    private static var hasRequestedAuthorization = false

    static var isEnabled: Bool {
        get { UserDefaults.standard.object(forKey: "bbJobNotificationsEnabled") as? Bool ?? true }
        set { UserDefaults.standard.set(newValue, forKey: "bbJobNotificationsEnabled") }
    }

    static func postJobFinished(_ job: BBJob) {
        guard isEnabled, Bundle.main.bundleIdentifier != nil else { return }
        let center = UNUserNotificationCenter.current()
        center.delegate = delegate
        let content = UNMutableNotificationContent()
        content.title = job.status == .done ? "Job done" : "Job couldn't finish"
        content.body = job.title
        content.userInfo = ["jobID": job.id.uuidString]
        let request = UNNotificationRequest(identifier: job.id.uuidString, content: content, trigger: nil)
        if hasRequestedAuthorization {
            center.add(request)
        } else {
            hasRequestedAuthorization = true
            center.requestAuthorization(options: [.alert, .sound]) { granted, _ in
                if granted { center.add(request) }
            }
        }
    }
}
