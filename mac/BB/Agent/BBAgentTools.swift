//
//  BBAgentTools.swift
//  BB
//
//  The tools a BB job can use. Every one is free and needs no account or key:
//    • web_search    DuckDuckGo (HTML results page), with Wikipedia as backup
//    • read_webpage  fetches a page and keeps only its readable text
//    • wikipedia     article summaries in any language
//    • weather       Open-Meteo forecast + geocoding
//    • calculate     on-device math
//    • write_file / read_file / list_files   only inside the job's folder in
//                    ~/Documents/BB Jobs, plus files the user attached
//    • remember      BB's memory file
//    • create_routine  daily/weekly jobs
//    • open_link     opens a web link in the default browser
//
//  The tools that do hands-on work (code, media, documents, charts, finding
//  and opening files) live in BBAgentPower.swift.
//
//  BB never moves the mouse, types into other apps or signs in anywhere.
//

import AppKit
import Foundation
import PDFKit

struct BBAgentToolContext {
    let jobID: UUID
    let jobFolderURL: URL
    let attachedFileURLs: [URL]
    /// The user's own words (request + follow-ups): paths they typed may be used.
    var userText: String = ""
}

enum BBAgentTools {
    private static let maximumToolResultCharacterCount = 9000

    private static let session: URLSession = {
        let configuration = URLSessionConfiguration.ephemeral
        configuration.timeoutIntervalForRequest = 10
        configuration.timeoutIntervalForResource = 20
        configuration.httpAdditionalHeaders = [
            "User-Agent": "Mozilla/5.0 (Macintosh; Intel Mac OS X 15_0) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Safari/605.1.15",
            "Accept-Language": "en-US,en;q=0.9,fa;q=0.8"
        ]
        return URLSession(configuration: configuration)
    }()

    /// OpenAI-style function definitions sent to the model: the research
    /// tools here plus the "hands" in BBAgentPower.
    static var definitions: [[String: Any]] { researchDefinitions + BBAgentPower.definitions }

    private static let researchDefinitions: [[String: Any]] = [
        function("web_search", "Search the web. Returns titles, links and snippets, plus the main text of the top 3 pages, so you usually don't need read_webpage. Use short, specific queries; call it several times at once for different angles.",
                 ["query": ["type": "string", "description": "What to search for"]], required: ["query"]),
        function("read_webpage", "Read the main text of a web page (from a search result or a link the user gave).",
                 ["url": ["type": "string", "description": "Full http(s) link"]], required: ["url"]),
        function("wikipedia", "Get the summary of a Wikipedia article. Good for facts about people, places, history and science.",
                 ["topic": ["type": "string"], "language": ["type": "string", "description": "Wikipedia language code, e.g. en or fa"]], required: ["topic"]),
        function("weather", "Current weather and the next 3 days' forecast for a city.",
                 ["city": ["type": "string"]], required: ["city"]),
        function("calculate", "Evaluate a math expression, e.g. (1250*0.18)+40 or sqrt(2).",
                 ["expression": ["type": "string"]], required: ["expression"]),
        function("write_file", "Save a file for the user (report, notes, table, email draft, code). Use .md for documents, .csv for tables, .html for pages, .txt for plain text. Writing the same name again replaces it.",
                 ["filename": ["type": "string", "description": "Short file name with extension, e.g. trip-plan.md"], "content": ["type": "string"]], required: ["filename", "content"]),
        function("read_file", "Read a file the user attached to this job, or one this job saved. Text, Markdown, CSV, JSON, code and PDF files work.",
                 ["filename": ["type": "string"]], required: ["filename"]),
        function("list_files", "List the files attached to this job and the ones it saved.", [:], required: []),
        function("remember", "Save a lasting fact about the user to Brains' memory (name, work, preferences, projects). Never secrets.",
                 ["fact": ["type": "string"]], required: ["fact"]),
        function("create_routine", "Schedule a job that repeats, e.g. a morning news brief. Brains runs it at that time while the Mac is on.",
                 ["title": ["type": "string"],
                  "instructions": ["type": "string", "description": "What Brains should do each time"],
                  "time": ["type": "string", "description": "24-hour local time, HH:mm"],
                  "weekdays": ["type": "string", "description": "Optional: comma-separated days like mon,tue,fri. Empty means every day."]],
                 required: ["title", "instructions", "time"]),
        function("open_link", "Open a web link in the user's browser so they can see it.",
                 ["url": ["type": "string"]], required: ["url"]),
    ]

