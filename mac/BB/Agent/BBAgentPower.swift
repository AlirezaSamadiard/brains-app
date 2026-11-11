//
//  BBAgentPower.swift
//  BB
//
//  The agent's hands: tools that do real work instead of only researching.
//    • run_code        Python or shell, in a sandbox: it can read and compute
//                      freely but can only write inside the job's folder, can't
//                      reach other apps (no Apple Events, no window server) and
//                      can't read keychains, mail, messages or Brains' keys.
//    • edit_video      trim, compress, convert, extract audio, merge, frame
//                      grab, mute, and green/blue-screen removal — all on-device
//                      with AVFoundation + Core Image, no downloads.
//    • edit_image      resize, convert, cut out the subject, remove a green screen.
//    • media_info      what's inside a video, audio or image file.
//    • find_files      Spotlight search of the user's home folder.
//    • make_document   real Word, Excel, PowerPoint, PDF and HTML files.
//    • make_chart      bar, line and pie charts as PNG.
//    • open_file       opens a result in its app, or shows it in Finder.
//    • export_file     copies a result to Desktop / Documents / Downloads —
//                      only after the user says yes.
//
//  Every output lands in the job's folder; nothing outside it is changed
//  without the user's approval. Brains still never moves the mouse or types
//  into other apps.
//

import AppKit
import AVFoundation
import CoreImage
import CoreImage.CIFilterBuiltins
import Foundation
import UniformTypeIdentifiers
import Vision

enum BBAgentPower {
    // MARK: - Tool definitions

    static let names: Set<String> = ["run_code", "edit_video", "edit_image", "media_info", "find_files", "make_document", "make_chart", "open_file", "export_file"]

    static var definitions: [[String: Any]] {
        [
            function("run_code", "Run a Python 3 or shell (zsh) program on the user's Mac and get its output. Use it for anything you'd do with a computer: data analysis, math, converting or batch-processing files, generating files, parsing CSV/JSON, testing code. It starts in the job's folder; files it writes there become results. It can read files you were given or found, use the internet, and only write inside the job's folder. Python has its standard library; numpy/pandas/matplotlib only if installed, so try/except the import and fall back. Print what you need to see.",
                     ["language": ["type": "string", "enum": ["python", "shell"]],
                      "code": ["type": "string", "description": "The full program"],
                      "timeout_seconds": ["type": "integer", "description": "Max run time, default 120, up to 600"]],
                     required: ["language", "code"]),
            function("edit_video", "Edit a video or audio file on-device. Actions: trim (start, end in seconds), compress (quality low|medium|high), convert (format mp4|mov), extract_audio (to m4a), mute, merge (inputs: several files, joined in order), snapshot (time → PNG frame), remove_green_screen (key_color green|blue, background: a #hex color, an image file, or 'transparent'). The result is saved as a new file in the job's folder.",
                     ["input": ["type": "string", "description": "File name or full path of the video"],
                      "action": ["type": "string", "enum": ["trim", "compress", "convert", "extract_audio", "mute", "merge", "snapshot", "remove_green_screen"]],
                      "start": ["type": "number"], "end": ["type": "number"], "time": ["type": "number"],
                      "quality": ["type": "string", "enum": ["low", "medium", "high"]],
                      "format": ["type": "string", "enum": ["mp4", "mov"]],
                      "inputs": ["type": "array", "items": ["type": "string"], "description": "For merge: the files in order"],
                      "key_color": ["type": "string", "enum": ["green", "blue"]],
                      "background": ["type": "string", "description": "For remove_green_screen: #RRGGBB, an image file, or transparent"],
                      "output_name": ["type": "string", "description": "Optional name for the result"]],
                     required: ["action"]),
            function("edit_image", "Edit a picture on-device. Actions: resize (width in pixels, keeps the shape), convert (format png|jpg|heic|tiff), remove_background (cuts out the main subject onto transparency), remove_green_screen (key_color, background like edit_video).",
                     ["input": ["type": "string"],
                      "action": ["type": "string", "enum": ["resize", "convert", "remove_background", "remove_green_screen"]],
                      "width": ["type": "integer"],
                      "format": ["type": "string", "enum": ["png", "jpg", "heic", "tiff"]],
                      "key_color": ["type": "string", "enum": ["green", "blue"]],
                      "background": ["type": "string"],
                      "output_name": ["type": "string"]],
                     required: ["input", "action"]),
            function("media_info", "Describe a video, audio or image file: duration, size, frame rate, tracks.",
                     ["input": ["type": "string"]], required: ["input"]),
            function("find_files", "Search the user's Mac (Spotlight, home folder) for files by name words, type and age — e.g. the video they recorded yesterday, their latest screenshot, a PDF about taxes. Found files can then be read, edited or opened. Newest first.",
                     ["name": ["type": "string", "description": "Words in the file name (optional)"],
                      "kind": ["type": "string", "enum": ["any", "video", "image", "audio", "pdf", "document", "spreadsheet", "presentation", "screenshot", "folder"]],
                      "contains": ["type": "string", "description": "Words inside the file's text (optional)"],
                      "days": ["type": "integer", "description": "Only files changed in the last N days (optional)"]],
                     required: []),
            function("make_document", "Create a real document in the job's folder. kind: docx (Word), xlsx (Excel), pptx (PowerPoint), pdf, html. For docx/pdf/html, content is Markdown (# headings, - bullets, **bold**, | tables |). For xlsx, content is CSV (first row = headers). For pptx, slides are separated by a line with ---; each slide starts with '# Title' then '- bullet' lines. Persian works.",
                     ["filename": ["type": "string", "description": "Name without or with extension"],
                      "kind": ["type": "string", "enum": ["docx", "xlsx", "pptx", "pdf", "html"]],
                      "title": ["type": "string"],
                      "content": ["type": "string"]],
                     required: ["filename", "kind", "content"]),
            function("make_chart", "Draw a chart as a PNG image in the job's folder.",
                     ["filename": ["type": "string"],
                      "type": ["type": "string", "enum": ["bar", "line", "pie"]],
                      "title": ["type": "string"],
                      "labels": ["type": "array", "items": ["type": "string"]],
                      "series": ["type": "array", "items": ["type": "object", "properties": ["name": ["type": "string"], "values": ["type": "array", "items": ["type": "number"]]]]]],
                     required: ["filename", "type", "labels", "series"]),
            function("open_file", "Open a result or a found file in its app for the user (reveal: true shows it in Finder instead).",
                     ["file": ["type": "string"], "reveal": ["type": "boolean"]], required: ["file"]),
            function("export_file", "Copy a result from the job's folder to the user's Desktop, Documents or Downloads. The user is asked to approve first; existing files are never overwritten.",
                     ["file": ["type": "string"], "destination": ["type": "string", "enum": ["desktop", "documents", "downloads"]]],
                     required: ["file", "destination"]),
        ]
    }

