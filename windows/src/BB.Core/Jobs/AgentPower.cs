using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace BB.Jobs;

/// <summary>
/// The agent's hands (Mac: BBAgentPower) — tools that do real work:
/// run_code (Python or PowerShell, sandboxed by the app at low integrity so it
/// can only write in the job's folder and can't send input to other apps),
/// edit_video / edit_image / media_info (bundled ffmpeg), find_files (the
/// user's folders), make_document (real docx/xlsx/pptx/pdf/html), make_chart,
/// open_file and export_file (only after the user approves).
/// Brains still never moves the mouse or types into other apps.
/// The Windows app plugs in the pieces that need Windows itself through the
/// hooks below; everything else is plain .NET and tested on any OS.
/// </summary>
public static class AgentPower
{
    // MARK: Hooks the app sets

    /// <summary>Runs a program sandboxed (Windows: low integrity). Returns exit code, output and whether it timed out.</summary>
    public static Func<ProcessStartInfo, string, TimeSpan, CancellationToken, Task<(int ExitCode, string Output, bool TimedOut)>>? SandboxedRunner { get; set; }
    /// <summary>Path to ffmpeg (bundled with the app).</summary>
    public static string? FfmpegPath { get; set; }
    /// <summary>Draws a chart PNG: (type, title, labels, series, outputPath) → success.</summary>
    public static Func<string, string, IReadOnlyList<string>, IReadOnlyList<(string Name, double[] Values)>, string, bool>? ChartRenderer { get; set; }
    /// <summary>Lays out Markdown into a PDF: (markdown, title, outputPath).</summary>
    public static Func<string, string, string, Task>? PdfRenderer { get; set; }
    /// <summary>Cuts the main subject out of a picture onto transparency: (input, output) → success.</summary>
    public static Func<string, string, bool>? SubjectCutter { get; set; }
    /// <summary>Opens a file in its app, or shows it in Explorer when reveal is true.</summary>
    public static Action<string, bool>? OpenFileHandler { get; set; }
    /// <summary>Asks the user yes/no: (title, message) → approved.</summary>
    public static Func<string, string, Task<bool>>? ApprovalHandler { get; set; }

    public static readonly HashSet<string> Names = new() { "run_code", "edit_video", "edit_image", "media_info", "find_files", "make_document", "make_chart", "open_file", "export_file" };

    // MARK: Definitions (same as the Mac, Windows wording)

    public static IEnumerable<JsonObject> Definitions()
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
        static JsonObject Text(string? description = null) => description is null ? new JsonObject { ["type"] = "string" } : new JsonObject { ["type"] = "string", ["description"] = description };
        static JsonObject Enum(params string[] values) => new() { ["type"] = "string", ["enum"] = new JsonArray(values.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()) };
        static JsonObject Number() => new() { ["type"] = "number" };
        static JsonObject Strings(string? description = null)
        {
            var node = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" } };
            if (description is not null) { node["description"] = description; }
            return node;
        }

