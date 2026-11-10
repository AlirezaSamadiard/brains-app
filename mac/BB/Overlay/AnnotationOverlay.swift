//
//  AnnotationOverlay.swift
//  BB
//
//  Draws BB's on-screen guidance: glowing highlight boxes around UI elements
//  and numbered step markers for walkthroughs ("1 → open this menu, 2 → pick
//  this"). Click-through windows, one per screen, so they never block the user.
//

import AppKit
import SwiftUI

struct ScreenAnnotation: Identifiable, Equatable {
    enum Kind: Equatable {
        /// Rectangle in AppKit global coordinates.
        case highlight(CGRect)
        /// Numbered marker centered on an AppKit global point.
        case step(number: Int, point: CGPoint)
        /// Hand-drawn yellow ring around a spot (AppKit global rect).
        case circle(CGRect)
        /// A small handwritten label pinned to a point (AppKit global).
        case callout(CGPoint)
    }

    let id = UUID()
    let kind: Kind
    let label: String
}

@MainActor
final class AnnotationOverlayController {
    private var overlayWindows: [NSWindow] = []

    func show(_ annotations: [ScreenAnnotation]) {
        clear()
        guard !annotations.isEmpty else { return }

        for screen in NSScreen.screens {
            let annotationsOnScreen = annotations.filter { annotation in
                switch annotation.kind {
                case .highlight(let rect), .circle(let rect): return screen.frame.intersects(rect)
                case .step(_, let point), .callout(let point): return screen.frame.contains(point)
                }
            }
            guard !annotationsOnScreen.isEmpty else { continue }

            let window = NSWindow(contentRect: screen.frame, styleMask: .borderless, backing: .buffered, defer: false)
            window.isOpaque = false
            window.backgroundColor = .clear
            window.ignoresMouseEvents = true
            window.hasShadow = false
            window.level = .screenSaver
            window.collectionBehavior = [.canJoinAllSpaces, .stationary, .fullScreenAuxiliary]
            window.contentView = NSHostingView(rootView: AnnotationCanvasView(annotations: annotationsOnScreen, screenFrame: screen.frame))
            window.orderFrontRegardless()
            overlayWindows.append(window)
        }
    }

    func clear() {
        overlayWindows.forEach { $0.orderOut(nil) }
        overlayWindows.removeAll()
    }
}

private struct AnnotationCanvasView: View {
    let annotations: [ScreenAnnotation]
    let screenFrame: CGRect
    @State private var hasAppeared = false

    /// AppKit global (bottom-left origin) → this window's SwiftUI space (top-left).
    private func localPoint(_ globalPoint: CGPoint) -> CGPoint {
        CGPoint(x: globalPoint.x - screenFrame.minX, y: screenFrame.maxY - globalPoint.y)
    }

    /// Keeps each label on the screen and clear of the others: it flips to the
    /// other side near the right edge, and neighbors step up out of each other's way.
    private var calloutPlacements: [UUID: CalloutLabelView.Placement] {
        var placements: [UUID: CalloutLabelView.Placement] = [:]
        var placedLabelRects: [CGRect] = []
        let callouts: [(id: UUID, point: CGPoint, text: String)] = annotations.compactMap { annotation in
            if case .callout(let globalPoint) = annotation.kind { return (annotation.id, localPoint(globalPoint), annotation.label) }
            return nil
        }
        for callout in callouts.sorted(by: { $0.point.y > $1.point.y }) {
            let labelWidth = CGFloat(callout.text.count) * 8 + 20
            let flipsLeft = callout.point.x + 28 + labelWidth > screenFrame.width - 8
            var lift: CGFloat = 0
            var rect: CGRect
            repeat {
                rect = CGRect(x: flipsLeft ? callout.point.x - 28 - labelWidth : callout.point.x + 28,
                              y: callout.point.y - 44 - lift, width: labelWidth, height: 26)
                if placedLabelRects.contains(where: { $0.intersects(rect) }) { lift += 28 } else { break }
            } while lift < 300
            // Near the top of the screen, hang it below the dot instead.
            if rect.minY < 30 { lift = -70 }
            placedLabelRects.append(rect)
            placements[callout.id] = .init(flipsLeft: flipsLeft, liftsBy: lift)
        }
        return placements
    }

