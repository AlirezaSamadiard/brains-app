//
//  BuddyMascotView.swift
//  BB
//
//  BB's character: the BrainsBalance avatar. One glyph (Resources/brain.png,
//  used as a template mask) brought to life with mood animations — it
//  breathes when idle, sends out rings while listening, shimmers while
//  thinking, and bounces with the voice while talking.
//

import AppKit
import SwiftUI

enum BuddyMascotMood: Equatable {
    case idle
    case listening
    case thinking
    case talking
    case pointing
}

/// Shared accent colors (also used by highlights, the area selector and bubbles).
enum BuddyMascotPalette {
    static let bodyTop = Color(hex: "#B9A8FF")
    static let bodyBottom = Color(hex: "#4C8DFF")
    static let glow = Color(hex: "#7E8CFF")
    static let blush = Color(hex: "#FF8FB1")
    static let ink = Color(hex: "#1B1640")
    /// The brain itself follows the BB brand: white-ish on dark, ink on light.
    static let brainTop = Color.adaptive(lightHex: "#26262E", darkHex: "#FFFFFF")
    static let brainBottom = Color.adaptive(lightHex: "#3A3A44", darkHex: "#E4E4EC")
    static let brainGlow = Color.adaptive(lightHex: "#9A9AA8", darkHex: "#C8C8D4")
}

/// BB's character: the boy in the red "B" shirt. Head-and-shoulders for the
/// big mascot (home, welcome), his face in a circle for small sizes.
enum BBCharacter {
    static let bust: NSImage? = load("character-bust")
    static let face: NSImage? = load("character-face")
    /// Head to chest, so the "B" on his shirt shows (buddy avatars).
    static let avatar: NSImage? = load("character-avatar")

    private static func load(_ name: String) -> NSImage? {
        if let bundledImage = Bundle.main.image(forResource: name) { return bundledImage }
        // Offscreen design previews (no app bundle) point at the folder directly.
        if let previewFolder = ProcessInfo.processInfo.environment["BB_PREVIEW_RESOURCES"] {
            return NSImage(contentsOfFile: "\(previewFolder)/\(name).png")
        }
        return nil
    }

    /// Below this size only the face is readable.
    static let faceOnlyBelowSize: CGFloat = 40
}

/// The character's face in a circle (chat avatar, status pill, BB's buddy avatar).
struct BBCharacterFaceView: View {
    var size: CGFloat

    var body: some View {
        Group {
            if let face = BBCharacter.face {
                Image(nsImage: face)
                    .resizable()
                    .interpolation(.high)
                    .scaledToFill()
            } else {
                Color(hex: "#6E7BFF")
            }
        }
        .frame(width: size, height: size)
        .background(Circle().fill(Color(hex: "#E8D9CC")))
        .clipShape(Circle())
    }
}

enum BrainGlyph {
    /// The brain shape as a template image (alpha = shape).
    static let image: NSImage = {
        if let bundledImage = Bundle.main.image(forResource: "brain") {
            bundledImage.isTemplate = true
            return bundledImage
        }
        // Offscreen design previews (no app bundle) can point at the PNG directly.
        if let previewPath = ProcessInfo.processInfo.environment["BB_PREVIEW_AVATAR_PNG"], let previewImage = NSImage(contentsOfFile: previewPath) {
            previewImage.isTemplate = true
            return previewImage
        }
        // Fallback (e.g. offscreen previews without the bundle): SF Symbol brain.
        let symbolImage = NSImage(systemSymbolName: "brain", accessibilityDescription: "Brains") ?? NSImage()
        symbolImage.isTemplate = true
        return symbolImage
    }()
}

/// False while the window showing the brain is hidden or covered, so its
/// animation stops entirely (saves CPU and battery).
private struct BBAnimationsActiveKey: EnvironmentKey {
    static let defaultValue = true
}

extension EnvironmentValues {
    var bbAnimationsActive: Bool {
        get { self[BBAnimationsActiveKey.self] }
        set { self[BBAnimationsActiveKey.self] = newValue }
    }
}

struct BuddyMascotView: View {
    @Environment(\.bbAnimationsActive) private var areAnimationsActive