    private static func function(_ name: String, _ description: String, _ properties: [String: Any], required: [String]) -> [String: Any] {
        ["type": "function", "function": [
            "name": name, "description": description,
            "parameters": ["type": "object", "properties": properties, "required": required]
        ]]
    }

    static func describe(name: String, arguments: [String: Any]) -> String? {
        func argument(_ key: String) -> String { (arguments[key] as? String) ?? "" }
        let input = (argument("input") as NSString).lastPathComponent
        switch name {
        case "run_code": return argument("language") == "shell" ? "Running a shell command" : "Running Python"
        case "edit_video":
            switch argument("action") {
            case "remove_green_screen": return "Removing the \(argument("key_color").isEmpty ? "green" : argument("key_color")) screen from \(input)"
            case "merge": return "Joining \((arguments["inputs"] as? [String])?.count ?? 0) clips"
            case "extract_audio": return "Pulling the audio out of \(input)"
            case "snapshot": return "Grabbing a frame from \(input)"
            default: return "\(argument("action").capitalized) \(input)"
            }
        case "edit_image":
            switch argument("action") {
            case "remove_background": return "Cutting out the subject in \(input)"
            case "remove_green_screen": return "Removing the green screen from \(input)"
            default: return "\(argument("action").capitalized) \(input)"
            }
        case "media_info": return "Looking inside \(input)"
        case "find_files":
            let what = [argument("name"), argument("contains")].filter { !$0.isEmpty }.joined(separator: " ")
            return "Searching your Mac for \(what.isEmpty ? argument("kind") : "“\(what)”")"
        case "make_document": return "Creating \(fileName(argument("filename"), kind: argument("kind")))"
        case "make_chart": return "Drawing a \(argument("type")) chart"
        case "open_file": return "Opening \((argument("file") as NSString).lastPathComponent)"
        case "export_file": return "Asking to save \((argument("file") as NSString).lastPathComponent) to \(argument("destination").capitalized)"
        default: return nil
        }
    }

    static func run(name: String, arguments: [String: Any], context: BBAgentToolContext) async throws -> String {
        func argument(_ key: String) -> String { ((arguments[key] as? String) ?? "").trimmingCharacters(in: .whitespacesAndNewlines) }
        try FileManager.default.createDirectory(at: context.jobFolderURL, withIntermediateDirectories: true)
        switch name {
        case "run_code":
            let timeout = min(600, max(5, (arguments["timeout_seconds"] as? Int) ?? 120))
            return try await runCode(language: argument("language"), code: (arguments["code"] as? String) ?? "", timeout: timeout, context: context)
        case "edit_video": return try await editVideo(arguments: arguments, context: context)
        case "edit_image": return try await editImage(arguments: arguments, context: context)
        case "media_info": return try await mediaInfo(argument("input"), context: context)
        case "find_files": return try await findFiles(arguments: arguments, context: context)
        case "make_document": return try await makeDocument(arguments: arguments, context: context)
        case "make_chart": return try await makeChart(arguments: arguments, context: context)
        case "open_file": return await openFile(argument("file"), reveal: (arguments["reveal"] as? Bool) ?? false, context: context)
        case "export_file": return try await exportFile(argument("file"), destination: argument("destination"), context: context)
        default: return "Unknown tool \(name)."
        }
    }

    // MARK: - Which files the agent may touch

    /// Files a job may read beyond its own folder and attachments: ones it
    /// found with find_files, or full paths the user typed in their request.
    private final class FoundFiles: @unchecked Sendable {
        private let lock = NSLock()
        private var paths: [UUID: Set<String>] = [:]
        func add(_ urls: [URL], job: UUID) { lock.lock(); paths[job, default: []].formUnion(urls.map { $0.standardizedFileURL.path }); lock.unlock() }
        func all(_ job: UUID) -> Set<String> { lock.lock(); defer { lock.unlock() }; return paths[job] ?? [] }
    }
    private static let foundFiles = FoundFiles()

    static func allow(_ urls: [URL], for jobID: UUID) {
        foundFiles.add(urls, job: jobID)
    }

    /// Turns a file name or path from the model into a file the job may read.
    static func resolveInput(_ nameOrPath: String, context: BBAgentToolContext) -> URL? {
        let trimmed = nameOrPath.trimmingCharacters(in: CharacterSet(charactersIn: " \"'\n"))
        guard !trimmed.isEmpty else { return nil }
        let expanded = (trimmed as NSString).expandingTildeInPath
        if expanded.hasPrefix("/") {
            let url = URL(fileURLWithPath: expanded).standardizedFileURL
            guard FileManager.default.fileExists(atPath: url.path) else { return nil }
            if url.path.hasPrefix(context.jobFolderURL.standardizedFileURL.path + "/") { return url }
            if context.attachedFileURLs.contains(where: { $0.standardizedFileURL.path == url.path }) { return url }
            if foundFiles.all(context.jobID).contains(url.path) { return url }
            if context.userText.contains(trimmed) || context.userText.contains(url.path) { return url }
            return nil
        }
        let name = (trimmed as NSString).lastPathComponent
        let saved = context.jobFolderURL.appendingPathComponent(name)
        if FileManager.default.fileExists(atPath: saved.path) { return saved }
        if let attached = context.attachedFileURLs.first(where: { $0.lastPathComponent == name }) { return attached }
        if let found = foundFiles.all(context.jobID).first(where: { ($0 as NSString).lastPathComponent == name }) {
            return URL(fileURLWithPath: found)
        }
        return nil
    }

    private static func notFound(_ name: String) -> String {
        "Brains can't use “\(name)”: use a file attached to this job, one saved by it, or one found with find_files (pass its full path)."
    }