    private static func function(_ name: String, _ description: String, _ properties: [String: Any], required: [String]) -> [String: Any] {
        ["type": "function", "function": [
            "name": name,
            "description": description,
            "parameters": ["type": "object", "properties": properties, "required": required]
        ]]
    }

    /// A short line for the job's step list, e.g. "Searching the web for …".
    static func describeCall(name: String, arguments: [String: Any]) -> String {
        func argument(_ key: String) -> String { (arguments[key] as? String) ?? "" }
        switch name {
        case "web_search": return "Searching the web for “\(argument("query"))”"
        case "read_webpage": return "Reading \(URL(string: argument("url"))?.host ?? argument("url"))"
        case "wikipedia": return "Looking up “\(argument("topic"))” on Wikipedia"
        case "weather": return "Checking the weather in \(argument("city"))"
        case "calculate": return "Calculating \(argument("expression"))"
        case "write_file": return "Saving \(argument("filename"))"
        case "read_file": return "Reading \(argument("filename"))"
        case "list_files": return "Looking at the job's files"
        case "remember": return "Remembering: \(argument("fact"))"
        case "create_routine": return "Setting up the routine “\(argument("title"))”"
        case "open_link": return "Opening \(URL(string: argument("url"))?.host ?? "a link")"
        default: return BBAgentPower.describe(name: name, arguments: arguments) ?? "Using \(name)"
        }
    }

    static func run(name: String, arguments: [String: Any], context: BBAgentToolContext) async -> String {
        func argument(_ key: String) -> String { ((arguments[key] as? String) ?? "").trimmingCharacters(in: .whitespacesAndNewlines) }
        let output: String
        do {
            switch name {
            case "web_search": output = try await webSearch(query: argument("query"))
            case "read_webpage": output = try await readWebpage(urlString: argument("url"))
            case "wikipedia": output = try await wikipedia(topic: argument("topic"), language: argument("language"))
            case "weather": output = try await weather(city: argument("city"))
            case "calculate": output = calculate(argument("expression"))
            case "write_file": output = try await writeFile(filename: argument("filename"), content: (arguments["content"] as? String) ?? "", context: context)
            case "read_file": output = try readFile(filename: argument("filename"), context: context)
            case "list_files": output = listFiles(context: context)
            case "remember": output = await MainActor.run { BBMemory.remember(argument("fact")) } ? "Saved to memory." : "Already known (or memory is off)."
            case "create_routine": output = await createRoutine(arguments: arguments)
            case "open_link": output = await openLink(argument("url"))
            default: output = BBAgentPower.names.contains(name) ? try await BBAgentPower.run(name: name, arguments: arguments, context: context) : "Unknown tool \(name)."
            }
        } catch {
            output = "Error: \(error.localizedDescription)"
        }
        return output.count > maximumToolResultCharacterCount ? String(output.prefix(maximumToolResultCharacterCount)) + "\n…(cut)" : output
    }

    // MARK: - Web

    private static func fetchText(_ url: URL) async throws -> (text: String, contentType: String) {
        let (data, response) = try await session.data(from: url)
        let contentType = (response as? HTTPURLResponse)?.value(forHTTPHeaderField: "Content-Type") ?? ""
        if let statusCode = (response as? HTTPURLResponse)?.statusCode, statusCode >= 400 {
            throw NSError(domain: "BBAgentTools", code: statusCode, userInfo: [NSLocalizedDescriptionKey: "The site answered with error \(statusCode)."])
        }
        let text = String(data: data, encoding: .utf8) ?? String(data: data, encoding: .isoLatin1) ?? ""
        return (text, contentType)
    }

