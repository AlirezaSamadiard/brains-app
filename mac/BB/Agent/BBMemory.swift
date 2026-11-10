//
//  BBMemory.swift
//  BB
//
//  BB's long-term memory about the user: a small, human-editable Markdown
//  file (memory.md) of facts like their name, job, preferred language and
//  ongoing projects. BB adds to it when the user says "remember …" (or a job
//  calls the remember tool) and reads it into every conversation.
//

import AppKit
import Foundation

enum BBMemory {
    /// Keep the prompt small: only this many characters of memory are sent.
    private static let maximumPromptCharacterCount = 1800
    private static let maximumFactCount = 80

    static var fileURL: URL {
        let applicationSupportURL = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        return applicationSupportURL.appendingPathComponent("BB/memory.md")
    }

    static var isEnabled: Bool {
        get { UserDefaults.standard.object(forKey: "bbMemoryEnabled") as? Bool ?? true }
        set { UserDefaults.standard.set(newValue, forKey: "bbMemoryEnabled") }
    }

    /// The remembered facts, one per line, newest last.
    static func facts() -> [String] {
        guard let text = try? String(contentsOf: fileURL, encoding: .utf8) else { return [] }
        return text.split(separator: "\n")
            .map { $0.trimmingCharacters(in: .whitespaces) }
            .filter { $0.hasPrefix("- ") }
            .map { String($0.dropFirst(2)) }
    }

    /// Adds a fact (skips near-duplicates). Returns false when nothing was added.
    @discardableResult
    static func remember(_ rawFact: String) -> Bool {
        let fact = rawFact
            .replacingOccurrences(of: "\n", with: " ")
            .trimmingCharacters(in: .whitespacesAndNewlines)
        guard isEnabled, fact.count >= 3, fact.count <= 300 else { return false }
        var currentFacts = facts()
        let normalizedFact = fact.lowercased()
        guard !currentFacts.contains(where: { $0.lowercased() == normalizedFact }) else { return false }
        currentFacts.append(fact)
        if currentFacts.count > maximumFactCount { currentFacts.removeFirst(currentFacts.count - maximumFactCount) }
        write(currentFacts)
        return true
    }

    static func forget(_ fact: String) {
        write(facts().filter { $0 != fact })
    }

    static func forgetEverything() {
        try? FileManager.default.removeItem(at: fileURL)
    }

    static func openInEditor() {
        if !FileManager.default.fileExists(atPath: fileURL.path) { write([]) }
        NSWorkspace.shared.open(fileURL)
    }

    /// The part of the system prompt that tells the model what it remembers.
    static func promptSection(includesTagInstructions: Bool = true) -> String {
        guard isEnabled else { return "" }
        let currentFacts = facts()
        var section = "\n\nwhat you remember about the user (from earlier conversations; use it naturally, don't recite it):\n"
        var factLines: [String] = []
        var characterCount = 0
        for fact in currentFacts.reversed() {
            characterCount += fact.count + 3
            if characterCount > maximumPromptCharacterCount { break }
            factLines.insert("- " + fact, at: 0)
        }
        section += factLines.isEmpty ? "- nothing yet.\n" : factLines.joined(separator: "\n") + "\n"
        guard includesTagInstructions else { return section }
        section += """
        memory: when the user tells you something lasting about themselves (their name, work, goals, preferences, people and projects they care about) or says "remember …", add a tag at the very end of your reply: [REMEMBER:short fact in english or the user's language]. at most one tag per reply, and never for passwords, codes, card numbers or other secrets.
        """
        return section
    }

    private static func write(_ factsToWrite: [String]) {
        try? FileManager.default.createDirectory(at: fileURL.deletingLastPathComponent(), withIntermediateDirectories: true)
        let body = "# What Brains remembers about you\n\nEdit or delete any line. Brains reads this file before every chat.\n\n"
            + factsToWrite.map { "- " + $0 }.joined(separator: "\n") + "\n"
        try? body.write(to: fileURL, atomically: true, encoding: .utf8)
    }
}
