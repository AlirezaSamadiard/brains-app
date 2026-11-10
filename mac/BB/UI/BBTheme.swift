//
//  BBTheme.swift
//  BB
//
//  Light / dark theme for BB's windows, and the fonts that make Persian look
//  right. Every window color is "adaptive": it resolves differently in light
//  and dark appearance, so one design works in both. Buttons follow the BB
//  brand — black on light, white on dark.
//

import AppKit
import CoreText
import SwiftUI

// MARK: - Appearance

enum BBAppearance: String, CaseIterable {
    case system
    case light
    case dark

    static var current: BBAppearance {
        BBAppearance(rawValue: UserDefaults.standard.string(forKey: "bbAppearance") ?? "") ?? .system
    }

    var displayName: String {
        switch self {
        case .system: return "Auto"
        case .light: return "Light"
        case .dark: return "Dark"
        }
    }

    var symbolName: String {
        switch self {
        case .system: return "circle.lefthalf.filled"
        case .light: return "sun.max.fill"
        case .dark: return "moon.fill"
        }
    }

    /// The next mode for the sidebar's one-tap theme button.
    var next: BBAppearance {
        switch self {
        case .system: return .light
        case .light: return .dark
        case .dark: return .system
        }
    }

    /// Applies the choice app-wide (nil = follow macOS).
    @MainActor
    static func apply(_ appearance: BBAppearance) {
        UserDefaults.standard.set(appearance.rawValue, forKey: "bbAppearance")
        switch appearance {
        case .system: NSApp.appearance = nil
        case .light: NSApp.appearance = NSAppearance(named: .aqua)
        case .dark: NSApp.appearance = NSAppearance(named: .darkAqua)
        }
    }
}

// MARK: - Adaptive Colors

extension NSColor {
    convenience init(bbHex hexString: String, alpha: CGFloat = 1) {
        let hexDigits = hexString.trimmingCharacters(in: CharacterSet(charactersIn: "#"))
        var hexValue: UInt64 = 0
        Scanner(string: hexDigits).scanHexInt64(&hexValue)
        self.init(
            srgbRed: CGFloat((hexValue >> 16) & 0xFF) / 255,
            green: CGFloat((hexValue >> 8) & 0xFF) / 255,
            blue: CGFloat(hexValue & 0xFF) / 255,
            alpha: alpha
        )
    }
}

extension Color {
    /// A color that resolves to `light` or `dark` depending on the appearance.
    static func adaptive(light: NSColor, dark: NSColor) -> Color {
        Color(nsColor: NSColor(name: nil) { appearance in
            appearance.bestMatch(from: [.darkAqua, .aqua]) == .darkAqua ? dark : light
        })
    }

    static func adaptive(lightHex: String, darkHex: String) -> Color {
        // Parse once here, not every time the color is resolved.
        let lightColor = NSColor(bbHex: lightHex)
        let darkColor = NSColor(bbHex: darkHex)
        return adaptive(light: lightColor, dark: darkColor)
    }
}

enum BuddyWindowPalette {
    static let windowBackground = Color.adaptive(lightHex: "#F6F6F8", darkHex: "#0E0E10")
    static let sidebarBackground = Color.adaptive(lightHex: "#EDEDF1", darkHex: "#18181B")
    static let cardBackground = Color.adaptive(lightHex: "#FFFFFF", darkHex: "#1F1F23")
    static let rowSelected = Color.adaptive(light: NSColor.black.withAlphaComponent(0.07), dark: NSColor.white.withAlphaComponent(0.07))
    static let rowHover = Color.adaptive(light: NSColor.black.withAlphaComponent(0.04), dark: NSColor.white.withAlphaComponent(0.04))
    static let hairline = Color.adaptive(light: NSColor.black.withAlphaComponent(0.09), dark: NSColor.white.withAlphaComponent(0.07))
    /// Quiet backgrounds for chips, keys and secondary buttons.
    static let subtleFill = Color.adaptive(light: NSColor.black.withAlphaComponent(0.05), dark: NSColor.white.withAlphaComponent(0.06))
    static let subtleFillStrong = Color.adaptive(light: NSColor.black.withAlphaComponent(0.09), dark: NSColor.white.withAlphaComponent(0.1))
    static let subtleStroke = Color.adaptive(light: NSColor.black.withAlphaComponent(0.12), dark: NSColor.white.withAlphaComponent(0.14))
    static let textPrimary = Color.adaptive(lightHex: "#111114", darkHex: "#F2F2F5")
    static let textSecondary = Color.adaptive(lightHex: "#52525C", darkHex: "#A1A1AA")
    static let textTertiary = Color.adaptive(lightHex: "#8A8A96", darkHex: "#6B6B75")
    /// Primary buttons in the BB brand: black on light, white on dark.
    static let pillTop = Color.adaptive(lightHex: "#2A2A31", darkHex: "#FFFFFF")
    static let pillBottom = Color.adaptive(lightHex: "#0B0B0E", darkHex: "#DCDCE3")
    static let buttonLabel = Color.adaptive(lightHex: "#FFFFFF", darkHex: "#0B0B0E")
    /// Links and highlighted text — the same ink as primary buttons.
    static let accentText = Color.adaptive(lightHex: "#111114", darkHex: "#FFFFFF")
    static let userBubble = Color.adaptive(lightHex: "#111114", darkHex: "#F2F2F5")
    static let userBubbleText = Color.adaptive(lightHex: "#FFFFFF", darkHex: "#0B0B0E")
    static let buttonGlow = Color.adaptive(light: NSColor.black.withAlphaComponent(0.25), dark: NSColor.white.withAlphaComponent(0.25))
}