    /// A free name in the job folder (adds -2, -3… instead of overwriting).
    private static func outputURL(_ name: String, context: BBAgentToolContext) -> URL {
        let safe = name.components(separatedBy: CharacterSet(charactersIn: "/\\:*?\"<>|\n\r\t")).joined(separator: "-")
            .trimmingCharacters(in: .whitespaces).drop(while: { $0 == "." })
        let base = String(safe.prefix(120)).isEmpty ? "result" : String(safe.prefix(120))
        var url = context.jobFolderURL.appendingPathComponent(base)
        var counter = 2
        while FileManager.default.fileExists(atPath: url.path) {
            let stem = (base as NSString).deletingPathExtension, ext = (base as NSString).pathExtension
            url = context.jobFolderURL.appendingPathComponent(ext.isEmpty ? "\(stem)-\(counter)" : "\(stem)-\(counter).\(ext)")
            counter += 1
        }
        return url
    }

    private static func registerResult(_ url: URL, context: BBAgentToolContext) async {
        await MainActor.run {
            BBJobStore.shared.update(context.jobID) { job in
                if !job.createdFiles.contains(url.path) { job.createdFiles.append(url.path) }
            }
        }
    }

    private static func sizeText(_ url: URL) -> String {
        let bytes = (try? FileManager.default.attributesOfItem(atPath: url.path)[.size] as? Int) ?? 0
        return ByteCountFormatter.string(fromByteCount: Int64(bytes), countStyle: .file)
    }

    private static func fileName(_ name: String, kind: String) -> String {
        let base = (name as NSString).lastPathComponent
        return (base as NSString).pathExtension.lowercased() == kind ? base : (base as NSString).deletingPathExtension + "." + kind
    }

    // MARK: - Running code (sandboxed)

    private static func pythonPath() -> String? {
        let candidates = ["/opt/homebrew/bin/python3", "/usr/local/bin/python3", "/Library/Frameworks/Python.framework/Versions/Current/bin/python3"]
        if let found = candidates.first(where: { FileManager.default.isExecutableFile(atPath: $0) }) { return found }
        // /usr/bin/python3 is only real once the command line tools are installed
        // (otherwise it pops an install dialog).
        let hasDeveloperTools = FileManager.default.fileExists(atPath: "/Library/Developer/CommandLineTools/usr/bin/python3")
            || FileManager.default.fileExists(atPath: "/Applications/Xcode.app/Contents/Developer/usr/bin/python3")
        return hasDeveloperTools ? "/usr/bin/python3" : nil
    }

    /// sandbox-exec profile: read and compute freely, write only in the job
    /// folder and temp, no Apple Events, no window server (so no synthetic
    /// clicks or keystrokes), no private stores.
    private static func sandboxProfile(jobFolder: String) -> String {
        let home = FileManager.default.homeDirectoryForCurrentUser.path
        func quoted(_ path: String) -> String { "\"" + path.replacingOccurrences(of: "\\", with: "\\\\").replacingOccurrences(of: "\"", with: "\\\"") + "\"" }
        let privatePlaces = ["Library/Keychains", ".ssh", ".gnupg", ".aws", "Library/Application Support/BB", "Library/Messages", "Library/Mail",
                             "Library/Cookies", "Library/Safari", "Library/Application Support/Google/Chrome", "Library/Accounts"]
        return """
        (version 1)
        (allow default)
        (deny file-write*)
        (allow file-write* (subpath \(quoted(jobFolder))) (subpath "/private/tmp") (subpath "/private/var/folders") (literal "/dev/null") (regex #"^/dev/(fd/|tty|stdout|stderr)"))
        (deny file-read* \(privatePlaces.map { "(subpath \(quoted(home + "/" + $0)))" }.joined(separator: " ")))
        (deny appleevent-send)
        (deny iokit-open (iokit-user-client-class "IOHIDParamUserClient"))
        (deny mach-lookup (global-name "com.apple.windowserver.active") (global-name "com.apple.windowserver") (global-name "com.apple.coreservices.launchservicesd"))
        (deny process-exec (literal "/usr/bin/osascript") (literal "/usr/bin/automator") (literal "/usr/bin/shortcuts") (literal "/usr/bin/open") (literal "/usr/bin/sudo"))
        """
    }

    static func runCode(language: String, code: String, timeout: Int, context: BBAgentToolContext) async throws -> String {
        guard !code.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else { return "No code given." }
        let workFolder = context.jobFolderURL.appendingPathComponent(".brains", isDirectory: true)
        let tempFolder = workFolder.appendingPathComponent("tmp", isDirectory: true)
        try FileManager.default.createDirectory(at: tempFolder, withIntermediateDirectories: true)
        let isPython = language.lowercased() != "shell"
        let interpreter: String
        if isPython {
            guard let python = pythonPath() else {
                return "Python isn't installed on this Mac. Use language \"shell\" (zsh with macOS tools like sips, avconvert, awk, sed, curl), or one of Brains' other tools."
            }
            interpreter = python
        } else {
            interpreter = "/bin/zsh"
        }
        let scriptURL = workFolder.appendingPathComponent(isPython ? "run.py" : "run.sh")
        try code.write(to: scriptURL, atomically: true, encoding: .utf8)
        let before = Set((try? FileManager.default.contentsOfDirectory(atPath: context.jobFolderURL.path)) ?? [])

        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/usr/bin/sandbox-exec")
        process.arguments = ["-p", sandboxProfile(jobFolder: context.jobFolderURL.path), interpreter, scriptURL.path]
        process.currentDirectoryURL = context.jobFolderURL
        var environment = ProcessInfo.processInfo.environment
        environment["TMPDIR"] = tempFolder.path + "/"
        environment["MPLBACKEND"] = "Agg"
        environment["MPLCONFIGDIR"] = tempFolder.path
        environment["PYTHONDONTWRITEBYTECODE"] = "1"
        environment["PYTHONIOENCODING"] = "utf-8"
        environment["PATH"] = "/opt/homebrew/bin:/usr/local/bin:/usr/bin:/bin:/usr/sbin:/sbin"
        process.environment = environment
        let outputPipe = Pipe()
        process.standardOutput = outputPipe
        process.standardError = outputPipe
        process.standardInput = FileHandle.nullDevice

        let collector = OutputCollector()
        outputPipe.fileHandleForReading.readabilityHandler = { handle in
            let data = handle.availableData
            if !data.isEmpty { collector.append(data) }
        }
        let started = Date()
        try process.run()
        let timedOut = await withTaskCancellationHandler {
            await waitForExit(process, timeout: TimeInterval(timeout))
        } onCancel: {
            process.terminate()
        }
        outputPipe.fileHandleForReading.readabilityHandler = nil
        collector.append(outputPipe.fileHandleForReading.readDataToEndOfFile())

        let after = Set((try? FileManager.default.contentsOfDirectory(atPath: context.jobFolderURL.path)) ?? [])
        let newFiles = after.subtracting(before).filter { !$0.hasPrefix(".") }.sorted()
        for name in newFiles { await registerResult(context.jobFolderURL.appendingPathComponent(name), context: context) }

        var output = collector.text
        if output.count > 12_000 { output = String(output.prefix(6000)) + "\n…(cut)…\n" + String(output.suffix(5000)) }
        var report = timedOut ? "Stopped after \(timeout) s (time limit)." : "Exit code \(process.terminationStatus) after \(String(format: "%.1f", Date().timeIntervalSince(started))) s."
        if !newFiles.isEmpty { report += "\nNew files: " + newFiles.joined(separator: ", ") }
        report += "\nOutput:\n" + (output.isEmpty ? "(nothing printed)" : output)
        if output.contains("Operation not permitted") || output.contains("deny") {
            report += "\n(note: the program may only write inside the job's folder and can't control other apps)"
        }
        return report
    }

