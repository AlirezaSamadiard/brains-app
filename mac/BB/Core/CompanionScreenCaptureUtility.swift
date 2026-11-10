//
//  CompanionScreenCaptureUtility.swift
//  leanring-buddy
//
//  Standalone screenshot capture for the companion voice flow.
//  Decoupled from the legacy ScreenshotManager so the companion mode
//  can capture screenshots independently without session state.
//

import AppKit
import ScreenCaptureKit

struct CompanionScreenCapture {
    let imageData: Data
    let label: String
    let isCursorScreen: Bool
    let displayWidthInPoints: Int
    let displayHeightInPoints: Int
    let displayFrame: CGRect
    let screenshotWidthInPixels: Int
    let screenshotHeightInPixels: Int
}

@MainActor
enum CompanionScreenCaptureUtility {

    /// Captures all connected displays as JPEG data, labeling each with
    /// whether the user's cursor is on that screen. This gives the AI
    /// full context across multiple monitors.
    ///
    /// When `focusRegion` (AppKit global coords) is set, only that area is
    /// captured — at higher detail — and its frame is reported as the
    /// "display" frame so pointing math maps straight back onto the region.
    static func captureAllScreensAsJPEG(focusRegion: CGRect?) async throws -> [CompanionScreenCapture] {
        let content = try await SCShareableContent.excludingDesktopWindows(false, onScreenWindowsOnly: true)

        guard !content.displays.isEmpty else {
            throw NSError(domain: "CompanionScreenCapture", code: -1,
                          userInfo: [NSLocalizedDescriptionKey: "No display available for capture"])
        }

        let mouseLocation = NSEvent.mouseLocation

        // Exclude all windows belonging to this app so the AI sees
        // only the user's content, not our overlays or panels.
        let ownBundleIdentifier = Bundle.main.bundleIdentifier
        let ownAppWindows = content.windows.filter { window in
            window.owningApplication?.bundleIdentifier == ownBundleIdentifier
        }

        // Build a lookup from display ID to NSScreen so we can use AppKit-coordinate
        // frames instead of CG-coordinate frames. NSEvent.mouseLocation and NSScreen.frame
        // both use AppKit coordinates (bottom-left origin), while SCDisplay.frame uses
        // Core Graphics coordinates (top-left origin). On multi-display setups, the Y
        // origins differ for secondary displays, which breaks cursor-contains checks
        // and downstream coordinate conversions.
        var nsScreenByDisplayID: [CGDirectDisplayID: NSScreen] = [:]
        for screen in NSScreen.screens {
            if let screenNumber = screen.deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? CGDirectDisplayID {
                nsScreenByDisplayID[screenNumber] = screen
            }
        }

        // Sort displays so the cursor screen is always first
        let sortedDisplays = content.displays.sorted { displayA, displayB in
            let frameA = nsScreenByDisplayID[displayA.displayID]?.frame ?? displayA.frame
            let frameB = nsScreenByDisplayID[displayB.displayID]?.frame ?? displayB.frame
            let aContainsCursor = frameA.contains(mouseLocation)
            let bContainsCursor = frameB.contains(mouseLocation)
            if aContainsCursor != bContainsCursor { return aContainsCursor }
            return false
        }

        if let focusRegion,
           let regionDisplay = content.displays.first(where: { display in
               let frame = nsScreenByDisplayID[display.displayID]?.frame ?? display.frame
               return frame.intersects(focusRegion)
           }),
           let regionScreenFrame = nsScreenByDisplayID[regionDisplay.displayID]?.frame {
            return [try await captureFocusRegion(
                focusRegion.intersection(regionScreenFrame),
                display: regionDisplay,
                displayScreenFrame: regionScreenFrame,
                excludingWindows: ownAppWindows
            )]
        }

        var capturedScreens: [CompanionScreenCapture] = []

        for (displayIndex, display) in sortedDisplays.enumerated() {
            // Use NSScreen.frame (AppKit coordinates, bottom-left origin) so
            // displayFrame is in the same coordinate system as NSEvent.mouseLocation
            // and the overlay window's screenFrame in BlueCursorView.
            let displayFrame = nsScreenByDisplayID[display.displayID]?.frame
                ?? CGRect(x: display.frame.origin.x, y: display.frame.origin.y,
                          width: CGFloat(display.width), height: CGFloat(display.height))
            let isCursorScreen = displayFrame.contains(mouseLocation)

            let filter = SCContentFilter(display: display, excludingWindows: ownAppWindows)

            let configuration = SCStreamConfiguration()
            // Smaller images upload and process faster. The cursor screen keeps
            // enough detail to read UI labels; other screens are context only.
            let maxDimension = isCursorScreen ? 1280 : 960
            let aspectRatio = CGFloat(display.width) / CGFloat(display.height)
            if display.width >= display.height {
                configuration.width = maxDimension
                configuration.height = Int(CGFloat(maxDimension) / aspectRatio)
            } else {
                configuration.height = maxDimension
                configuration.width = Int(CGFloat(maxDimension) * aspectRatio)
            }

            let cgImage = try await SCScreenshotManager.captureImage(
                contentFilter: filter,
                configuration: configuration
            )

            guard let jpegData = NSBitmapImageRep(cgImage: cgImage)
                    .representation(using: .jpeg, properties: [.compressionFactor: 0.7]) else {
                continue
            }

            let screenLabel: String
            if sortedDisplays.count == 1 {
                screenLabel = "user's screen (cursor is here)"
            } else if isCursorScreen {
                screenLabel = "screen \(displayIndex + 1) of \(sortedDisplays.count) — cursor is on this screen (primary focus)"
            } else {
                screenLabel = "screen \(displayIndex + 1) of \(sortedDisplays.count) — secondary screen"
            }

            capturedScreens.append(CompanionScreenCapture(
                imageData: jpegData,
                label: screenLabel,
                isCursorScreen: isCursorScreen,
                displayWidthInPoints: Int(displayFrame.width),
                displayHeightInPoints: Int(displayFrame.height),
                displayFrame: displayFrame,
                screenshotWidthInPixels: configuration.width,
                screenshotHeightInPixels: configuration.height
            ))
        }

        guard !capturedScreens.isEmpty else {
            throw NSError(domain: "CompanionScreenCapture", code: -2,
                          userInfo: [NSLocalizedDescriptionKey: "Failed to capture any screen"])
        }

        return capturedScreens
    }

