//
//  BBJobStore.swift
//  BB
//
//  Background jobs ("BB agent, …"): bigger requests BB works on by itself
//  with free tools (web search, reading pages, files it writes for you),
//  plus daily routines. Saved as JSON in BB's Application Support folder.
//
//  Power: nothing here polls. Routines arm a single timer for the next one
//  due, and only while at least one routine exists.
//

import AppKit
import Combine
import Foundation

struct BBJobStep: Codable, Identifiable, Equatable {
    enum Kind: String, Codable { case thought, tool, result, error }
    var id = UUID()
    var kind: Kind
    var text: String
    var date = Date()
}

struct BBJob: Codable, Identifiable, Equatable {
    enum Status: String, Codable { case queued, running, done, failed, cancelled }

    var id = UUID()
    var title: String
    var prompt: String
    var agentRawValue: String = BBAgent.bb.rawValue
    var status: Status = .queued
    var steps: [BBJobStep] = []
    var result: String = ""
    var createdFiles: [String] = []
    var attachedFiles: [String] = []
    /// What was on screen when the job was started by voice (on-device text reading).
    var screenContext: String?
    var routineID: UUID?
    var createdAt = Date()
    var updatedAt = Date()
    var isUnread = true
    var startedByVoice = false
    /// Messages the user sent after the first answer.
    var followUps: [String] = []
    /// The model conversation (OpenAI-style message dictionaries), kept so
    /// follow-ups continue where the job left off.
    var transcriptJSON: Data?

    var agent: BBAgent { BBAgent(rawValue: agentRawValue) ?? .bb }
    var isActive: Bool { status == .queued || status == .running }
}

struct BBRoutine: Codable, Identifiable, Equatable {
    var id = UUID()
    var title: String
    var instructions: String
    /// Minutes after midnight, local time.
    var minuteOfDay: Int
    /// 1 = Sunday … 7 = Saturday (Calendar weekday). Empty = every day.
    var weekdays: [Int] = []
    var isPaused = false
    var lastRunAt: Date?
    var consecutiveFailureCount = 0

    var timeText: String {
        String(format: "%02d:%02d", minuteOfDay / 60, minuteOfDay % 60)
    }

    var scheduleText: String {
        guard !weekdays.isEmpty, weekdays.count < 7 else { return "Every day at \(timeText)" }
        let symbols = Calendar.current.shortWeekdaySymbols
        return weekdays.sorted().map { symbols[($0 - 1) % 7] }.joined(separator: ", ") + " at \(timeText)"
    }

    /// The next time this routine should run after `date`.
    func nextRunDate(after date: Date) -> Date? {
        let calendar = Calendar.current
        for dayOffset in 0...7 {
            guard let day = calendar.date(byAdding: .day, value: dayOffset, to: calendar.startOfDay(for: date)),
                  let candidate = calendar.date(byAdding: .minute, value: minuteOfDay, to: day) else { continue }
            guard candidate > date else { continue }
            if weekdays.isEmpty || weekdays.contains(calendar.component(.weekday, from: candidate)) {
                return candidate
            }
        }
        return nil
    }
}

@MainActor
final class BBJobStore: ObservableObject {
    static let shared = BBJobStore()

    @Published private(set) var jobs: [BBJob] = []
    @Published private(set) var routines: [BBRoutine] = []
    @Published var selectedJobID: UUID?

    private var saveWorkItem: DispatchWorkItem?
    private var routineTimer: Timer?
    private var wakeObserver: NSObjectProtocol?

    private static var folderURL: URL {
        let applicationSupportURL = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        return applicationSupportURL.appendingPathComponent("BB", isDirectory: true)
    }
    private static var jobsFileURL: URL { folderURL.appendingPathComponent("jobs.json") }
    private static var routinesFileURL: URL { folderURL.appendingPathComponent("routines.json") }

    /// Where jobs save the files they make (reports, notes, tables).
    static var workspaceURL: URL {
        let documentsURL = FileManager.default.urls(for: .documentDirectory, in: .userDomainMask)[0]
        return documentsURL.appendingPathComponent("Brains Jobs", isDirectory: true)
    }

    private init() {
        let decoder = JSONDecoder()
        if let data = try? Data(contentsOf: Self.jobsFileURL), let savedJobs = try? decoder.decode([BBJob].self, from: data) {
            // A job that was running when BB quit can't resume mid-step.
            jobs = savedJobs.map { job in
                var job = job
                if job.isActive {
                    job.status = .failed
                    job.steps.append(BBJobStep(kind: .error, text: "Brains was closed while this job was running. Ask again to retry."))
                }
                return job
            }
        }
        if let data = try? Data(contentsOf: Self.routinesFileURL), let savedRoutines = try? decoder.decode([BBRoutine].self, from: data) {
            routines = savedRoutines
        }
        wakeObserver = NSWorkspace.shared.notificationCenter.addObserver(forName: NSWorkspace.didWakeNotification, object: nil, queue: .main) { [weak self] _ in
            Task { @MainActor in self?.armRoutineTimer() }
        }
        armRoutineTimer()
    }

    var activeJobs: [BBJob] { jobs.filter(\.isActive) }
    var unreadFinishedCount: Int { jobs.filter { !$0.isActive && $0.isUnread }.count }

    func job(id: UUID) -> BBJob? { jobs.first { $0.id == id } }

    // MARK: - Jobs