    var body: some View {
        ZStack(alignment: .topLeading) {
            Color.clear
            ForEach(annotations) { annotation in
                switch annotation.kind {
                case .highlight(let globalRect):
                    let topLeft = localPoint(CGPoint(x: globalRect.minX, y: globalRect.maxY))
                    HighlightBoxView(label: annotation.label)
                        .frame(width: globalRect.width + 12, height: globalRect.height + 12)
                        .position(x: topLeft.x + globalRect.width / 2, y: topLeft.y + globalRect.height / 2)
                case .step(let number, let globalPoint):
                    let center = localPoint(globalPoint)
                    StepMarkerView(number: number, label: annotation.label)
                        .position(x: center.x, y: center.y)
                case .circle(let globalRect):
                    let topLeft = localPoint(CGPoint(x: globalRect.minX, y: globalRect.maxY))
                    HandDrawnRingView(seed: annotation.id.hashValue)
                        .frame(width: globalRect.width + 24, height: globalRect.height + 18)
                        .position(x: topLeft.x + globalRect.width / 2, y: topLeft.y + globalRect.height / 2)
                case .callout(let globalPoint):
                    let point = localPoint(globalPoint)
                    let placement = calloutPlacements[annotation.id] ?? .init(flipsLeft: false, liftsBy: 0)
                    CalloutLabelView(text: annotation.label, flipsLeft: placement.flipsLeft, liftsBy: placement.liftsBy)
                        .position(x: point.x, y: point.y)
                }
            }
        }
        .frame(width: screenFrame.width, height: screenFrame.height)
        .opacity(hasAppeared ? 1 : 0)
        .scaleEffect(hasAppeared ? 1 : 0.98)
        .onAppear {
            withAnimation(.easeOut(duration: 0.22)) { hasAppeared = true }
        }
    }
}

private struct HighlightBoxView: View {
    let label: String
    @State private var isPulsing = false

    var body: some View {
        ZStack(alignment: .topLeading) {
            RoundedRectangle(cornerRadius: 10, style: .continuous)
                .fill(BBCursorColor.current.color.opacity(0.10))
            RoundedRectangle(cornerRadius: 10, style: .continuous)
                .stroke(BBCursorColor.current.color, lineWidth: 3)
                .shadow(color: BBCursorColor.current.glowColor.opacity(isPulsing ? 0.95 : 0.4), radius: isPulsing ? 12 : 5)
            if !label.isEmpty {
                Text(label)
                    .font(.system(size: 11, weight: .semibold))
                    .foregroundColor(.white)
                    .padding(.horizontal, 7)
                    .padding(.vertical, 3)
                    .background(Capsule().fill(BBCursorColor.current.color))
                    .fixedSize()
                    .offset(x: 6, y: -22)
            }
        }
        .onAppear {
            withAnimation(.easeInOut(duration: 0.9).repeatForever(autoreverses: true)) { isPulsing = true }
        }
    }
}

private struct StepMarkerView: View {
    let number: Int
    let label: String

    var body: some View {
        HStack(spacing: 6) {
            Text("\(number)")
                .font(.system(size: 13, weight: .heavy, design: .rounded))
                .foregroundColor(.white)
                .frame(width: 26, height: 26)
                .background(
                    Circle()
                        .fill(LinearGradient(colors: [BBCursorColor.current.color.opacity(0.75), BBCursorColor.current.color], startPoint: .top, endPoint: .bottom))
                        .shadow(color: BBCursorColor.current.glowColor.opacity(0.8), radius: 6)
                )
                .overlay(Circle().stroke(Color.white.opacity(0.85), lineWidth: 2))
            if !label.isEmpty {
                Text(label)
                    .font(.system(size: 12, weight: .semibold))
                    .foregroundColor(.white)
                    .padding(.horizontal, 8)
                    .padding(.vertical, 4)
                    .background(Capsule().fill(Color.black.opacity(0.75)))
                    .fixedSize()
            }
        }
        // Keep the number itself centered on the target point.
        .offset(x: label.isEmpty ? 0 : (CGFloat(label.count) * 3.4 + 8))
    }
}

/// A teacher's yellow pen circling something: a slightly uneven ring that draws itself.
struct HandDrawnRingView: View {
    let seed: Int
    @State private var progress: CGFloat = 0