    static func webSearch(query: String) async throws -> String {
        guard !query.isEmpty else { return "Empty query." }
        var components = URLComponents(string: "https://html.duckduckgo.com/html/")!
        components.queryItems = [URLQueryItem(name: "q", value: query)]
        if let (html, _) = try? await fetchText(components.url!) {
            let results = parseDuckDuckGoResults(html)
            if !results.isEmpty {
                let resultList = results.prefix(8).enumerated().map { index, result in
                    "\(index + 1). \(result.title)\n   \(result.url)\n   \(result.snippet)"
                }.joined(separator: "\n")
                // Read the top pages right away (in parallel) so the model doesn't
                // need another round trip per page.
                let pageExcerpts = await topPageExcerpts(results.prefix(3).map(\.url))
                return pageExcerpts.isEmpty ? resultList : resultList + "\n\n" + pageExcerpts
            }
        }
        // Backup: Wikipedia full-text search.
        var wikiComponents = URLComponents(string: "https://en.wikipedia.org/w/api.php")!
        wikiComponents.queryItems = [
            URLQueryItem(name: "action", value: "query"), URLQueryItem(name: "list", value: "search"),
            URLQueryItem(name: "srsearch", value: query), URLQueryItem(name: "format", value: "json"), URLQueryItem(name: "srlimit", value: "6")
        ]
        let (json, _) = try await fetchText(wikiComponents.url!)
        guard let payload = try? JSONSerialization.jsonObject(with: Data(json.utf8)) as? [String: Any],
              let searchResults = (payload["query"] as? [String: Any])?["search"] as? [[String: Any]], !searchResults.isEmpty else {
            return "No results. Try different words."
        }
        return "Web search was unavailable, Wikipedia results:\n" + searchResults.enumerated().map { index, result in
            let title = result["title"] as? String ?? ""
            let snippet = stripHTML(result["snippet"] as? String ?? "")
            return "\(index + 1). \(title)\n   https://en.wikipedia.org/wiki/\(title.replacingOccurrences(of: " ", with: "_"))\n   \(snippet)"
        }.joined(separator: "\n")
    }

    private struct SearchResult { let title: String; let url: String; let snippet: String }

    private static func parseDuckDuckGoResults(_ html: String) -> [SearchResult] {
        let linkPattern = #"<a[^>]*class="result__a"[^>]*href="([^"]+)"[^>]*>(.*?)</a>"#
        let snippetPattern = #"<a[^>]*class="result__snippet"[^>]*>(.*?)</a>"#
        guard let linkRegex = try? NSRegularExpression(pattern: linkPattern, options: [.dotMatchesLineSeparators]),
              let snippetRegex = try? NSRegularExpression(pattern: snippetPattern, options: [.dotMatchesLineSeparators]) else { return [] }
        let nsHTML = html as NSString
        let linkMatches = linkRegex.matches(in: html, range: NSRange(location: 0, length: nsHTML.length))
        let snippetMatches = snippetRegex.matches(in: html, range: NSRange(location: 0, length: nsHTML.length))
        var results: [SearchResult] = []
        for (index, match) in linkMatches.enumerated() {
            var href = decodeEntities(nsHTML.substring(with: match.range(at: 1)))
            if href.hasPrefix("//") { href = "https:" + href }
            // DuckDuckGo wraps links as /l/?uddg=<real url>.
            if let components = URLComponents(string: href), let realURL = components.queryItems?.first(where: { $0.name == "uddg" })?.value {
                href = realURL
            }
            // Skip ads.
            if href.contains("duckduckgo.com/y.js") { continue }
            let title = stripHTML(nsHTML.substring(with: match.range(at: 2)))
            let snippet = index < snippetMatches.count ? stripHTML(nsHTML.substring(with: snippetMatches[index].range(at: 1))) : ""
            results.append(SearchResult(title: title, url: href, snippet: snippet))
        }
        return results
    }