        yield return Function("run_code", "Run a Python 3 or shell (PowerShell) program on the user's PC and get its output. Use it for anything you'd do with a computer: data analysis, math, converting or batch-processing files, generating files, parsing CSV/JSON, testing code. It starts in the job's folder; files it writes there become results. It can read files you were given or found, use the internet, and only write inside the job's folder. Python has its standard library; numpy/pandas/matplotlib only if installed, so try/except the import and fall back. Print what you need to see.",
            new JsonObject { ["language"] = Enum("python", "shell"), ["code"] = Text("The full program"), ["timeout_seconds"] = new JsonObject { ["type"] = "integer", ["description"] = "Max run time, default 120, up to 600" } }, "language", "code");
        yield return Function("edit_video", "Edit a video or audio file. Actions: trim (start, end in seconds), compress (quality low|medium|high), convert (format mp4|mov), extract_audio (to m4a), mute, merge (inputs: several files, joined in order), snapshot (time → PNG frame), remove_green_screen (key_color green|blue, background: a #hex color, an image file, or 'transparent'). The result is saved as a new file in the job's folder.",
            new JsonObject
            {
                ["input"] = Text("File name or full path of the video"),
                ["action"] = Enum("trim", "compress", "convert", "extract_audio", "mute", "merge", "snapshot", "remove_green_screen"),
                ["start"] = Number(), ["end"] = Number(), ["time"] = Number(),
                ["quality"] = Enum("low", "medium", "high"),
                ["format"] = Enum("mp4", "mov"),
                ["inputs"] = Strings("For merge: the files in order"),
                ["key_color"] = Enum("green", "blue"),
                ["background"] = Text("For remove_green_screen: #RRGGBB, an image file, or transparent"),
                ["output_name"] = Text("Optional name for the result"),
            }, "action");
        yield return Function("edit_image", "Edit a picture. Actions: resize (width in pixels, keeps the shape), convert (format png|jpg|tiff|webp), remove_background (cuts out the main subject onto transparency), remove_green_screen (key_color, background like edit_video).",
            new JsonObject
            {
                ["input"] = Text(),
                ["action"] = Enum("resize", "convert", "remove_background", "remove_green_screen"),
                ["width"] = new JsonObject { ["type"] = "integer" },
                ["format"] = Enum("png", "jpg", "tiff", "webp"),
                ["key_color"] = Enum("green", "blue"),
                ["background"] = Text(),
                ["output_name"] = Text(),
            }, "input", "action");
        yield return Function("media_info", "Describe a video, audio or image file: duration, size, frame rate, tracks.", new JsonObject { ["input"] = Text() }, "input");
        yield return Function("find_files", "Search the user's PC (their Desktop, Documents, Downloads, Pictures, Videos, Music and OneDrive) for files by name words, type and age — e.g. the video they recorded yesterday, their latest screenshot, a PDF about taxes. Found files can then be read, edited or opened. Newest first.",
            new JsonObject
            {
                ["name"] = Text("Words in the file name (optional)"),
                ["kind"] = Enum("any", "video", "image", "audio", "pdf", "document", "spreadsheet", "presentation", "screenshot", "folder"),
                ["contains"] = Text("Words inside the file's text (optional, text files only)"),
                ["days"] = new JsonObject { ["type"] = "integer", ["description"] = "Only files changed in the last N days (optional)" },
            });
        yield return Function("make_document", "Create a real document in the job's folder. kind: docx (Word), xlsx (Excel), pptx (PowerPoint), pdf, html. For docx/pdf/html, content is Markdown (# headings, - bullets, **bold**, | tables |). For xlsx, content is CSV (first row = headers). For pptx, slides are separated by a line with ---; each slide starts with '# Title' then '- bullet' lines. Persian works.",
            new JsonObject { ["filename"] = Text("Name without or with extension"), ["kind"] = Enum("docx", "xlsx", "pptx", "pdf", "html"), ["title"] = Text(), ["content"] = Text() }, "filename", "kind", "content");
        yield return Function("make_chart", "Draw a chart as a PNG image in the job's folder.",
            new JsonObject
            {
                ["filename"] = Text(),
                ["type"] = Enum("bar", "line", "pie"),
                ["title"] = Text(),
                ["labels"] = Strings(),
                ["series"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject { ["name"] = Text(), ["values"] = new JsonObject { ["type"] = "array", ["items"] = Number() } } } },
            }, "filename", "type", "labels", "series");
        yield return Function("open_file", "Open a result or a found file in its app for the user (reveal: true shows it in File Explorer instead).",
            new JsonObject { ["file"] = Text(), ["reveal"] = new JsonObject { ["type"] = "boolean" } }, "file");
        yield return Function("export_file", "Copy a result from the job's folder to the user's Desktop, Documents or Downloads. The user is asked to approve first; existing files are never overwritten.",
            new JsonObject { ["file"] = Text(), ["destination"] = Enum("desktop", "documents", "downloads") }, "file", "destination");
    }

    public static string? Describe(string name, JsonObject arguments)
    {
        string Argument(string key) => arguments[key]?.ToString() ?? "";
        var input = Path.GetFileName(Argument("input"));
        return name switch
        {
            "run_code" => Argument("language") == "shell" ? "Running a shell command" : "Running Python",
            "edit_video" => Argument("action") switch
            {
                "remove_green_screen" => $"Removing the {(Argument("key_color") is { Length: > 0 } color ? color : "green")} screen from {input}",
                "merge" => $"Joining {(arguments["inputs"] as JsonArray)?.Count ?? 0} clips",
                "extract_audio" => $"Pulling the audio out of {input}",
                "snapshot" => $"Grabbing a frame from {input}",
                var action => $"{Capitalized(action)} {input}",
            },
            "edit_image" => Argument("action") switch
            {
                "remove_background" => $"Cutting out the subject in {input}",
                "remove_green_screen" => $"Removing the green screen from {input}",
                var action => $"{Capitalized(action)} {input}",
            },
            "media_info" => $"Looking inside {input}",
            "find_files" => $"Searching your PC for {(string.Join(" ", new[] { Argument("name"), Argument("contains") }.Where(text => text.Length > 0)) is { Length: > 0 } what ? $"“{what}”" : Argument("kind"))}",
            "make_document" => $"Creating {FileNameWith(Argument("filename"), Argument("kind"))}",
            "make_chart" => $"Drawing a {Argument("type")} chart",
            "open_file" => $"Opening {Path.GetFileName(Argument("file"))}",
            "export_file" => $"Asking to save {Path.GetFileName(Argument("file"))} to {Capitalized(Argument("destination"))}",
            _ => null,
        };
    }

    private static string Capitalized(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    public static async Task<string> RunAsync(string name, JsonObject arguments, AgentToolContext context, CancellationToken cancellationToken)
    {
        string Argument(string key) => (arguments[key]?.ToString() ?? "").Trim();
        Directory.CreateDirectory(context.JobFolder);
        return name switch
        {
            "run_code" => await RunCodeAsync(Argument("language"), arguments["code"]?.ToString() ?? "", Math.Clamp(IntArgument(arguments, "timeout_seconds") ?? 120, 5, 600), context, cancellationToken),
            "edit_video" => await EditVideoAsync(arguments, context, cancellationToken),
            "edit_image" => await EditImageAsync(arguments, context, cancellationToken),
            "media_info" => await MediaInfoAsync(Argument("input"), context, cancellationToken),
            "find_files" => FindFiles(arguments, context),
            "make_document" => await MakeDocumentAsync(arguments, context),
            "make_chart" => MakeChart(arguments, context),
            "open_file" => OpenFile(Argument("file"), arguments["reveal"]?.GetValue<bool>() ?? false, context),
            "export_file" => await ExportFileAsync(Argument("file"), Argument("destination"), context),
            _ => $"Unknown tool {name}.",
        };
    }

    private static int? IntArgument(JsonObject arguments, string key)
    {
        var node = arguments[key];
        if (node is null) { return null; }
        return int.TryParse(node.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var value) ? value
            : double.TryParse(node.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var number) ? (int)number : null;
    }

    private static double? NumberArgument(JsonObject arguments, string key) =>
        double.TryParse(arguments[key]?.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var value) ? value : null;

    // MARK: Which files the agent may touch

    private static readonly object foundLock = new();
    private static readonly Dictionary<Guid, HashSet<string>> foundFiles = new();

    public static void Allow(IEnumerable<string> paths, Guid jobId)
    {
        lock (foundLock)
        {
            if (!foundFiles.TryGetValue(jobId, out var set)) { foundFiles[jobId] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase); }
            foreach (var path in paths) { set.Add(Path.GetFullPath(path)); }
        }
    }

    private static HashSet<string> Found(Guid jobId)
    {
        lock (foundLock) { return foundFiles.TryGetValue(jobId, out var set) ? new HashSet<string>(set, StringComparer.OrdinalIgnoreCase) : new HashSet<string>(StringComparer.OrdinalIgnoreCase); }
    }

    /// <summary>A file name or path from the model → a file the job may read.</summary>
    public static string? ResolveInput(string nameOrPath, AgentToolContext context)
    {
        var trimmed = nameOrPath.Trim().Trim('"', '\'');
        if (trimmed.Length == 0) { return null; }
        if (trimmed.StartsWith("~", StringComparison.Ordinal)) { trimmed = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + trimmed[1..]; }
        if (Path.IsPathRooted(trimmed))
        {
            var full = Path.GetFullPath(trimmed);
            if (!File.Exists(full)) { return null; }
            var jobFolder = Path.GetFullPath(context.JobFolder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (full.StartsWith(jobFolder, StringComparison.OrdinalIgnoreCase)) { return full; }
            if (context.AttachedFiles.Any(path => string.Equals(Path.GetFullPath(path), full, StringComparison.OrdinalIgnoreCase))) { return full; }
            if (Found(context.JobId).Contains(full)) { return full; }
            if (context.UserText.Contains(trimmed, StringComparison.OrdinalIgnoreCase)) { return full; }
            return null;
        }
        var name = Path.GetFileName(trimmed.Replace('/', Path.DirectorySeparatorChar));
        var saved = Path.Combine(context.JobFolder, name);
        if (File.Exists(saved)) { return saved; }
        var attached = context.AttachedFiles.FirstOrDefault(path => string.Equals(Path.GetFileName(path), name, StringComparison.OrdinalIgnoreCase));
        if (attached is not null) { return attached; }
        return Found(context.JobId).FirstOrDefault(path => string.Equals(Path.GetFileName(path), name, StringComparison.OrdinalIgnoreCase));
    }

    private static string NotFound(string name) =>
        $"Brains can't use “{name}”: use a file attached to this job, one saved by it, or one found with find_files (pass its full path).";

    /// <summary>A free name in the job folder (adds -2, -3… instead of overwriting).</summary>
    private static string OutputPath(string name, AgentToolContext context)
    {
        var safe = new string(name.Select(character => "/\\:*?\"<>|\n\r\t".Contains(character) ? '-' : character).ToArray()).Trim().TrimStart('.');
        if (safe.Length > 120) { safe = safe[..120]; }
        if (safe.Length == 0) { safe = "result"; }
        var path = Path.Combine(context.JobFolder, safe);
        var stem = Path.GetFileNameWithoutExtension(safe);
        var extension = Path.GetExtension(safe);
        for (var counter = 2; File.Exists(path); counter++) { path = Path.Combine(context.JobFolder, $"{stem}-{counter}{extension}"); }
        return path;
    }

    private static void RegisterResult(string path, AgentToolContext context)
    {
        JobStore.Shared.Update(context.JobId, job =>
        {
            if (!job.CreatedFiles.Contains(path)) { job.CreatedFiles.Add(path); }
        });
    }

    private static string SizeText(string path)
    {
        var bytes = File.Exists(path) ? new FileInfo(path).Length : 0;
        return bytes switch
        {
            >= 1_000_000_000 => $"{bytes / 1e9:0.0} GB",
            >= 1_000_000 => $"{bytes / 1e6:0.0} MB",
            >= 1_000 => $"{bytes / 1e3:0} KB",
            _ => $"{bytes} bytes",
        };
    }

    private static string FileNameWith(string name, string kind)
    {
        var baseName = Path.GetFileName(name);
        return string.Equals(Path.GetExtension(baseName).TrimStart('.'), kind, StringComparison.OrdinalIgnoreCase) ? baseName : Path.GetFileNameWithoutExtension(baseName) + "." + kind;
    }

    // MARK: Running code

    private static string? PythonPath()
    {
        var names = OperatingSystem.IsWindows() ? new[] { "python.exe", "py.exe" } : new[] { "python3" };
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var name in names)
            {
                var candidate = Path.Combine(directory, name);
                // The Microsoft Store stub opens the Store instead of running Python.
                if (File.Exists(candidate) && !candidate.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase)) { return candidate; }
            }
        }
        if (OperatingSystem.IsWindows())
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var installed = Directory.Exists(Path.Combine(local, "Programs", "Python"))
                ? Directory.GetDirectories(Path.Combine(local, "Programs", "Python")).OrderByDescending(path => path).Select(path => Path.Combine(path, "python.exe")).FirstOrDefault(File.Exists)
                : null;
            return installed;
        }
        foreach (var candidate in new[] { "/opt/homebrew/bin/python3", "/usr/local/bin/python3", "/usr/bin/python3" })
        {
            if (File.Exists(candidate)) { return candidate; }
        }
        return null;
    }

    public static async Task<string> RunCodeAsync(string language, string code, int timeoutSeconds, AgentToolContext context, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(code)) { return "No code given."; }
        if (OperatingSystem.IsWindows() && SandboxedRunner is null) { return "Brains' code runner isn't available right now."; }
        var workFolder = Path.Combine(context.JobFolder, ".brains");
        var tempFolder = Path.Combine(workFolder, "tmp");
        Directory.CreateDirectory(tempFolder);
        var isPython = !string.Equals(language, "shell", StringComparison.OrdinalIgnoreCase);
        string executable;
        string scriptPath;
        if (isPython)
        {
            executable = PythonPath() ?? "";
            if (executable.Length == 0)
            {
                return OperatingSystem.IsWindows()
                    ? "Python isn't installed on this PC. Use language \"shell\" (PowerShell), or one of Brains' other tools."
                    : "Python isn't installed. Use language \"shell\", or one of Brains' other tools.";
            }
            scriptPath = Path.Combine(workFolder, "run.py");
        }
        else
        {
            executable = OperatingSystem.IsWindows() ? "powershell.exe" : "/bin/zsh";
            scriptPath = Path.Combine(workFolder, OperatingSystem.IsWindows() ? "run.ps1" : "run.sh");
        }
        await File.WriteAllTextAsync(scriptPath, code, new UTF8Encoding(encoderShouldEmitUTF8Identifier: OperatingSystem.IsWindows() && !isPython), cancellationToken);
        var before = Directory.GetFiles(context.JobFolder).Select(Path.GetFileName).ToHashSet();

        var startInfo = new ProcessStartInfo(executable)
        {
            WorkingDirectory = context.JobFolder,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (!isPython && OperatingSystem.IsWindows())
        {
            foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", scriptPath }) { startInfo.ArgumentList.Add(argument); }
        }
        else { startInfo.ArgumentList.Add(scriptPath); }
        startInfo.Environment["TEMP"] = tempFolder;
        startInfo.Environment["TMP"] = tempFolder;
        startInfo.Environment["TMPDIR"] = tempFolder;
        startInfo.Environment["MPLBACKEND"] = "Agg";
        startInfo.Environment["MPLCONFIGDIR"] = tempFolder;
        startInfo.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
        startInfo.Environment["PYTHONIOENCODING"] = "utf-8";

        var stopwatch = Stopwatch.StartNew();
        var timeout = TimeSpan.FromSeconds(timeoutSeconds);
        var (exitCode, output, timedOut) = SandboxedRunner is { } runner
            ? await runner(startInfo, context.JobFolder, timeout, cancellationToken)
            : await RunPlainAsync(startInfo, timeout, cancellationToken);

        var newFiles = Directory.GetFiles(context.JobFolder).Select(Path.GetFileName).Where(name => name is not null && !before.Contains(name) && !name.StartsWith('.')).OrderBy(name => name).ToList();
        foreach (var name in newFiles) { RegisterResult(Path.Combine(context.JobFolder, name!), context); }
        if (output.Length > 12_000) { output = output[..6000] + "\n…(cut)…\n" + output[^5000..]; }
        var report = new StringBuilder(timedOut ? $"Stopped after {timeoutSeconds} s (time limit)." : $"Exit code {exitCode} after {stopwatch.Elapsed.TotalSeconds:0.0} s.");
        if (newFiles.Count > 0) { report.Append("\nNew files: ").Append(string.Join(", ", newFiles)); }
        report.Append("\nOutput:\n").Append(output.Length == 0 ? "(nothing printed)" : output);
        if (output.Contains("Access is denied", StringComparison.OrdinalIgnoreCase) || output.Contains("Operation not permitted", StringComparison.OrdinalIgnoreCase))
        {
            report.Append("\n(note: the program may only write inside the job's folder and can't control other apps)");
        }
        return report.ToString();
    }

    /// <summary>Runs a process with a time limit (also used by the Windows sandbox once the process exists).</summary>
    public static async Task<(int ExitCode, string Output, bool TimedOut)> RunPlainAsync(ProcessStartInfo startInfo, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var process = new Process { StartInfo = startInfo };
        var output = new StringBuilder();
        var gate = new object();
        void Collect(object? sender, DataReceivedEventArgs eventArgs)
        {
            if (eventArgs.Data is null) { return; }
            lock (gate) { if (output.Length < 400_000) { output.AppendLine(eventArgs.Data); } }
        }
        process.OutputDataReceived += Collect;
        process.ErrorDataReceived += Collect;
        process.Start();
        if (startInfo.RedirectStandardInput) { process.StandardInput.Close(); }
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);
        var timedOut = false;
        try { await process.WaitForExitAsync(timeoutSource.Token); }
        catch (OperationCanceledException)
        {
            timedOut = !cancellationToken.IsCancellationRequested;
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            cancellationToken.ThrowIfCancellationRequested();
        }
        process.WaitForExit(2000);
        lock (gate) { return (timedOut ? -1 : process.ExitCode, output.ToString().TrimEnd(), timedOut); }
    }

    // MARK: Media (ffmpeg)

    private static async Task<(int ExitCode, string Log)> FfmpegAsync(IEnumerable<string> arguments, CancellationToken cancellationToken, TimeSpan? timeout = null)
    {
        var ffmpeg = FfmpegPath is { Length: > 0 } path && File.Exists(path) ? path : "ffmpeg";
        var startInfo = new ProcessStartInfo(ffmpeg) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in new[] { "-hide_banner", "-nostdin", "-y" }.Concat(arguments)) { startInfo.ArgumentList.Add(argument); }
        try
        {
            var (exitCode, output, timedOut) = await RunPlainAsync(startInfo, timeout ?? TimeSpan.FromMinutes(20), cancellationToken);
            return (timedOut ? -1 : exitCode, output);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return (-2, "Brains' video engine is missing. Reinstall Brains.");
        }
    }

    private static string FfmpegError(string log)
    {
        if (log.StartsWith("Brains'", StringComparison.Ordinal)) { return log; }
        var lines = log.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0).TakeLast(4);
        return "The edit failed: " + string.Join(" | ", lines);
    }

    private static string Seconds(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static async Task<double> DurationAsync(string path, CancellationToken cancellationToken)
    {
        var (_, log) = await FfmpegAsync(new[] { "-i", path }, cancellationToken, TimeSpan.FromSeconds(30));
        var match = Regex.Match(log, @"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)");
        return match.Success ? int.Parse(match.Groups[1].Value) * 3600 + int.Parse(match.Groups[2].Value) * 60 + double.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture) : 0;
    }

    private static async Task<string> MediaInfoAsync(string input, AgentToolContext context, CancellationToken cancellationToken)
    {
        var path = ResolveInput(input, context);
        if (path is null) { return NotFound(input); }
        var (_, log) = await FfmpegAsync(new[] { "-i", path }, cancellationToken, TimeSpan.FromSeconds(30));
        if (log.StartsWith("Brains'", StringComparison.Ordinal)) { return log; }
        var lines = new List<string> { $"{Path.GetFileName(path)}: {SizeText(path)}." };
        lines.AddRange(log.Split('\n').Select(line => line.Trim()).Where(line => line.StartsWith("Duration:", StringComparison.Ordinal) || line.StartsWith("Stream #", StringComparison.Ordinal)).Take(6));
        return string.Join("\n", lines);
    }

    private static string? ParseColor(string text)
    {
        var value = text.Trim().ToLowerInvariant();
        var named = new Dictionary<string, string> { ["white"] = "ffffff", ["black"] = "000000", ["red"] = "ff3b30", ["blue"] = "3380ff", ["green"] = "22c55e", ["gray"] = "8e8e93", ["grey"] = "8e8e93" };
        if (named.TryGetValue(value, out var hex)) { value = hex; }
        value = value.TrimStart('#');
        return value.Length == 6 && int.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _) ? value : null;
    }

    /// <summary>Key out green/blue with soft edges, then pull the spill out of what's left.</summary>
    private static string KeyFilter(bool keyBlue) => keyBlue
        ? "chromakey=0x0047BB:0.18:0.08,despill=type=blue"
        : "chromakey=0x00B140:0.18:0.08,despill=type=green";

    private static async Task<string> EditVideoAsync(JsonObject arguments, AgentToolContext context, CancellationToken cancellationToken)
    {
        string Argument(string key) => (arguments[key]?.ToString() ?? "").Trim();
        var action = Argument("action");
        var outputName = Argument("output_name");

        if (action == "merge")
        {
            var names = (arguments["inputs"] as JsonArray)?.Select(node => node?.ToString() ?? "").ToList() ?? new List<string>();
            var paths = names.Select(name => ResolveInput(name, context)).ToList();
            if (paths.Count < 2 || paths.Any(path => path is null))
            {
                return "merge needs two or more files Brains can use. " + (names.FirstOrDefault(name => ResolveInput(name, context) is null) is { } missing ? NotFound(missing) : "");
            }
            var mergedPath = OutputPath(outputName.Length > 0 ? FileNameWith(outputName, "mp4") : "merged.mp4", context);
            var arguments2 = new List<string>();
            foreach (var path in paths) { arguments2.AddRange(new[] { "-i", path! }); }
            // Same size and frame rate for every clip, then join the pictures.
            var filter = new StringBuilder();
            for (var index = 0; index < paths.Count; index++)
            {
                filter.Append($"[{index}:v:0]scale=1920:1080:force_original_aspect_ratio=decrease,pad=1920:1080:(ow-iw)/2:(oh-ih)/2,setsar=1,fps=30,format=yuv420p[v{index}];");
            }
            for (var index = 0; index < paths.Count; index++) { filter.Append($"[v{index}]"); }
            filter.Append($"concat=n={paths.Count}:v=1:a=0[v]");
            arguments2.AddRange(new[] { "-filter_complex", filter.ToString(), "-map", "[v]", "-c:v", "libx264", "-preset", "veryfast", "-crf", "20", mergedPath });
            var (mergeExit, mergeLog) = await FfmpegAsync(arguments2, cancellationToken);
            if (mergeExit != 0) { return FfmpegError(mergeLog); }
            // Put the sound back: join the clips' audio the same way when they all have it.
            var audioPath = Path.Combine(context.JobFolder, ".brains", "merged-audio.m4a");
            Directory.CreateDirectory(Path.GetDirectoryName(audioPath)!);
            var audioArguments = new List<string>();
            foreach (var path in paths) { audioArguments.AddRange(new[] { "-i", path! }); }
            audioArguments.AddRange(new[] { "-filter_complex", string.Concat(Enumerable.Range(0, paths.Count).Select(index => $"[{index}:a:0]")) + $"concat=n={paths.Count}:v=0:a=1[a]", "-map", "[a]", "-c:a", "aac", audioPath });
            if ((await FfmpegAsync(audioArguments, cancellationToken)).ExitCode == 0)
            {
                var withSound = mergedPath + ".tmp.mp4";
                if ((await FfmpegAsync(new[] { "-i", mergedPath, "-i", audioPath, "-map", "0:v", "-map", "1:a", "-c", "copy", "-shortest", withSound }, cancellationToken)).ExitCode == 0)
                {
                    File.Move(withSound, mergedPath, overwrite: true);
                }
                File.Delete(audioPath);
            }
            RegisterResult(mergedPath, context);
            return $"Joined {paths.Count} clips into {Path.GetFileName(mergedPath)} ({Seconds(await DurationAsync(mergedPath, cancellationToken))} s, {SizeText(mergedPath)}).";
        }

        var input = ResolveInput(Argument("input"), context);
        if (input is null) { return NotFound(Argument("input")); }
        var stem = Path.GetFileNameWithoutExtension(input);
        string Named(string suffix, string extension) => OutputPath(outputName.Length > 0 ? FileNameWith(outputName, extension) : $"{stem}-{suffix}.{extension}", context);
        var duration = await DurationAsync(input, cancellationToken);

        switch (action)
        {
            case "trim":
            {
                var start = Math.Max(0, NumberArgument(arguments, "start") ?? 0);
                var end = Math.Min(duration > 0 ? duration : double.MaxValue, NumberArgument(arguments, "end") ?? duration);
                if (end <= start) { return $"The end must be after the start (video is {Seconds(duration)} s)."; }
                var output = Named("trimmed", "mp4");
                var (exitCode, log) = await FfmpegAsync(new[] { "-ss", Seconds(start), "-i", input, "-t", Seconds(end - start), "-c:v", "libx264", "-preset", "veryfast", "-crf", "18", "-c:a", "aac", "-movflags", "+faststart", output }, cancellationToken);
                if (exitCode != 0) { return FfmpegError(log); }
                RegisterResult(output, context);
                return $"Saved {Path.GetFileName(output)}: {Seconds(end - start)} s from {Seconds(start)} s ({SizeText(output)}).";
            }
            case "compress":
            {
                var (height, crf) = Argument("quality") switch { "low" => (540, 30), "high" => (1080, 23), _ => (720, 27) };
                var output = Named("small", "mp4");
                var (exitCode, log) = await FfmpegAsync(new[] { "-i", input, "-vf", $"scale=-2:'min({height},ih)'", "-c:v", "libx264", "-preset", "veryfast", "-crf", crf.ToString(CultureInfo.InvariantCulture), "-c:a", "aac", "-b:a", "128k", "-movflags", "+faststart", output }, cancellationToken);
                if (exitCode != 0) { return FfmpegError(log); }
                RegisterResult(output, context);
                return $"Saved {Path.GetFileName(output)}: {SizeText(output)} (was {SizeText(input)}).";
            }
            case "convert":
            {
                var isMov = Argument("format") == "mov";
                var output = Named("converted", isMov ? "mov" : "mp4");
                var (exitCode, log) = await FfmpegAsync(new[] { "-i", input, "-c:v", "libx264", "-preset", "veryfast", "-crf", "18", "-c:a", "aac", output }, cancellationToken);
                if (exitCode != 0) { return FfmpegError(log); }
                RegisterResult(output, context);
                return $"Saved {Path.GetFileName(output)} ({SizeText(output)}).";
            }
            case "extract_audio":
            {
                var output = Named("audio", "m4a");
                var (exitCode, log) = await FfmpegAsync(new[] { "-i", input, "-vn", "-c:a", "aac", "-b:a", "192k", output }, cancellationToken);
                if (exitCode != 0) { return FfmpegError(log); }
                RegisterResult(output, context);
                return $"Saved the audio as {Path.GetFileName(output)} ({SizeText(output)}).";
            }
            case "mute":
            {
                var output = Named("muted", "mp4");
                var (exitCode, log) = await FfmpegAsync(new[] { "-i", input, "-an", "-c:v", "copy", output }, cancellationToken);
                if (exitCode != 0) { return FfmpegError(log); }
                RegisterResult(output, context);
                return $"Saved {Path.GetFileName(output)} without sound.";
            }
            case "snapshot":
            {
                var time = Math.Clamp(NumberArgument(arguments, "time") ?? 0, 0, Math.Max(0, duration - 0.05));
                var output = Named("frame", "png");
                var (exitCode, log) = await FfmpegAsync(new[] { "-ss", Seconds(time), "-i", input, "-frames:v", "1", output }, cancellationToken);
                if (exitCode != 0 || !File.Exists(output)) { return FfmpegError(log); }
                RegisterResult(output, context);
                return $"Saved the frame at {Seconds(time)} s as {Path.GetFileName(output)}.";
            }
            case "remove_green_screen":
            {
                var keyBlue = Argument("key_color") == "blue";
                var background = Argument("background") is { Length: > 0 } text ? text : "transparent";
                var transparent = string.Equals(background, "transparent", StringComparison.OrdinalIgnoreCase);
                var arguments2 = new List<string> { "-i", input };
                string filter;
                string output;
                if (transparent)
                {
                    output = Named("transparent", "mov");
                    filter = $"[0:v]{KeyFilter(keyBlue)},format=yuva444p10le[out]";
                    arguments2.AddRange(new[] { "-filter_complex", filter, "-map", "[out]", "-map", "0:a?", "-c:v", "prores_ks", "-profile:v", "4444", "-pix_fmt", "yuva444p10le", "-c:a", "aac", output });
                }
                else
                {
                    output = Named("keyed", "mp4");
                    if (ParseColor(background) is { } color)
                    {
                        filter = $"color=c=0x{color}:s=16x16[bg];[bg][0:v]scale2ref[bg2][fg];[fg]{KeyFilter(keyBlue)}[keyed];[bg2][keyed]overlay=shortest=1,format=yuv420p[out]";
                    }
                    else if (ResolveInput(background, context) is { } imagePath)
                    {
                        arguments2.AddRange(new[] { "-loop", "1", "-i", imagePath });
                        filter = $"[1:v][0:v]scale2ref=w=iw:h=ih[bg][fg];[fg]{KeyFilter(keyBlue)}[keyed];[bg][keyed]overlay=shortest=1,format=yuv420p[out]";
                    }
                    else
                    {
                        return "The background must be a #hex color, “transparent”, or an image Brains can use. " + NotFound(background);
                    }
                    arguments2.AddRange(new[] { "-filter_complex", filter, "-map", "[out]", "-map", "0:a?", "-c:v", "libx264", "-preset", "veryfast", "-crf", "18", "-c:a", "aac", "-shortest", "-movflags", "+faststart", output });
                }
                var (exitCode, log) = await FfmpegAsync(arguments2, cancellationToken);
                if (exitCode != 0) { return FfmpegError(log); }
                RegisterResult(output, context);
                return $"Removed the {(keyBlue ? "blue" : "green")} screen → {Path.GetFileName(output)} ({(transparent ? "transparent background, ProRes 4444" : $"background {background}")}, {SizeText(output)}). Tip: check a frame with edit_video snapshot.";
            }
            default:
                return $"Unknown video action {action}.";
        }
    }

    private static async Task<string> EditImageAsync(JsonObject arguments, AgentToolContext context, CancellationToken cancellationToken)
    {
        string Argument(string key) => (arguments[key]?.ToString() ?? "").Trim();
        var input = ResolveInput(Argument("input"), context);
        if (input is null) { return NotFound(Argument("input")); }
        var stem = Path.GetFileNameWithoutExtension(input);
        var outputName = Argument("output_name");
        string Named(string suffix, string extension) => OutputPath(outputName.Length > 0 ? FileNameWith(outputName, extension) : $"{stem}-{suffix}.{extension}", context);
        switch (Argument("action"))
        {
            case "resize":
            {
                var width = Math.Clamp(IntArgument(arguments, "width") ?? 1200, 16, 16000);
                var extension = Path.GetExtension(input).Equals(".png", StringComparison.OrdinalIgnoreCase) ? "png" : "jpg";
                var output = Named($"{width}w", extension);
                var (exitCode, log) = await FfmpegAsync(new[] { "-i", input, "-vf", $"scale={width}:-2:flags=lanczos", "-q:v", "2", output }, cancellationToken);
                if (exitCode != 0) { return FfmpegError(log); }
                RegisterResult(output, context);
                return $"Saved {Path.GetFileName(output)} ({width} px wide, {SizeText(output)}).";
            }
            case "convert":
            {
                var format = Argument("format") is { Length: > 0 } value ? value : "png";
                if (format == "jpeg") { format = "jpg"; }
                if (format is not ("png" or "jpg" or "tiff" or "webp")) { format = "png"; }
                var output = Named("converted", format);
                var (exitCode, log) = await FfmpegAsync(new[] { "-i", input, "-q:v", "2", output }, cancellationToken);
                if (exitCode != 0) { return FfmpegError(log); }
                RegisterResult(output, context);
                return $"Saved {Path.GetFileName(output)} ({SizeText(output)}).";
            }
            case "remove_background":
            {
                var output = Named("cutout", "png");
                if (SubjectCutter is null || !SubjectCutter(input, output) || !File.Exists(output))
                {
                    return "Brains couldn't find a clear subject in that picture. If it has a green or blue backdrop, use remove_green_screen.";
                }
                RegisterResult(output, context);
                return $"Cut out the subject → {Path.GetFileName(output)} (transparent background).";
            }
            case "remove_green_screen":
            {
                var keyBlue = Argument("key_color") == "blue";
                var background = Argument("background");
                var output = Named("keyed", "png");
                var arguments2 = new List<string> { "-i", input };
                string filter;
                if (ParseColor(background) is { } color)
                {
                    filter = $"color=c=0x{color}:s=16x16[bg];[bg][0:v]scale2ref[bg2][fg];[fg]{KeyFilter(keyBlue)}[keyed];[bg2][keyed]overlay[out]";
                }
                else if (background.Length > 0 && !string.Equals(background, "transparent", StringComparison.OrdinalIgnoreCase) && ResolveInput(background, context) is { } imagePath)
                {
                    arguments2.AddRange(new[] { "-i", imagePath });
                    filter = $"[1:v][0:v]scale2ref=w=iw:h=ih[bg][fg];[fg]{KeyFilter(keyBlue)}[keyed];[bg][keyed]overlay[out]";
                }
                else
                {
                    filter = $"[0:v]{KeyFilter(keyBlue)},format=rgba[out]";
                }
                arguments2.AddRange(new[] { "-filter_complex", filter, "-map", "[out]", "-frames:v", "1", output });
                var (exitCode, log) = await FfmpegAsync(arguments2, cancellationToken);
                if (exitCode != 0) { return FfmpegError(log); }
                RegisterResult(output, context);
                return $"Removed the screen → {Path.GetFileName(output)}.";
            }
            default:
                return $"Unknown image action {Argument("action")}.";
        }
    }

    // MARK: Finding files

    private static readonly Dictionary<string, string[]> kindExtensions = new()
    {
        ["video"] = new[] { "mp4", "mov", "m4v", "avi", "mkv", "webm", "mpg", "mpeg", "3gp", "wmv", "flv", "mts", "m2ts" },
        ["image"] = new[] { "png", "jpg", "jpeg", "gif", "heic", "webp", "bmp", "tif", "tiff", "svg" },
        ["audio"] = new[] { "mp3", "m4a", "wav", "aac", "aiff", "flac", "ogg", "opus", "wma" },
        ["pdf"] = new[] { "pdf" },
        ["document"] = new[] { "docx", "doc", "txt", "md", "rtf", "odt", "pdf", "pages" },
        ["spreadsheet"] = new[] { "xlsx", "xls", "csv", "ods", "numbers" },
        ["presentation"] = new[] { "pptx", "ppt", "odp", "key" },
        ["screenshot"] = new[] { "png", "jpg", "jpeg" },
    };

    public static IEnumerable<string> SearchRoots()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var roots = new List<string>
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Path.Combine(profile, "Downloads"),
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            Path.Combine(profile, "OneDrive"),
            Path.Combine(profile, "Movies"),
        };
        return roots.Where(root => root.Length > 0 && Directory.Exists(root)).Distinct(StringComparer.OrdinalIgnoreCase);
    }

    private static string FindFiles(JsonObject arguments, AgentToolContext context)
    {
        string Argument(string key) => (arguments[key]?.ToString() ?? "").Trim();
        var kind = Argument("kind");
        var words = Argument("name").Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(word => word.Length > 1)
            .Where(word => !(kind == "screenshot" && word.StartsWith("screenshot", StringComparison.OrdinalIgnoreCase))).ToList();
        var contains = Argument("contains");
        var days = IntArgument(arguments, "days") ?? 0;
        if (words.Count == 0 && kind is "" or "any" && contains.Length == 0 && days <= 0)
        {
            return "Say what to look for: name words, a kind, text inside, or how many days back.";
        }

        // Walk the user's folders once (skipping system and code folders), then filter.
        var skip = new[] { "node_modules", ".git", "AppData", "BB Jobs", ".brains", "$RECYCLE.BIN", "Library" };
        var candidates = new List<FileSystemInfo>();
        foreach (var root in SearchRoots())
        {
            var stack = new Stack<(string Path, int Depth)>();
            stack.Push((root, 0));
            while (stack.Count > 0 && candidates.Count < 60_000)
            {
                var (folder, depth) = stack.Pop();
                try
                {
                    var directory = new DirectoryInfo(folder);
                    foreach (var entry in directory.EnumerateFileSystemInfos())
                    {
                        if (entry.Name.StartsWith('.') || skip.Contains(entry.Name, StringComparer.OrdinalIgnoreCase) || entry.Attributes.HasFlag(FileAttributes.Hidden)) { continue; }
                        if (entry is DirectoryInfo subfolder)
                        {
                            if (kind == "folder") { candidates.Add(subfolder); }
                            if (depth < 8 && !subfolder.Attributes.HasFlag(FileAttributes.ReparsePoint)) { stack.Push((subfolder.FullName, depth + 1)); }
                        }
                        else if (kind != "folder") { candidates.Add(entry); }
                    }
                }
                catch (Exception exception) when (exception is UnauthorizedAccessException or IOException or System.Security.SecurityException) { }
            }
        }

        bool KindMatches(FileSystemInfo entry)
        {
            if (kind is "" or "any" or "folder") { return true; }
            var extension = entry.Extension.TrimStart('.').ToLowerInvariant();
            if (!kindExtensions.TryGetValue(kind, out var extensions) || !extensions.Contains(extension)) { return false; }
            return kind != "screenshot" || Regex.IsMatch(entry.Name, @"^(screenshot|screen shot|snip|capture)", RegexOptions.IgnoreCase) || entry.FullName.Contains("Screenshots", StringComparison.OrdinalIgnoreCase);
        }
        bool ContainsText(FileSystemInfo entry)
        {
            if (contains.Length == 0) { return true; }
            if (entry is not FileInfo file || file.Length > 5_000_000) { return false; }
            if (!new[] { ".txt", ".md", ".csv", ".json", ".html", ".xml", ".log", ".py", ".js", ".cs" }.Contains(file.Extension, StringComparer.OrdinalIgnoreCase))
            {
                return file.Extension is ".docx" or ".xlsx" or ".pptx" or ".pdf" && (DocumentReader.Text(file.FullName)?.Contains(contains, StringComparison.OrdinalIgnoreCase) ?? false);
            }
            try { return File.ReadAllText(file.FullName).Contains(contains, StringComparison.OrdinalIgnoreCase); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return false; }
        }

        var since = days > 0 ? DateTime.Now.AddDays(-days) : DateTime.MinValue;
        // Strict first; if nothing matches, loosen step by step.
        var attempts = new (Func<FileSystemInfo, bool> Test, string? Note)[]
        {
            (entry => words.All(word => entry.Name.Contains(word, StringComparison.OrdinalIgnoreCase)) && KindMatches(entry) && entry.LastWriteTime >= since, null),
            (entry => words.All(word => entry.Name.Contains(word, StringComparison.OrdinalIgnoreCase)) && KindMatches(entry), "ignoring the date"),
            (entry => (words.Count == 0 || words.Any(word => entry.Name.Contains(word, StringComparison.OrdinalIgnoreCase))) && KindMatches(entry), "matching any of the name words"),
            (entry => kind is not ("" or "any") && KindMatches(entry), "by type only"),
        };
        List<FileSystemInfo> matches = new();
        string? note = null;
        foreach (var (test, attemptNote) in attempts)
        {
            matches = candidates.Where(test).OrderByDescending(entry => entry.LastWriteTime).Where(ContainsText).Take(200).ToList();
            note = attemptNote;
            if (matches.Count > 0) { break; }
        }
        if (matches.Count == 0) { return "Nothing found. Try fewer or different words, another kind, or more days."; }
        var top = matches.Take(25).ToList();
        Allow(top.Select(entry => entry.FullName), context.JobId);
        var lines = top.Select(entry => $"{entry.FullName}  — {entry.LastWriteTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}{(entry is FileInfo file ? ", " + SizeText(file.FullName) : "")}");
        return $"Found {matches.Count}{(note is null ? "" : $" ({note})")} — newest first, showing {top.Count}. Use the full path with other tools:\n" + string.Join("\n", lines);
    }

    // MARK: Documents & charts

    private static async Task<string> MakeDocumentAsync(JsonObject arguments, AgentToolContext context)
    {
        string Argument(string key) => (arguments[key]?.ToString() ?? "").Trim();
        var kind = Argument("kind").ToLowerInvariant();
        var content = arguments["content"]?.ToString() ?? "";
        var title = Argument("title");
        if (content.Length == 0) { return "The document needs content."; }
        var baseName = Argument("filename") is { Length: > 0 } name ? name : title.Length > 0 ? title : "document";
        var output = OutputPath(FileNameWith(baseName, kind), context);
        switch (kind)
        {
            case "docx": OfficeWriter.WriteDocx(content, title, output); break;
            case "xlsx": OfficeWriter.WriteXlsx(content, title.Length > 0 ? title : "Sheet1", output); break;
            case "pptx": OfficeWriter.WritePptx(content, output); break;
            case "html": await File.WriteAllTextAsync(output, OfficeWriter.Html(content, title), new UTF8Encoding(false)); break;
            case "pdf":
                if (PdfRenderer is null) { return "PDF isn't available here; make a docx or html instead."; }
                await PdfRenderer(content, title, output);
                break;
            default: return "kind must be docx, xlsx, pptx, pdf or html.";
        }
        RegisterResult(output, context);
        return $"Created {Path.GetFileName(output)} ({SizeText(output)}).";
    }

    private static string MakeChart(JsonObject arguments, AgentToolContext context)
    {
        var labels = (arguments["labels"] as JsonArray)?.Select(node => node?.ToString() ?? "").ToList() ?? new List<string>();
        var series = ((arguments["series"] as JsonArray) ?? new JsonArray()).OfType<JsonObject>().Select(item =>
            (Name: item["name"]?.ToString() ?? "",
             Values: ((item["values"] as JsonArray) ?? new JsonArray()).Select(value => double.TryParse(value?.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var number) ? number : double.NaN).Where(number => !double.IsNaN(number)).ToArray()))
            .Where(item => item.Values.Length > 0).ToList();
        if (labels.Count == 0 || series.Count == 0) { return "A chart needs labels and at least one series of numbers."; }
        var type = arguments["type"]?.ToString() ?? "bar";
        var title = arguments["title"]?.ToString() ?? "";
        if (ChartRenderer is null) { return "Charts aren't available here."; }
        var output = OutputPath(FileNameWith(arguments["filename"]?.ToString() ?? "chart", "png"), context);
        if (!ChartRenderer(type, title, labels, series, output)) { return "Couldn't draw that chart."; }
        RegisterResult(output, context);
        return $"Drew {Path.GetFileName(output)} ({type} chart, {labels.Count} points). Add it to a report or open it.";
    }

    // MARK: Opening & exporting

    private static string OpenFile(string file, bool reveal, AgentToolContext context)
    {
        var path = ResolveInput(file, context);
        if (path is null) { return NotFound(file); }
        if (OpenFileHandler is null) { return "Opening files isn't available here."; }
        OpenFileHandler(path, reveal);
        return reveal ? $"Showed {Path.GetFileName(path)} in File Explorer." : $"Opened {Path.GetFileName(path)}.";
    }

    private static async Task<string> ExportFileAsync(string file, string destination, AgentToolContext context)
    {
        var path = ResolveInput(file, context);
        var jobFolder = Path.GetFullPath(context.JobFolder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (path is null || !Path.GetFullPath(path).StartsWith(jobFolder, StringComparison.OrdinalIgnoreCase))
        {
            return "Only files this job made can be exported. " + NotFound(file);
        }
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var folder = destination switch
        {
            "documents" => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "downloads" => Path.Combine(profile, "Downloads"),
            _ => Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
        };
        var folderName = destination.Length > 0 ? Capitalized(destination) : "Desktop";
        if (ApprovalHandler is null || !await ApprovalHandler($"Save “{Path.GetFileName(path)}” to {folderName}?",
                $"Brains wants to copy this result out of its job folder to your {folderName} folder. Nothing there will be replaced."))
        {
            return "The user said no; the file stays in the job's folder.";
        }
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, Path.GetFileName(path));
        for (var counter = 2; File.Exists(target); counter++)
        {
            target = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(path)} {counter}{Path.GetExtension(path)}");
        }
        File.Copy(path, target);
        return $"Saved to {target}.";
    }
}
