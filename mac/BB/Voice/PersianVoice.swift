//
//  PersianVoice.swift
//  BB
//
//  BB's Persian voices: Microsoft's neural Dilara (female) and Farid (male),
//  the most human-sounding Persian voices available. They run through Azure
//  Speech with the user's own free key (F0 tier: 500,000 characters a month),
//  so no Persian voice files ship with or are downloaded by the app.
//

import Foundation

enum PersianVoice: String, CaseIterable, Identifiable {
    case dilara
    case farid

    var id: String { rawValue }

    static let userDefaultsKey = "bbPersianVoice"

    /// The chosen voice. Before the user picks one, it follows the
    /// Female / Male English setting.
    static var current: PersianVoice {
        if let storedRawValue = UserDefaults.standard.string(forKey: userDefaultsKey),
           let storedVoice = PersianVoice(rawValue: storedRawValue) {
            return storedVoice
        }
        return BuddyVoiceGender.current == .male ? .farid : .dilara
    }

    var isFemale: Bool { self == .dilara }

    var displayName: String {
        switch self {
        case .dilara: return "Dilara · دلارا"
        case .farid: return "Farid · فرید"
        }
    }

    var summary: String {
        switch self {
        case .dilara: return "Female · warm and natural"
        case .farid: return "Male · calm and natural"
        }
    }

    var azureVoiceName: String {
        switch self {
        case .dilara: return "fa-IR-DilaraNeural"
        case .farid: return "fa-IR-FaridNeural"
        }
    }

    static let previewSentence = "سلام! من برینز هستم، دستیار شما. هر وقت سؤالی داشتید، کافیه از من بپرسید."
}
