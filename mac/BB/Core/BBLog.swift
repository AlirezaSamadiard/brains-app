//
//  BBLog.swift
//  BB
//
//  BB's diagnostic log. Every `print` in the app also lands in
//  ~/Library/Logs/BB/BB.log so problems (permissions, network, speech) can be
//  diagnosed after the fact. Kept local, rotated at 2 MB, never uploaded.
//  API keys are never printed anywhere in the app.
//

import Foundation

enum BBLog {
    static let logFileURL: URL = {
        let logsDirectoryURL = FileManager.default.urls(for: .libraryDirectory, in: .userDomainMask)[0]
            .appendingPathComponent("Logs/Brains", isDirectory: true)
        try? FileManager.default.createDirectory(at: logsDirectoryURL, withIntermediateDirectories: true)
        return logsDirectoryURL.appendingPathComponent("BB.log")
    }()

    private static let writeQueue = DispatchQueue(label: "com.brainsbalance.bb.log")
    private static let maximumLogFileBytes = 2_000_000
    private static let timestampFormatter: ISO8601DateFormatter = {
        let formatter = ISO8601DateFormatter()
        formatter.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
        return formatter
    }()

    static func write(_ message: String) {
        let line = "\(timestampFormatter.string(from: Date())) \(message)\n"
        writeQueue.async {
            let fileManager = FileManager.default
            if let attributes = try? fileManager.attributesOfItem(atPath: logFileURL.path),
               let fileSize = attributes[.size] as? Int, fileSize > maximumLogFileBytes {
                let previousLogURL = logFileURL.deletingPathExtension().appendingPathExtension("previous.log")
                try? fileManager.removeItem(at: previousLogURL)
                try? fileManager.moveItem(at: logFileURL, to: previousLogURL)
            }
            if let fileHandle = try? FileHandle(forWritingTo: logFileURL) {
                fileHandle.seekToEndOfFile()
                fileHandle.write(Data(line.utf8))
                try? fileHandle.close()
            } else {
                try? Data(line.utf8).write(to: logFileURL)
            }
        }
    }
}

/// Module-wide `print` that also writes to BB's log file.
func print(_ items: Any..., separator: String = " ", terminator: String = "\n") {
    let message = items.map { "\($0)" }.joined(separator: separator)
    Swift.print(message, terminator: terminator)
    BBLog.write(message)
}