    private final class OutputCollector: @unchecked Sendable {
        private let lock = NSLock()
        private var data = Data()
        func append(_ chunk: Data) { lock.lock(); if data.count < 400_000 { data.append(chunk) }; lock.unlock() }
        var text: String { lock.lock(); defer { lock.unlock() }; return String(decoding: data, as: UTF8.self) }
    }

    /// True when the process had to be stopped.
    private static func waitForExit(_ process: Process, timeout: TimeInterval) async -> Bool {
        let deadline = Date().addingTimeInterval(timeout)
        while process.isRunning {
            if Date() > deadline || Task.isCancelled {
                process.terminate()
                try? await Task.sleep(nanoseconds: 500_000_000)
                if process.isRunning { kill(process.processIdentifier, SIGKILL) }
                return true
            }
            try? await Task.sleep(nanoseconds: 150_000_000)
        }
        return false
    }

    // MARK: - Media

    private static func mediaInfo(_ input: String, context: BBAgentToolContext) async throws -> String {
        guard let url = resolveInput(input, context: context) else { return notFound(input) }
        if let type = UTType(filenameExtension: url.pathExtension), type.conforms(to: .image) {
            guard let source = CGImageSourceCreateWithURL(url as CFURL, nil),
                  let properties = CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [CFString: Any] else { return "Couldn't read that image." }
            let width = properties[kCGImagePropertyPixelWidth] as? Int ?? 0, height = properties[kCGImagePropertyPixelHeight] as? Int ?? 0
            return "\(url.lastPathComponent): image, \(width)×\(height) px, \(sizeText(url))."
        }
        let asset = AVURLAsset(url: url)
        let duration = try await asset.load(.duration).seconds
        var lines = ["\(url.lastPathComponent): \(String(format: "%.2f", duration)) s, \(sizeText(url))."]
        for track in try await asset.loadTracks(withMediaType: .video) {
            let size = try await track.load(.naturalSize), fps = try await track.load(.nominalFrameRate)
            let transform = try await track.load(.preferredTransform)
            let shown = size.applying(transform)
            lines.append("video: \(Int(abs(shown.width)))×\(Int(abs(shown.height))), \(String(format: "%.0f", fps)) fps")
        }
        for track in try await asset.loadTracks(withMediaType: .audio) {
            let rate = (try await track.load(.formatDescriptions)).first.flatMap { CMAudioFormatDescriptionGetStreamBasicDescription($0)?.pointee.mSampleRate } ?? 0
            lines.append("audio: \(Int(rate)) Hz")
        }
        return lines.joined(separator: "\n")
    }

