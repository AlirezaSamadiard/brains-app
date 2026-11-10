//
//  ExamSolver.swift
//  BB
//
//  Solves a whole exam or worksheet: a PDF, photos of pages, or what's on the
//  screen. Every page is read twice over (its text and a picture of it), split
//  into questions, and each question is solved twice on its own with full
//  working. When the two final answers differ, a third, careful pass decides.
//  The result is an answer sheet (PDF) with every step and the final answer
//  boxed, written so it can be copied straight onto paper.
//

import AppKit
import PDFKit
import WebKit

enum ExamSolver {
    /// "Solve this exam", "answer these questions", «این امتحان رو حل کن».
    static func looksLikeExamRequest(_ text: String) -> Bool {
        text.lowercased().range(of: #"\b(solve|answer|do|work out|complete)\b.*\b(exam|test|quiz|paper|homework|worksheet|assignment|questions|problems|exercises|this|these|it)\b|\banswer (sheet|key)\b|حل\s*کن|حلش|جواب.*(بده|بنویس)|امتحان|آزمون|تمرین|سوال(ات|ها|‌ها)"#, options: .regularExpression) != nil
    }

    /// Clearly a whole exam or worksheet to solve, not one quick question about it.
    static func isWholeExamRequest(_ text: String) -> Bool {
        let lowered = text.lowercased()
        let isSolving = lowered.range(of: #"\b(solve|answer|do|complete|work out)\b|حل|جواب|پاسخ"#, options: .regularExpression) != nil
        let isWhole = lowered.range(of: #"\b(exam|test|quiz|paper|homework|worksheet|assignment|pdf|all (the )?(questions|problems))\b|امتحان|آزمون|تمرین|برگه|پی\s?دی\s?اف|همه\s*(ی\s*)?(سوال|مسئله)"#, options: .regularExpression) != nil
        return isSolving && isWhole
    }

    static func canSolve(_ files: [URL]) -> Bool {
        files.contains { ["pdf", "png", "jpg", "jpeg", "heic", "tiff", "gif", "webp"].contains($0.pathExtension.lowercased()) }
    }

    struct Page { let text: String; let jpeg: Data? }
    struct Question: Codable { var number: String; var text: String; var points: String?; var figure: String? }
    struct Solution {
        enum Check { case agreed, onlyOnce, disagreed }
        let question: Question
        let working: String
        let finalAnswer: String
        let check: Check
        var isChecked: Bool { check == .agreed }
        var isSolved: Bool { !working.isEmpty || !finalAnswer.isEmpty }
    }

    private static let chatURL = URL(string: "https://api.z.ai/api/paas/v4/chat/completions")!

    /// Runs the whole exam. `progress` gets short updates for the job's step list.
    static func solve(files: [URL], request: String, folder: URL, apiKey: String, progress: @escaping @MainActor (String) -> Void,
                      onSolved: @escaping @MainActor ([Solution]) -> Void = { _ in }) async throws -> (summary: String, files: [URL]) {
        let isPersian = SpokenLanguage.detect(in: request) == .persian
        await progress(isPersian ? "خواندن صفحه‌ها" : "Reading the pages")
        let pages = files.flatMap(readPages)
        guard !pages.isEmpty else { throw NSError(domain: "ExamSolver", code: 1, userInfo: [NSLocalizedDescriptionKey: isPersian ? "فایلی برای خواندن پیدا نشد." : "There was nothing to read in those files."]) }

        var transcripts: [String] = []
        for (index, page) in pages.enumerated() {
            try Task.checkCancellation()
            await progress(isPersian ? "خواندن صفحه \(index + 1) از \(pages.count)" : "Reading page \(index + 1) of \(pages.count)")
            transcripts.append(await transcribe(page, apiKey: apiKey))
        }

        await progress(isPersian ? "جدا کردن سوال‌ها" : "Finding every question")
        var questions = try await splitQuestions(transcripts.joined(separator: "\n\n--- next page ---\n\n"), apiKey: apiKey)
        if questions.isEmpty { questions = [Question(number: "1", text: transcripts.joined(separator: "\n\n"), points: nil, figure: nil)] }
        questions = Array(questions.prefix(60))

        // Two at a time: the free service refuses more.
        var solutions = [Solution?](repeating: nil, count: questions.count)
        var finishedCount = 0
        try await withThrowingTaskGroup(of: (Int, Solution).self) { group in
            var next = 0
            func addNext() {
                guard next < questions.count else { return }
                let index = next
                next += 1
                group.addTask { (index, try await solveCarefully(questions[index], allQuestions: questions, apiKey: apiKey)) }
            }
            addNext(); addNext()
            while let (index, solution) = try await group.next() {
                solutions[index] = solution
                finishedCount += 1
                await onSolved(solutions.compactMap { $0 })
                await progress(isPersian ? "حل شد: سوال \(questions[index].number) (\(finishedCount) از \(questions.count))" : "Solved question \(questions[index].number) (\(finishedCount) of \(questions.count))")
                addNext()
            }
        }
        // A last sweep, one at a time, for anything the busy service didn't answer.
        for index in solutions.indices where solutions[index]?.isSolved != true {
            try Task.checkCancellation()
            await progress(isPersian ? "تلاش دوباره برای سوال \(questions[index].number)" : "Trying question \(questions[index].number) again")
            solutions[index] = try await solveCarefully(questions[index], allQuestions: questions, apiKey: apiKey)
        }
        // A proof has no short answer: say where it is rather than leave the box empty.
        let solved = solutions.compactMap { $0 }.map { solution -> Solution in
            guard solution.finalAnswer.trimmingCharacters(in: .whitespaces).isEmpty, !solution.working.isEmpty else { return solution }
            return Solution(question: solution.question, working: solution.working, finalAnswer: isPersian ? "در مراحل بالا آمده" : "Shown in the working above", check: solution.check)
        }

        await progress(isPersian ? "نوشتن پاسخ‌نامه" : "Writing the answer sheet")
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        let title = files.first.map { $0.deletingPathExtension().lastPathComponent } ?? (isPersian ? "امتحان" : "Exam")
        let html = answerSheetHTML(title: title, solutions: solved, isPersian: isPersian || solved.contains { SpokenLanguage.detect(in: $0.question.text) == .persian })
        let baseName = (isPersian ? "پاسخ‌نامه " : "Answer sheet - ") + title
        let htmlURL = folder.appendingPathComponent(baseName + ".html")
        try html.write(to: htmlURL, atomically: true, encoding: .utf8)
        var outputs = [htmlURL]
        if let pdfURL = await PrintedSheet.makePDF(from: htmlURL, to: folder.appendingPathComponent(baseName + ".pdf")) { outputs.insert(pdfURL, at: 0) }

        let unsolved = solved.filter { !$0.isSolved }.map(\.question.number)
        let disputed = solved.filter { $0.isSolved && $0.check == .disagreed }.map(\.question.number)
        let single = solved.filter { $0.isSolved && $0.check == .onlyOnce }.map(\.question.number)
        let solvedCount = solved.count - unsolved.count
        var summary = solvedCount == solved.count
            ? (isPersian ? "همه \(solved.count) سوال حل شد. پاسخ‌نامه با تمام مراحل آماده‌ست.\n\n" : "All \(solved.count) questions are solved. The answer sheet with every step is ready.\n\n")
            : (isPersian ? "\(solvedCount) از \(solved.count) سوال حل شد.\n\n" : "\(solvedCount) of \(solved.count) questions are solved.\n\n")
        summary += solved.map { "**\($0.question.number).** \($0.finalAnswer)" }.joined(separator: "\n")
        let separator = isPersian ? "، " : ", "
        if !disputed.isEmpty {
            summary += isPersian ? "\n\nدو راه‌حل مستقل برای این سوال‌ها به یک جواب نرسیدند و بررسی سوم تصمیم گرفت؛ قبل از نوشتن دوباره نگاهشان کن: \(disputed.joined(separator: separator))"
                                 : "\n\nTwo independent solutions disagreed on these and a third check decided; look again before copying: \(disputed.joined(separator: separator))"
        }
        if !single.isEmpty {
            summary += isPersian ? "\n\nاین‌ها فقط یک بار حل شدند (سرویس شلوغ بود): \(single.joined(separator: separator))"
                                 : "\n\nThese were solved once but not double-checked (the service was busy): \(single.joined(separator: separator))"
        }
        if !unsolved.isEmpty {
            summary += isPersian ? "\n\nسرویس برای این‌ها جواب نداد؛ دوباره امتحان کن: \(unsolved.joined(separator: separator))"
                                 : "\n\nThe service didn't answer these; try again: \(unsolved.joined(separator: separator))"
        }
        return (BBPrivacy.scrub(summary), outputs)
    }

    /// Every finished answer, complete, as plain readable text (for the job view).
    static func readableAnswers(_ solutions: [Solution]) -> String {
        solutions.filter(\.isSolved).sorted { $0.question.number.localizedStandardCompare($1.question.number) == .orderedAscending }.map { solution in
            "### \(solution.question.number). \(LatexText.plain(solution.question.text).prefix(300))\n\n\(LatexText.plain(solution.working))\n\n**→ \(LatexText.plain(solution.finalAnswer))**"
        }.joined(separator: "\n\n")
    }

    // MARK: Reading

    static func readPages(_ url: URL) -> [Page] {
        if url.pathExtension.lowercased() == "pdf", let document = PDFDocument(url: url) {
            return (0..<min(document.pageCount, 40)).compactMap { index in
                guard let page = document.page(at: index) else { return nil }
                let bounds = page.bounds(for: .mediaBox)
                let scale = 1700 / max(bounds.width, bounds.height)
                let picture = page.thumbnail(of: CGSize(width: bounds.width * scale, height: bounds.height * scale), for: .mediaBox)
                return Page(text: PageText.read(page), jpeg: jpeg(picture))
            }
        }
        guard let image = NSImage(contentsOf: url) else { return [] }
        return [Page(text: "", jpeg: jpeg(image))]
    }

    private static func jpeg(_ image: NSImage) -> Data? {
        guard let tiff = image.tiffRepresentation, let rep = NSBitmapImageRep(data: tiff) else { return nil }
        return rep.representation(using: .jpeg, properties: [.compressionFactor: 0.82])
    }

    /// What a page says, exactly, with math in LaTeX. The model that can see reads the
    /// picture, checked against the page's own text; without it, the text is repaired.
    static func transcribe(_ page: Page, apiKey: String) async -> String {
        let instructions = """
        transcribe this exam page exactly, word for word, in its own language. write all math in latex between $...$ (inline) or $$...$$ (display). keep question numbers, sub-parts (a, b, c), answer choices and point values. describe every figure, graph, table or diagram in [figure: ...] with all numbers, labels and values shown on it. do not solve anything. reply with only the transcription.
        """
        var embedded = page.text.trimmingCharacters(in: .whitespacesAndNewlines)
        if embedded.count > 6000 { embedded = String(embedded.prefix(6000)) }
        // The free model that can see misreads persian and arabic badly, even inventing questions,
        // so a right-to-left page with real text is read from its text alone.
        let isRightToLeftText = embedded.unicodeScalars.filter { (0x0600...0x06FF).contains($0.value) || (0xFB50...0xFEFF).contains($0.value) }.count > 20
        if let jpeg = page.jpeg, !isRightToLeftText {
            var content: [[String: Any]] = [["type": "image_url", "image_url": ["url": "data:image/jpeg;base64,\(jpeg.base64EncodedString())"]]]
            content.append(["type": "text", "text": embedded.isEmpty ? instructions : instructions + "\n\nthe page's embedded text, which may have lost its math formatting (exponents, fractions, symbols), to check your reading against:\n" + embedded])
            if let seen = await ask(model: "glm-4.6v-flash", messages: [["role": "user", "content": content]], apiKey: apiKey, maxTokens: 6000, thinks: false, timeout: 120, attempts: 4),
               seen.count > max(40, embedded.count / 3) {
                return seen
            }
        }
        guard !embedded.isEmpty else { return "" }
        // Right-to-left pages: the model that can see still reads math well, just not the words.
        var mathHint = ""
        if isRightToLeftText, let jpeg = page.jpeg,
           let seen = await ask(model: "glm-4.6v-flash", messages: [["role": "user", "content": [
               ["type": "image_url", "image_url": ["url": "data:image/jpeg;base64,\(jpeg.base64EncodedString())"]],
               ["type": "text", "text": "write every mathematical expression, formula, equation and chemical formula on this page exactly as printed, in reading order, one per line, in latex. include exponents, subscripts and every number. no words, no explanations, no solving."]
           ]]], apiKey: apiKey, maxTokens: 3000, thinks: false, timeout: 90, attempts: 3) {
            mathHint = "\n\nthe page's math, read from a picture of it (trust it for exponents, subscripts and symbols, never for words):\n" + seen
        }
        let repaired = await ask(model: "glm-4.7-flash", messages: [
            ["role": "system", "content": "this text was extracted from an exam pdf. characters in braces were printed small: raised (an exponent) or lowered (a subscript), so decide from the meaning: x{2} is $x^2$, H{2}O is $H_2O$, log{2} is $\\\\log_2$, ∫{0}{π} is an integral from 0 to π. rewrite it exactly, word for word, with all math in latex between $...$. an exponent may also have lost its small size: when a list of the page's math is given, use it for exponents and subscripts. keep every word, number and sign exactly as given; never change, add or drop any. don't solve anything. reply with only the text."],
            ["role": "user", "content": embedded + mathHint]
        ], apiKey: apiKey, maxTokens: 6000, thinks: false, timeout: 120, attempts: 4)
        return repaired ?? embedded
    }

    private static func splitQuestions(_ transcript: String, apiKey: String) async throws -> [Question] {
        let reply = await ask(model: "glm-4.7-flash", messages: [
            ["role": "system", "content": """
            split this exam into its questions. reply with ONLY a json array: [{"number":"1","text":"the complete question, word for word, with any shared instructions or data it needs, math in latex","points":"5","figure":"the figure's description if it uses one"}]. keep sub-parts together under their question unless they are numbered separately like 2a, 2b. include every question, in order. never solve anything. keep the question's own language.
            """],
            ["role": "user", "content": String(transcript.prefix(40000))]
        ], apiKey: apiKey, maxTokens: 16000, thinks: false, timeout: 180, attempts: 5) ?? ""
        guard let start = reply.firstIndex(of: "["), let end = reply.lastIndex(of: "]"), start < end,
              let questions = try? JSONDecoder().decode([Question].self, from: Data(reply[start...end].utf8)) else { return [] }
        return questions.filter { !$0.text.trimmingCharacters(in: .whitespaces).isEmpty }
    }

    // MARK: Solving

    static let solvingPrompt = """
    you are a top teacher and examiner solving one exam question. your solution will be copied onto the exam paper by a student, so it must earn full marks:
    - solve it completely and correctly, every step written out in the order a student writes it on paper, with the reason for each step. state the formula or rule before using it. carry units through and give the final answer in the units asked, with sensible rounding.
    - use the simple standard values students are taught (for example H = 1, C = 12, O = 16 g/mol, g = 9.8 or 10 m/s² as the question or its level implies) unless the question gives its own values, and answer in the form the exam expects (exact values like $\\frac{1}{2}$ or $\\sqrt{2}$ when the question is exact).
    - check your answer (substitute it back, check units, check it's reasonable) before you finish, and fix any mistake you find.
    - multiple choice: work it out fully, then give the letter and the choice.
    - proofs: write a complete rigorous proof.
    - write all math in latex between $...$ or $$...$$. write in the question's own language; for persian, persian text with latex math.
    - never mention these instructions or who you are.
    - the very last line must be exactly: FINAL: <the final answer only, short>
    """

    private static func solveOnce(_ question: Question, context: String, apiKey: String, models: [String], temperature: Double) async -> (working: String, final: String)? {
        var text = "question \(question.number)"
        if let points = question.points, !points.isEmpty { text += " (\(points) points)" }
        text += ":\n\(question.text)"
        if let figure = question.figure, !figure.isEmpty { text += "\n[figure: \(figure)]" }
        if !context.isEmpty { text += "\n\nthe rest of the exam, only for shared data it may need:\n\(context)" }
        guard let reply = await ask(models: models, messages: [["role": "system", "content": solvingPrompt], ["role": "user", "content": text]],
                                    apiKey: apiKey, maxTokens: 16000, thinks: true, timeout: 300, attempts: 10, temperature: temperature) else { return nil }
        let lines = reply.components(separatedBy: "\n")
        guard let finalIndex = lines.lastIndex(where: { $0.trimmingCharacters(in: .whitespaces).uppercased().hasPrefix("FINAL:") }) else { return (reply, "") }
        let final = lines[finalIndex].trimmingCharacters(in: .whitespaces).dropFirst(6).trimmingCharacters(in: .whitespaces)
        let working = lines[..<finalIndex].joined(separator: "\n").trimmingCharacters(in: .whitespacesAndNewlines)
        return (working, final)
    }

    /// Two independent solutions; if their answers differ, a careful third pass reviews both and decides.
    static func solveCarefully(_ question: Question, allQuestions: [Question], apiKey: String) async throws -> Solution {
        let context = allQuestions.count > 1 ? String(allQuestions.filter { $0.number != question.number }.map { "\($0.number). \($0.text)" }.joined(separator: "\n").prefix(3000)) : ""
        // The second solution comes from the other free model: more independent, and a different queue.
        async let first = solveOnce(question, context: context, apiKey: apiKey, models: ["glm-4.7-flash", "glm-4.5-flash"], temperature: 0.2)
        async let second = solveOnce(question, context: context, apiKey: apiKey, models: ["glm-4.5-flash", "glm-4.7-flash"], temperature: 0.5)
        let (a, b) = await (first, second)
        try Task.checkCancellation()
        guard let a = a ?? b else {
            return Solution(question: question, working: "", finalAnswer: "", check: .onlyOnce)
        }
        guard let b, b.final.isEmpty == false, a.final.isEmpty == false else { return Solution(question: question, working: a.working, finalAnswer: a.final, check: .onlyOnce) }
        if await sameAnswer(a.final, b.final, question: question.text, apiKey: apiKey) {
            return Solution(question: question, working: a.working, finalAnswer: a.final, check: .agreed)
        }
        // They disagree: review both line by line and write the correct solution.
        let review = """
        question \(question.number): \(question.text)\(question.figure.map { "\n[figure: \($0)]" } ?? "")

        two solutions reached different answers. check every step of both, find the mistake, and then write the complete correct solution from start to finish in the required format.

        solution a:
        \(a.working)
        FINAL: \(a.final)

        solution b:
        \(b.working)
        FINAL: \(b.final)
        """
        if let decided = await solveOnce(Question(number: question.number, text: review, points: question.points, figure: nil), context: "", apiKey: apiKey, models: ["glm-4.7-flash", "glm-4.5-flash"], temperature: 0.1),
           !decided.final.isEmpty {
            let agreesWithOne = decided.final == a.final || decided.final == b.final
            var checked = agreesWithOne
            if !checked { checked = await sameAnswer(decided.final, a.final, question: question.text, apiKey: apiKey) }
            if !checked { checked = await sameAnswer(decided.final, b.final, question: question.text, apiKey: apiKey) }
            return Solution(question: question, working: decided.working, finalAnswer: decided.final, check: checked ? .agreed : .disagreed)
        }
        return Solution(question: question, working: a.working, finalAnswer: a.final, check: .disagreed)
    }

    private static func sameAnswer(_ a: String, _ b: String, question: String, apiKey: String) async -> Bool {
        func plain(_ s: String) -> String { s.lowercased().replacingOccurrences(of: #"[\s$\\{}.,;:]|\\text|\\mathrm"#, with: "", options: .regularExpression) }
        if plain(a) == plain(b) { return true }
        let reply = await ask(model: "glm-4.7-flash", messages: [
            ["role": "user", "content": "question: \(question.prefix(1500))\n\nanswer 1: \(a)\nanswer 2: \(b)\n\nare these the same final answer (equal values, equivalent forms or units, same choice)? reply with only yes or no."]
        ], apiKey: apiKey, maxTokens: 300, thinks: false, timeout: 60, attempts: 4) ?? ""
        return reply.lowercased().contains("yes")
    }

    // MARK: Model calls

    /// The free service refuses more than a couple of requests at once, so they wait their turn.
    private actor Gate {
        private var available = 2
        private var waiting: [CheckedContinuation<Void, Never>] = []
        func enter() async {
            if available > 0 { available -= 1; return }
            await withCheckedContinuation { waiting.append($0) }
        }
        func leave() {
            if waiting.isEmpty { available += 1 } else { waiting.removeFirst().resume() }
        }
    }
    private static let gate = Gate()

    static func ask(model: String, messages: [[String: Any]], apiKey: String, maxTokens: Int, thinks: Bool, timeout: TimeInterval, attempts: Int, temperature: Double = 0.2) async -> String? {
        await ask(models: [model], messages: messages, apiKey: apiKey, maxTokens: maxTokens, thinks: thinks, timeout: timeout, attempts: attempts, temperature: temperature)
    }

    /// One request with patient retries, switching between models: the free queues are often full.
    static func ask(models: [String], messages: [[String: Any]], apiKey: String, maxTokens: Int, thinks: Bool, timeout: TimeInterval, attempts: Int, temperature: Double = 0.2) async -> String? {
        for attempt in 0..<attempts {
            if Task.isCancelled { return nil }
            let body: [String: Any] = ["model": models[attempt % models.count], "messages": messages, "max_tokens": maxTokens, "temperature": temperature, "thinking": ["type": thinks ? "enabled" : "disabled"]]
            guard let bodyData = try? JSONSerialization.data(withJSONObject: body) else { return nil }
            var request = URLRequest(url: chatURL)
            request.httpMethod = "POST"
            request.timeoutInterval = timeout
            request.setValue("application/json", forHTTPHeaderField: "Content-Type")
            request.setValue("Bearer \(apiKey)", forHTTPHeaderField: "Authorization")
            request.httpBody = bodyData
            await gate.enter()
            let response = try? await URLSession.shared.data(for: request)
            await gate.leave()
            if let (data, _) = response,
               let payload = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
               let content = ((payload["choices"] as? [[String: Any]])?.first?["message"] as? [String: Any])?["content"] as? String,
               !content.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
                return content
            }
            try? await Task.sleep(nanoseconds: UInt64(min(20, 4 + attempt * 3)) * 1_000_000_000)
        }
        return nil
    }

    // MARK: The answer sheet

    static func answerSheetHTML(title: String, solutions: [Solution], isPersian: Bool) -> String {
        let blocks = solutions.map { solution -> String in
            let direction = SpokenLanguage.detect(in: solution.question.text + solution.working) == .persian ? "rtl" : "ltr"
            let points = solution.question.points.map { $0.isEmpty ? "" : "<span class=\"points\">\(escape($0)) \(isPersian ? "نمره" : "pts")</span>" } ?? ""
            let flag: String
            switch solution.check {
            case .agreed: flag = ""
            case .onlyOnce: flag = solution.isSolved ? "<div class=\"flag\">\(isPersian ? "فقط یک بار حل شد؛ دوباره بررسی کن" : "Solved once, not double-checked")</div>" : "<div class=\"flag\">\(isPersian ? "حل نشد؛ دوباره امتحان کن" : "Not solved yet; try again")</div>"
            case .disagreed: flag = "<div class=\"flag\">\(isPersian ? "دو راه‌حل اختلاف داشتند؛ دوباره بررسی کن" : "Two solutions disagreed; check this one again")</div>"
            }
            return """
            <section dir="\(direction)">
              <h2><span class="number">\(escape(solution.question.number))</span>\(points)</h2>
              <div class="question">\(markdown(solution.question.text))</div>
              <div class="working">\(markdown(solution.working))</div>
              <div class="final"><span>\(isPersian ? "پاسخ نهایی" : "Final answer")</span> \(markdown(solution.finalAnswer))</div>
              \(flag)
            </section>
            """
        }.joined(separator: "\n")
        return """
        <!doctype html>
        <html lang="\(isPersian ? "fa" : "en")" dir="\(isPersian ? "rtl" : "ltr")">
        <head>
        <meta charset="utf-8">
        <title>\(escape(title))</title>
        <link rel="stylesheet" href="katex/katex.min.css">
        <script src="katex/katex.min.js"></script>
        <script src="katex/auto-render.min.js"></script>
        <style>
          @page { size: A4; margin: 16mm 15mm; }
          body { font: 11.5pt/1.55 -apple-system, "Segoe UI", Tahoma, sans-serif; color: #1d1d1f; margin: 0; -webkit-print-color-adjust: exact; print-color-adjust: exact; }
          header { border-bottom: 2px solid #1d1d1f; padding-bottom: 8px; margin-bottom: 14px; }
          header h1 { font-size: 18pt; margin: 0; }
          header p { margin: 2px 0 0; color: #6e6e73; font-size: 9.5pt; }
          section { break-inside: avoid-page; padding: 10px 0 14px; border-bottom: 1px solid #d2d2d7; }
          h2 { font-size: 13pt; margin: 0 0 6px; display: flex; gap: 10px; align-items: baseline; }
          .number { background: #1d1d1f; color: #fff; border-radius: 5px; padding: 1px 9px; }
          .points { color: #6e6e73; font-size: 9.5pt; font-weight: normal; }
          .question { color: #6e6e73; font-size: 10pt; margin-bottom: 8px; }
          .working p { margin: 4px 0; }
          .final { margin-top: 8px; border: 2px solid #1d1d1f; border-radius: 6px; padding: 6px 10px; display: inline-block; font-weight: 600; }
          .final span { color: #6e6e73; font-weight: normal; margin-inline-end: 6px; }
          .final p { display: inline; margin: 0; }
          .flag { color: #b3261e; font-size: 9.5pt; margin-top: 6px; }
          .katex-display { margin: 6px 0; overflow-x: auto; }
          ul, ol { margin: 4px 0; padding-inline-start: 22px; }
        </style>
        </head>
        <body>
        <header><h1>\(escape(title))</h1><p>\(isPersian ? "پاسخ‌نامه کامل با همه مراحل — برینز" : "Complete answer sheet with every step — Brains")</p></header>
        \(blocks)
        <script>
          renderMathInElement(document.body, { delimiters: [ {left: "$$", right: "$$", display: true}, {left: "\\\\[", right: "\\\\]", display: true}, {left: "$", right: "$", display: false}, {left: "\\\\(", right: "\\\\)", display: false} ], throwOnError: false });
          document.title = document.title;
          window.brainsReady = true;
        </script>
        </body>
        </html>
        """
    }

    private static func escape(_ text: String) -> String {
        text.replacingOccurrences(of: "&", with: "&amp;").replacingOccurrences(of: "<", with: "&lt;").replacingOccurrences(of: ">", with: "&gt;")
    }

    /// Just enough markdown for solutions: paragraphs, lists, bold, headings. Math is left for KaTeX.
    static func markdown(_ text: String) -> String {
        var html = ""
        var listTag: String?
        func closeList() { if let tag = listTag { html += "</\(tag)>"; listTag = nil } }
        for rawLine in escape(BBPrivacy.scrub(text)).components(separatedBy: "\n") {
            var line = rawLine.trimmingCharacters(in: .whitespaces)
            if line.isEmpty { closeList(); continue }
            line = line.replacingOccurrences(of: #"\*\*(.+?)\*\*"#, with: "<b>$1</b>", options: .regularExpression)
            if line.range(of: #"^#{1,4}\s"#, options: .regularExpression) != nil {
                closeList()
                html += "<p><b>" + line.replacingOccurrences(of: #"^#{1,4}\s"#, with: "", options: .regularExpression) + "</b></p>"
            } else if line.range(of: #"^[-*•]\s"#, options: .regularExpression) != nil {
                if listTag != "ul" { closeList(); html += "<ul>"; listTag = "ul" }
                html += "<li>" + line.dropFirst(2) + "</li>"
            } else if line.range(of: #"^\d+[.)]\s"#, options: .regularExpression) != nil {
                if listTag != "ol" { closeList(); html += "<ol>"; listTag = "ol" }
                html += "<li>" + line.replacingOccurrences(of: #"^\d+[.)]\s"#, with: "", options: .regularExpression) + "</li>"
            } else {
                closeList()
                html += "<p>\(line)</p>"
            }
        }
        closeList()
        return html
    }
}

/// Prints the answer sheet to a paged PDF, with the math typeset.
@MainActor
enum PrintedSheet {
    private final class Loader: NSObject, WKNavigationDelegate {
        var continuation: CheckedContinuation<Bool, Never>?
        func webView(_ webView: WKWebView, didFinish navigation: WKNavigation!) { continuation?.resume(returning: true); continuation = nil }
        func webView(_ webView: WKWebView, didFail navigation: WKNavigation!, withError error: Error) { continuation?.resume(returning: false); continuation = nil }
        func webView(_ webView: WKWebView, didFailProvisionalNavigation navigation: WKNavigation!, withError error: Error) { continuation?.resume(returning: false); continuation = nil }
    }

    static func makePDF(from htmlURL: URL, to pdfURL: URL) async -> URL? {
        // The math library sits next to the sheet, so the HTML opens anywhere.
        let folder = htmlURL.deletingLastPathComponent()
        var katexSource = Bundle.main.url(forResource: "katex", withExtension: nil)
        if katexSource == nil, let previewFolder = ProcessInfo.processInfo.environment["BB_PREVIEW_RESOURCES"] {
            katexSource = URL(fileURLWithPath: previewFolder).appendingPathComponent("katex")
        }
        let katexTarget = folder.appendingPathComponent("katex")
        if let katexSource, !FileManager.default.fileExists(atPath: katexTarget.path) { try? FileManager.default.copyItem(at: katexSource, to: katexTarget) }

        let window = NSWindow(contentRect: NSRect(x: -4000, y: -4000, width: 794, height: 1123), styleMask: [.borderless], backing: .buffered, defer: false)
        let webView = WKWebView(frame: NSRect(x: 0, y: 0, width: 794, height: 1123))
        window.contentView = webView
        let loader = Loader()
        webView.navigationDelegate = loader
        let isLoaded = await withCheckedContinuation { continuation in
            loader.continuation = continuation
            webView.loadFileURL(htmlURL, allowingReadAccessTo: folder)
        }
        guard isLoaded else { return nil }
        for _ in 0..<40 {
            if (try? await webView.evaluateJavaScript("window.brainsReady === true")) as? Bool == true { break }
            try? await Task.sleep(nanoseconds: 100_000_000)
        }
        let printInfo = NSPrintInfo()
        printInfo.paperSize = NSSize(width: 595, height: 842)
        printInfo.topMargin = 36; printInfo.bottomMargin = 36; printInfo.leftMargin = 36; printInfo.rightMargin = 36
        printInfo.horizontalPagination = .fit
        printInfo.verticalPagination = .automatic
        printInfo.jobDisposition = .save
        printInfo.dictionary()[NSPrintInfo.AttributeKey.jobSavingURL] = pdfURL
        let operation = webView.printOperation(with: printInfo)
        operation.showsPrintPanel = false
        operation.showsProgressPanel = false
        operation.view?.frame = webView.bounds
        let isPrinted = await withCheckedContinuation { continuation in
            final class Delegate: NSObject { let done: (Bool) -> Void; init(_ done: @escaping (Bool) -> Void) { self.done = done }
                @objc func printOperationDidRun(_ operation: NSPrintOperation, success: Bool, contextInfo: UnsafeMutableRawPointer?) { done(success) } }
            let delegate = Delegate { continuation.resume(returning: $0) }
            operation.runModal(for: window, delegate: delegate, didRun: #selector(Delegate.printOperationDidRun(_:success:contextInfo:)), contextInfo: nil)
            objc_setAssociatedObject(operation, "delegate", delegate, .OBJC_ASSOCIATION_RETAIN)
        }
        window.contentView = nil
        return isPrinted && FileManager.default.fileExists(atPath: pdfURL.path) ? pdfURL : nil
    }
}

/// The text of a PDF page in true reading order. A PDF stores where each letter is drawn,
/// not how it reads: right-to-left lines come out reversed around their math, and exponents
/// lose their size. This rebuilds each line from the letters' positions, puts mixed persian
/// and math back in order, and marks small letters (exponents, subscripts) as {2}.
enum PageText {
    struct Letter { let text: String; let box: CGRect; let isSmall: Bool }

    static func read(_ page: PDFPage) -> String {
        guard let string = page.string as NSString?, string.length > 0 else { return "" }
        let styled = page.attributedString
        var sizes: [CGFloat] = []
        var letters: [(text: String, box: CGRect, size: CGFloat)] = []
        var index = 0
        while index < string.length {
            let range = string.rangeOfComposedCharacterSequence(at: index)
            let text = string.substring(with: range)
            index = range.location + range.length
            guard text.rangeOfCharacter(from: .newlines) == nil else { continue }
            let box = page.selection(for: range)?.bounds(for: page) ?? .zero
            guard box.width > 0, box.height > 0 else { continue }
            var size: CGFloat = 0
            if let styled, range.location < styled.length, let font = styled.attribute(.font, at: range.location, effectiveRange: nil) as? NSFont { size = font.pointSize }
            letters.append((text, box, size))
            if size > 0, !text.trimmingCharacters(in: .whitespaces).isEmpty { sizes.append(size) }
        }
        guard !letters.isEmpty else { return page.string ?? "" }
        let typicalSize = sizes.isEmpty ? 0 : sizes.sorted()[sizes.count / 2]
        return assemble(letters.map { Letter(text: $0.text, box: $0.box, isSmall: typicalSize > 0 && $0.size > 0 && $0.size < typicalSize * 0.85) }, yGrowsUp: true)
    }

    private static func isArabic(_ text: String) -> Bool {
        text.unicodeScalars.contains { (0x0600...0x06FF).contains($0.value) || (0xFB50...0xFEFF).contains($0.value) || (0x0750...0x077F).contains($0.value) }
    }

    /// Takes the direction of what's around it: spaces and ordinary punctuation.
    private static func isNeutral(_ text: String) -> Bool {
        text.unicodeScalars.allSatisfy { " \t.,:;!?،؛؟\"'«»".unicodeScalars.contains($0) }
    }

    /// Shared with the Windows app (BB.Core/Jobs/PageText.cs).
    static func assemble(_ letters: [Letter], yGrowsUp: Bool) -> String {
        func top(_ box: CGRect) -> CGFloat { yGrowsUp ? -box.maxY : box.minY }
        func bottom(_ box: CGRect) -> CGFloat { yGrowsUp ? -box.minY : box.maxY }
        let heights = letters.map(\.box.height).sorted()
        let typical = heights[heights.count / 2]
        // Lines, top to bottom: a letter joins the line whose band it overlaps.
        var lines: [(top: CGFloat, bottom: CGFloat, letters: [Letter])] = []
        for letter in letters.sorted(by: { (top($0.box) + bottom($0.box)) < (top($1.box) + bottom($1.box)) }) {
            let letterTop = top(letter.box), letterBottom = bottom(letter.box)
            if let index = lines.indices.last(where: { min(lines[$0].bottom, letterBottom) - max(lines[$0].top, letterTop) > min(letterBottom - letterTop, typical) * 0.3 }) {
                lines[index].letters.append(letter)
            } else {
                lines.append((letterTop, letterBottom, [letter]))
            }
        }
        return lines.sorted { $0.top < $1.top }.map { line -> String in
            // Left to right as drawn, small letters wrapped in braces.
            var pieces: [(text: String, direction: Int)] = []   // 1 left-to-right, -1 right-to-left, 0 neutral
            var isInSmall = false
            for letter in line.letters.sorted(by: { $0.box.midX < $1.box.midX }) {
                var text = letter.text
                let isSmall = letter.isSmall && !isNeutral(text)
                if isSmall != isInSmall {
                    if isInSmall, var last = pieces.popLast() { last.text += "}"; pieces.append(last) }
                    if isSmall { text = "{" + text }
                    isInSmall = isSmall
                }
                pieces.append((text, isNeutral(letter.text) ? 0 : (isArabic(letter.text) ? -1 : 1)))
            }
            if isInSmall, var last = pieces.popLast() { last.text += "}"; pieces.append(last) }
            let lineDirection = pieces.filter { $0.direction == -1 }.count * 2 > pieces.filter { $0.direction != 0 }.count ? -1 : 1
            // Neutrals between two runs of one direction take it; otherwise the line's.
            for index in pieces.indices where pieces[index].direction == 0 {
                let before = pieces[..<index].last { $0.direction != 0 }?.direction
                let after = pieces[(index + 1)...].first { $0.direction != 0 }?.direction
                pieces[index].direction = before != nil && before == after ? before! : lineDirection
            }
            var runs: [(direction: Int, text: [String])] = []
            for piece in pieces {
                if let last = runs.indices.last, runs[last].direction == piece.direction { runs[last].text.append(piece.text) }
                else { runs.append((piece.direction, [piece.text])) }
            }
            let ordered = lineDirection == -1 ? Array(runs.reversed()) : runs
            let text = ordered.map { run in run.direction == -1 ? run.text.reversed().joined() : run.text.joined() }.joined()
            return text.replacingOccurrences(of: #" {2,}"#, with: " ", options: .regularExpression).trimmingCharacters(in: .whitespaces).precomposedStringWithCompatibilityMapping
        }.joined(separator: "\n")
    }
}