// MARK: - Persian-Friendly Fonts

enum BBFonts {
    /// Registers the bundled fonts (SIL OFL) once at launch: Vazirmatn for
    /// Persian and Patrick Hand for the whiteboard's handwriting.
    static func registerBundledFonts() {
        for fontName in ["Vazirmatn", "PatrickHand-Regular"] {
            let fontURL = Bundle.main.url(forResource: fontName, withExtension: "ttf")
                ?? ProcessInfo.processInfo.environment["BB_PREVIEW_RESOURCES"].map { URL(fileURLWithPath: $0).appendingPathComponent("Fonts/\(fontName).ttf") }
            guard let fontURL else { continue }
            CTFontManagerRegisterFontsForURL(fontURL as CFURL, .process, nil)
        }
    }

    /// System font for Latin text with Vazirmatn cascaded in for Persian
    /// letters, so mixed English + فارسی text looks right in one line.
    static func nsFont(size: CGFloat, weight: NSFont.Weight = .regular) -> NSFont {
        let cacheKey = "\(size)-\(weight.rawValue)"
        fontCacheLock.lock()
        defer { fontCacheLock.unlock() }
        if let cachedFont = nsFontCache[cacheKey] { return cachedFont }
        let font = makeNSFont(size: size, weight: weight)
        nsFontCache[cacheKey] = font
        return font
    }

    /// Building a cascading font is slow and views ask for one on every redraw.
    private static let fontCacheLock = NSLock()
    nonisolated(unsafe) private static var nsFontCache: [String: NSFont] = [:]
    nonisolated(unsafe) private static var swiftUIFontCache: [String: Font] = [:]

    private static func makeNSFont(size: CGFloat, weight: NSFont.Weight) -> NSFont {
        let systemFont = NSFont.systemFont(ofSize: size, weight: weight)
        let persianFontDescriptor = NSFontDescriptor(fontAttributes: [
            .family: "Vazirmatn",
            .traits: [NSFontDescriptor.TraitKey.weight: weight.rawValue]
        ])
        let cascadingDescriptor = systemFont.fontDescriptor.addingAttributes([.cascadeList: [persianFontDescriptor]])
        return NSFont(descriptor: cascadingDescriptor, size: size) ?? systemFont
    }

    static func font(size: CGFloat, weight: NSFont.Weight = .regular) -> Font {
        let cacheKey = "\(size)-\(weight.rawValue)"
        let baseFont = nsFont(size: size, weight: weight)
        fontCacheLock.lock()
        defer { fontCacheLock.unlock() }
        if let cachedFont = swiftUIFontCache[cacheKey] { return cachedFont }
        let font = Font(baseFont)
        swiftUIFontCache[cacheKey] = font
        return font
    }
}


// MARK: - Cursor Color

/// The color of BB's on-screen pointer (and its speech bubbles, trail,
/// highlights and focus outline). Chosen in Settings › Cursor.
enum BBCursorColor: String, CaseIterable {
    case blue
    case red
    case green
    case purple
    case yellow
    case black

    static var current: BBCursorColor {
        BBCursorColor(rawValue: UserDefaults.standard.string(forKey: "bbCursorColor") ?? "") ?? .blue
    }

    var displayName: String { rawValue.capitalized }

    var color: Color {
        switch self {
        case .blue: return Color(hex: "#3380FF")
        case .red: return Color(hex: "#FF3B4E")
        case .green: return Color(hex: "#22C55E")
        case .purple: return Color(hex: "#A855F7")
        case .yellow: return Color(hex: "#F5B400")
        case .black: return Color(hex: "#111114")
        }
    }

    /// Black would vanish on dark screens, so it glows white instead.
    var glowColor: Color {
        self == .black ? Color.white.opacity(0.9) : color
    }

    /// Readable text on top of the color (speech bubbles).
    var labelColor: Color {
        self == .yellow ? Color(hex: "#1A1400") : .white
    }
}