    /// Pages are read with a short time limit: a slow site is skipped, not waited on.
    private static let fastSession: URLSession = {
        let configuration = URLSessionConfiguration.ephemeral
        configuration.timeoutIntervalForRequest = 6
        configuration.timeoutIntervalForResource = 8
        configuration.httpAdditionalHeaders = session.configuration.httpAdditionalHeaders
        return URLSession(configuration: configuration)
    }()
    private static let excerptCharacterCount = 1500

    private static func topPageExcerpts(_ urlStrings: [String]) async -> String {
        let excerpts = await withTaskGroup(of: (Int, String?).self) { group in
            for (index, urlString) in urlStrings.enumerated() {
                group.addTask {
                    guard let url = URL(string: urlString), url.pathExtension.lowercased() != "pdf",
                          let (data, response) = try? await fastSession.data(from: url),
                          (response as? HTTPURLResponse)?.statusCode ?? 500 < 400,
                          data.count < 4_000_000,
                          let html = String(data: data, encoding: .utf8) ?? String(data: data, encoding: .isoLatin1) else { return (index, nil) }
                    let mainHTML = firstMatch(#"<article[^>]*>(.*?)</article>"#, in: html) ?? firstMatch(#"<main[^>]*>(.*?)</main>"#, in: html) ?? html
                    let text = readableTextFromHTML(mainHTML)
                    guard text.count > 200 else { return (index, nil) }
                    return (index, "— page \(index + 1) (\(url.host ?? urlString)):\n" + String(text.prefix(excerptCharacterCount)))
                }
            }
            var collected: [Int: String] = [:]
            for await (index, excerpt) in group { if let excerpt { collected[index] = excerpt } }
            return collected.keys.sorted().compactMap { collected[$0] }
        }
        return excerpts.isEmpty ? "" : "main text of the top pages:\n" + excerpts.joined(separator: "\n\n")
    }

    static func readWebpage(urlString: String) async throws -> String {
        guard let url = URL(string: urlString), let scheme = url.scheme?.lowercased(), scheme == "https" || scheme == "http" else {
            return "That isn't a web link."
        }
        let (data, response) = try await session.data(from: url)
        let contentType = (response as? HTTPURLResponse)?.value(forHTTPHeaderField: "Content-Type")?.lowercased() ?? ""
        if contentType.contains("pdf") || url.pathExtension.lowercased() == "pdf" {
            return PDFDocument(data: data)?.string.map { "PDF text:\n" + $0 } ?? "Couldn't read that PDF."
        }
        let html = String(data: data, encoding: .utf8) ?? String(data: data, encoding: .isoLatin1) ?? ""
        let pageTitle = firstMatch(#"<title[^>]*>(.*?)</title>"#, in: html).map { stripHTML($0) } ?? ""
        // Prefer the article/main element when the page has one.
        let mainHTML = firstMatch(#"<article[^>]*>(.*?)</article>"#, in: html)
            ?? firstMatch(#"<main[^>]*>(.*?)</main>"#, in: html)
            ?? html
        let readableText = readableTextFromHTML(mainHTML)
        guard readableText.count > 40 else { return "The page had no readable text (it may need JavaScript)." }
        return "Title: \(pageTitle)\n\n\(readableText)"
    }

    static func wikipedia(topic: String, language: String) async throws -> String {
        let languageCode = language.range(of: #"^[a-z]{2,3}$"#, options: .regularExpression) != nil ? language : (SpokenLanguage.detect(in: topic) == .persian ? "fa" : "en")
        var searchComponents = URLComponents(string: "https://\(languageCode).wikipedia.org/w/api.php")!
        searchComponents.queryItems = [
            URLQueryItem(name: "action", value: "query"), URLQueryItem(name: "list", value: "search"),
            URLQueryItem(name: "srsearch", value: topic), URLQueryItem(name: "format", value: "json"), URLQueryItem(name: "srlimit", value: "1")
        ]
        let (searchJSON, _) = try await fetchText(searchComponents.url!)
        guard let payload = try? JSONSerialization.jsonObject(with: Data(searchJSON.utf8)) as? [String: Any],
              let title = ((payload["query"] as? [String: Any])?["search"] as? [[String: Any]])?.first?["title"] as? String else {
            return "No Wikipedia article found."
        }
        var extractComponents = URLComponents(string: "https://\(languageCode).wikipedia.org/w/api.php")!
        extractComponents.queryItems = [
            URLQueryItem(name: "action", value: "query"), URLQueryItem(name: "prop", value: "extracts"),
            URLQueryItem(name: "explaintext", value: "1"), URLQueryItem(name: "exchars", value: "6000"),
            URLQueryItem(name: "titles", value: title), URLQueryItem(name: "format", value: "json"), URLQueryItem(name: "redirects", value: "1")
        ]
        let (extractJSON, _) = try await fetchText(extractComponents.url!)
        guard let extractPayload = try? JSONSerialization.jsonObject(with: Data(extractJSON.utf8)) as? [String: Any],
              let pages = (extractPayload["query"] as? [String: Any])?["pages"] as? [String: Any],
              let page = pages.values.first as? [String: Any],
              let extract = page["extract"] as? String else {
            return "Couldn't read the article."
        }
        return "\(title) (https://\(languageCode).wikipedia.org/wiki/\(title.replacingOccurrences(of: " ", with: "_")))\n\n\(extract)"
    }

    static func weather(city: String) async throws -> String {
        var geocodeComponents = URLComponents(string: "https://geocoding-api.open-meteo.com/v1/search")!
        geocodeComponents.queryItems = [URLQueryItem(name: "name", value: city), URLQueryItem(name: "count", value: "1")]
        let (geocodeJSON, _) = try await fetchText(geocodeComponents.url!)
        guard let geocode = try? JSONSerialization.jsonObject(with: Data(geocodeJSON.utf8)) as? [String: Any],
              let place = (geocode["results"] as? [[String: Any]])?.first,
              let latitude = place["latitude"] as? Double, let longitude = place["longitude"] as? Double else {
            return "Couldn't find that city."
        }
        var forecastComponents = URLComponents(string: "https://api.open-meteo.com/v1/forecast")!
        forecastComponents.queryItems = [
            URLQueryItem(name: "latitude", value: String(latitude)), URLQueryItem(name: "longitude", value: String(longitude)),
            URLQueryItem(name: "current", value: "temperature_2m,apparent_temperature,relative_humidity_2m,weather_code,wind_speed_10m"),
            URLQueryItem(name: "daily", value: "weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max"),
            URLQueryItem(name: "forecast_days", value: "4"), URLQueryItem(name: "timezone", value: "auto")
        ]
        let (forecastJSON, _) = try await fetchText(forecastComponents.url!)
        guard let forecast = try? JSONSerialization.jsonObject(with: Data(forecastJSON.utf8)) as? [String: Any] else { return "No forecast." }
        let placeName = [place["name"] as? String, place["country"] as? String].compactMap { $0 }.joined(separator: ", ")
        var lines = ["Weather for \(placeName):"]
        if let current = forecast["current"] as? [String: Any] {
            lines.append("Now: \(current["temperature_2m"] ?? "?")°C (feels \(current["apparent_temperature"] ?? "?")°C), \(weatherDescription(current["weather_code"] as? Int)), humidity \(current["relative_humidity_2m"] ?? "?")%, wind \(current["wind_speed_10m"] ?? "?") km/h")
        }
        if let daily = forecast["daily"] as? [String: Any], let days = daily["time"] as? [String] {
            let maxima = daily["temperature_2m_max"] as? [Double] ?? []
            let minima = daily["temperature_2m_min"] as? [Double] ?? []
            let codes = daily["weather_code"] as? [Int] ?? []
            let rain = daily["precipitation_probability_max"] as? [Int] ?? []
            for (index, day) in days.enumerated() {
                lines.append("\(day): \(index < minima.count ? minima[index] : 0)–\(index < maxima.count ? maxima[index] : 0)°C, \(weatherDescription(index < codes.count ? codes[index] : nil)), rain chance \(index < rain.count ? rain[index] : 0)%")
            }
        }
        return lines.joined(separator: "\n")
    }

    private static func weatherDescription(_ code: Int?) -> String {
        switch code ?? -1 {
        case 0: return "clear"
        case 1, 2: return "partly cloudy"
        case 3: return "cloudy"
        case 45, 48: return "foggy"
        case 51...57: return "drizzle"
        case 61...67: return "rain"
        case 71...77: return "snow"
        case 80...82: return "showers"
        case 85, 86: return "snow showers"
        case 95...99: return "thunderstorm"
        default: return "unknown"
        }
    }

    // MARK: - Math

    static func calculate(_ expression: String) -> String {
        var parser = MathExpressionParser(text: expression.replacingOccurrences(of: ",", with: "").lowercased())
        guard let value = parser.parse(), value.isFinite else { return "Couldn't calculate that." }
        return value.rounded() == value && abs(value) < 1e15 ? String(Int64(value)) : String(format: "%.10g", value)
    }

    // MARK: - Files

    private static func safeFilename(_ filename: String) -> String {
        let lastComponent = (filename as NSString).lastPathComponent
        let cleaned = lastComponent.components(separatedBy: CharacterSet(charactersIn: "/\\:*?\"<>|\n\r\t")).joined(separator: "-")
            .trimmingCharacters(in: .whitespacesAndNewlines)
        let withoutLeadingDots = cleaned.drop(while: { $0 == "." })
        let finalName = String(withoutLeadingDots.prefix(120))
        guard !finalName.isEmpty else { return "result.md" }
        return (finalName as NSString).pathExtension.isEmpty ? finalName + ".md" : finalName
    }

    static func writeFile(filename: String, content: String, context: BBAgentToolContext) async throws -> String {
        let name = safeFilename(filename)
        let allowedExtensions: Set<String> = ["md", "txt", "csv", "html", "json", "py", "js", "ts", "swift", "css", "xml", "yaml", "yml", "tsv", "ics", "sql", "sh"]
        guard allowedExtensions.contains((name as NSString).pathExtension.lowercased()) else {
            return "Brains can save text files only (md, txt, csv, html, json, code)."
        }
        guard content.utf8.count <= 2_000_000 else { return "That file is too big (2 MB max)." }
        try FileManager.default.createDirectory(at: context.jobFolderURL, withIntermediateDirectories: true)
        let fileURL = context.jobFolderURL.appendingPathComponent(name)
        try content.write(to: fileURL, atomically: true, encoding: .utf8)
        await MainActor.run {
            BBJobStore.shared.update(context.jobID) { job in
                if !job.createdFiles.contains(fileURL.path) { job.createdFiles.append(fileURL.path) }
            }
        }
        return "Saved \(name) (\(content.count) characters)."
    }

    private static func accessibleFileURL(named filename: String, context: BBAgentToolContext) -> URL? {
        let name = (filename as NSString).lastPathComponent
        if let attached = context.attachedFileURLs.first(where: { $0.lastPathComponent == name || $0.path == filename }) {
            return attached
        }
        let savedURL = context.jobFolderURL.appendingPathComponent(name)
        if FileManager.default.fileExists(atPath: savedURL.path) { return savedURL }
        // files found with find_files, or paths the user typed
        return BBAgentPower.resolveInput(filename, context: context)
    }

    static func readFile(filename: String, context: BBAgentToolContext) throws -> String {
        guard let fileURL = accessibleFileURL(named: filename, context: context) else {
            return "Brains can only read files attached to this job, saved by it, or found with find_files (use the full path). Use list_files or find_files."
        }
        return readDocumentText(at: fileURL) ?? "Couldn't read \(fileURL.lastPathComponent) as text."
    }

    /// Text of a document BB can understand (PDF, text, rich text, Word).
    static func readDocumentText(at fileURL: URL) -> String? {
        let fileExtension = fileURL.pathExtension.lowercased()
        if fileExtension == "pdf" { return PDFDocument(url: fileURL)?.string }
        if ["docx", "xlsx", "pptx"].contains(fileExtension) {
            let text = DocumentKit.read(fileURL)
            if !text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty { return text }
        }
        if ["rtf", "rtfd", "doc", "docx", "odt", "html", "htm", "webarchive"].contains(fileExtension) {
            return (try? NSAttributedString(url: fileURL, options: [:], documentAttributes: nil))?.string
        }
        guard let data = try? Data(contentsOf: fileURL), data.count < 5_000_000 else { return nil }
        return String(data: data, encoding: .utf8) ?? String(data: data, encoding: .isoLatin1)
    }

    static func listFiles(context: BBAgentToolContext) -> String {
        let attached = context.attachedFileURLs.map { "attached: \($0.lastPathComponent)" }
        let saved = ((try? FileManager.default.contentsOfDirectory(atPath: context.jobFolderURL.path)) ?? []).sorted().map { "saved: \($0)" }
        let all = attached + saved
        return all.isEmpty ? "No files yet." : all.joined(separator: "\n")
    }

    // MARK: - Routines & links

    private static func createRoutine(arguments: [String: Any]) async -> String {
        let title = (arguments["title"] as? String) ?? "Routine"
        let instructions = (arguments["instructions"] as? String) ?? title
        let timeText = (arguments["time"] as? String) ?? ""
        let parts = timeText.split(separator: ":").compactMap { Int($0.trimmingCharacters(in: .whitespaces)) }
        guard parts.count >= 2, (0..<24).contains(parts[0]), (0..<60).contains(parts[1]) else {
            return "Give the time as HH:mm, e.g. 08:30."
        }
        let dayNames = ["sun": 1, "mon": 2, "tue": 3, "wed": 4, "thu": 5, "fri": 6, "sat": 7]
        let weekdays = ((arguments["weekdays"] as? String) ?? "").lowercased()
            .split(whereSeparator: { $0 == "," || $0 == " " })
            .compactMap { dayNames[String($0.prefix(3))] }
        let routine = await MainActor.run {
            BBJobStore.shared.addRoutine(title: title, instructions: instructions, minuteOfDay: parts[0] * 60 + parts[1], weekdays: weekdays)
        }
        return "Routine saved: \(routine.title), \(routine.scheduleText). The user can pause or delete it in Brains' Agent tab."
    }

    private static func openLink(_ urlString: String) async -> String {
        guard let url = URL(string: urlString), let scheme = url.scheme?.lowercased(), scheme == "https" || scheme == "http" else {
            return "Only web links can be opened."
        }
        await MainActor.run { _ = NSWorkspace.shared.open(url) }
        return "Opened."
    }

    // MARK: - HTML helpers

    private static func firstMatch(_ pattern: String, in text: String) -> String? {
        guard let regex = try? NSRegularExpression(pattern: pattern, options: [.dotMatchesLineSeparators, .caseInsensitive]),
              let match = regex.firstMatch(in: text, range: NSRange(text.startIndex..., in: text)),
              let range = Range(match.range(at: 1), in: text) else { return nil }
        return String(text[range])
    }

    static func readableTextFromHTML(_ html: String) -> String {
        var text = html
        for blockPattern in [#"<script[^>]*>.*?</script>"#, #"<style[^>]*>.*?</style>"#, #"<noscript[^>]*>.*?</noscript>"#,
                             #"<nav[^>]*>.*?</nav>"#, #"<footer[^>]*>.*?</footer>"#, #"<svg[^>]*>.*?</svg>"#, #"<!--.*?-->"#] {
            text = text.replacingOccurrences(of: blockPattern, with: " ", options: [.regularExpression, .caseInsensitive])
        }
        text = text.replacingOccurrences(of: #"<(br|/p|/div|/li|/h[1-6]|/tr)[^>]*>"#, with: "\n", options: [.regularExpression, .caseInsensitive])
        text = text.replacingOccurrences(of: #"<li[^>]*>"#, with: "• ", options: [.regularExpression, .caseInsensitive])
        text = stripHTML(text, keepNewlines: true)
        let lines = text.split(separator: "\n").map { $0.trimmingCharacters(in: .whitespaces) }.filter { $0.count > 1 }
        return lines.joined(separator: "\n")
    }

    static func stripHTML(_ html: String, keepNewlines: Bool = false) -> String {
        var text = html.replacingOccurrences(of: #"<[^>]+>"#, with: " ", options: .regularExpression)
        text = decodeEntities(text)
        text = text.replacingOccurrences(of: keepNewlines ? #"[ \t]+"# : #"\s+"#, with: " ", options: .regularExpression)
        return text.trimmingCharacters(in: .whitespacesAndNewlines)
    }

    private static func decodeEntities(_ text: String) -> String {
        var decoded = text
        let entities = ["&amp;": "&", "&lt;": "<", "&gt;": ">", "&quot;": "\"", "&#39;": "'", "&#x27;": "'", "&nbsp;": " ", "&mdash;": "—", "&ndash;": "–", "&hellip;": "…", "&rsquo;": "’", "&lsquo;": "‘", "&ldquo;": "“", "&rdquo;": "”"]
        for (entity, character) in entities { decoded = decoded.replacingOccurrences(of: entity, with: character) }
        decoded = decoded.replacingOccurrences(of: #"&#(\d+);"#, with: "", options: .regularExpression)
        return decoded
    }
}

/// A tiny, safe calculator: + - * / % ^, parentheses, pi, e and common functions.
private struct MathExpressionParser {
    private let characters: [Character]
    private var position = 0

    init(text: String) { characters = Array(text.filter { !$0.isWhitespace }) }

    mutating func parse() -> Double? {
        guard let value = parseSum(), position == characters.count else { return nil }
        return value
    }

    private var current: Character? { position < characters.count ? characters[position] : nil }

    private mutating func parseSum() -> Double? {
        guard var value = parseProduct() else { return nil }
        while let character = current, character == "+" || character == "-" {
            position += 1
            guard let right = parseProduct() else { return nil }
            value = character == "+" ? value + right : value - right
        }
        return value
    }

    private mutating func parseProduct() -> Double? {
        guard var value = parsePower() else { return nil }
        while let character = current, character == "*" || character == "/" || character == "%" {
            position += 1
            guard let right = parsePower() else { return nil }
            switch character {
            case "*": value *= right
            case "/": value /= right
            default: value = value.truncatingRemainder(dividingBy: right)
            }
        }
        return value
    }

    private mutating func parsePower() -> Double? {
        guard let base = parseUnary() else { return nil }
        if current == "^" {
            position += 1
            guard let exponent = parsePower() else { return nil }
            return pow(base, exponent)
        }
        return base
    }

    private mutating func parseUnary() -> Double? {
        if current == "-" { position += 1; return parseUnary().map { -$0 } }
        if current == "+" { position += 1; return parseUnary() }
        return parseAtom()
    }

    private mutating func parseAtom() -> Double? {
        guard let character = current else { return nil }
        if character == "(" {
            position += 1
            guard let value = parseSum(), current == ")" else { return nil }
            position += 1
            return value
        }
        if character.isNumber || character == "." {
            let start = position
            while let next = current, next.isNumber || next == "." { position += 1 }
            return Double(String(characters[start..<position]))
        }
        if character.isLetter {
            let start = position
            while let next = current, next.isLetter { position += 1 }
            let name = String(characters[start..<position])
            if name == "pi" { return Double.pi }
            if name == "e" { return M_E }
            guard current == "(" else { return nil }
            position += 1
            guard let argument = parseSum(), current == ")" else { return nil }
            position += 1
            switch name {
            case "sqrt": return sqrt(argument)
            case "abs": return abs(argument)
            case "ln": return log(argument)
            case "log": return log10(argument)
            case "exp": return exp(argument)
            case "floor": return floor(argument)
            case "ceil", "ceiling": return ceil(argument)
            case "round": return argument.rounded()
            case "sin": return sin(argument)
            case "cos": return cos(argument)
            case "tan": return tan(argument)
            default: return nil
            }
        }
        return nil
    }
}