    private static func captureFocusRegion(
        _ focusRegion: CGRect,
        display: SCDisplay,
        displayScreenFrame: CGRect,
        excludingWindows ownAppWindows: [SCWindow]
    ) async throws -> CompanionScreenCapture {
        let filter = SCContentFilter(display: display, excludingWindows: ownAppWindows)
        let configuration = SCStreamConfiguration()

        // sourceRect is in display-local points with a top-left origin.
        configuration.sourceRect = CGRect(
            x: focusRegion.minX - displayScreenFrame.minX,
            y: displayScreenFrame.maxY - focusRegion.maxY,
            width: focusRegion.width,
            height: focusRegion.height
        )

        // Capture at Retina detail, capped so uploads stay small.
        let backingScale = NSScreen.screens.first(where: { $0.frame == displayScreenFrame })?.backingScaleFactor ?? 2
        let maxDimension: CGFloat = 1600
        let scaleToFit = min(backingScale, maxDimension / max(focusRegion.width, focusRegion.height))
        configuration.width = max(1, Int(focusRegion.width * scaleToFit))
        configuration.height = max(1, Int(focusRegion.height * scaleToFit))

        let cgImage = try await SCScreenshotManager.captureImage(contentFilter: filter, configuration: configuration)
        print("🔲 Captured focus area: \(configuration.width)×\(configuration.height) px")
        guard let jpegData = NSBitmapImageRep(cgImage: cgImage)
                .representation(using: .jpeg, properties: [.compressionFactor: 0.8]) else {
            throw NSError(domain: "CompanionScreenCapture", code: -3,
                          userInfo: [NSLocalizedDescriptionKey: "Failed to encode the selected area"])
        }

        return CompanionScreenCapture(
            imageData: jpegData,
            label: "the area of the screen the user selected (focus on this)",
            isCursorScreen: true,
            displayWidthInPoints: Int(focusRegion.width),
            displayHeightInPoints: Int(focusRegion.height),
            displayFrame: focusRegion,
            screenshotWidthInPixels: configuration.width,
            screenshotHeightInPixels: configuration.height
        )
    }
}
