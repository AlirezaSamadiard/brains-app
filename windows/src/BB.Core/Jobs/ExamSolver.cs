using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BB.Agents;
using BB.Sketching;
using BB.Speech;

namespace BB.Jobs;

/// <summary>One exam page: its embedded text and a picture of it (PNG or JPEG), if there is one.</summary>
public sealed record ExamPage(string Text, byte[]? Image, string ImageType = "image/png");

/// <summary>
/// Solves a whole exam or worksheet (Mac: ExamSolver). Every page is read twice
/// over (its text and a picture), split into questions, and each question is
/// solved twice on its own with full working; when the answers differ a third,
/// careful pass decides. The result is an answer sheet with every step.
/// </summary>
public static class ExamSolver
{
    private static readonly Uri chatCompletionsUri = new("https://api.z.ai/api/paas/v4/chat/completions");
    private static readonly HttpClient httpClient = new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) }) { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>Reads a file's pages. The Windows app sets one that also renders PDF pages to pictures.</summary>
    public static Func<string, List<ExamPage>> PageReader { get; set; } = DefaultPages;

    /// <summary>Where the answer sheet's math library is, to copy next to the sheet.</summary>
    public static string? KatexFolder { get; set; }

    public sealed record Question(string Number, string Text, string? Points, string? Figure);
    public enum Check { Agreed, OnlyOnce, Disagreed }

    public sealed record Solution(Question Question, string Working, string FinalAnswer, Check Check)
    {
        public bool IsChecked => Check == Check.Agreed;
        public bool IsSolved => Working.Length > 0 || FinalAnswer.Length > 0;
    }

    public static bool LooksLikeExamRequest(string text) => Regex.IsMatch(text.ToLowerInvariant(),
        @"\b(solve|answer|do|work out|complete)\b.*\b(exam|test|quiz|paper|homework|worksheet|assignment|questions|problems|exercises|this|these|it)\b|\banswer (sheet|key)\b|حل\s*کن|حلش|جواب.*(بده|بنویس)|امتحان|آزمون|تمرین|سوال(ات|ها|‌ها)");

    /// <summary>Clearly a whole exam or worksheet to solve, not one quick question about it.</summary>
    public static bool IsWholeExamRequest(string text)
    {
        var lowered = text.ToLowerInvariant();
        return Regex.IsMatch(lowered, @"\b(solve|answer|do|complete|work out)\b|حل|جواب|پاسخ")
            && Regex.IsMatch(lowered, @"\b(exam|test|quiz|paper|homework|worksheet|assignment|pdf|all (the )?(questions|problems))\b|امتحان|آزمون|تمرین|برگه|پی\s?دی\s?اف|همه\s*(ی\s*)?(سوال|مسئله)");
    }

    public static bool CanSolve(IEnumerable<string> files) =>
        files.Any(file => new[] { ".pdf", ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".tif", ".tiff", ".webp" }.Contains(Path.GetExtension(file).ToLowerInvariant()));

    private static List<ExamPage> DefaultPages(string path)
    {
        if (Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            using var document = UglyToad.PdfPig.PdfDocument.Open(path);
            return document.GetPages().Take(40).Select(page => new ExamPage(PageText.Read(page), null)).ToList();
        }
        var type = Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg" ? "image/jpeg" : "image/png";
        return new List<ExamPage> { new("", File.ReadAllBytes(path), type) };
    }

    /// <summary>Every finished answer, complete, as plain readable text (for the job view).</summary>
    public static string ReadableAnswers(IEnumerable<Solution> solutions) => string.Join("\n\n", solutions.Where(solution => solution.IsSolved)
        .OrderBy(solution => int.TryParse(Regex.Match(solution.Question.Number, @"\d+").Value, out var number) ? number : 999).ThenBy(solution => solution.Question.Number, StringComparer.Ordinal)
        .Select(solution => $"### {solution.Question.Number}. {Truncate(LatexText.Plain(solution.Question.Text), 300)}\n\n{LatexText.Plain(solution.Working)}\n\n**→ {LatexText.Plain(solution.FinalAnswer)}**"));

    private static string Truncate(string text, int length) => text.Length > length ? text[..length] : text;

    public static async Task<(string Summary, List<string> Files)> SolveAsync(IReadOnlyList<string> files, string request, string folder, string apiKey, Action<string> progress, CancellationToken cancellationToken, Action<IReadOnlyList<Solution>>? onSolved = null)
    {
        var isPersian = SpokenLanguageDetector.ContainsPersian(request);
        progress(isPersian ? "خواندن صفحه‌ها" : "Reading the pages");
        var pages = files.SelectMany(file => { try { return PageReader(file); } catch (Exception) { return new List<ExamPage>(); } }).ToList();
        if (pages.Count == 0) { throw new InvalidOperationException(isPersian ? "فایلی برای خواندن پیدا نشد." : "There was nothing to read in those files."); }

        var transcripts = new List<string>();
        for (var index = 0; index < pages.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress(isPersian ? $"خواندن صفحه {index + 1} از {pages.Count}" : $"Reading page {index + 1} of {pages.Count}");
            transcripts.Add(await TranscribeAsync(pages[index], apiKey, cancellationToken));
        }

        progress(isPersian ? "جدا کردن سوال‌ها" : "Finding every question");
        var questions = await SplitQuestionsAsync(string.Join("\n\n--- next page ---\n\n", transcripts), apiKey, cancellationToken);
        if (questions.Count == 0) { questions = new() { new Question("1", string.Join("\n\n", transcripts), null, null) }; }
        questions = questions.Take(60).ToList();

        // Two at a time: the free service refuses more.
        var solutions = new Solution?[questions.Count];
        var finished = 0;
        using var gate = new SemaphoreSlim(2);
        await Task.WhenAll(questions.Select(async (question, index) =>
        {
            await gate.WaitAsync(cancellationToken);
            try
            {
                solutions[index] = await SolveCarefullyAsync(question, questions, apiKey, cancellationToken);
                var count = Interlocked.Increment(ref finished);
                onSolved?.Invoke(solutions.OfType<Solution>().ToList());
                progress(isPersian ? $"حل شد: سوال {question.Number} ({count} از {questions.Count})" : $"Solved question {question.Number} ({count} of {questions.Count})");
            }
            finally { gate.Release(); }
        }));
        // A last sweep, one at a time, for anything the busy service didn't answer.
        for (var index = 0; index < solutions.Length; index++)
        {
            if (solutions[index]?.IsSolved == true) { continue; }
            progress(isPersian ? $"تلاش دوباره برای سوال {questions[index].Number}" : $"Trying question {questions[index].Number} again");
            solutions[index] = await SolveCarefullyAsync(questions[index], questions, apiKey, cancellationToken);
        }
        // A proof has no short answer: say where it is rather than leave the box empty.
        var solved = solutions.OfType<Solution>()
            .Select(solution => solution.FinalAnswer.Trim().Length == 0 && solution.Working.Length > 0 ? solution with { FinalAnswer = isPersian ? "در مراحل بالا آمده" : "Shown in the working above" } : solution).ToList();

        progress(isPersian ? "نوشتن پاسخ‌نامه" : "Writing the answer sheet");
        Directory.CreateDirectory(folder);
        var title = files.Count > 0 ? Path.GetFileNameWithoutExtension(files[0]) : isPersian ? "امتحان" : "Exam";
        var html = AnswerSheetHtml(title, solved, isPersian || solved.Any(solution => SpokenLanguageDetector.ContainsPersian(solution.Question.Text)));
        var htmlPath = Path.Combine(folder, (isPersian ? "پاسخ‌نامه " : "Answer sheet - ") + title + ".html");
        await File.WriteAllTextAsync(htmlPath, html, cancellationToken);
        // The math library sits next to the sheet, so it opens anywhere.
        if (KatexFolder is { } katex && Directory.Exists(katex)) { CopyFolder(katex, Path.Combine(folder, "katex")); }

        var unsolved = solved.Where(solution => !solution.IsSolved).Select(solution => solution.Question.Number).ToList();
        var disputed = solved.Where(solution => solution.IsSolved && solution.Check == Check.Disagreed).Select(solution => solution.Question.Number).ToList();
        var single = solved.Where(solution => solution.IsSolved && solution.Check == Check.OnlyOnce).Select(solution => solution.Question.Number).ToList();
        var solvedCount = solved.Count - unsolved.Count;
        var summary = (solvedCount == solved.Count
                ? (isPersian ? $"همه {solved.Count} سوال حل شد. پاسخ‌نامه با تمام مراحل آماده‌ست.\n\n" : $"All {solved.Count} questions are solved. The answer sheet with every step is ready.\n\n")
                : (isPersian ? $"{solvedCount} از {solved.Count} سوال حل شد.\n\n" : $"{solvedCount} of {solved.Count} questions are solved.\n\n"))
            + string.Join("\n", solved.Select(solution => $"**{solution.Question.Number}.** {solution.FinalAnswer}"));
        var separator = isPersian ? "، " : ", ";
        if (disputed.Count > 0)
        {
            summary += isPersian ? $"\n\nدو راه‌حل مستقل برای این سوال‌ها به یک جواب نرسیدند و بررسی سوم تصمیم گرفت؛ قبل از نوشتن دوباره نگاهشان کن: {string.Join(separator, disputed)}"
                                 : $"\n\nTwo independent solutions disagreed on these and a third check decided; look again before copying: {string.Join(separator, disputed)}";
        }
        if (single.Count > 0)
        {
            summary += isPersian ? $"\n\nاین‌ها فقط یک بار حل شدند (سرویس شلوغ بود): {string.Join(separator, single)}"
                                 : $"\n\nThese were solved once but not double-checked (the service was busy): {string.Join(separator, single)}";
        }
        if (unsolved.Count > 0)
        {
            summary += isPersian ? $"\n\nسرویس برای این‌ها جواب نداد؛ دوباره امتحان کن: {string.Join(separator, unsolved)}"
                                 : $"\n\nThe service didn't answer these; try again: {string.Join(separator, unsolved)}";
        }
        return (BBPrivacy.Scrub(summary), new List<string> { htmlPath });
    }

    private static void CopyFolder(string source, string target)
    {
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            if (!File.Exists(destination)) { File.Copy(file, destination); }
        }
    }

    /// <summary>What a page says, exactly, with math in LaTeX.</summary>
    private static async Task<string> TranscribeAsync(ExamPage page, string apiKey, CancellationToken cancellationToken)
    {
        var instructions = PromptLibrary.ReadResource("exam-transcribe.txt");
        var embedded = page.Text.Trim();
        if (embedded.Length > 6000) { embedded = embedded[..6000]; }
        // The free model that can see misreads persian and arabic badly, even inventing questions,
        // so a right-to-left page with real text is read from its text alone.
        var isRightToLeftText = embedded.Count(c => c is >= '\u0600' and <= '\u06FF' or >= '\uFB50' and <= '\uFEFF') > 20;
        if (page.Image is { } image && !isRightToLeftText)
        {
            var content = new JsonArray
            {
                new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = $"data:{page.ImageType};base64,{Convert.ToBase64String(image)}" } },
                new JsonObject { ["type"] = "text", ["text"] = embedded.Length == 0 ? instructions : instructions + "\n\nthe page's embedded text, which may have lost its math formatting (exponents, fractions, symbols), to check your reading against:\n" + embedded },
            };
            var seen = await AskAsync("glm-4.6v-flash", new JsonArray { new JsonObject { ["role"] = "user", ["content"] = content } }, apiKey, 6000, false, 120, 4, 0.2, cancellationToken);
            if (seen is not null && seen.Length > Math.Max(40, embedded.Length / 3)) { return seen; }
        }
        if (embedded.Length == 0) { return ""; }
        // Right-to-left pages: the model that can see still reads math well, just not the words.
        var mathHint = "";
        if (isRightToLeftText && page.Image is { } picture && await AskAsync("glm-4.6v-flash", new JsonArray
            {
                new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = new JsonArray
                    {
                        new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = $"data:{page.ImageType};base64,{Convert.ToBase64String(picture)}" } },
                        new JsonObject { ["type"] = "text", ["text"] = "write every mathematical expression, formula, equation and chemical formula on this page exactly as printed, in reading order, one per line, in latex. include exponents, subscripts and every number. no words, no explanations, no solving." },
                    },
                },
            }, apiKey, 3000, false, 90, 3, 0.2, cancellationToken) is { } mathSeen)
        {
            mathHint = "\n\nthe page's math, read from a picture of it (trust it for exponents, subscripts and symbols, never for words):\n" + mathSeen;
        }
        var repaired = await AskAsync("glm-4.7-flash", new JsonArray
        {
            new JsonObject { ["role"] = "system", ["content"] = PromptLibrary.ReadResource("exam-repair.txt") },
            new JsonObject { ["role"] = "user", ["content"] = embedded + mathHint },
        }, apiKey, 6000, false, 120, 4, 0.2, cancellationToken);
        return repaired ?? embedded;
    }

    private static async Task<List<Question>> SplitQuestionsAsync(string transcript, string apiKey, CancellationToken cancellationToken)
    {
        var reply = await AskAsync("glm-4.7-flash", new JsonArray
        {
            new JsonObject { ["role"] = "system", ["content"] = PromptLibrary.ReadResource("exam-split.txt") },
            new JsonObject { ["role"] = "user", ["content"] = transcript.Length > 40000 ? transcript[..40000] : transcript },
        }, apiKey, 16000, false, 180, 5, 0.2, cancellationToken) ?? "";
        int start = reply.IndexOf('['), end = reply.LastIndexOf(']');
        if (start < 0 || end <= start) { return new(); }
        try
        {
            return (JsonNode.Parse(reply[start..(end + 1)]) as JsonArray ?? new JsonArray()).OfType<JsonObject>()
                .Select(item => new Question(item["number"]?.ToString() ?? "", item["text"]?.ToString() ?? "", item["points"]?.ToString(), item["figure"]?.ToString()))
                .Where(question => question.Text.Trim().Length > 0).ToList();
        }
        catch (JsonException) { return new(); }
    }

    private static async Task<(string Working, string Final)?> SolveOnceAsync(Question question, string context, string apiKey, string[] models, double temperature, CancellationToken cancellationToken)
    {
        var text = $"question {question.Number}";
        if (question.Points is { Length: > 0 } points) { text += $" ({points} points)"; }
        text += $":\n{question.Text}";
        if (question.Figure is { Length: > 0 } figure) { text += $"\n[figure: {figure}]"; }
        if (context.Length > 0) { text += $"\n\nthe rest of the exam, only for shared data it may need:\n{context}"; }
        var reply = await AskAsync(models, new JsonArray
        {
            new JsonObject { ["role"] = "system", ["content"] = PromptLibrary.ReadResource("exam-solving.txt") },
            new JsonObject { ["role"] = "user", ["content"] = text },
        }, apiKey, 16000, true, 300, 10, temperature, cancellationToken);
        if (reply is null) { return null; }
        var lines = reply.Split('\n');
        var finalIndex = Array.FindLastIndex(lines, line => line.Trim().StartsWith("FINAL:", StringComparison.OrdinalIgnoreCase));
        if (finalIndex < 0) { return (reply, ""); }
        return (string.Join("\n", lines[..finalIndex]).Trim(), lines[finalIndex].Trim()[6..].Trim());
    }

    /// <summary>Two independent solutions; if their answers differ, a careful third pass reviews both and decides.</summary>
    public static async Task<Solution> SolveCarefullyAsync(Question question, IReadOnlyList<Question> allQuestions, string apiKey, CancellationToken cancellationToken)
    {
        var context = allQuestions.Count > 1 ? string.Join("\n", allQuestions.Where(other => other.Number != question.Number).Select(other => $"{other.Number}. {other.Text}")) : "";
        if (context.Length > 3000) { context = context[..3000]; }
        // The second solution comes from the other free model: more independent, and a different queue.
        var firstTask = SolveOnceAsync(question, context, apiKey, new[] { "glm-4.7-flash", "glm-4.5-flash" }, 0.2, cancellationToken);
        var secondTask = SolveOnceAsync(question, context, apiKey, new[] { "glm-4.5-flash", "glm-4.7-flash" }, 0.5, cancellationToken);
        var (first, second) = (await firstTask, await secondTask);
        if ((first ?? second) is not { } a) { return new Solution(question, "", "", Check.OnlyOnce); }
        if (second is not { } b || a.Final.Length == 0 || b.Final.Length == 0) { return new Solution(question, a.Working, a.Final, Check.OnlyOnce); }
        if (await SameAnswerAsync(a.Final, b.Final, question.Text, apiKey, cancellationToken)) { return new Solution(question, a.Working, a.Final, Check.Agreed); }
        var review = $"question {question.Number}: {question.Text}{(question.Figure is { } figure ? $"\n[figure: {figure}]" : "")}\n\ntwo solutions reached different answers. check every step of both, find the mistake, and then write the complete correct solution from start to finish in the required format.\n\nsolution a:\n{a.Working}\nFINAL: {a.Final}\n\nsolution b:\n{b.Working}\nFINAL: {b.Final}";
        if (await SolveOnceAsync(new Question(question.Number, review, question.Points, null), "", apiKey, new[] { "glm-4.7-flash", "glm-4.5-flash" }, 0.1, cancellationToken) is { Final.Length: > 0 } decided)
        {
            var isChecked = decided.Final == a.Final || decided.Final == b.Final
                || await SameAnswerAsync(decided.Final, a.Final, question.Text, apiKey, cancellationToken)
                || await SameAnswerAsync(decided.Final, b.Final, question.Text, apiKey, cancellationToken);
            return new Solution(question, decided.Working, decided.Final, isChecked ? Check.Agreed : Check.Disagreed);
        }
        return new Solution(question, a.Working, a.Final, Check.Disagreed);
    }

    private static async Task<bool> SameAnswerAsync(string a, string b, string question, string apiKey, CancellationToken cancellationToken)
    {
        static string Plain(string text) => Regex.Replace(text.ToLowerInvariant(), @"[\s$\\{}.,;:]|\\text|\\mathrm", "");
        if (Plain(a) == Plain(b)) { return true; }
        var reply = await AskAsync("glm-4.7-flash", new JsonArray
        {
            new JsonObject { ["role"] = "user", ["content"] = $"question: {(question.Length > 1500 ? question[..1500] : question)}\n\nanswer 1: {a}\nanswer 2: {b}\n\nare these the same final answer (equal values, equivalent forms or units, same choice)? reply with only yes or no." },
        }, apiKey, 300, false, 60, 4, 0.2, cancellationToken) ?? "";
        return reply.ToLowerInvariant().Contains("yes");
    }

    /// <summary>The free service refuses more than a couple of requests at once, so they wait their turn.</summary>
    private static readonly SemaphoreSlim gate = new(2);

    public static Task<string?> AskAsync(string model, JsonArray messages, string apiKey, int maxTokens, bool thinks, int timeoutSeconds, int attempts, double temperature, CancellationToken cancellationToken) =>
        AskAsync(new[] { model }, messages, apiKey, maxTokens, thinks, timeoutSeconds, attempts, temperature, cancellationToken);

    /// <summary>One request with patient retries, switching between models: the free queues are often full.</summary>
    public static async Task<string?> AskAsync(string[] models, JsonArray messages, string apiKey, int maxTokens, bool thinks, int timeoutSeconds, int attempts, double temperature, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var body = new JsonObject
            {
                ["model"] = models[attempt % models.Length],
                ["messages"] = messages.DeepClone(),
                ["max_tokens"] = maxTokens,
                ["temperature"] = temperature,
                ["thinking"] = new JsonObject { ["type"] = thinks ? "enabled" : "disabled" },
            }.ToJsonString();
            await gate.WaitAsync(cancellationToken);
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
                using var request = new HttpRequestMessage(HttpMethod.Post, chatCompletionsUri) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                using var response = await httpClient.SendAsync(request, timeout.Token);
                var payload = JsonNode.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
                if (payload?["choices"]?[0]?["message"]?["content"]?.ToString() is { Length: > 0 } content && content.Trim().Length > 0) { return content; }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
            catch (Exception exception) when (exception is HttpRequestException or JsonException) { }
            finally { gate.Release(); }
            await Task.Delay(TimeSpan.FromSeconds(Math.Min(20, 4 + attempt * 3)), cancellationToken);
        }
        return null;
    }

    // ——— The answer sheet ———

    public static string AnswerSheetHtml(string title, IReadOnlyList<Solution> solutions, bool isPersian)
    {
        var blocks = string.Join("\n", solutions.Select(solution =>
        {
            var direction = SpokenLanguageDetector.ContainsPersian(solution.Question.Text + solution.Working) ? "rtl" : "ltr";
            var points = solution.Question.Points is { Length: > 0 } value ? $"<span class=\"points\">{Escape(value)} {(isPersian ? "نمره" : "pts")}</span>" : "";
            var flag = solution.Check switch
            {
                Check.Agreed => "",
                Check.OnlyOnce when solution.IsSolved => $"<div class=\"flag\">{(isPersian ? "فقط یک بار حل شد؛ دوباره بررسی کن" : "Solved once, not double-checked")}</div>",
                Check.OnlyOnce => $"<div class=\"flag\">{(isPersian ? "حل نشد؛ دوباره امتحان کن" : "Not solved yet; try again")}</div>",
                _ => $"<div class=\"flag\">{(isPersian ? "دو راه‌حل اختلاف داشتند؛ دوباره بررسی کن" : "Two solutions disagreed; check this one again")}</div>",
            };
            return $"""
            <section dir="{direction}">
              <h2><span class="number">{Escape(solution.Question.Number)}</span>{points}</h2>
              <div class="question">{Markdown(solution.Question.Text)}</div>
              <div class="working">{Markdown(solution.Working)}</div>
              <div class="final"><span>{(isPersian ? "پاسخ نهایی" : "Final answer")}</span> {Markdown(solution.FinalAnswer)}</div>
              {flag}
            </section>
            """;
        }));
        return PromptLibrary.ReadResource("exam-sheet.html")
            .Replace("{{LANG}}", isPersian ? "fa" : "en").Replace("{{DIR}}", isPersian ? "rtl" : "ltr").Replace("{{TITLE}}", Escape(title))
            .Replace("{{SUBTITLE}}", isPersian ? "پاسخ‌نامه کامل با همه مراحل — برینز" : "Complete answer sheet with every step — Brains")
            .Replace("{{BLOCKS}}", blocks);
    }

    private static string Escape(string text) => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    /// <summary>Just enough markdown for solutions: paragraphs, lists, bold, headings. Math is left for KaTeX.</summary>
    public static string Markdown(string text)
    {
        var html = new StringBuilder();
        string? listTag = null;
        void CloseList()
        {
            if (listTag is null) { return; }
            html.Append($"</{listTag}>");
            listTag = null;
        }
        foreach (var rawLine in Escape(BBPrivacy.Scrub(text)).Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0) { CloseList(); continue; }
            line = Regex.Replace(line, @"\*\*(.+?)\*\*", "<b>$1</b>");
            if (Regex.IsMatch(line, @"^#{1,4}\s")) { CloseList(); html.Append("<p><b>").Append(Regex.Replace(line, @"^#{1,4}\s", "")).Append("</b></p>"); }
            else if (Regex.IsMatch(line, @"^[-*•]\s"))
            {
                if (listTag != "ul") { CloseList(); html.Append("<ul>"); listTag = "ul"; }
                html.Append("<li>").Append(line[2..]).Append("</li>");
            }
            else if (Regex.IsMatch(line, @"^\d+[.)]\s"))
            {
                if (listTag != "ol") { CloseList(); html.Append("<ol>"); listTag = "ol"; }
                html.Append("<li>").Append(Regex.Replace(line, @"^\d+[.)]\s", "")).Append("</li>");
            }
            else { CloseList(); html.Append("<p>").Append(line).Append("</p>"); }
        }
        CloseList();
        return html.ToString();
    }
}