    var body: some View {
        GeometryReader { geometry in
            let rect = CGRect(origin: .zero, size: geometry.size)
            ringPath(in: rect)
                .trim(from: 0, to: progress)
                .stroke(Color(hex: "#E8B923").opacity(0.9), style: StrokeStyle(lineWidth: 3.2, lineCap: .round, lineJoin: .round))
                .shadow(color: Color.black.opacity(0.15), radius: 1, y: 1)
        }
        .onAppear { withAnimation(.easeOut(duration: 0.55)) { progress = 1 } }
    }

    private func ringPath(in rect: CGRect) -> Path {
        var random = SeededRandom(seed: UInt64(bitPattern: Int64(seed)))
        var path = Path()
        let startAngle = random.next(in: -2.4...(-1.6))
        let steps = 48
        // A little more than a full turn, so the ends overlap like a real pen stroke.
        for step in 0...steps + 5 {
            let angle = startAngle + Double(step) / Double(steps) * 2 * .pi
            let wobble = 1 + random.next(in: -0.035...0.035)
            let point = CGPoint(x: rect.midX + cos(angle) * rect.width / 2 * wobble, y: rect.midY + sin(angle) * rect.height / 2 * wobble)
            if step == 0 { path.move(to: point) } else { path.addLine(to: point) }
        }
        return path
    }
}

/// A small handwritten label on a cream card, with a leader line to a dot on
/// the part it names. The view's center is the dot; `.position` it on the part.
struct CalloutLabelView: View {
    struct Placement { let flipsLeft: Bool; let liftsBy: CGFloat }
    let text: String
    var flipsLeft = false
    var liftsBy: CGFloat = 0
    @State private var isVisible = false

    var body: some View {
        let direction: CGFloat = flipsLeft ? -1 : 1
        let labelEnd = CGPoint(x: 26 * direction, y: -28 - liftsBy)
        ZStack {
            Path { path in
                path.move(to: .zero)
                path.addLine(to: labelEnd)
            }
            .trim(from: 0, to: isVisible ? 1 : 0)
            .stroke(Color.white, style: StrokeStyle(lineWidth: 2, lineCap: .round))
            .shadow(color: Color.black.opacity(0.6), radius: 1)
            .frame(width: 0, height: 0)
            Circle()
                .fill(Color(hex: "#E8B923"))
                .overlay(Circle().stroke(Color.white, lineWidth: 1.5))
                .frame(width: 10, height: 10)
            Text(text)
                .font(SpokenLanguage.detect(in: text) == .persian ? .custom("Vazirmatn", size: 13) : .custom("Patrick Hand", size: 16))
                .foregroundColor(Color(hex: "#2B2B2B"))
                .padding(.horizontal, 7)
                .padding(.vertical, 2)
                .background(RoundedRectangle(cornerRadius: 4).fill(Color(hex: "#FBF8EF")))
                .overlay(RoundedRectangle(cornerRadius: 4).stroke(Color(hex: "#2B2B2B").opacity(0.55), lineWidth: 1))
                .shadow(color: Color.black.opacity(0.18), radius: 3, y: 1)
                .fixedSize()
                .background(GeometryReader { geometry in
                    Color.clear.preference(key: CalloutWidthKey.self, value: geometry.size.width)
                })
                .modifier(CalloutOffset(end: labelEnd, flipsLeft: flipsLeft))
                .opacity(isVisible ? 1 : 0)
        }
        .frame(width: 0, height: 0)
        .onAppear { withAnimation(.easeOut(duration: 0.35)) { isVisible = true } }
    }
}

private struct CalloutWidthKey: PreferenceKey {
    static let defaultValue: CGFloat = 0
    static func reduce(value: inout CGFloat, nextValue: () -> CGFloat) { value = max(value, nextValue()) }
}

/// Puts the label's near edge at the end of the leader line, whatever its width.
private struct CalloutOffset: ViewModifier {
    let end: CGPoint
    let flipsLeft: Bool
    @State private var width: CGFloat = 0

    func body(content: Content) -> some View {
        content
            .onPreferenceChange(CalloutWidthKey.self) { width = $0 }
            .offset(x: end.x + (flipsLeft ? -width / 2 : width / 2), y: end.y - 8)
    }
}