    @discardableResult
    func addJob(prompt: String, agent: BBAgent, screenContext: String? = nil, attachedFiles: [String] = [], routineID: UUID? = nil) -> BBJob {
        let job = BBJob(
            title: Self.makeTitle(from: prompt),
            prompt: prompt,
            agentRawValue: agent.rawValue,
            attachedFiles: attachedFiles,
            screenContext: screenContext,
            routineID: routineID
        )
        jobs.insert(job, at: 0)
        // Keep the list light: the newest 200 jobs are plenty.
        if jobs.count > 200 { jobs.removeLast(jobs.count - 200) }
        scheduleSave()
        return job
    }

    func update(_ jobID: UUID, _ change: (inout BBJob) -> Void) {
        guard let index = jobs.firstIndex(where: { $0.id == jobID }) else { return }
        change(&jobs[index])
        jobs[index].updatedAt = Date()
        scheduleSave()
    }

    func appendStep(_ jobID: UUID, kind: BBJobStep.Kind, text: String) {
        update(jobID) { $0.steps.append(BBJobStep(kind: kind, text: text)) }
    }

    func markRead(_ jobID: UUID) {
        guard job(id: jobID)?.isUnread == true else { return }
        update(jobID) { $0.isUnread = false }
    }

    func deleteJob(_ jobID: UUID) {
        jobs.removeAll { $0.id == jobID }
        if selectedJobID == jobID { selectedJobID = nil }
        scheduleSave()
    }

    func clearFinishedJobs() {
        jobs.removeAll { !$0.isActive }
        selectedJobID = nil
        scheduleSave()
    }

    static func makeTitle(from prompt: String) -> String {
        let firstLine = prompt.split(separator: "\n").first.map(String.init) ?? prompt
        let trimmed = firstLine.trimmingCharacters(in: .whitespacesAndNewlines)
        return trimmed.count > 60 ? String(trimmed.prefix(57)) + "…" : (trimmed.isEmpty ? "New job" : trimmed)
    }

    // MARK: - Routines

    @discardableResult
    func addRoutine(title: String, instructions: String, minuteOfDay: Int, weekdays: [Int]) -> BBRoutine {
        let routine = BBRoutine(title: title, instructions: instructions, minuteOfDay: max(0, min(1439, minuteOfDay)), weekdays: weekdays)
        routines.append(routine)
        saveRoutines()
        armRoutineTimer()
        return routine
    }

    func setRoutinePaused(_ routineID: UUID, _ isPaused: Bool) {
        guard let index = routines.firstIndex(where: { $0.id == routineID }) else { return }
        routines[index].isPaused = isPaused
        if !isPaused { routines[index].consecutiveFailureCount = 0 }
        saveRoutines()
        armRoutineTimer()
    }

    func deleteRoutine(_ routineID: UUID) {
        routines.removeAll { $0.id == routineID }
        saveRoutines()
        armRoutineTimer()
    }

    func routineFinished(_ routineID: UUID, succeeded: Bool) {
        guard let index = routines.firstIndex(where: { $0.id == routineID }) else { return }
        routines[index].consecutiveFailureCount = succeeded ? 0 : routines[index].consecutiveFailureCount + 1
        // Don't retry forever: pause after three failures in a row.
        if routines[index].consecutiveFailureCount >= 3 { routines[index].isPaused = true }
        saveRoutines()
    }

    /// One timer for the next due routine. Missed runs (Mac asleep) run once on wake, the same day.
    private func armRoutineTimer() {
        routineTimer?.invalidate()
        routineTimer = nil
        let now = Date()
        runMissedRoutines(now: now)
        let nextDates = routines.filter { !$0.isPaused }.compactMap { $0.nextRunDate(after: now) }
        guard let nextDate = nextDates.min() else { return }
        let timer = Timer(fire: nextDate.addingTimeInterval(1), interval: 0, repeats: false) { [weak self] _ in
            Task { @MainActor in self?.armRoutineTimer() }
        }
        timer.tolerance = 30
        RunLoop.main.add(timer, forMode: .common)
        routineTimer = timer
    }

    private func runMissedRoutines(now: Date) {
        let calendar = Calendar.current
        for index in routines.indices where !routines[index].isPaused {
            let routine = routines[index]
            guard let todaysRun = calendar.date(byAdding: .minute, value: routine.minuteOfDay, to: calendar.startOfDay(for: now)),
                  todaysRun <= now,
                  now.timeIntervalSince(todaysRun) < 6 * 3600,
                  routine.weekdays.isEmpty || routine.weekdays.contains(calendar.component(.weekday, from: now)),
                  (routine.lastRunAt ?? .distantPast) < todaysRun else { continue }
            routines[index].lastRunAt = now
            saveRoutines()
            NotificationCenter.default.post(name: .bbRoutineDue, object: routine)
        }
    }

    // MARK: - Saving

    private func scheduleSave() {
        saveWorkItem?.cancel()
        let jobsSnapshot = jobs
        let workItem = DispatchWorkItem {
            try? FileManager.default.createDirectory(at: Self.folderURL, withIntermediateDirectories: true)
            if let data = try? JSONEncoder().encode(jobsSnapshot) {
                try? data.write(to: Self.jobsFileURL, options: .atomic)
            }
        }
        saveWorkItem = workItem
        DispatchQueue.global(qos: .utility).asyncAfter(deadline: .now() + 0.8, execute: workItem)
    }

    private func saveRoutines() {
        try? FileManager.default.createDirectory(at: Self.folderURL, withIntermediateDirectories: true)
        if let data = try? JSONEncoder().encode(routines) {
            try? data.write(to: Self.routinesFileURL, options: .atomic)
        }
    }
}

extension Notification.Name {
    static let bbRoutineDue = Notification.Name("bbRoutineDue")
    static let bbShowJob = Notification.Name("bbShowJob")
}
