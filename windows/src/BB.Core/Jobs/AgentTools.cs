using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BB.Speech;

namespace BB.Jobs;

/// <param name="UserText">The user's own words (request + follow-ups): paths they typed may be used.</param>
public sealed record AgentToolContext(Guid JobId, string JobFolder, IReadOnlyList<string> AttachedFiles, string UserText = "");

/// <summary>
/// The tools a BB job can use (Mac: BBAgentTools). Every one is free and needs
/// no account or key: DuckDuckGo search (Wikipedia as backup), reading web
/// pages, Wikipedia, Open-Meteo weather, a calculator, files inside the job's
/// folder in Documents\BB Jobs, memory, routines and opening links.
/// The hands-on tools (code, media, documents, charts, finding and opening
/// files) live in AgentPower.
/// BB never moves the mouse, types into other apps or signs in anywhere.
/// </summary>
public static class AgentTools
{
    private const int MaximumToolResultCharacterCount = 9000;

    /// <summary>Opens a web link in the default browser (set by the Windows app).</summary>
    public static Action<string>? OpenLinkHandler { get; set; }

    private static readonly HttpClient httpClient = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        })
        { Timeout = TimeSpan.FromSeconds(12) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0 Safari/537.36");
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en-US,en;q=0.9,fa;q=0.8");
        return client;
    }

    // MARK: Definitions (identical to the Mac)

    public static JsonArray Definitions()
    {
        static JsonObject Function(string name, string description, JsonObject properties, params string[] required) => new()
        {
            ["type"] = "function",
            ["function"] = new JsonObject
            {
                ["name"] = name,
                ["description"] = description,
                ["parameters"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = properties,
                    ["required"] = new JsonArray(required.Select(item => (JsonNode?)JsonValue.Create(item)).ToArray()),
                },
            },
        };
        static JsonObject Text(string? description = null) => description is null
            ? new JsonObject { ["type"] = "string" }
            : new JsonObject { ["type"] = "string", ["description"] = description };

        var definitions = new JsonArray
        {
            Function("web_search", "Search the web. Returns titles, links and snippets, plus the main text of the top 3 pages, so you usually don't need read_webpage. Use short, specific queries; call it several times at once for different angles.",
                new JsonObject { ["query"] = Text("What to search for") }, "query"),
            Function("read_webpage", "Read the main text of a web page (from a search result or a link the user gave).",
                new JsonObject { ["url"] = Text("Full http(s) link") }, "url"),
            Function("wikipedia", "Get the summary of a Wikipedia article. Good for facts about people, places, history and science.",
                new JsonObject { ["topic"] = Text(), ["language"] = Text("Wikipedia language code, e.g. en or fa") }, "topic"),
            Function("weather", "Current weather and the next 3 days' forecast for a city.",
                new JsonObject { ["city"] = Text() }, "city"),
            Function("calculate", "Evaluate a math expression, e.g. (1250*0.18)+40 or sqrt(2).",
                new JsonObject { ["expression"] = Text() }, "expression"),
            Function("write_file", "Save a file for the user (report, notes, table, email draft, code). Use .md for documents, .csv for tables, .html for pages, .txt for plain text. Writing the same name again replaces it.",
                new JsonObject { ["filename"] = Text("Short file name with extension, e.g. trip-plan.md"), ["content"] = Text() }, "filename", "content"),
            Function("read_file", "Read a file the user attached to this job, or one this job saved. Text, Markdown, CSV, JSON, code and PDF files work.",
                new JsonObject { ["filename"] = Text() }, "filename"),
            Function("list_files", "List the files attached to this job and the ones it saved.", new JsonObject()),
            Function("remember", "Save a lasting fact about the user to Brains' memory (name, work, preferences, projects). Never secrets.",
                new JsonObject { ["fact"] = Text() }, "fact"),
            Function("create_routine", "Schedule a job that repeats, e.g. a morning news brief. Brains runs it at that time while the PC is on.",
                new JsonObject
                {
                    ["title"] = Text(),
                    ["instructions"] = Text("What Brains should do each time"),
                    ["time"] = Text("24-hour local time, HH:mm"),
                    ["weekdays"] = Text("Optional: comma-separated days like mon,tue,fri. Empty means every day."),
                }, "title", "instructions", "time"),
            Function("open_link", "Open a web link in the user's browser so they can see it.",
                new JsonObject { ["url"] = Text() }, "url"),
        };
        // The hands-on tools (code, media, documents, charts, files) — AgentPower.
        foreach (var definition in AgentPower.Definitions()) { definitions.Add(definition); }
        return definitions;
    }

    public static string DescribeCall(string name, JsonObject arguments)
    {
        string Argument(string key) => arguments[key]?.ToString() ?? "";
        static string Host(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : url;
        return name switch
        {
            "web_search" => $"Searching the web for “{Argument("query")}”",
            "read_webpage" => $"Reading {Host(Argument("url"))}",
            "wikipedia" => $"Looking up “{Argument("topic")}” on Wikipedia",
            "weather" => $"Checking the weather in {Argument("city")}",
            "calculate" => $"Calculating {Argument("expression")}",
            "write_file" => $"Saving {Argument("filename")}",
            "read_file" => $"Reading {Argument("filename")}",
            "list_files" => "Looking at the job's files",
            "remember" => $"Remembering: {Argument("fact")}",
            "create_routine" => $"Setting up the routine “{Argument("title")}”",
            "open_link" => $"Opening {Host(Argument("url"))}",
            _ => AgentPower.Describe(name, arguments) ?? $"Using {name}",
        };
    }

    public static async Task<string> RunAsync(string name, JsonObject arguments, AgentToolContext context, CancellationToken cancellationToken)
    {
        string Argument(string key) => (arguments[key]?.ToString() ?? "").Trim();
        string output;
        try
        {
            output = name switch
            {
                "web_search" => await WebSearchAsync(Argument("query"), cancellationToken),
                "read_webpage" => await ReadWebpageAsync(Argument("url"), cancellationToken),
                "wikipedia" => await WikipediaAsync(Argument("topic"), Argument("language"), cancellationToken),
                "weather" => await WeatherAsync(Argument("city"), cancellationToken),
                "calculate" => Calculate(Argument("expression")),
                "write_file" => WriteFile(Argument("filename"), arguments["content"]?.ToString() ?? "", context),
                "read_file" => ReadFile(Argument("filename"), context),
                "list_files" => ListFiles(context),
                "remember" => Memory.Remember(Argument("fact")) ? "Saved to memory." : "Already known (or memory is off).",
                "create_routine" => CreateRoutine(arguments),
                "open_link" => OpenLink(Argument("url")),
                _ when AgentPower.Names.Contains(name) => await AgentPower.RunAsync(name, arguments, context, cancellationToken),
                _ => $"Unknown tool {name}.",
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            output = "Error: " + exception.Message;
        }
        return output.Length > MaximumToolResultCharacterCount ? output[..MaximumToolResultCharacterCount] + "\n…(cut)" : output;
    }

    // MARK: Web

    public static async Task<string> WebSearchAsync(string query, CancellationToken cancellationToken)
    {
        if (query.Length == 0) { return "Empty query."; }
        try
        {
            var html = await httpClient.GetStringAsync("https://html.duckduckgo.com/html/?q=" + Uri.EscapeDataString(query), cancellationToken);
            var results = ParseDuckDuckGoResults(html);
            if (results.Count > 0)
            {
                var resultList = string.Join("\n", results.Take(8).Select((result, index) => $"{index + 1}. {result.Title}\n   {result.Url}\n   {result.Snippet}"));
                // Read the top pages right away (in parallel) so the model doesn't need another round trip per page.
                var excerpts = await TopPageExcerptsAsync(results.Take(3).Select(result => result.Url).ToList(), cancellationToken);
                return excerpts.Length == 0 ? resultList : resultList + "\n\n" + excerpts;
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Fall back to Wikipedia below.
        }
        var json = await httpClient.GetStringAsync($"https://en.wikipedia.org/w/api.php?action=query&list=search&format=json&srlimit=6&srsearch={Uri.EscapeDataString(query)}", cancellationToken);
        var searchResults = JsonNode.Parse(json)?["query"]?["search"]?.AsArray();
        if (searchResults is null || searchResults.Count == 0) { return "No results. Try different words."; }
        return "Web search was unavailable, Wikipedia results:\n" + string.Join("\n", searchResults.Select((result, index) =>
        {
            var title = result?["title"]?.ToString() ?? "";
            return $"{index + 1}. {title}\n   https://en.wikipedia.org/wiki/{title.Replace(' ', '_')}\n   {StripHtml(result?["snippet"]?.ToString() ?? "")}";
        }));
    }

    private sealed record SearchResult(string Title, string Url, string Snippet);

    private const int ExcerptCharacterCount = 1500;

    /// <summary>The main text of the top pages; a slow site (over 6 s) is skipped, not waited on.</summary>
    private static async Task<string> TopPageExcerptsAsync(IReadOnlyList<string> urls, CancellationToken cancellationToken)
    {
        var excerpts = await Task.WhenAll(urls.Select(async (url, index) =>
        {
            try
            {
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.AbsolutePath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) { return null; }
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(6));
                using var response = await httpClient.GetAsync(uri, timeout.Token);
                if ((int)response.StatusCode >= 400) { return null; }
                var html = await response.Content.ReadAsStringAsync(timeout.Token);
                var mainHtml = FirstMatch(html, "<article[^>]*>(.*?)</article>") ?? FirstMatch(html, "<main[^>]*>(.*?)</main>") ?? html;
                var text = ReadableTextFromHtml(mainHtml);
                if (text.Length <= 200) { return null; }
                return $"— page {index + 1} ({uri.Host}):\n" + (text.Length > ExcerptCharacterCount ? text[..ExcerptCharacterCount] : text);
            }
            catch (Exception)
            {
                return null;
            }
        }));
        var found = excerpts.OfType<string>().ToList();
        return found.Count == 0 ? "" : "main text of the top pages:\n" + string.Join("\n\n", found);
    }

    private static readonly Regex resultLinkPattern = new("<a[^>]*class=\"result__a\"[^>]*href=\"([^\"]+)\"[^>]*>(.*?)</a>", RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex resultSnippetPattern = new("<a[^>]*class=\"result__snippet\"[^>]*>(.*?)</a>", RegexOptions.Singleline | RegexOptions.Compiled);

    private static List<SearchResult> ParseDuckDuckGoResults(string html)
    {
        var links = resultLinkPattern.Matches(html);
        var snippets = resultSnippetPattern.Matches(html);
        var results = new List<SearchResult>();
        for (var index = 0; index < links.Count; index++)
        {
            var href = WebUtility.HtmlDecode(links[index].Groups[1].Value);
            if (href.StartsWith("//", StringComparison.Ordinal)) { href = "https:" + href; }
            // DuckDuckGo wraps links as /l/?uddg=<real url>.
            var wrapped = Regex.Match(href, @"[?&]uddg=([^&]+)");
            if (wrapped.Success) { href = Uri.UnescapeDataString(wrapped.Groups[1].Value); }
            if (href.Contains("duckduckgo.com/y.js", StringComparison.Ordinal)) { continue; } // ads
            var snippet = index < snippets.Count ? StripHtml(snippets[index].Groups[1].Value) : "";
            results.Add(new SearchResult(StripHtml(links[index].Groups[2].Value), href, snippet));
        }
        return results;
    }

    public static async Task<string> ReadWebpageAsync(string url, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != "https" && uri.Scheme != "http"))
        {
            return "That isn't a web link.";
        }
        using var response = await httpClient.GetAsync(uri, cancellationToken);
        if ((int)response.StatusCode >= 400) { return $"The site answered with error {(int)response.StatusCode}."; }
        var contentType = response.Content.Headers.ContentType?.MediaType ?? "";
        var data = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        if (contentType.Contains("pdf", StringComparison.OrdinalIgnoreCase) || uri.AbsolutePath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            var pdfText = DocumentReader.PdfText(data);
            return pdfText is null ? "Couldn't read that PDF." : "PDF text:\n" + pdfText;
        }
        var html = Encoding.UTF8.GetString(data);
        var pageTitle = StripHtml(FirstMatch(html, "<title[^>]*>(.*?)</title>") ?? "");
        // Prefer the article/main element when the page has one.
        var mainHtml = FirstMatch(html, "<article[^>]*>(.*?)</article>") ?? FirstMatch(html, "<main[^>]*>(.*?)</main>") ?? html;
        var readableText = ReadableTextFromHtml(mainHtml);
        return readableText.Length <= 40 ? "The page had no readable text (it may need JavaScript)." : $"Title: {pageTitle}\n\n{readableText}";
    }

    public static async Task<string> WikipediaAsync(string topic, string language, CancellationToken cancellationToken)
    {
        var languageCode = Regex.IsMatch(language, "^[a-z]{2,3}$") ? language
            : (SpokenLanguageDetector.ContainsPersian(topic) ? "fa" : "en");
        var searchJson = await httpClient.GetStringAsync($"https://{languageCode}.wikipedia.org/w/api.php?action=query&list=search&format=json&srlimit=1&srsearch={Uri.EscapeDataString(topic)}", cancellationToken);
        var title = JsonNode.Parse(searchJson)?["query"]?["search"]?.AsArray().FirstOrDefault()?["title"]?.ToString();
        if (title is null) { return "No Wikipedia article found."; }
        var extractJson = await httpClient.GetStringAsync($"https://{languageCode}.wikipedia.org/w/api.php?action=query&prop=extracts&explaintext=1&exchars=6000&format=json&redirects=1&titles={Uri.EscapeDataString(title)}", cancellationToken);
        var pages = JsonNode.Parse(extractJson)?["query"]?["pages"]?.AsObject();
        var extract = pages?.Select(page => page.Value?["extract"]?.ToString()).FirstOrDefault(text => text is not null);
        return extract is null ? "Couldn't read the article." : $"{title} (https://{languageCode}.wikipedia.org/wiki/{title.Replace(' ', '_')})\n\n{extract}";
    }

    public static async Task<string> WeatherAsync(string city, CancellationToken cancellationToken)
    {
        var geocodeJson = await httpClient.GetStringAsync($"https://geocoding-api.open-meteo.com/v1/search?count=1&name={Uri.EscapeDataString(city)}", cancellationToken);
        var place = JsonNode.Parse(geocodeJson)?["results"]?.AsArray().FirstOrDefault();
        if (place?["latitude"] is null || place["longitude"] is null) { return "Couldn't find that city."; }
        var latitude = place["latitude"]!.GetValue<double>().ToString(System.Globalization.CultureInfo.InvariantCulture);
        var longitude = place["longitude"]!.GetValue<double>().ToString(System.Globalization.CultureInfo.InvariantCulture);
        var forecastJson = await httpClient.GetStringAsync(
            $"https://api.open-meteo.com/v1/forecast?latitude={latitude}&longitude={longitude}&current=temperature_2m,apparent_temperature,relative_humidity_2m,weather_code,wind_speed_10m&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max&forecast_days=4&timezone=auto",
            cancellationToken);
        var forecast = JsonNode.Parse(forecastJson);
        var placeName = string.Join(", ", new[] { place["name"]?.ToString(), place["country"]?.ToString() }.Where(part => !string.IsNullOrEmpty(part)));
        var lines = new List<string> { $"Weather for {placeName}:" };
        if (forecast?["current"] is JsonObject current)
        {
            lines.Add($"Now: {current["temperature_2m"]}°C (feels {current["apparent_temperature"]}°C), {WeatherDescription(current["weather_code"]?.GetValue<int>())}, humidity {current["relative_humidity_2m"]}%, wind {current["wind_speed_10m"]} km/h");
        }
        if (forecast?["daily"] is JsonObject daily && daily["time"] is JsonArray days)
        {
            for (var index = 0; index < days.Count; index++)
            {
                lines.Add($"{days[index]}: {daily["temperature_2m_min"]?[index]}–{daily["temperature_2m_max"]?[index]}°C, {WeatherDescription(daily["weather_code"]?[index]?.GetValue<int>())}, rain chance {daily["precipitation_probability_max"]?[index]}%");
            }
        }
        return string.Join("\n", lines);
    }

    private static string WeatherDescription(int? code) => code switch
    {
        0 => "clear",
        1 or 2 => "partly cloudy",
        3 => "cloudy",
        45 or 48 => "foggy",
        >= 51 and <= 57 => "drizzle",
        >= 61 and <= 67 => "rain",
        >= 71 and <= 77 => "snow",
        >= 80 and <= 82 => "showers",
        85 or 86 => "snow showers",
        >= 95 and <= 99 => "thunderstorm",
        _ => "unknown",
    };

    // MARK: Math

    public static string Calculate(string expression)
    {
        var parser = new MathExpressionParser(expression.Replace(",", "").ToLowerInvariant());
        var value = parser.Parse();
        if (value is not { } result || double.IsNaN(result) || double.IsInfinity(result)) { return "Couldn't calculate that."; }
        return Math.Round(result) == result && Math.Abs(result) < 1e15
            ? ((long)result).ToString(System.Globalization.CultureInfo.InvariantCulture)
            : result.ToString("G10", System.Globalization.CultureInfo.InvariantCulture);
    }

    // MARK: Files

    private static readonly HashSet<string> writableExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "md", "txt", "csv", "html", "json", "py", "js", "ts", "swift", "css", "xml", "yaml", "yml", "tsv", "ics", "sql", "sh", "cs", "ps1",
    };

    public static string SafeFileName(string fileName)
    {
        var lastComponent = fileName.Replace('\\', '/').Split('/').Last();
        var cleaned = new string(lastComponent.Select(character => "/\\:*?\"<>|\n\r\t".Contains(character) ? '-' : character).ToArray()).Trim().TrimStart('.');
        if (cleaned.Length > 120) { cleaned = cleaned[..120]; }
        if (cleaned.Length == 0) { return "result.md"; }
        return Path.HasExtension(cleaned) ? cleaned : cleaned + ".md";
    }

    public static string WriteFile(string fileName, string content, AgentToolContext context)
    {
        var name = SafeFileName(fileName);
        if (!writableExtensions.Contains(Path.GetExtension(name).TrimStart('.')))
        {
            return "Brains can save text files only (md, txt, csv, html, json, code).";
        }
        if (Encoding.UTF8.GetByteCount(content) > 2_000_000) { return "That file is too big (2 MB max)."; }
        Directory.CreateDirectory(context.JobFolder);
        var filePath = Path.Combine(context.JobFolder, name);
        File.WriteAllText(filePath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        JobStore.Shared.Update(context.JobId, job =>
        {
            if (!job.CreatedFiles.Contains(filePath)) { job.CreatedFiles.Add(filePath); }
        });
        return $"Saved {name} ({content.Length} characters).";
    }

    private static string? AccessibleFile(string fileName, AgentToolContext context)
    {
        var name = Path.GetFileName(fileName.Replace('/', Path.DirectorySeparatorChar));
        var attached = context.AttachedFiles.FirstOrDefault(path => Path.GetFileName(path) == name || path == fileName);
        if (attached is not null) { return attached; }
        var saved = Path.Combine(context.JobFolder, name);
        if (File.Exists(saved)) { return saved; }
        // files found with find_files, or paths the user typed
        return AgentPower.ResolveInput(fileName, context);
    }

    public static string ReadFile(string fileName, AgentToolContext context)
    {
        var filePath = AccessibleFile(fileName, context);
        if (filePath is null) { return "Brains can only read files attached to this job, saved by it, or found with find_files (use the full path). Use list_files or find_files."; }
        return DocumentReader.Text(filePath) ?? $"Couldn't read {Path.GetFileName(filePath)} as text.";
    }

    public static string ListFiles(AgentToolContext context)
    {
        var attached = context.AttachedFiles.Select(path => "attached: " + Path.GetFileName(path));
        var saved = Directory.Exists(context.JobFolder)
            ? Directory.GetFiles(context.JobFolder).Select(Path.GetFileName).OrderBy(name => name).Select(name => "saved: " + name)
            : Enumerable.Empty<string>();
        var all = attached.Concat(saved).ToList();
        return all.Count == 0 ? "No files yet." : string.Join("\n", all);
    }

    // MARK: Routines & links

    private static string CreateRoutine(JsonObject arguments)
    {
        var title = arguments["title"]?.ToString() ?? "Routine";
        var instructions = arguments["instructions"]?.ToString() ?? title;
        var parts = (arguments["time"]?.ToString() ?? "").Split(':').Select(part => int.TryParse(part.Trim(), out var number) ? number : -1).ToArray();
        if (parts.Length < 2 || parts[0] is < 0 or > 23 || parts[1] is < 0 or > 59) { return "Give the time as HH:mm, e.g. 08:30."; }
        var dayNumbers = new Dictionary<string, int> { ["sun"] = 1, ["mon"] = 2, ["tue"] = 3, ["wed"] = 4, ["thu"] = 5, ["fri"] = 6, ["sat"] = 7 };
        var weekdays = (arguments["weekdays"]?.ToString() ?? "").ToLowerInvariant()
            .Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(day => day.Length >= 3 && dayNumbers.TryGetValue(day[..3], out var number) ? number : 0)
            .Where(number => number > 0)
            .ToList();
        var routine = JobStore.Shared.AddRoutine(title, instructions, parts[0] * 60 + parts[1], weekdays);
        return $"Routine saved: {routine.Title}, {routine.ScheduleText}. The user can pause or delete it in Brains' Agent tab.";
    }

    private static string OpenLink(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != "https" && uri.Scheme != "http")) { return "Only web links can be opened."; }
        OpenLinkHandler?.Invoke(uri.AbsoluteUri);
        return "Opened.";
    }

    // MARK: HTML helpers

    private static string? FirstMatch(string text, string pattern)
    {
        var match = Regex.Match(text, pattern, RegexOptions.Singleline | RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value : null;
    }

    public static string ReadableTextFromHtml(string html)
    {
        var text = html;
        foreach (var blockPattern in new[] { "<script[^>]*>.*?</script>", "<style[^>]*>.*?</style>", "<noscript[^>]*>.*?</noscript>", "<nav[^>]*>.*?</nav>", "<footer[^>]*>.*?</footer>", "<svg[^>]*>.*?</svg>", "<!--.*?-->" })
        {
            text = Regex.Replace(text, blockPattern, " ", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        }
        text = Regex.Replace(text, "<(br|/p|/div|/li|/h[1-6]|/tr)[^>]*>", "\n", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, "<li[^>]*>", "• ", RegexOptions.IgnoreCase);
        text = StripHtml(text, keepNewlines: true);
        return string.Join("\n", text.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 1));
    }

    public static string StripHtml(string html, bool keepNewlines = false)
    {
        var text = Regex.Replace(html, "<[^>]+>", " ");
        text = WebUtility.HtmlDecode(text);
        text = Regex.Replace(text, keepNewlines ? "[ \\t]+" : "\\s+", " ");
        return text.Trim();
    }
}

