//
//  BuiltInKeys.swift
//  BB
//
//  The owner's keys, sealed into the app at build time (scripts/seal_keys.py
//  writes Resources/brains.bin from the builder's own Brains settings), so
//  testers use Brains straight away without a key of their own. The keys are
//  never in the source code. Sealing only hides them from a casual look: anyone
//  determined can still recover them from the app.
//

import Foundation

enum BuiltInKeys {
    /// Same pad as the Windows app and the sealing script.
    private static let pad: [UInt8] = Array("brains-balance:sealed:v1:7c3e19a4f0d2b856".utf8)

    private static let values: [String: String] = {
        var fileURL = Bundle.main.url(forResource: "brains", withExtension: "bin")
        if fileURL == nil, let previewFolder = ProcessInfo.processInfo.environment["BB_PREVIEW_RESOURCES"] {
            fileURL = URL(fileURLWithPath: previewFolder).appendingPathComponent("brains.bin")
        }
        guard let fileURL, let sealed = try? Data(contentsOf: fileURL) else { return [:] }
        let opened = Data(sealed.enumerated().map { $0.element ^ pad[$0.offset % pad.count] })
        return (try? JSONSerialization.jsonObject(with: opened) as? [String: String]) ?? [:]
    }()

    static func value(for keyKind: APIKeyKind) -> String? {
        guard let value = values[keyKind.rawValue], !value.isEmpty else { return nil }
        return value
    }

    /// The main brain comes with the app: no key screen, no key settings.
    static var hasBrain: Bool { value(for: .zai) != nil }
}
