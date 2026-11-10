using System.Text.Json.Nodes;
using BB.Agents;
using BB.Infra;

namespace BB.Sketching;

public sealed record DrawingStroke(string PathData, string? FillHex, double Width);

/// <summary>A picture on a square canvas (Mac: WhiteboardDrawing). Icons are outlines, so they get a soft blob behind them.</summary>
public sealed class WhiteboardDrawing
{
    public double CanvasSize { get; init; }
    public IReadOnlyList<DrawingStroke> Strokes { get; init; } = Array.Empty<DrawingStroke>();
    public bool IsIcon { get; init; }
}

/// <summary>The bundled icon set (shared/icons.json, Lucide, ISC license).</summary>
public static class WhiteboardIcons
{
    private static readonly Lazy<(Dictionary<string, List<string>> Icons, Dictionary<string, string> Aliases)> store = new(Load);

    private static (Dictionary<string, List<string>>, Dictionary<string, string>) Load()
    {
        var icons = new Dictionary<string, List<string>>();
        var aliases = new Dictionary<string, string>();
        if (JsonNode.Parse(PromptLibrary.ReadResource("icons.json")) is not JsonObject root) { return (icons, aliases); }
        foreach (var (name, node) in root["icons"] as JsonObject ?? new JsonObject())
        {
            if (node is JsonArray paths) { icons[name] = paths.Select(path => path?.ToString() ?? "").ToList(); }
        }
        foreach (var (word, node) in root["aliases"] as JsonObject ?? new JsonObject())
        {
            if (node is not null) { aliases[word] = node.ToString(); }
        }
        return (icons, aliases);
    }

    /// <summary>The best icon for a word: a known synonym, exact, the singular, or the plainest icon named after it.</summary>
    public static string? BestName(string rawWord)
    {
        var (icons, aliases) = store.Value;
        var word = rawWord.Trim().ToLowerInvariant();
        if (word.Length == 0) { return null; }
        var dashed = word.Replace(' ', '-');
        if (aliases.TryGetValue(word, out var alias) && icons.ContainsKey(alias)) { return alias; }
        if (icons.ContainsKey(dashed)) { return dashed; }
        if (word.EndsWith('s'))
        {
            var singular = word[..^1];
            if (aliases.TryGetValue(singular, out var singularAlias) && icons.ContainsKey(singularAlias)) { return singularAlias; }
            if (icons.ContainsKey(singular)) { return singular; }
        }
        return icons.Keys.Where(name => name.StartsWith(dashed + "-", StringComparison.Ordinal))
            .OrderBy(name => name.Length).ThenBy(name => name, StringComparer.Ordinal).FirstOrDefault();
    }

    /// <summary>Tries each word in order; the first word that has an icon wins.</summary>
    public static WhiteboardDrawing? Drawing(IEnumerable<string> words)
    {
        foreach (var word in words)
        {
            if (BestName(word) is { } name) { return Named(name); }
        }
        return null;
    }

    public static WhiteboardDrawing? Named(string name) => store.Value.Icons.TryGetValue(name, out var paths)
        ? new WhiteboardDrawing { CanvasSize = 24, IsIcon = true, Strokes = paths.Select(path => new DrawingStroke(path, null, 1.5)).ToList() }
        : null;
}