    private static func editVideo(arguments: [String: Any], context: BBAgentToolContext) async throws -> String {
        func argument(_ key: String) -> String { ((arguments[key] as? String) ?? "").trimmingCharacters(in: .whitespacesAndNewlines) }
        func number(_ key: String) -> Double? { (arguments[key] as? Double) ?? (arguments[key] as? Int).map(Double.init) ?? Double(argument(key)) }
        let action = argument("action")

        if action == "merge" {
            let names = (arguments["inputs"] as? [String]) ?? []
            let urls = names.compactMap { resolveInput($0, context: context) }
            guard urls.count >= 2, urls.count == names.count else { return "merge needs two or more files Brains can use. " + (names.first(where: { resolveInput($0, context: context) == nil }).map(notFound) ?? "") }
            let composition = AVMutableComposition()
            let videoTrack = composition.addMutableTrack(withMediaType: .video, preferredTrackID: kCMPersistentTrackID_Invalid)
            let audioTrack = composition.addMutableTrack(withMediaType: .audio, preferredTrackID: kCMPersistentTrackID_Invalid)
            var cursor = CMTime.zero
            for url in urls {
                let asset = AVURLAsset(url: url)
                let duration = try await asset.load(.duration)
                let range = CMTimeRange(start: .zero, duration: duration)
                if let video = try await asset.loadTracks(withMediaType: .video).first {
                    try videoTrack?.insertTimeRange(range, of: video, at: cursor)
                    if cursor == .zero { videoTrack?.preferredTransform = try await video.load(.preferredTransform) }
                }
                if let audio = try await asset.loadTracks(withMediaType: .audio).first { try audioTrack?.insertTimeRange(range, of: audio, at: cursor) }
                cursor = cursor + duration
            }
            let out = outputURL(argument("output_name").isEmpty ? "merged.mp4" : fileName(argument("output_name"), kind: "mp4"), context: context)
            try await export(composition, preset: AVAssetExportPresetHighestQuality, to: out, type: .mp4)
            await registerResult(out, context: context)
            return "Joined \(urls.count) clips into \(out.lastPathComponent) (\(String(format: "%.1f", cursor.seconds)) s, \(sizeText(out)))."
        }

        guard let url = resolveInput(argument("input"), context: context) else { return notFound(argument("input")) }
        let asset = AVURLAsset(url: url)
        let stem = url.deletingPathExtension().lastPathComponent
        func named(_ suffix: String, _ ext: String) -> URL {
            outputURL(argument("output_name").isEmpty ? "\(stem)-\(suffix).\(ext)" : fileName(argument("output_name"), kind: ext), context: context)
        }
        let duration = try await asset.load(.duration)

        switch action {
        case "trim":
            let start = max(0, number("start") ?? 0), end = min(duration.seconds, number("end") ?? duration.seconds)
            guard end > start else { return "The end must be after the start (video is \(String(format: "%.1f", duration.seconds)) s)." }
            let out = named("trimmed", "mp4")
            try await export(asset, preset: AVAssetExportPresetHighestQuality, to: out, type: .mp4,
                             range: CMTimeRange(start: CMTime(seconds: start, preferredTimescale: 600), end: CMTime(seconds: end, preferredTimescale: 600)))
            await registerResult(out, context: context)
            return "Saved \(out.lastPathComponent): \(String(format: "%.1f", end - start)) s from \(String(format: "%.1f", start)) s (\(sizeText(out)))."
        case "compress":
            let preset = ["low": AVAssetExportPreset960x540, "medium": AVAssetExportPreset1280x720, "high": AVAssetExportPreset1920x1080][argument("quality")] ?? AVAssetExportPreset1280x720
            let out = named("small", "mp4")
            try await export(asset, preset: preset, to: out, type: .mp4)
            await registerResult(out, context: context)
            return "Saved \(out.lastPathComponent): \(sizeText(out)) (was \(sizeText(url)))."
        case "convert":
            let isMov = argument("format") == "mov"
            let out = named("converted", isMov ? "mov" : "mp4")
            try await export(asset, preset: AVAssetExportPresetHighestQuality, to: out, type: isMov ? .mov : .mp4)
            await registerResult(out, context: context)
            return "Saved \(out.lastPathComponent) (\(sizeText(out)))."
        case "extract_audio":
            let out = named("audio", "m4a")
            try await export(asset, preset: AVAssetExportPresetAppleM4A, to: out, type: .m4a)
            await registerResult(out, context: context)
            return "Saved the audio as \(out.lastPathComponent) (\(sizeText(out)))."
        case "mute":
            let composition = AVMutableComposition()
            guard let video = try await asset.loadTracks(withMediaType: .video).first,
                  let track = composition.addMutableTrack(withMediaType: .video, preferredTrackID: kCMPersistentTrackID_Invalid) else { return "That file has no video." }
            try track.insertTimeRange(CMTimeRange(start: .zero, duration: duration), of: video, at: .zero)
            track.preferredTransform = try await video.load(.preferredTransform)
            let out = named("muted", "mp4")
            try await export(composition, preset: AVAssetExportPresetHighestQuality, to: out, type: .mp4)
            await registerResult(out, context: context)
            return "Saved \(out.lastPathComponent) without sound."
        case "snapshot":
            let generator = AVAssetImageGenerator(asset: asset)
            generator.appliesPreferredTrackTransform = true
            generator.requestedTimeToleranceBefore = .zero
            generator.requestedTimeToleranceAfter = .zero
            let time = CMTime(seconds: min(max(0, number("time") ?? 0), max(0, duration.seconds - 0.05)), preferredTimescale: 600)
            let (image, _) = try await generator.image(at: time)
            let out = named("frame", "png")
            try writePNG(image, to: out)
            await registerResult(out, context: context)
            return "Saved the frame at \(String(format: "%.1f", time.seconds)) s as \(out.lastPathComponent) (\(image.width)×\(image.height))."
        case "remove_green_screen":
            let keyBlue = argument("key_color") == "blue"
            let backgroundText = argument("background").isEmpty ? "transparent" : argument("background")
            let transparent = backgroundText.lowercased() == "transparent"
            var backgroundImage: CIImage?
            var backgroundColor = CIColor(red: 1, green: 1, blue: 1)
            if !transparent {
                if let color = parseHexColor(backgroundText) {
                    backgroundColor = color
                } else if let imageURL = resolveInput(backgroundText, context: context), let image = CIImage(contentsOf: imageURL) {
                    backgroundImage = image
                } else {
                    return "The background must be a #hex color, “transparent”, or an image Brains can use. " + notFound(backgroundText)
                }
            }
            let keyer = chromaKeyFilter(keyBlue: keyBlue)
            let videoComposition = try await AVMutableVideoComposition.videoComposition(with: asset) { request in
                let source = request.sourceImage.clampedToExtent()
                keyer.setValue(source, forKey: kCIInputImageKey)
                let extent = request.sourceImage.extent
                guard let keyed = keyer.outputImage?.cropped(to: extent) else { return request.finish(with: request.sourceImage, context: nil) }
                if transparent { return request.finish(with: keyed, context: nil) }
                let background: CIImage
                if let backgroundImage {
                    let scale = max(extent.width / backgroundImage.extent.width, extent.height / backgroundImage.extent.height)
                    let scaled = backgroundImage.transformed(by: CGAffineTransform(scaleX: scale, y: scale))
                    background = scaled.transformed(by: CGAffineTransform(translationX: extent.midX - scaled.extent.midX, y: extent.midY - scaled.extent.midY)).cropped(to: extent)
                } else {
                    background = CIImage(color: backgroundColor).cropped(to: extent)
                }
                request.finish(with: keyed.composited(over: background), context: nil)
            }
            let out = named(transparent ? "transparent" : "keyed", transparent ? "mov" : "mp4")
            try await export(asset, preset: transparent ? AVAssetExportPresetHEVCHighestQualityWithAlpha : AVAssetExportPresetHighestQuality,
                             to: out, type: transparent ? .mov : .mp4, videoComposition: videoComposition)
            await registerResult(out, context: context)
            return "Removed the \(keyBlue ? "blue" : "green") screen → \(out.lastPathComponent) (\(transparent ? "transparent background, HEVC with alpha" : "background \(backgroundText)"), \(sizeText(out))). Tip: check a frame with edit_video snapshot."
        default:
            return "Unknown video action \(action)."
        }
    }

    private static func export(_ asset: AVAsset, preset: String, to url: URL, type: AVFileType, range: CMTimeRange? = nil, videoComposition: AVVideoComposition? = nil) async throws {
        guard let session = AVAssetExportSession(asset: asset, presetName: preset) else {
            throw NSError(domain: "BBAgentPower", code: 1, userInfo: [NSLocalizedDescriptionKey: "This file can't be exported that way."])
        }
        session.outputURL = url
        session.outputFileType = session.supportedFileTypes.contains(type) ? type : session.supportedFileTypes.first
        if let range { session.timeRange = range }
        if let videoComposition { session.videoComposition = videoComposition }
        session.shouldOptimizeForNetworkUse = true
        await withTaskCancellationHandler {
            await withCheckedContinuation { (continuation: CheckedContinuation<Void, Never>) in
                session.exportAsynchronously { continuation.resume() }
            }
        } onCancel: {
            session.cancelExport()
        }
        if session.status != .completed {
            throw session.error ?? NSError(domain: "BBAgentPower", code: 2, userInfo: [NSLocalizedDescriptionKey: "The export didn't finish."])
        }
    }

