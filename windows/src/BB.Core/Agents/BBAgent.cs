using System.Reflection;
using System.Text.Json;

namespace BB.Agents;

/// <summary>
/// BB's specialist buddies, exactly as on the Mac: each chat belongs to one
/// buddy, and each buddy is trained (by its system prompt) for one job only.
/// </summary>
public enum BBAgent { BB, Marketing, Engineer, Research }

public sealed record BBAgentDetails(string Id, string DisplayName, string PersianName, string Tagline, IReadOnlyList<string> GreetingLines, string AccentHex);

public static class BBAgentInfo
{
    public static IReadOnlyList<BBAgent> All { get; } = new[] { BBAgent.BB, BBAgent.Marketing, BBAgent.Engineer, BBAgent.Research };

    private static readonly Dictionary<string, BBAgentDetails> detailsById = LoadDetails();

    private static Dictionary<string, BBAgentDetails> LoadDetails()
    {
        var accentById = new Dictionary<string, string>
        {
            ["bb"] = "#6E7BFF",
            ["marketing"] = "#FF7A59",
            ["engineer"] = "#2FB879",
            ["research"] = "#3D9BFF",
        };
        using var document = JsonDocument.Parse(PromptLibrary.ReadResource("agents-meta.json"));
        var details = new Dictionary<string, BBAgentDetails>();
        foreach (var element in document.RootElement.EnumerateArray())
        {
            var id = element.GetProperty("id").GetString()!;
            details[id] = new BBAgentDetails(
                id,
                element.GetProperty("name").GetString()!,
                element.GetProperty("persianName").GetString()!,
                element.GetProperty("tagline").GetString()!,
                element.GetProperty("greeting").EnumerateArray().Select(line => line.GetString()!).ToList(),
                accentById[id]);
        }
        return details;
    }

    public static string Id(BBAgent agent) => agent switch
    {
        BBAgent.Marketing => "marketing",
        BBAgent.Engineer => "engineer",
        BBAgent.Research => "research",
        _ => "bb",
    };

    public static BBAgent FromId(string? id) => id switch
    {
        "marketing" => BBAgent.Marketing,
        "engineer" => BBAgent.Engineer,
        "research" => BBAgent.Research,
        _ => BBAgent.BB,
    };

    public static BBAgentDetails Details(BBAgent agent) => detailsById[Id(agent)];

    /// <summary>The icon shown on a specialist's badge (Segoe Fluent Icons glyph).</summary>
    public static string BadgeGlyph(BBAgent agent) => agent switch
    {
        BBAgent.Marketing => "", // megaphone
        BBAgent.Engineer => "", // code
        BBAgent.Research => "", // search
        _ => "",
    };
}

/// <summary>
/// The exact Mac prompts, exported from the Mac app into shared/prompts and
/// embedded in BB.Core so both apps always say the same thing.
/// </summary>
public static class PromptLibrary
{
    public static string ReadResource(string fileName)
    {
        var assembly = typeof(PromptLibrary).GetTypeInfo().Assembly;
        using var stream = assembly.GetManifestResourceStream("prompts/" + fileName)
            ?? throw new InvalidOperationException($"Missing embedded prompt {fileName}");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public static string CompanionBasePrompt { get; } = ReadResource("companion-base.txt");
    public static string ScreenWriterPrompt { get; } = ReadResource("screen-writer.txt");
    public static string OnboardingDemoPrompt { get; } = ReadResource("onboarding-demo.txt");

    /// <summary>
    /// A buddy's full system prompt — identical to the Mac's
    /// BBAgent.composedSystemPrompt(basePrompt:isVoice:).
    /// </summary>
    public static string ComposedSystemPrompt(BBAgent agent, bool isVoice) => ComposedSystemPrompt(agent, isVoice, "");

    /// <summary>
    /// Same as the Mac: <paramref name="basePromptAddition"/> (background-job
    /// instructions + memory) goes right after BB's base prompt, inside the
    /// specialist's scope header and training.
    /// </summary>
    public static string ComposedSystemPrompt(BBAgent agent, bool isVoice, string basePromptAddition)
    {
        var basePrompt = CompanionBasePrompt + basePromptAddition;
        // Brains itself: typed chats get the written-answer rules (headings, steps, code blocks).
        if (agent == BBAgent.BB) { return isVoice ? basePrompt : basePrompt + ReadResource("bb-typed-suffix.txt"); }
        var turnKind = isVoice ? "voice" : "typed";
        var id = BBAgentInfo.Id(agent);
        return ReadResource($"agent-{id}-{turnKind}-prefix.txt") + basePrompt + ReadResource($"agent-{id}-{turnKind}-suffix.txt");
    }

    /// <summary>Lets talk replies hand bigger work to a background job (Mac: backgroundJobInstructions).</summary>
    public static string BackgroundJobInstructions { get; } = ReadResource("background-jobs.txt");

    /// <summary>Added for GLM models, which answer on a 0–1000 grid (Mac: coordinateSpaceInstruction).</summary>
    public const string CoordinateSpaceInstruction =
        "\n\nCOORDINATE SPACE OVERRIDE: ignore the pixel dimensions in the image labels. give every [POINT:x,y], [BOX], [STEP], [CIRCLE] and [LABEL] coordinate on a normalized 0-1000 grid, where 0,0 is the top-left corner and 1000,1000 is the bottom-right corner of that screenshot.";

    /// <summary>Added for text-only models that get the screen as recognized text (Mac: ZaiAPI).</summary>
    public const string TextOnlyScreenInstruction =
        "\n\nHOW YOU SEE THE SCREEN: you don't receive images. instead you get a list of the text visible on the user's screen (read on-device), each with its center position on a 0-1000 grid (x from the left, y from the top). treat that list as what you see. buttons, menus, tabs and links usually show up as their labels. to point at or draw on something, use those coordinates directly. if the thing they ask about has no text (an icon, a picture), say you can't make it out instead of guessing.";

    /// <summary>Circling something without saying anything still gets an answer.</summary>
    public const string SilentCircleQuestion = "what's this thing i circled? tell me what it is.";
}
