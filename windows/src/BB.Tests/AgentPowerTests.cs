using System.IO.Compression;
using System.Text.Json.Nodes;
using BB.Infra;
using BB.Jobs;
using Xunit;

namespace BB.Tests;

/// <summary>
/// The agent's hands (AgentPower / OfficeWriter). Media tests use ffmpeg from
/// PATH (Homebrew on the Mac build machine) and skip when it isn't there.
/// </summary>
[Collection("UsesDataFolder")]
public class AgentPowerTests
{
    private readonly string root;
    private readonly AgentToolContext context;

    public AgentPowerTests()
    {
        root = Path.Combine(Path.GetTempPath(), "bb-power-" + Guid.NewGuid().ToString("N"));
        Paths.OverrideRoot(root);
        Settings.Shared.Reload();
        JobStore.Shared.Reload();
        var job = JobStore.Shared.AddJob("test", BB.Agents.BBAgent.BB);
        var jobFolder = Path.Combine(root, "job");
        Directory.CreateDirectory(jobFolder);
        context = new AgentToolContext(job.Id, jobFolder, Array.Empty<string>(), "");
        foreach (var candidate in new[] { "/opt/homebrew/bin/ffmpeg", "/usr/local/bin/ffmpeg", "/usr/bin/ffmpeg" })
        {
            if (File.Exists(candidate)) { AgentPower.FfmpegPath = candidate; break; }
        }
    }

    private static bool HasFfmpeg => AgentPower.FfmpegPath is { } path && File.Exists(path);

    private Task<string> Run(string name, JsonObject arguments) => AgentPower.RunAsync(name, arguments, context, CancellationToken.None);

    [Fact]
    public void ToolsAreOfferedToTheModel()
    {
        var names = AgentTools.Definitions().Select(node => node!["function"]!["name"]!.ToString()).ToList();
        foreach (var name in AgentPower.Names) { Assert.Contains(name, names); }
        Assert.Contains("web_search", names);
    }

    [Fact]
    public async Task WordExcelPowerPointArePackagedCorrectly()
    {
        var word = await Run("make_document", new JsonObject { ["kind"] = "docx", ["filename"] = "report", ["title"] = "Report", ["content"] = "# Hi\n**bold** text\n- one\n| A | B |\n|---|---|\n| 1 | 2 |\nسلام دنیا" });
        Assert.StartsWith("Created report.docx", word);
        using (var archive = ZipFile.OpenRead(Path.Combine(context.JobFolder, "report.docx")))
        {
            Assert.Equal("[Content_Types].xml", archive.Entries[0].FullName);
            var document = new StreamReader(archive.GetEntry("word/document.xml")!.Open()).ReadToEnd();
            Assert.Contains("<w:tbl>", document);
            Assert.Contains("<w:bidi/>", document);  // Persian paragraph is right-to-left
            Assert.Contains("<w:b/>", document);
            System.Xml.Linq.XDocument.Parse(document);
        }

        var excel = await Run("make_document", new JsonObject { ["kind"] = "xlsx", ["filename"] = "sales", ["content"] = "Month,Revenue\nJan,1200\nFeb,\"1,500\"\nTotal,=SUM(B2:B3)" });
        Assert.StartsWith("Created sales.xlsx", excel);
        using (var archive = ZipFile.OpenRead(Path.Combine(context.JobFolder, "sales.xlsx")))
        {
            var sheet = new StreamReader(archive.GetEntry("xl/worksheets/sheet1.xml")!.Open()).ReadToEnd();
            Assert.Contains("<v>1200</v>", sheet);
            Assert.Contains("<v>1500</v>", sheet);
            Assert.Contains("<f>SUM(B2:B3)</f>", sheet);
            System.Xml.Linq.XDocument.Parse(sheet);
        }

        var slides = await Run("make_document", new JsonObject { ["kind"] = "pptx", ["filename"] = "deck", ["content"] = "# Brains\nsubtitle\n---\n# Slide two\n- a\n- b" });
        Assert.StartsWith("Created deck.pptx", slides);
        using (var archive = ZipFile.OpenRead(Path.Combine(context.JobFolder, "deck.pptx")))
        {
            Assert.NotNull(archive.GetEntry("ppt/slides/slide2.xml"));
            foreach (var entry in archive.Entries) { System.Xml.Linq.XDocument.Parse(new StreamReader(entry.Open()).ReadToEnd()); }
        }
        Assert.Contains(Path.Combine(context.JobFolder, "deck.pptx"), JobStore.Shared.Get(context.JobId)!.CreatedFiles);
    }

    [Fact]
    public async Task ResultsNeverOverwriteEachOther()
    {
        await Run("make_document", new JsonObject { ["kind"] = "html", ["filename"] = "page", ["content"] = "# One" });
        var second = await Run("make_document", new JsonObject { ["kind"] = "html", ["filename"] = "page", ["content"] = "# Two" });
        Assert.StartsWith("Created page-2.html", second);
    }