/// <summary>Text from documents a job can read: PDF (PdfPig), Word (.docx), HTML and plain text.</summary>
public static class DocumentReader
{
    public static string? Text(string filePath)
    {
        try
        {
            var extension = Path.GetExtension(filePath).TrimStart('.').ToLowerInvariant();
            if (extension == "pdf") { return PdfText(File.ReadAllBytes(filePath)); }
            if (extension == "docx") { return DocxText(filePath); }
            if (extension is "xlsx" or "pptx") { return DocumentKit.Read(filePath) is { Length: > 0 } office ? office : null; }
            var info = new FileInfo(filePath);
            if (info.Length > 5_000_000) { return null; }
            var text = File.ReadAllText(filePath);
            return extension is "html" or "htm" ? AgentTools.ReadableTextFromHtml(text) : text;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static string? PdfText(byte[] data)
    {
        try
        {
            using var document = UglyToad.PdfPig.PdfDocument.Open(data);
            var builder = new StringBuilder();
            foreach (var page in document.GetPages())
            {
                builder.AppendLine(page.Text);
                if (builder.Length > 200_000) { break; }
            }
            return builder.ToString();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string? DocxText(string filePath)
    {
        using var archive = ZipFile.OpenRead(filePath);
        var entry = archive.GetEntry("word/document.xml");
        if (entry is null) { return null; }
        using var reader = new StreamReader(entry.Open());
        var xml = reader.ReadToEnd();
        xml = Regex.Replace(xml, "</w:p>", "\n");
        xml = Regex.Replace(xml, "<w:tab/>", "\t");
        return WebUtility.HtmlDecode(Regex.Replace(xml, "<[^>]+>", ""));
    }
}

/// <summary>A tiny, safe calculator: + - * / % ^, parentheses, pi, e and common functions.</summary>
internal sealed class MathExpressionParser
{
    private readonly string text;
    private int position;

    public MathExpressionParser(string expression) => text = new string(expression.Where(character => !char.IsWhiteSpace(character)).ToArray());

    public double? Parse()
    {
        var value = ParseSum();
        return value is not null && position == text.Length ? value : null;
    }

    private char? Current => position < text.Length ? text[position] : null;

    private double? ParseSum()
    {
        var value = ParseProduct();
        while (value is not null && Current is '+' or '-')
        {
            var operation = Current;
            position++;
            var right = ParseProduct();
            if (right is null) { return null; }
            value = operation == '+' ? value + right : value - right;
        }
        return value;
    }

    private double? ParseProduct()
    {
        var value = ParsePower();
        while (value is not null && Current is '*' or '/' or '%')
        {
            var operation = Current;
            position++;
            var right = ParsePower();
            if (right is null) { return null; }
            value = operation switch { '*' => value * right, '/' => value / right, _ => value % right };
        }
        return value;
    }

    private double? ParsePower()
    {
        var baseValue = ParseUnary();
        if (baseValue is null || Current != '^') { return baseValue; }
        position++;
        var exponent = ParsePower();
        return exponent is null ? null : Math.Pow(baseValue.Value, exponent.Value);
    }

    private double? ParseUnary()
    {
        if (Current == '-') { position++; return -ParseUnary(); }
        if (Current == '+') { position++; return ParseUnary(); }
        return ParseAtom();
    }

    private double? ParseAtom()
    {
        if (Current is not { } character) { return null; }
        if (character == '(')
        {
            position++;
            var value = ParseSum();
            if (value is null || Current != ')') { return null; }
            position++;
            return value;
        }
        if (char.IsDigit(character) || character == '.')
        {
            var start = position;
            while (Current is { } next && (char.IsDigit(next) || next == '.')) { position++; }
            return double.TryParse(text[start..position], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number) ? number : null;
        }
        if (char.IsLetter(character))
        {
            var start = position;
            while (Current is { } next && char.IsLetter(next)) { position++; }
            var name = text[start..position];
            if (name == "pi") { return Math.PI; }
            if (name == "e") { return Math.E; }
            if (Current != '(') { return null; }
            position++;
            var argument = ParseSum();
            if (argument is null || Current != ')') { return null; }
            position++;
            var value = argument.Value;
            return name switch
            {
                "sqrt" => Math.Sqrt(value),
                "abs" => Math.Abs(value),
                "ln" => Math.Log(value),
                "log" => Math.Log10(value),
                "exp" => Math.Exp(value),
                "floor" => Math.Floor(value),
                "ceil" or "ceiling" => Math.Ceiling(value),
                "round" => Math.Round(value),
                "sin" => Math.Sin(value),
                "cos" => Math.Cos(value),
                "tan" => Math.Tan(value),
                _ => null,
            };
        }
        return null;
    }
}
