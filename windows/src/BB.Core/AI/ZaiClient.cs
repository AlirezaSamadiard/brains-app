using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BB.Agents;
using BB.Infra;

namespace BB.AI;

/// <summary>One screen for the model: a JPEG, its label, and its on-device text reading.</summary>
public sealed record ScreenImage(byte[] JpegData, string Label, string TextDescription);

public sealed class ZaiException : Exception
{
    public ZaiException(string message) : base(message) { }
}

/// <summary>
/// Z.ai (GLM) streaming client — a port of the Mac's ZaiAPI. Vision models
/// ("glm-4.6v-flash") get the screenshots; text-only models ("glm-4.5-flash")
/// get the on-device text reading instead. Retries "overloaded" (1305) and
/// falls back to the free vision model on "no balance" (1113).
/// </summary>
public sealed class ZaiClient
{
    private static readonly Uri chatCompletionsUri = new("https://api.z.ai/api/paas/v4/chat/completions");
    private const string OverloadedErrorCode = "1305";
    private const int MaximumOverloadRetryCount = 5;
    private const string InsufficientBalanceErrorCode = "1113";
    public const string FreeFallbackModel = "glm-4.6v-flash";

    private static readonly HttpClient httpClient = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        AutomaticDecompression = System.Net.DecompressionMethods.All,
    })
    { Timeout = TimeSpan.FromSeconds(300) };

    public string Model { get; }
    private readonly Func<string?> apiKeyProvider;

    public ZaiClient(string model, Func<string?> apiKeyProvider)
    {
        Model = model;
        this.apiKeyProvider = apiKeyProvider;
    }

    /// <summary>GLM vision models have a "v" right after the version ("glm-4.6v-flash").</summary>
    public bool AcceptsImages => IsCodingBrain ? Model.Contains("vl", StringComparison.OrdinalIgnoreCase) : Regex.IsMatch(Model, @"glm-\d+(\.\d+)?v");

    /// <summary>"openrouter:&lt;id&gt;": the free coding brain, through OpenRouter.</summary>
    private bool IsCodingBrain => Model.StartsWith("openrouter:", StringComparison.Ordinal);

    public async Task<string> StreamAsync(
        IReadOnlyList<ScreenImage> images,
        string systemPrompt,
        IReadOnlyList<(string UserText, string AssistantText)> conversationHistory,
        string userPrompt,
        Action<string> onAccumulatedText,
        CancellationToken cancellationToken)
    {
        var apiKey = IsCodingBrain ? CodingBrain.KeyProvider?.Invoke() : apiKeyProvider();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new ZaiException("No key yet. Add one in Brains' Settings.");
        }

        var effectiveSystemPrompt = AcceptsImages ? systemPrompt : systemPrompt + PromptLibrary.TextOnlyScreenInstruction;
        var messages = new JsonArray { new JsonObject { ["role"] = "system", ["content"] = effectiveSystemPrompt } };
        foreach (var (userText, assistantText) in conversationHistory)
        {
            messages.Add(new JsonObject { ["role"] = "user", ["content"] = userText });
            messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = assistantText });
        }

        if (AcceptsImages)
        {
            var contentBlocks = new JsonArray();
            foreach (var image in images)
            {
                contentBlocks.Add(new JsonObject
                {
                    ["type"] = "image_url",
                    ["image_url"] = new JsonObject { ["url"] = "data:image/jpeg;base64," + Convert.ToBase64String(image.JpegData) },
                });
                contentBlocks.Add(new JsonObject { ["type"] = "text", ["text"] = image.Label });
            }
            contentBlocks.Add(new JsonObject { ["type"] = "text", ["text"] = userPrompt });
            messages.Add(new JsonObject { ["role"] = "user", ["content"] = contentBlocks });
        }
        else
        {
            var combinedPrompt = string.Join("\n\n", images.Select(image => image.TextDescription).Append("the user says: " + userPrompt));
            messages.Add(new JsonObject { ["role"] = "user", ["content"] = combinedPrompt });
        }

        var body = new JsonObject
        {
            ["model"] = IsCodingBrain ? Model["openrouter:".Length..] : Model,
            ["max_tokens"] = IsCodingBrain ? 8192 : 4096,
            ["stream"] = true,
            ["messages"] = messages,
        };
        // Voice turns need to be fast; reasoning would add seconds of silence.
        if (!IsCodingBrain) { body["thinking"] = new JsonObject { ["type"] = "disabled" }; }

        var overloadRetryCount = 0;
        var hasFallenBackToFreeModel = false;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var request = new HttpRequestMessage(HttpMethod.Post, IsCodingBrain ? CodingBrain.ChatUri : chatCompletionsUri)
            {
                Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            Log.Info($"🌐 Brains streaming request, {images.Count} screen(s)");

            using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            await using var responseStream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var reader = new StreamReader(responseStream, Encoding.UTF8);

            var accumulatedText = new StringBuilder();
            var nonStreamBodyLines = new List<string>();
            while (await reader.ReadLineAsync(cancellationToken) is { } line)
            {
                if (!line.StartsWith("data:", StringComparison.Ordinal))
                {
                    if (line.Length > 0) { nonStreamBodyLines.Add(line); }
                    continue;
                }
                var jsonText = line[5..].Trim();
                if (jsonText == "[DONE]") { break; }
                var textChunk = ExtractDeltaContent(jsonText);
                if (string.IsNullOrEmpty(textChunk)) { continue; }
                accumulatedText.Append(textChunk);
                onAccumulatedText(accumulatedText.ToString());
            }

            if (accumulatedText.Length > 0) { return accumulatedText.ToString(); }

            var errorBody = string.Join("\n", nonStreamBodyLines);
            var isOutOfBalance = errorBody.Contains($"\"{InsufficientBalanceErrorCode}\"");
            if (isOutOfBalance && !hasFallenBackToFreeModel && body["model"]?.GetValue<string>() != FreeFallbackModel)
            {
                hasFallenBackToFreeModel = true;
                body["model"] = FreeFallbackModel;
                Log.Info($"💸 Z.ai balance empty — falling back to {FreeFallbackModel}");
                continue;
            }

            var isOverloaded = errorBody.Contains($"\"{OverloadedErrorCode}\"");
            if (isOverloaded && overloadRetryCount < MaximumOverloadRetryCount)
            {
                overloadRetryCount++;
                Log.Info($"⏳ Z.ai overloaded, retrying ({overloadRetryCount}/{MaximumOverloadRetryCount})…");
                await Task.Delay(TimeSpan.FromMilliseconds(1500 * overloadRetryCount), cancellationToken);
                continue;
            }

            throw new ZaiException($"Z.ai error ({(int)response.StatusCode}): {(errorBody.Length == 0 ? "empty response" : errorBody)}");
        }
    }

    private static string? ExtractDeltaContent(string jsonText)
    {
        try
        {
            using var document = JsonDocument.Parse(jsonText);
            if (!document.RootElement.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0) { return null; }
            if (!choices[0].TryGetProperty("delta", out var delta)) { return null; }
            return delta.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String ? content.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>
/// Races BB's two free Z.ai models on every question (Mac: analyzeWithFallback).
/// Whichever starts answering first wins and the other is cancelled — Z.ai's
/// free queues swing from 2 s to 60 s+, so racing keeps BB fast.
/// </summary>
public static class ModelRace
{
    public static readonly string[] RacedFreeModelIds = { "glm-4.7-flash", "glm-4.5-flash", "glm-4.6v-flash" };

    /// <summary>The free model that actually sees the screenshot; the others only get its text.</summary>
    public const string VisionModelId = "glm-4.6v-flash";
    private static readonly TimeSpan secondWaveDelay = TimeSpan.FromSeconds(6);
    /// <summary>Whether the model that won the latest race could see the screenshot.</summary>
    public static bool LastWinnerCouldSee { get; private set; } = true;

    /// <summary>Asking about what's on screen, or to label or circle it? Then only real eyes will do.</summary>
    public static bool QuestionNeedsEyes(string text) => Regex.IsMatch(text.ToLowerInvariant(),
        @"\b(label|circle|mark|point|highlight|where|this|these|that|here|picture|image|photo|screen|video|see|look)\b|این|اینجا|اینو|کجا|عکس|تصویر|برچسب|دایره|نشون|صفحه|ویدیو");

    /// <summary>
    /// Asks the free models at once. The first to start writing wins and the
    /// others are stopped right away, so only one answer is ever downloaded.
    /// If nobody has started after 6 s (a stuck free queue), it asks again.
    /// </summary>
    public static async Task<string> RunAsync(
        Func<string?> apiKeyProvider,
        IReadOnlyList<ScreenImage> images,
        string systemPrompt,
        IReadOnlyList<(string, string)> conversationHistory,
        string userPrompt,
        Action<string> onAccumulatedText,
        CancellationToken cancellationToken,
        bool prefersVision = false,
        bool prefersCoding = false)
    {
        using var everything = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var raceLock = new object();
        int? winningAttempt = null;
        var attempts = new List<(Task<string> Task, CancellationTokenSource Cancellation)>();

        void Start(string modelId)
        {
            int attempt;
            CancellationTokenSource attemptCancellation;
            lock (raceLock)
            {
                attempt = attempts.Count;
                attemptCancellation = CancellationTokenSource.CreateLinkedTokenSource(everything.Token);
            }
            var client = new ZaiClient(modelId, apiKeyProvider);
            var task = Task.Run(() => client.StreamAsync(images, systemPrompt + PromptLibrary.CoordinateSpaceInstruction, conversationHistory, userPrompt, accumulatedText =>
            {
                lock (raceLock)
                {
                    if (winningAttempt is null)
                    {
                        winningAttempt = attempt;
                        Log.Info($"🏁 {modelId} answered first");
                        LastWinnerCouldSee = client.AcceptsImages;
                        for (var other = 0; other < attempts.Count; other++)
                        {
                            if (other != attempt) { attempts[other].Cancellation.Cancel(); }
                        }
                    }
                    if (winningAttempt != attempt) { return; }
                }
                onAccumulatedText(accumulatedText);
            }, attemptCancellation.Token));
            lock (raceLock) { attempts.Add((task, attemptCancellation)); }
        }

        // Code goes to the coding brain first; the usual free models join if it's slow.
        var firstWave = prefersCoding && CodingBrain.ModelId is { } codingModel ? new[] { codingModel } : prefersVision ? new[] { VisionModelId } : RacedFreeModelIds;
        foreach (var modelId in firstWave) { Start(modelId); }
        var hasStartedSecondWave = false;
        void StartSecondWave()
        {
            hasStartedSecondWave = true;
            Log.Info("⏳ No model has answered yet — asking again");
            foreach (var modelId in RacedFreeModelIds) { Start(modelId); }
        }
        var secondWaveTimer = Task.Delay(secondWaveDelay, everything.Token);

        Exception? firstError = null;
        var finished = new HashSet<Task<string>>();
        try
        {
            while (true)
            {
                List<Task> waitingFor;
                lock (raceLock) { waitingFor = attempts.Select(attempt => (Task)attempt.Task).Where(task => !finished.Contains((Task<string>)task)).ToList(); }
                if (!hasStartedSecondWave) { waitingFor.Add(secondWaveTimer); }
                if (waitingFor.Count == 0) { break; }
                var done = await Task.WhenAny(waitingFor);
                if (done == secondWaveTimer)
                {
                    bool nobodyAnswered;
                    lock (raceLock) { nobodyAnswered = winningAttempt is null; }
                    if (nobodyAnswered && secondWaveTimer.IsCompletedSuccessfully) { StartSecondWave(); } else { hasStartedSecondWave = true; }
                    continue;
                }
                var doneTask = (Task<string>)done;
                finished.Add(doneTask);
                int attemptIndex;
                int? winner;
                lock (raceLock)
                {
                    attemptIndex = attempts.FindIndex(attempt => attempt.Task == doneTask);
                    winner = winningAttempt;
                }
                if (doneTask.IsCompletedSuccessfully)
                {
                    if (winner is null || winner == attemptIndex)
                    {
                        lock (raceLock) { winningAttempt = attemptIndex; }
                        return doneTask.Result;
                    }
                    continue;
                }
                var error = doneTask.Exception?.GetBaseException() ?? new OperationCanceledException();
                if (error is not OperationCanceledException)
                {
                    Log.Error("A model failed", error);
                    firstError ??= error;
                }
                if (winner == attemptIndex) { throw error; }
                bool allFailed;
                lock (raceLock) { allFailed = winningAttempt is null && finished.Count == attempts.Count; }
                if (allFailed && !hasStartedSecondWave) { StartSecondWave(); }
            }
        }
        finally
        {
            everything.Cancel();
        }
        cancellationToken.ThrowIfCancellationRequested();
        throw firstError ?? new OperationCanceledException();
    }

    /// <summary>The Mac's friendly messages for common Z.ai problems.</summary>
    public static string FriendlyErrorMessage(Exception error, string providerName = "Z.ai")
    {
        var description = error.Message;
        if (description.Contains("1305") || description.Contains("(429)"))
            return "Brains is busy right now. Try again in a minute.";
        if (description.Contains("1113") || description.Contains("balance", StringComparison.OrdinalIgnoreCase))
            return $"{providerName} says your balance is empty. Top up your account, or pick another model in Settings.";
        if (description.Contains("401") || description.Contains("api key", StringComparison.OrdinalIgnoreCase))
            return $"{providerName} rejected the API key. Check it in settings.";
        if (error is HttpRequestException)
            return "Brains couldn't reach the internet. Check your connection and try again.";
        return "Brains couldn't answer that. Please try again.";
    }
}

/// <summary>
/// The free coding brain (Mac: CodingBrain): the newest free Nemotron on OpenRouter,
/// preferring the "super" and vision ("vl") versions, chosen once a day.
/// </summary>
public static class CodingBrain
{
    public static readonly Uri ChatUri = new("https://openrouter.ai/api/v1/chat/completions");
    private static readonly HttpClient httpClient = new() { Timeout = TimeSpan.FromSeconds(20) };

    /// <summary>The coding key. Set by the Windows app.</summary>
    public static Func<string?>? KeyProvider { get; set; }

    /// <summary>"openrouter:&lt;id&gt;" when a coding key is available and a free Nemotron was found.</summary>
    public static string? ModelId => KeyProvider?.Invoke() is { Length: > 0 } && Settings.Shared.GetString("bbCodingModelID") is { Length: > 0 } id ? "openrouter:" + id : null;

    public static bool IsCodingQuestion(string text) => Regex.IsMatch(text.ToLowerInvariant(),
        @"\b(code|coding|program|programming|function|bug|error|exception|stack trace|compile|syntax|script|api|sql|regex|algorithm|refactor|debug|swift|python|javascript|typescript|java|kotlin|c\+\+|c#|rust|golang|php|html|css|react|node|git|terminal|json|class|method|variable)\b|کد|برنامه[\s\u200C]*نویس|باگ|ارور|تابع|اسکریپت");

    public static async Task RefreshIfNeededAsync()
    {
        if (KeyProvider?.Invoke() is not { Length: > 0 } key) { return; }
        if (DateTime.TryParse(Settings.Shared.GetString("bbCodingModelChecked"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var checkedAt)
            && DateTime.UtcNow - checkedAt < TimeSpan.FromDays(1) && Settings.Shared.GetString("bbCodingModelID") is { Length: > 0 }) { return; }
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://openrouter.ai/api/v1/models");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            using var response = await httpClient.SendAsync(request);
            if (JsonNode.Parse(await response.Content.ReadAsStringAsync())?["data"] is not JsonArray models) { return; }
            static bool IsFree(JsonNode model) => (model["id"]?.ToString() ?? "").EndsWith(":free", StringComparison.Ordinal)
                || (model["pricing"]?["prompt"]?.ToString() == "0" && model["pricing"]?["completion"]?.ToString() == "0");
            static double Score(JsonNode model)
            {
                var id = (model["id"]?.ToString() ?? "").ToLowerInvariant();
                var inputs = model["architecture"]?["input_modalities"] as JsonArray;
                var value = (double.TryParse(model["created"]?.ToString(), out var created) ? created : 0) / 1e10;
                if (id.Contains("super")) { value += 4; }
                if (id.Contains("ultra")) { value += 3; }
                if (id.Contains("vl") || inputs?.Any(input => input?.ToString() == "image") == true) { value += 2; }
                return value;
            }
            var best = models.OfType<JsonNode>().Where(model => (model["id"]?.ToString() ?? "").Contains("nemotron", StringComparison.OrdinalIgnoreCase) && IsFree(model))
                .OrderByDescending(Score).FirstOrDefault()?["id"]?.ToString();
            if (best is null) { return; }
            Settings.Shared.Set("bbCodingModelID", best);
            Settings.Shared.Set("bbCodingModelChecked", DateTime.UtcNow.ToString("o", System.Globalization.CultureInfo.InvariantCulture));
            Log.Info($"🧑‍💻 Coding brain: {best}");
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException) { }
    }
}