    /// A colour cube that makes green (or blue) pixels transparent with soft
    /// edges, and pulls the green spill out of the edges that stay.
    private static func chromaKeyFilter(keyBlue: Bool) -> CIFilter {
        let size = 48
        var cube = [Float](repeating: 0, count: size * size * size * 4)
        var offset = 0
        for blueIndex in 0..<size {
            let b = Float(blueIndex) / Float(size - 1)
            for greenIndex in 0..<size {
                let g = Float(greenIndex) / Float(size - 1)
                for redIndex in 0..<size {
                    var r = Float(redIndex) / Float(size - 1)
                    var gg = g, bb = b
                    let key = keyBlue ? b : g
                    let others = keyBlue ? max(r, g) : max(r, b)
                    let dominance = key - others          // how much the key colour wins
                    var alpha: Float
                    if key < 0.18 { alpha = 1 }
                    else if dominance >= 0.20 { alpha = 0 }
                    else if dominance <= 0.06 { alpha = 1 }
                    else { alpha = 1 - (dominance - 0.06) / 0.14 }
                    // spill suppression on what stays
                    if alpha > 0, dominance > 0 {
                        if keyBlue { bb = others } else { gg = others }
                    }
                    r *= alpha; gg *= alpha; bb *= alpha  // premultiplied
                    cube[offset] = r; cube[offset + 1] = gg; cube[offset + 2] = bb; cube[offset + 3] = alpha
                    offset += 4
                }
            }
        }
        let data = cube.withUnsafeBufferPointer { Data(buffer: $0) }
        let filter = CIFilter(name: "CIColorCubeWithColorSpace")!
        filter.setValue(size, forKey: "inputCubeDimension")
        filter.setValue(data, forKey: "inputCubeData")
        filter.setValue(CGColorSpace(name: CGColorSpace.sRGB)!, forKey: "inputColorSpace")
        return filter
    }

    private static func parseHexColor(_ text: String) -> CIColor? {
        var hex = text.trimmingCharacters(in: .whitespaces).lowercased()
        let named = ["white": "ffffff", "black": "000000", "red": "ff3b30", "blue": "3380ff", "green": "22c55e", "gray": "8e8e93", "grey": "8e8e93"]
        if let value = named[hex] { hex = value }
        if hex.hasPrefix("#") { hex.removeFirst() }
        guard hex.count == 6, let value = Int(hex, radix: 16) else { return nil }
        return CIColor(red: CGFloat((value >> 16) & 255) / 255, green: CGFloat((value >> 8) & 255) / 255, blue: CGFloat(value & 255) / 255)
    }

    private static func writePNG(_ image: CGImage, to url: URL) throws {
        try writeImage(image, to: url, type: .png)
    }

    private static func writeImage(_ image: CGImage, to url: URL, type: UTType, quality: Double = 0.9) throws {
        guard let destination = CGImageDestinationCreateWithURL(url as CFURL, type.identifier as CFString, 1, nil) else {
            throw NSError(domain: "BBAgentPower", code: 3, userInfo: [NSLocalizedDescriptionKey: "Can't write \(type.preferredFilenameExtension ?? "that format")."])
        }
        CGImageDestinationAddImage(destination, image, [kCGImageDestinationLossyCompressionQuality: quality] as CFDictionary)
        guard CGImageDestinationFinalize(destination) else {
            throw NSError(domain: "BBAgentPower", code: 4, userInfo: [NSLocalizedDescriptionKey: "Couldn't save the picture."])
        }
    }

    private static let ciContext = CIContext(options: [.workingColorSpace: CGColorSpace(name: CGColorSpace.sRGB)!])

    private static func editImage(arguments: [String: Any], context: BBAgentToolContext) async throws -> String {
        func argument(_ key: String) -> String { ((arguments[key] as? String) ?? "").trimmingCharacters(in: .whitespacesAndNewlines) }
        guard let url = resolveInput(argument("input"), context: context) else { return notFound(argument("input")) }
        guard let input = CIImage(contentsOf: url, options: [.applyOrientationProperty: true]) else { return "Couldn't open \(url.lastPathComponent) as a picture." }
        let stem = url.deletingPathExtension().lastPathComponent
        func named(_ suffix: String, _ ext: String) -> URL {
            outputURL(argument("output_name").isEmpty ? "\(stem)-\(suffix).\(ext)" : fileName(argument("output_name"), kind: ext), context: context)
        }
        func render(_ image: CIImage) -> CGImage? { ciContext.createCGImage(image, from: image.extent, format: .RGBA8, colorSpace: CGColorSpace(name: CGColorSpace.sRGB)) }

        switch argument("action") {
        case "resize":
            let width = Double((arguments["width"] as? Int) ?? Int(argument("width")) ?? 1200)
            let scale = max(0.01, min(8, width / input.extent.width))
            let filter = CIFilter.lanczosScaleTransform()
            filter.inputImage = input
            filter.scale = Float(scale)
            filter.aspectRatio = 1
            guard let output = filter.outputImage, let cg = render(output) else { return "Couldn't resize it." }
            let ext = url.pathExtension.lowercased() == "png" ? "png" : "jpg"
            let out = named("\(cg.width)w", ext)
            try writeImage(cg, to: out, type: ext == "png" ? .png : .jpeg)
            await registerResult(out, context: context)
            return "Saved \(out.lastPathComponent) (\(cg.width)×\(cg.height), \(sizeText(out)))."
        case "convert":
            let format = argument("format").isEmpty ? "png" : argument("format")
            let type: UTType = ["png": .png, "jpg": .jpeg, "jpeg": .jpeg, "heic": .heic, "tiff": .tiff][format] ?? .png
            guard let cg = render(input) else { return "Couldn't read the picture." }
            let out = named("converted", type.preferredFilenameExtension ?? format)
            try writeImage(cg, to: out, type: type)
            await registerResult(out, context: context)
            return "Saved \(out.lastPathComponent) (\(sizeText(out)))."
        case "remove_background":
            guard let cgInput = render(input) else { return "Couldn't read the picture." }
            let request = VNGenerateForegroundInstanceMaskRequest()
            let handler = VNImageRequestHandler(cgImage: cgInput)
            try handler.perform([request])
            guard let observation = request.results?.first, !observation.allInstances.isEmpty else { return "Brains couldn't find a clear subject in that picture." }
            let buffer = try observation.generateMaskedImage(ofInstances: observation.allInstances, from: handler, croppedToInstancesExtent: false)
            guard let cg = render(CIImage(cvPixelBuffer: buffer)) else { return "Couldn't cut it out." }
            let out = named("cutout", "png")
            try writePNG(cg, to: out)
            await registerResult(out, context: context)
            return "Cut out the subject → \(out.lastPathComponent) (transparent background)."
        case "remove_green_screen":
            let keyer = chromaKeyFilter(keyBlue: argument("key_color") == "blue")
            keyer.setValue(input, forKey: kCIInputImageKey)
            guard var output = keyer.outputImage?.cropped(to: input.extent) else { return "Couldn't key it." }
            let background = argument("background")
            if let color = parseHexColor(background) {
                output = output.composited(over: CIImage(color: color).cropped(to: input.extent))
            } else if !background.isEmpty, background.lowercased() != "transparent", let backgroundURL = resolveInput(background, context: context), let image = CIImage(contentsOf: backgroundURL) {
                let scale = max(input.extent.width / image.extent.width, input.extent.height / image.extent.height)
                output = output.composited(over: image.transformed(by: CGAffineTransform(scaleX: scale, y: scale)).cropped(to: input.extent))
            }
            guard let cg = render(output) else { return "Couldn't key it." }
            let out = named("keyed", "png")
            try writePNG(cg, to: out)
            await registerResult(out, context: context)
            return "Removed the screen → \(out.lastPathComponent)."
        default:
            return "Unknown image action \(argument("action"))."
        }
    }

