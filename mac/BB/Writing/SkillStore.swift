//
//  SkillStore.swift
//  BB
//
//  Skills are small markdown files that teach BB how to behave in specific
//  apps — "reply to email in my voice", "write a Claude Code prompt", "do
//  crypto research the BrainsBalance way". Each file has a tiny header:
//
//      ---
//      name: Email Reply
//      apps: [mail, gmail, outlook]
//      ---
//      When replying to an email, …
//
//  Skills with no `apps:` apply everywhere. Files live in
//  ~/Library/Application Support/BB/Skills so users can edit them in any editor.
//

import AppKit
import Combine
import Foundation

struct BBSkill: Identifiable, Equatable {
    let id: String
    let name: String
    let appKeywords: [String]
    let instructions: String
    let fileURL: URL

    func applies(to appContext: FrontmostAppContext?) -> Bool {
        guard !appKeywords.isEmpty else { return true }
        guard let appContext else { return false }
        let searchableText = "\(appContext.applicationName) \(appContext.bundleIdentifier) \(appContext.windowTitle ?? "")".lowercased()
        return appKeywords.contains { searchableText.contains($0.lowercased()) }
    }
}

@MainActor
final class SkillStore: ObservableObject {
    static let shared = SkillStore()

    @Published private(set) var skills: [BBSkill] = []
    @Published private(set) var disabledSkillIDs: Set<String> = Set(UserDefaults.standard.stringArray(forKey: "disabledSkillIDs") ?? [])

    static var skillsDirectoryURL: URL {
        let applicationSupportURL = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        return applicationSupportURL.appendingPathComponent("BB/Skills", isDirectory: true)
    }

    private init() {
        seedDefaultSkillsIfNeeded()
        reload()
    }

    func reload() {
        let fileURLs = (try? FileManager.default.contentsOfDirectory(at: Self.skillsDirectoryURL, includingPropertiesForKeys: nil)) ?? []
        skills = fileURLs
            .filter { $0.pathExtension.lowercased() == "md" }
            .compactMap(Self.parseSkill(at:))
            .sorted { $0.name.localizedCaseInsensitiveCompare($1.name) == .orderedAscending }
    }

    func isEnabled(_ skill: BBSkill) -> Bool {
        !disabledSkillIDs.contains(skill.id)
    }

    func setEnabled(_ isEnabled: Bool, for skill: BBSkill) {
        if isEnabled { disabledSkillIDs.remove(skill.id) } else { disabledSkillIDs.insert(skill.id) }
        UserDefaults.standard.set(Array(disabledSkillIDs), forKey: "disabledSkillIDs")
    }

    func openSkillsFolder() {
        NSWorkspace.shared.open(Self.skillsDirectoryURL)
    }

    /// Instructions from every enabled skill that matches the app the user is in.
    func promptSection(for appContext: FrontmostAppContext?) -> String {
        let matchingSkills = skills.filter { isEnabled($0) && $0.applies(to: appContext) }
        guard !matchingSkills.isEmpty else { return "" }
        let skillBlocks = matchingSkills.map { "### skill: \($0.name)\n\($0.instructions)" }
        return "\n\nactive skills (follow these when relevant):\n" + skillBlocks.joined(separator: "\n\n")
    }

    // MARK: - Parsing

    private static func parseSkill(at fileURL: URL) -> BBSkill? {
        guard let fileContents = try? String(contentsOf: fileURL, encoding: .utf8) else { return nil }
        var skillName = fileURL.deletingPathExtension().lastPathComponent
        var appKeywords: [String] = []
        var instructions = fileContents

        if fileContents.hasPrefix("---") {
            let sections = fileContents.components(separatedBy: "---")
            if sections.count >= 3 {
                let headerLines = sections[1].components(separatedBy: .newlines)
                for headerLine in headerLines {
                    let parts = headerLine.split(separator: ":", maxSplits: 1).map { $0.trimmingCharacters(in: .whitespaces) }
                    guard parts.count == 2 else { continue }
                    if parts[0] == "name" {
                        skillName = parts[1]
                    } else if parts[0] == "apps" {
                        appKeywords = parts[1]
                            .trimmingCharacters(in: CharacterSet(charactersIn: "[]"))
                            .split(separator: ",")
                            .map { $0.trimmingCharacters(in: .whitespacesAndNewlines.union(CharacterSet(charactersIn: "\"'"))) }
                            .filter { !$0.isEmpty }
                    }
                }
                instructions = sections[2...].joined(separator: "---").trimmingCharacters(in: .whitespacesAndNewlines)
            }
        }

        return BBSkill(id: fileURL.lastPathComponent, name: skillName, appKeywords: appKeywords, instructions: instructions, fileURL: fileURL)
    }

    // MARK: - Default Skills

    private func seedDefaultSkillsIfNeeded() {
        let fileManager = FileManager.default
        guard !fileManager.fileExists(atPath: Self.skillsDirectoryURL.path) else { return }
        try? fileManager.createDirectory(at: Self.skillsDirectoryURL, withIntermediateDirectories: true)

        let defaultSkills: [(fileName: String, contents: String)] = [
            ("email-reply.md", """
            ---
            name: Email Reply
            apps: [mail, gmail, outlook, spark, superhuman]
            ---
            When writing an email reply: read the thread on screen, answer every question that was asked, keep it short and warm, write in the first person as the user, and match the language of the email (persian or english). No subject line unless asked. End with a simple sign-off without a name.
            """),
            ("messaging.md", """
            ---
            name: Chat Messages
            apps: [slack, telegram, whatsapp, discord, messages, signal]
            ---
            When writing a chat message: sound like a real person texting — short, casual, no greetings like "Dear", no sign-off. Match the language and tone of the conversation on screen.
            """),
            ("coding-prompt.md", """
            ---
            name: Coding Agent Prompt
            apps: [terminal, iterm, warp, cursor, code, claude, codex, xcode]
            ---
            When writing for a coding tool or AI coding agent: turn the user's idea into a clear, specific prompt. Name the files, functions or errors visible on screen, state what "done" looks like, and keep it in plain prose without markdown headings.
            """),
            ("brainsbalance-research.md", """
            ---
            name: BrainsBalance Crypto Research
            apps: [etherscan, bscscan, arkham, debank, dexscreener, coingecko, coinmarketcap, chrome, safari, brave, arc]
            ---
            When the screen shows wallets, tokens or on-chain data: be precise about addresses, amounts and chains, call out risk signals (fresh wallets, mixers, sanctioned entities, rug patterns, concentrated holders), never give financial advice, and say clearly when something can't be verified from the screen.
            """),
            ("persian-writing.md", """
            ---
            name: Persian Writing Style
            ---
            When writing in persian: use natural, modern conversational persian (محاوره‌ای‌ ولی مؤدب) unless the context is formal, use the zero-width non-joiner correctly (می‌خواهم، نمی‌شود), and use persian punctuation (، ؛ ؟).
            """)
        ]

        for defaultSkill in defaultSkills {
            let fileURL = Self.skillsDirectoryURL.appendingPathComponent(defaultSkill.fileName)
            try? defaultSkill.contents.write(to: fileURL, atomically: true, encoding: .utf8)
        }
    }
}
