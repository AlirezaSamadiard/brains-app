using System.Text.Json;
using BB.Agents;
using BB.Chat;
using BB.Infra;
using BB.Pointing;
using BB.Speech;
using BB.Writing;
using Xunit;

namespace BB.Tests;

/// <summary>
/// Golden tests: the expected values were produced by running the same inputs
/// through the Mac app's Swift code, so the Windows port can't drift from it.
/// </summary>
public class MacParityTests
{
    public static IEnumerable<object[]> GoldenCases()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "mac-golden.json")));
        for (var index = 0; index < document.RootElement.GetArrayLength(); index++) { yield return new object[] { index }; }
    }

    private static JsonElement Case(int index)
    {
        var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "mac-golden.json")));
        return document.RootElement[index];
    }

    [Theory]
    [MemberData(nameof(GoldenCases))]
    public void SentenceSplitterMatchesMac(int index)
    {
        var golden = Case(index);
        var input = golden.GetProperty("input").GetString()!;
        var splitter = new StreamingSentenceSplitter();
        var pieces = new List<string>();
        for (var length = 1; length <= input.Length; length++)
        {
            pieces.AddRange(splitter.TakeCompletedSentences(input[..length], isFinal: false));
        }
        pieces.AddRange(splitter.TakeCompletedSentences(input, isFinal: true));
        var expected = golden.GetProperty("pieces").EnumerateArray().Select(piece => piece.GetString()!).ToList();
        Assert.Equal(expected, pieces);
    }

    [Theory]
    [MemberData(nameof(GoldenCases))]
    public void PointTagParsingMatchesMac(int index)
    {
        var golden = Case(index);
        var result = PointingTags.ParsePoint(golden.GetProperty("input").GetString()!);
        Assert.Equal(golden.GetProperty("spoken").GetString(), result.SpokenText);
        Assert.Equal(NullableDouble(golden.GetProperty("x")), result.X);
        Assert.Equal(NullableDouble(golden.GetProperty("y")), result.Y);
        Assert.Equal(golden.GetProperty("label").ValueKind == JsonValueKind.Null ? null : golden.GetProperty("label").GetString(), result.ElementLabel);
        Assert.Equal(golden.GetProperty("screen").ValueKind == JsonValueKind.Null ? null : golden.GetProperty("screen").GetInt32(), result.ScreenNumber);
        Assert.Equal(golden.GetProperty("stripped").GetString(), StreamingSentenceSplitter.RemovingPointTags(golden.GetProperty("input").GetString()!, isFinal: true));
        Assert.Equal(golden.GetProperty("speakable").GetString(), StreamingSentenceSplitter.SpeakableText(golden.GetProperty("input").GetString()!, isFinal: true));
    }

    private static double? NullableDouble(JsonElement element) => element.ValueKind == JsonValueKind.Null ? null : element.GetDouble();

    [Fact]
    public void BoxAndStepTagsParse()
    {
        var steps = PointingTags.ParseSteps("[STEP:1:880,40:share][STEP:2:640,420:copy link:screen2]");
        Assert.Equal(2, steps.Count);
        Assert.Equal(new StepTag(2, 640, 420, "copy link", 2), steps[1]);
        var boxes = PointingTags.ParseBoxes("[BOX:100,200,400,500:settings panel]");
        Assert.Equal(new BoxTag(100, 200, 400, 500, "settings panel", null), boxes.Single());
    }

    [Fact]
    public void SpecialistPromptsWrapTheBasePrompt()
    {
        foreach (var agent in new[] { BBAgent.Marketing, BBAgent.Engineer, BBAgent.Research })
        {
            var prompt = PromptLibrary.ComposedSystemPrompt(agent, isVoice: false);
            Assert.StartsWith("IMPORTANT — WHO YOU ARE: you are " + BBAgentInfo.Details(agent).DisplayName.ToLowerInvariant(), prompt);
            Assert.Contains(PromptLibrary.CompanionBasePrompt, prompt);
            Assert.Contains("remember: you are", prompt);
        }
        Assert.Equal(PromptLibrary.CompanionBasePrompt, PromptLibrary.ComposedSystemPrompt(BBAgent.BB, isVoice: true));
        Assert.Contains("on their pc", PromptLibrary.CompanionBasePrompt);
    }

    [Fact]
    public void GreetingsUseWindowsShortcuts()
    {
        foreach (var agent in BBAgentInfo.All)
        {
            var greeting = string.Join(" ", BBAgentInfo.Details(agent).GreetingLines);
            Assert.DoesNotContain("Control + Option", greeting);
            Assert.Contains("Ctrl + Win", greeting);
        }
    }

    [Fact]
    public void PersianIsDetectedLikeMac()
    {
        Assert.Equal(SpokenLanguage.Persian, SpokenLanguageDetector.Detect("سلام، این دکمه ذخیره است"));
        Assert.Equal(SpokenLanguage.English, SpokenLanguageDetector.Detect("Click the save button"));
        Assert.Equal(SpokenLanguage.Persian, SpokenLanguageDetector.Detect("این BB است"));
    }

    [Fact]
    public void ScreenWriterCleansWrappedOutput()
    {
        Assert.Equal("see you friday", ScreenWriter.CleanedModelOutput("\"see you friday\""));
        Assert.Equal("let x = 1", ScreenWriter.CleanedModelOutput("```swift\nlet x = 1\n```"));
        Assert.Equal("hello", ScreenWriter.CleanedModelOutput("[POINT:none] hello"));
    }

    [Fact]
    public void ChatTitlesMatchMac()
    {
        Assert.Equal("New chat", ConversationStore.MakeTitle("  "));
        Assert.Equal(new string('a', 40) + "…", ConversationStore.MakeTitle(new string('a', 50)));
    }

    [Fact]
    public void ReadsMacChatHistoryFormat()
    {
        var macJson = """
            [{"id":"8E1B6E04-6C6B-4F7B-9E2B-2D0C9A1B3C4D","title":"hi","createdAt":814530379.641204,"updatedAt":814530390.5,
              "messages":[{"id":"1B9D6BCD-BBFD-4B2D-9B5D-AB8DFBBD4BED","role":"user","text":"hi","createdAt":814530379.6,"isVoice":true}],
              "agentID":"engineer"}]
            """;
        var conversations = JsonSerializer.Deserialize<List<BuddyConversation>>(macJson)!;
        Assert.Equal(BBAgent.Engineer, conversations[0].Agent);
        Assert.Equal(ChatRole.User, conversations[0].Messages[0].Role);
        Assert.True(conversations[0].Messages[0].IsVoice);
        Assert.Equal(2026, conversations[0].UpdatedAt.Year);
    }
}