    var size: CGFloat
    var mood: BuddyMascotMood
    /// Kept for call-site compatibility; the brain doesn't use a pointer.
    var pointerAngleDegrees: Double = -35
    var showsPointer: Bool = true
    /// 0…1 microphone level, drives the listening rings.
    var audioLevel: CGFloat = 0

    var body: some View {
        TimelineView(.animation(minimumInterval: 1.0 / 20.0, paused: !shouldAnimate)) { timeline in
            let time = timeline.date.timeIntervalSinceReferenceDate
            ZStack {
                if mood == .listening {
                    listeningRings(time: time)
                }
                brainBody(time: time)
                if mood == .thinking {
                    thinkingDots(time: time)
                        .offset(x: size * 0.5, y: -size * 0.48)
                }
            }
            .frame(width: size * 1.5, height: size * 1.5)
        }
        .modifier(CoreAnimationBreathingModifier(isBreathing: shouldBreatheWhileIdle))
    }

    /// Frame-by-frame animation only while listening/thinking/talking, and
    /// only while visible. Idle brains don't redraw at all — the big one
    /// breathes with a system animation (runs outside BB, nearly free).
    private var shouldAnimate: Bool {
        areAnimationsActive && mood != .idle
    }

    private var shouldBreatheWhileIdle: Bool {
        areAnimationsActive && mood == .idle && size >= 60
    }



    // MARK: - Brain

    private func brainBody(time: TimeInterval) -> AnyView {
        let breathingScale = 1 + 0.03 * sin(time * 2.0)
        let talkingBounce = mood == .talking ? 0.06 * abs(sin(time * 9)) * (0.6 + 0.4 * abs(sin(time * 3.7))) : 0
        let listeningBoost = mood == .listening ? min(0.12, audioLevel * 0.35) : 0
        let glowStrength: Double = {
            switch mood {
            case .idle: return 0.45 + 0.15 * sin(time * 2.0)
            case .listening: return 0.75
            case .thinking: return 0.55 + 0.3 * sin(time * 5)
            case .talking: return 0.8
            case .pointing: return 0.7
            }
        }()

        if let characterImage = size < BBCharacter.faceOnlyBelowSize ? BBCharacter.face : BBCharacter.bust {
            // BB's character, with the same moods: breathing, listening boost
            // and talking bounce (listening rings and thinking dots draw around him).
            let isFaceOnly = size < BBCharacter.faceOnlyBelowSize
            return AnyView(
                ZStack {
                    if isFaceOnly {
                        BBCharacterFaceView(size: size * 1.25)
                    } else {
                        Image(nsImage: characterImage)
                            .resizable()
                            .interpolation(.high)
                            .scaledToFit()
                            .frame(width: size * 1.42, height: size * 1.42)
                            .shadow(color: Color.black.opacity(0.18), radius: size * 0.06, y: size * 0.03)
                    }
                }
                .scaleEffect(breathingScale + talkingBounce * 0.5 + listeningBoost * 0.5)
                .offset(y: -talkingBounce * size * 0.25)
            )
        }

        return AnyView(ZStack {
            // Soft glow behind the brain.
            Image(nsImage: BrainGlyph.image)
                .resizable()
                .renderingMode(.template)
                .foregroundColor(BuddyMascotPalette.brainGlow)
                .frame(width: size, height: size)
                .blur(radius: size * 0.16)
                .opacity(glowStrength)

            // The brain itself: a light gradient, with a moving shine while thinking.
            LinearGradient(
                colors: [BuddyMascotPalette.brainTop, BuddyMascotPalette.brainBottom],
                startPoint: .top,
                endPoint: .bottom
            )
            .overlay(thinkingShimmer(time: time))
            .frame(width: size, height: size)
            .mask(
                Image(nsImage: BrainGlyph.image)
                    .resizable()
                    .renderingMode(.template)
                    .frame(width: size, height: size)
            )
        }
        .scaleEffect(breathingScale + talkingBounce + listeningBoost))
    }