    [Fact]
    public void FilesOutsideTheJobNeedPermission()
    {
        var secret = Path.Combine(root, "elsewhere", "secret.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(secret)!);
        File.WriteAllText(secret, "x");
        Assert.Null(AgentPower.ResolveInput(secret, context));
        AgentPower.Allow(new[] { secret }, context.JobId);       // found with find_files
        Assert.Equal(Path.GetFullPath(secret), AgentPower.ResolveInput(secret, context));
        var typed = context with { JobId = Guid.NewGuid(), UserText = $"please use {secret}" };
        Assert.NotNull(AgentPower.ResolveInput(secret, typed));   // the user typed the path
    }

    [Fact]
    public async Task ExportNeedsTheUsersYes()
    {
        await Run("make_document", new JsonObject { ["kind"] = "html", ["filename"] = "x", ["content"] = "hi" });
        AgentPower.ApprovalHandler = (_, _) => Task.FromResult(false);
        var answer = await Run("export_file", new JsonObject { ["file"] = "x.html", ["destination"] = "desktop" });
        Assert.Contains("said no", answer);
        AgentPower.ApprovalHandler = null;
    }

    [Fact]
    public async Task CodeRunsInTheJobFolder()
    {
        if (OperatingSystem.IsWindows()) { return; } // Windows runs it through the app's low-integrity sandbox
        var answer = await Run("run_code", new JsonObject { ["language"] = "shell", ["code"] = "echo hello > out.txt; echo printed" });
        Assert.Contains("Exit code 0", answer);
        Assert.Contains("New files: out.txt", answer);
        Assert.Contains("printed", answer);
        var timedOut = await Run("run_code", new JsonObject { ["language"] = "shell", ["code"] = "sleep 30", ["timeout_seconds"] = 5 });
        Assert.Contains("time limit", timedOut);
    }

    [Fact]
    public async Task VideoEditsWork()
    {
        if (!HasFfmpeg) { return; }
        var clip = Path.Combine(context.JobFolder, "green.mp4");
        var make = new System.Diagnostics.ProcessStartInfo(AgentPower.FfmpegPath!) { RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var argument in new[] { "-y", "-loglevel", "error", "-f", "lavfi", "-i", "color=c=0x00B140:s=320x240:d=2", "-f", "lavfi", "-i", "sine=f=440:d=2", "-vf", "drawbox=x=100:y=60:w=120:h=120:color=red:t=fill", "-shortest", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", clip })
        {
            make.ArgumentList.Add(argument);
        }
        System.Diagnostics.Process.Start(make)!.WaitForExit();

        Assert.Contains("Duration", await Run("media_info", new JsonObject { ["input"] = "green.mp4" }));
        Assert.StartsWith("Saved green-trimmed.mp4", await Run("edit_video", new JsonObject { ["action"] = "trim", ["input"] = "green.mp4", ["start"] = 0.5, ["end"] = 1.5 }));
        Assert.StartsWith("Saved the audio", await Run("edit_video", new JsonObject { ["action"] = "extract_audio", ["input"] = "green.mp4" }));
        Assert.StartsWith("Removed the green screen", await Run("edit_video", new JsonObject { ["action"] = "remove_green_screen", ["input"] = "green.mp4", ["background"] = "#3380FF" }));
        Assert.StartsWith("Saved the frame", await Run("edit_video", new JsonObject { ["action"] = "snapshot", ["input"] = "green-keyed.mp4", ["time"] = 1 }));
        Assert.StartsWith("Joined 2 clips", await Run("edit_video", new JsonObject { ["action"] = "merge", ["inputs"] = new JsonArray("green.mp4", "green-trimmed.mp4") }));
        Assert.StartsWith("Removed the green screen", await Run("edit_video", new JsonObject { ["action"] = "remove_green_screen", ["input"] = "green.mp4", ["background"] = "transparent" }));

        // the keyed frame: the green is gone (now blue), the red box stays red
        var frame = Path.Combine(context.JobFolder, "green-keyed-frame.png");
        var pixels = Path.Combine(context.JobFolder, "probe.rgb");
        var probe = new System.Diagnostics.ProcessStartInfo(AgentPower.FfmpegPath!) { RedirectStandardError = true };
        foreach (var argument in new[] { "-y", "-loglevel", "error", "-i", frame, "-f", "rawvideo", "-pix_fmt", "rgb24", pixels }) { probe.ArgumentList.Add(argument); }
        System.Diagnostics.Process.Start(probe)!.WaitForExit();
        var data = File.ReadAllBytes(pixels);
        (int R, int G, int B) At(int x, int y) { var index = (y * 320 + x) * 3; return (data[index], data[index + 1], data[index + 2]); }
        var corner = At(10, 10);
        var box = At(160, 120);
        Assert.True(corner.B > 200 && corner.G < 160, $"background should be blue, got {corner}");
        Assert.True(box.R > 180 && box.G < 90, $"box should stay red, got {box}");
    }

    [Fact]
    public async Task FindFilesNeedsSomethingToLookFor()
    {
        Assert.StartsWith("Say what to look for", await Run("find_files", new JsonObject()));
    }
}