    // MARK: - Finding files

    private static func findFiles(arguments: [String: Any], context: BBAgentToolContext) async throws -> String {
        func argument(_ key: String) -> String { ((arguments[key] as? String) ?? "").trimmingCharacters(in: .whitespacesAndNewlines) }
        func escaped(_ text: String) -> String { text.replacingOccurrences(of: "\\", with: "").replacingOccurrences(of: "\"", with: "") }
        var nameClauses: [String] = []
        for word in argument("name").split(whereSeparator: \.isWhitespace) where word.count > 1 {
            // "screenshot" as a name word is better served by the screenshot kind
            if argument("kind") == "screenshot", word.lowercased().hasPrefix("screenshot") { continue }
            nameClauses.append("kMDItemFSName == \"*\(escaped(String(word)))*\"cd")
        }
        let kinds: [String: String] = [
            "video": "kMDItemContentTypeTree == \"public.movie\"",
            "image": "kMDItemContentTypeTree == \"public.image\"",
            "audio": "kMDItemContentTypeTree == \"public.audio\"",
            "pdf": "kMDItemContentType == \"com.adobe.pdf\"",
            "document": "(kMDItemContentTypeTree == \"public.text\" || kMDItemContentTypeTree == \"public.composite-content\" || kMDItemContentType == \"org.openxmlformats.wordprocessingml.document\")",
            "spreadsheet": "(kMDItemContentType == \"org.openxmlformats.spreadsheetml.sheet\" || kMDItemContentType == \"public.comma-separated-values-text\" || kMDItemContentType == \"com.apple.iwork.numbers.sffnumbers\")",
            "presentation": "(kMDItemContentType == \"org.openxmlformats.presentationml.presentation\" || kMDItemContentTypeTree == \"com.apple.iwork.keynote.key\")",
            "screenshot": "(kMDItemIsScreenCapture == 1 || kMDItemFSName == \"Screenshot*\"c || kMDItemFSName == \"Screen Shot*\"c)",
            "folder": "kMDItemContentType == \"public.folder\"",
        ]
        let kindClause = kinds[argument("kind")]
        let containsClause = argument("contains").isEmpty ? nil : "kMDItemTextContent == \"*\(escaped(argument("contains")))*\"cd"
        let daysValue = (arguments["days"] as? Int) ?? Int(argument("days")) ?? 0
        let daysClause = daysValue > 0 ? "kMDItemFSContentChangeDate >= $time.today(-\(daysValue))" : nil
        guard !nameClauses.isEmpty || kindClause != nil || containsClause != nil || daysClause != nil else {
            return "Say what to look for: name words, a kind, text inside, or how many days back."
        }

        // Strict first; if nothing matches, loosen the search step by step.
        let attempts: [(clauses: [String], note: String?)] = [
            (nameClauses + [kindClause, containsClause, daysClause].compactMap { $0 }, nil),
            (nameClauses + [kindClause, containsClause].compactMap { $0 }, "ignoring the date"),
            ([kindClause, containsClause].compactMap { $0 } + (nameClauses.isEmpty ? [] : ["(" + nameClauses.joined(separator: " || ") + ")"]), "matching any of the name words"),
            ([kindClause].compactMap { $0 }, "by type only"),
        ]
        var data = Data(), note: String?
        let home = FileManager.default.homeDirectoryForCurrentUser.path
        for attempt in attempts where !attempt.clauses.isEmpty {
            let process = Process()
            process.executableURL = URL(fileURLWithPath: "/usr/bin/mdfind")
            process.arguments = ["-onlyin", home, attempt.clauses.joined(separator: " && ")]
            let pipe = Pipe()
            process.standardOutput = pipe
            process.standardError = FileHandle.nullDevice
            try process.run()
            data = pipe.fileHandleForReading.readDataToEndOfFile()
            _ = await waitForExit(process, timeout: 20)
            note = attempt.note
            if !String(decoding: data, as: UTF8.self).trimmingCharacters(in: .whitespacesAndNewlines).isEmpty { break }
        }

        let hidden = ["/Library/", "/.Trash/", "/node_modules/", "/.git/", "/BB Jobs/", "/.brains/"]
        // Spotlight files .ts code under "movie" (MPEG transport stream) — keep real media only.
        let mediaExtensions: [String: Set<String>] = [
            "video": ["mp4", "mov", "m4v", "avi", "mkv", "webm", "mpg", "mpeg", "3gp", "wmv", "flv", "mts", "m2ts"],
            "audio": ["mp3", "m4a", "wav", "aac", "aiff", "aif", "flac", "ogg", "opus", "caf", "wma"],
        ]
        let keep = mediaExtensions[argument("kind")]
        let paths = String(decoding: data, as: UTF8.self).split(separator: "\n").map(String.init)
            .filter { path in !hidden.contains(where: { path.contains($0) }) && !(path as NSString).lastPathComponent.hasPrefix(".") }
            .filter { path in keep?.contains((path as NSString).pathExtension.lowercased()) ?? true }
        let dated: [(path: String, date: Date, size: Int)] = paths.prefix(3000).compactMap { path in
            guard let attributes = try? FileManager.default.attributesOfItem(atPath: path) else { return nil }
            return (path, attributes[.modificationDate] as? Date ?? .distantPast, attributes[.size] as? Int ?? 0)
        }.sorted { $0.date > $1.date }
        let top = Array(dated.prefix(25))
        guard !top.isEmpty else { return "Nothing found. Try fewer or different words, another kind, or more days." }
        allow(top.map { URL(fileURLWithPath: $0.path) }, for: context.jobID)
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.calendar = Calendar(identifier: .gregorian)
        formatter.dateFormat = "yyyy-MM-dd HH:mm"
        let lines = top.map { "\($0.path)  — \(formatter.string(from: $0.date)), \(ByteCountFormatter.string(fromByteCount: Int64($0.size), countStyle: .file))" }
        return "Found \(dated.count == 3000 ? "3000+" : String(dated.count))\(note.map { " (\($0))" } ?? "") — newest first, showing \(top.count). Use the full path with other tools:\n" + lines.joined(separator: "\n")
    }