    @ViewBuilder
    private func thinkingShimmer(time: TimeInterval) -> some View {
        if mood == .thinking {
            let shimmerPosition = CGFloat((time * 0.9).truncatingRemainder(dividingBy: 1.6)) - 0.3
            LinearGradient(
                colors: [.clear, BuddyMascotPalette.bodyBottom.opacity(0.85), .clear],
                startPoint: UnitPoint(x: shimmerPosition - 0.25, y: 0),
                endPoint: UnitPoint(x: shimmerPosition + 0.25, y: 1)
            )
        }
    }

    private func listeningRings(time: TimeInterval) -> some View {
        ZStack {
            ForEach(0..<2, id: \.self) { ringIndex in
                let phase = (time * 0.9 + Double(ringIndex) * 0.5).truncatingRemainder(dividingBy: 1)
                Circle()
                    .stroke(BuddyMascotPalette.brainGlow.opacity(0.7 * (1 - phase)), lineWidth: max(1, size * 0.03))
                    .frame(width: size * (0.9 + 0.55 * CGFloat(phase) + min(0.2, audioLevel * 0.6)),
                           height: size * (0.9 + 0.55 * CGFloat(phase) + min(0.2, audioLevel * 0.6)))
            }
        }
    }

    private func thinkingDots(time: TimeInterval) -> some View {
        HStack(spacing: size * 0.05) {
            ForEach(0..<3, id: \.self) { dotIndex in
                Circle()
                    .fill(BuddyMascotPalette.brainTop)
                    .frame(width: max(2, size * 0.08), height: max(2, size * 0.08))
                    .opacity(0.3 + 0.7 * max(0, sin(time * 6 - Double(dotIndex) * 0.9)))
            }
        }
    }
}


// MARK: - Zero-CPU Breathing

/// Gently scales its content up and down with a Core Animation layer
/// animation. The window server runs it, so BB itself does no per-frame work
/// (a SwiftUI repeatForever animation re-lays-out the whole window 60×/s).
private struct CoreAnimationBreathingModifier: ViewModifier {
    let isBreathing: Bool

    func body(content: Content) -> some View {
        if isBreathing {
            CoreAnimationBreathingContainer(content: content)
        } else {
            content
        }
    }
}

private struct CoreAnimationBreathingContainer<Content: View>: NSViewRepresentable {
    let content: Content

    func makeNSView(context: Context) -> BreathingHostView {
        let hostView = BreathingHostView()
        let hostingView = NSHostingView(rootView: content)
        hostingView.translatesAutoresizingMaskIntoConstraints = false
        hostView.addSubview(hostingView)
        NSLayoutConstraint.activate([
            hostingView.leadingAnchor.constraint(equalTo: hostView.leadingAnchor),
            hostingView.trailingAnchor.constraint(equalTo: hostView.trailingAnchor),
            hostingView.topAnchor.constraint(equalTo: hostView.topAnchor),
            hostingView.bottomAnchor.constraint(equalTo: hostView.bottomAnchor)
        ])
        return hostView
    }

    func updateNSView(_ hostView: BreathingHostView, context: Context) {
        (hostView.subviews.first as? NSHostingView<Content>)?.rootView = content
    }

    final class BreathingHostView: NSView {
        override init(frame frameRect: NSRect) {
            super.init(frame: frameRect)
            wantsLayer = true
        }

        required init?(coder: NSCoder) { fatalError("init(coder:) has not been implemented") }

        override func layout() {
            super.layout()
            guard let layer else { return }
            // Scale around the center rather than the corner.
            let centerPoint = CGPoint(x: bounds.midX, y: bounds.midY)
            if layer.anchorPoint != CGPoint(x: 0.5, y: 0.5) {
                layer.anchorPoint = CGPoint(x: 0.5, y: 0.5)
                layer.position = centerPoint
            }
            guard layer.animation(forKey: "breathing") == nil else { return }
            let breathingAnimation = CABasicAnimation(keyPath: "transform.scale")
            breathingAnimation.fromValue = 1.0
            breathingAnimation.toValue = 1.035
            breathingAnimation.duration = 1.6
            breathingAnimation.autoreverses = true
            breathingAnimation.repeatCount = .infinity
            breathingAnimation.timingFunction = CAMediaTimingFunction(name: .easeInEaseOut)
            layer.add(breathingAnimation, forKey: "breathing")
        }
    }
}
