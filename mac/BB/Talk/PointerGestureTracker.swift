//
//  PointerGestureTracker.swift
//  BB
//
//  "Circle to ask": while the user holds ⌃⌥, every mouse
//  movement is recorded. On release, a loop / scribble around something
//  becomes the area BB explains; otherwise the spot under the pointer is what
//  "this" refers to. Mouse movement monitors need no extra permission.
//

import AppKit

enum PointerGesture {
    /// The user drew around an area (AppKit global coordinates).
    case circledArea(CGRect)
    /// No real drawing — the pointer's resting point (AppKit global coordinates).
    case hoveredPoint(CGPoint)
}

@MainActor
final class PointerGestureTracker {
    /// Points of the trail being drawn, for the glowing stroke on screen.
    private(set) var trailPoints: [CGPoint] = []
    var onTrailChanged: (([CGPoint]) -> Void)?

    private var globalMouseMonitor: Any?
    private var localMouseMonitor: Any?

    func beginTracking() {
        stopMonitors()
        trailPoints = [NSEvent.mouseLocation]
        onTrailChanged?(trailPoints)

        let trackedEventTypes: NSEvent.EventTypeMask = [.mouseMoved, .leftMouseDragged, .rightMouseDragged, .otherMouseDragged]
        globalMouseMonitor = NSEvent.addGlobalMonitorForEvents(matching: trackedEventTypes) { [weak self] _ in
            Task { @MainActor in self?.recordCurrentMouseLocation() }
        }
        localMouseMonitor = NSEvent.addLocalMonitorForEvents(matching: trackedEventTypes) { [weak self] event in
            Task { @MainActor in self?.recordCurrentMouseLocation() }
            return event
        }
    }

    /// Stops recording and classifies what the user did.
    func endTracking() -> PointerGesture {
        recordCurrentMouseLocation()
        stopMonitors()
        let gesture = Self.classify(trailPoints)
        if case .circledArea = gesture { lastCircle = trailPoints } else { lastCircle = [] }
        return gesture
    }

    /// The loop of the last circle the user drew (AppKit global coordinates), so
    /// only what's inside it counts.
    private(set) var lastCircle: [CGPoint] = []

    func clearTrail() {
        trailPoints = []
        onTrailChanged?(trailPoints)
    }

    private func recordCurrentMouseLocation() {
        let mouseLocation = NSEvent.mouseLocation
        if let lastPoint = trailPoints.last, hypot(mouseLocation.x - lastPoint.x, mouseLocation.y - lastPoint.y) < 2 {
            return
        }
        trailPoints.append(mouseLocation)
        // A trail of a few hundred points is plenty for any gesture.
        if trailPoints.count > 600 { trailPoints.removeFirst(trailPoints.count - 600) }
        onTrailChanged?(trailPoints)
    }

    private func stopMonitors() {
        if let globalMouseMonitor { NSEvent.removeMonitor(globalMouseMonitor) }
        if let localMouseMonitor { NSEvent.removeMonitor(localMouseMonitor) }
        globalMouseMonitor = nil
        localMouseMonitor = nil
    }

    /// A circle, box or scribble around something counts as an area: the
    /// trail must cover at least ~30pt and travel well beyond a straight line.
    private static func classify(_ points: [CGPoint]) -> PointerGesture {
        let restingPoint = points.last ?? NSEvent.mouseLocation
        guard points.count >= 6 else { return .hoveredPoint(restingPoint) }

        let minimumX = points.map(\.x).min() ?? 0
        let maximumX = points.map(\.x).max() ?? 0
        let minimumY = points.map(\.y).min() ?? 0
        let maximumY = points.map(\.y).max() ?? 0
        let boundingRect = CGRect(x: minimumX, y: minimumY, width: maximumX - minimumX, height: maximumY - minimumY)
        let longestSide = max(boundingRect.width, boundingRect.height)
        let shortestSide = min(boundingRect.width, boundingRect.height)

        var pathLength: CGFloat = 0
        for pointIndex in 1..<points.count {
            pathLength += hypot(points[pointIndex].x - points[pointIndex - 1].x, points[pointIndex].y - points[pointIndex - 1].y)
        }

        let isAreaGesture = longestSide >= 30 && shortestSide >= 14 && pathLength >= 1.6 * longestSide
        guard isAreaGesture else { return .hoveredPoint(restingPoint) }
        // Pad a little so things on the edge of the loop are included.
        return .circledArea(boundingRect.insetBy(dx: -14, dy: -14))
    }
}