    // MARK: - Documents

    private static func makeDocument(arguments: [String: Any], context: BBAgentToolContext) async throws -> String {
        func argument(_ key: String) -> String { ((arguments[key] as? String) ?? "").trimmingCharacters(in: .whitespacesAndNewlines) }
        let kind = argument("kind").lowercased()
        let content = (arguments["content"] as? String) ?? ""
        let title = argument("title")
        guard !content.isEmpty else { return "The document needs content." }
        let out = outputURL(fileName(argument("filename").isEmpty ? (title.isEmpty ? "document" : title) : argument("filename"), kind: kind), context: context)
        switch kind {
        case "docx": try BBOfficeWriter.writeDocx(markdown: content, title: title, to: out)
        case "xlsx": try BBOfficeWriter.writeXlsx(csv: content, sheetName: title.isEmpty ? "Sheet1" : title, to: out)
        case "pptx": try BBOfficeWriter.writePptx(slidesText: content, to: out)
        case "html": try BBOfficeWriter.html(markdown: content, title: title).write(to: out, atomically: true, encoding: .utf8)
        case "pdf": try await BBOfficeWriter.writePDF(markdown: content, title: title, to: out)
        default: return "kind must be docx, xlsx, pptx, pdf or html."
        }
        await registerResult(out, context: context)
        return "Created \(out.lastPathComponent) (\(sizeText(out)))."
    }

    // MARK: - Charts

    private static func makeChart(arguments: [String: Any], context: BBAgentToolContext) async throws -> String {
        let labels = (arguments["labels"] as? [Any])?.map { "\($0)" } ?? []
        let series: [(name: String, values: [Double])] = ((arguments["series"] as? [[String: Any]]) ?? []).map { item in
            let values = (item["values"] as? [Any] ?? []).compactMap { ($0 as? Double) ?? ($0 as? Int).map(Double.init) ?? Double("\($0)") }
            return ((item["name"] as? String) ?? "", values)
        }.filter { !$0.values.isEmpty }
        guard !labels.isEmpty, !series.isEmpty else { return "A chart needs labels and at least one series of numbers." }
        let type = (arguments["type"] as? String) ?? "bar"
        let title = (arguments["title"] as? String) ?? ""
        guard let image = BBChartRenderer.render(type: type, title: title, labels: labels, series: series) else { return "Couldn't draw that chart." }
        let out = outputURL(fileName((arguments["filename"] as? String) ?? "chart", kind: "png"), context: context)
        try writePNG(image, to: out)
        await registerResult(out, context: context)
        return "Drew \(out.lastPathComponent) (\(type) chart, \(labels.count) points). Add it to a report or open it."
    }

    // MARK: - Opening & exporting

    private static func openFile(_ file: String, reveal: Bool, context: BBAgentToolContext) async -> String {
        guard let url = resolveInput(file, context: context) else { return notFound(file) }
        await MainActor.run {
            if reveal { NSWorkspace.shared.activateFileViewerSelecting([url]) } else { NSWorkspace.shared.open(url) }
        }
        return reveal ? "Showed \(url.lastPathComponent) in Finder." : "Opened \(url.lastPathComponent)."
    }

    private static func exportFile(_ file: String, destination: String, context: BBAgentToolContext) async throws -> String {
        guard let url = resolveInput(file, context: context), url.path.hasPrefix(context.jobFolderURL.standardizedFileURL.path) || url.path.hasPrefix(context.jobFolderURL.path) else {
            return "Only files this job made can be exported. " + notFound(file)
        }
        let directory: FileManager.SearchPathDirectory = ["documents": .documentDirectory, "downloads": .downloadsDirectory][destination] ?? .desktopDirectory
        guard let folder = FileManager.default.urls(for: directory, in: .userDomainMask).first else { return "That folder isn't available." }
        let folderName = destination.isEmpty ? "Desktop" : destination.capitalized
        let approved = await askApproval(title: "Save “\(url.lastPathComponent)” to \(folderName)?",
                                         message: "Brains wants to copy this result out of its job folder to your \(folderName) folder. Nothing there will be replaced.")
        guard approved else { return "The user said no; the file stays in the job's folder." }
        var target = folder.appendingPathComponent(url.lastPathComponent)
        var counter = 2
        while FileManager.default.fileExists(atPath: target.path) {
            target = folder.appendingPathComponent("\(url.deletingPathExtension().lastPathComponent) \(counter).\(url.pathExtension)")
            counter += 1
        }
        try FileManager.default.copyItem(at: url, to: target)
        return "Saved to \(target.path)."
    }

    @MainActor
    static func askApproval(title: String, message: String) async -> Bool {
        NSApp.activate(ignoringOtherApps: true)
        let alert = NSAlert()
        alert.messageText = title
        alert.informativeText = message
        alert.alertStyle = .informational
        alert.addButton(withTitle: "Allow")
        alert.addButton(withTitle: "Don't Allow")
        return alert.runModal() == .alertFirstButtonReturn
    }
}
