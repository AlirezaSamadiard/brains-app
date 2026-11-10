using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using BB.Agents;

namespace BB.Jobs;

/// <summary>Expert answers about a file the user dropped, streamed as they're written (Mac: DocumentAnswerer).</summary>
public static class DocumentAnswerer
{
    private static readonly HttpClient httpClient = new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) }) { Timeout = Timeout.InfiniteTimeSpan };
    public static string SystemPrompt => PromptLibrary.ReadResource("document-answer.txt");

    /// <summary>Streams the answer from the fastest free model; <paramref name="onText"/> gets the text so far.</summary>
    public static async Task StreamAsync(string system, string user, string apiKey, Action<string> onText, CancellationToken cancellationToken)
    {
        var models = new[] { "glm-4.7-flash", "glm-4.5-flash", "glm-4.7-flash", "glm-4.5-flash" };
        for (var attempt = 0; attempt < models.Length; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var text = new StringBuilder();
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(90));
                var body = new JsonObject
                {
                    ["model"] = models[attempt],
                    ["stream"] = true,
                    ["max_tokens"] = 6000,
                    ["temperature"] = 0.3,
                    ["thinking"] = new JsonObject { ["type"] = "disabled" },
                    ["messages"] = new JsonArray
                    {
                        new JsonObject { ["role"] = "system", ["content"] = system },
                        new JsonObject { ["role"] = "user", ["content"] = user },
                    },
                };
                using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.z.ai/api/paas/v4/chat/completions") { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(timeout.Token));
                var lastDelivery = DateTime.MinValue;
                while (await reader.ReadLineAsync(timeout.Token) is { } line)
                {
                    if (!line.StartsWith("data:", StringComparison.Ordinal)) { continue; }
                    var payload = line[5..].Trim();
                    if (payload == "[DONE]") { break; }
                    try
                    {
                        if (JsonNode.Parse(payload)?["choices"]?[0]?["delta"]?["content"]?.ToString() is { Length: > 0 } piece)
                        {
                            text.Append(piece);
                            if ((DateTime.UtcNow - lastDelivery).TotalMilliseconds > 100) { lastDelivery = DateTime.UtcNow; onText(text.ToString()); }
                        }
                    }
                    catch (System.Text.Json.JsonException) { }
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
            catch (HttpRequestException) { }
            if (text.Length > 0) { onText(text.ToString()); return; }
            await Task.Delay(TimeSpan.FromSeconds(2 + attempt * 2), cancellationToken);
        }
    }
}
