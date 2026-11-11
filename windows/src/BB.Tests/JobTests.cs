using System.Text.Json.Nodes;
using BB.Agents;
using BB.Infra;
using BB.Jobs;
using BB.Speech;
using Xunit;

namespace BB.Tests;

/// <summary>
/// Background jobs ("BB agent, …"). Expected values come from running the same
/// inputs through the Mac app's Swift code.
/// </summary>
[Collection("UsesDataFolder")]
public class JobTests
{
    public JobTests()
    {
        var temporaryRoot = Path.Combine(Path.GetTempPath(), "bb-tests-" + Guid.NewGuid().ToString("N"));
        Paths.OverrideRoot(temporaryRoot);
        Settings.Shared.Reload();
        JobStore.Shared.Reload();
    }

    [Theory]
    [InlineData("BB agent, find the weather", "find the weather")]
    [InlineData("Hey BB agent: research X", "research X")]
    [InlineData("baby agent compare prices", "compare prices")]
    [InlineData("ایجنت یه گزارش بنویس", "یه گزارش بنویس")]
    [InlineData("what is this button?", null)]
    [InlineData("agent find cheap flights", "find cheap flights")]
    public void SpokenTriggerMatchesMac(string transcript, string? expectedTask)
    {
        Assert.Equal(expectedTask, JobRunner.SpokenJobRequest(transcript));
    }

    [Theory]
    [InlineData("(1250*0.18)+40^2/sqrt(16)", "625")]
    [InlineData("0.18 * 1250", "225")]
    [InlineData("2^10", "1024")]
    [InlineData("1/3", "0.3333333333")]
    [InlineData("rm -rf /", "Couldn't calculate that.")]
    public void CalculatorIsSafeAndCorrect(string expression, string expected)
    {
        Assert.Equal(expected, AgentTools.Calculate(expression));
    }

    [Theory]
    [InlineData("../../evil/report", "report.md")]
    [InlineData("..\\..\\Windows\\win.ini", "win.ini")]
    [InlineData("trip plan.md", "trip plan.md")]
    [InlineData("", "result.md")]
    public void FileNamesStayInsideTheJobFolder(string requested, string expected)
    {
        Assert.Equal(expected, AgentTools.SafeFileName(requested));
    }

    [Fact]
    public void WriteFileRefusesExecutables()
    {
        var job = JobStore.Shared.AddJob("test", BBAgent.BB);
        var context = new AgentToolContext(job.Id, Path.Combine(Path.GetTempPath(), "bb-job-" + Guid.NewGuid().ToString("N")), Array.Empty<string>());
        Assert.StartsWith("Brains can save text files only", AgentTools.WriteFile("run.exe", "MZ", context));
        Assert.StartsWith("Saved notes.md", AgentTools.WriteFile("notes", "# hi", context));
        Assert.Single(JobStore.Shared.Get(job.Id)!.CreatedFiles);
    }

    [Fact]
    public void JobAndRememberTagsAreParsedAndNeverSpoken()
    {
        const string reply = "on it, i'll dig into that. [JOB:compare the top 3 note apps] [REMEMBER:works at brainsbalance]";
        Assert.Equal("compare the top 3 note apps", JobRunner.JobTag(reply));
        Assert.Equal(new[] { "works at brainsbalance" }, JobRunner.RememberTags(reply));
        Assert.Equal("on it, i'll dig into that.", StreamingSentenceSplitter.SpeakableText(reply, isFinal: true).Trim());
    }

    [Fact]
    public void MemoryAddsFactsOnceAndFeedsThePrompt()
    {
        Assert.True(Memory.Remember("my name is Alireza"));
        Assert.False(Memory.Remember("My name is Alireza"));
        Assert.Contains("- my name is Alireza", Memory.PromptSection());
        Assert.Contains("[REMEMBER:", Memory.PromptSection());
        Assert.DoesNotContain("[REMEMBER:", Memory.PromptSection(includesTagInstructions: false));
        Memory.ForgetEverything();
        Assert.Empty(Memory.Facts());
    }

    [Fact]
    public void BackgroundJobInstructionsMatchMac()
    {
        Assert.StartsWith("\n\nbackground jobs: you can hand bigger work to a background job.", PromptLibrary.BackgroundJobInstructions);
        var composed = PromptLibrary.ComposedSystemPrompt(BBAgent.Research, isVoice: false, PromptLibrary.BackgroundJobInstructions);
        Assert.Contains("[JOB:", composed);
        Assert.Contains("start a background job with the [JOB:…] tag", composed);
    }

    [Fact]
    public void RoutineScheduleMatchesMac()
    {
        var routine = new Routine { Title = "news", MinuteOfDay = 510, Weekdays = new() { 2, 6 } };
        Assert.Equal("Mon, Fri at 08:30", routine.ScheduleText);
        var monday = new DateTime(2026, 10, 26, 9, 0, 0); // a Monday, after 08:30
        Assert.Equal(new DateTime(2026, 10, 30, 8, 30, 0), routine.NextRunDate(monday));
    }

    [Fact]
    public void ToolDefinitionsAreValid()
    {
        var definitions = AgentTools.Definitions();
        Assert.Equal(20, definitions.Count); // 11 research tools + 9 hands-on tools, same as the Mac
        Assert.All(definitions, definition => Assert.Equal("function", definition!["type"]!.ToString()));
    }

    /// <summary>Runs a real job on the free models when BB_LIVE_ZAI_KEY is set.</summary>
    [Fact]
    public async Task LiveJobFinishesWithAFile()
    {
        var apiKey = Environment.GetEnvironmentVariable("BB_LIVE_ZAI_KEY");
        if (string.IsNullOrEmpty(apiKey)) { return; }
        JobRunner.Shared.ApiKeyProvider = () => Task.FromResult<string?>(apiKey);
        var jobId = JobRunner.Shared.StartJob("What's the weather in Tehran right now, and what's 18% of 1250? Save a two-line note as brief.md");
        var deadline = DateTime.UtcNow.AddSeconds(120);
        while (DateTime.UtcNow < deadline && JobStore.Shared.Get(jobId)!.IsActive) { await Task.Delay(500); }
        var job = JobStore.Shared.Get(jobId)!;
        foreach (var step in job.Steps) { Console.WriteLine($" - {step.Kind} {step.Text}"); }
        Console.WriteLine(job.Result);
        Assert.Equal(JobStatus.Done, job.Status);
        Assert.Contains("225", job.Result);
        Assert.Single(job.CreatedFiles);
        foreach (var file in job.CreatedFiles) { File.Delete(file); Directory.Delete(Path.GetDirectoryName(file)!); }
    }
}
