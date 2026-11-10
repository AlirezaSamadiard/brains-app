using BB.Agents;
using BB.Infra;
using BB.Speech;

namespace BB.Writing;

/// <summary>The app the user is typing in (Mac: FrontmostAppContext).</summary>
public sealed record ForegroundAppContext(string ApplicationName, string ProcessName, string? WindowTitle, IntPtr WindowHandle);

public sealed record BBSkill(string Id, string Name, IReadOnlyList<string> AppKeywords, string Instructions, string FilePath)
{
    public bool AppliesTo(ForegroundAppContext? appContext)
    {
        if (AppKeywords.Count == 0) { return true; }
        if (appContext is null) { return false; }
        var searchableText = $"{appContext.ApplicationName} {appContext.ProcessName} {appContext.WindowTitle ?? ""}".ToLowerInvariant();
        return AppKeywords.Any(keyword => searchableText.Contains(keyword.ToLowerInvariant()));
    }
}

/// <summary>
/// Skills are small markdown files that teach BB how to write in specific
/// apps — the same format as the Mac, in %APPDATA%\BB\Skills. Built-in skills
/// match the Mac's, with Windows app names added (outlook, msedge, code, …).
/// </summary>
public sealed class SkillStore
{
    public static SkillStore Shared { get; } = new();

    public List<BBSkill> Skills { get; private set; } = new();
    public event Action? Changed;

    private SkillStore()
    {
        SeedDefaultSkillsIfNeeded();
        Reload();
    }

    public void Reload()
    {
        try
        {
            Skills = Directory.Exists(Paths.SkillsDirectory)
                ? Directory.GetFiles(Paths.SkillsDirectory, "*.md").Select(ParseSkill).OrderBy(skill => skill.Name, StringComparer.OrdinalIgnoreCase).ToList()
                : new List<BBSkill>();
        }
        catch (Exception exception)
        {
            Log.Error("Couldn't read skills", exception);
            Skills = new List<BBSkill>();
        }
        Changed?.Invoke();
    }

    private HashSet<string> DisabledSkillIds => new(Settings.Shared.GetStringList("disabledSkillIDs"));

    public bool IsEnabled(BBSkill skill) => !DisabledSkillIds.Contains(skill.Id);

    public void SetEnabled(bool isEnabled, BBSkill skill)
    {
        var disabledSkillIds = DisabledSkillIds;
        if (isEnabled) { disabledSkillIds.Remove(skill.Id); } else { disabledSkillIds.Add(skill.Id); }
        Settings.Shared.Set("disabledSkillIDs", disabledSkillIds);
        Changed?.Invoke();
    }

    /// <summary>Instructions from every enabled skill that matches the app the user is in.</summary>
    public string PromptSection(ForegroundAppContext? appContext)
    {
        var matchingSkills = Skills.Where(skill => IsEnabled(skill) && skill.AppliesTo(appContext)).ToList();
        if (matchingSkills.Count == 0) { return ""; }
        return "\n\nactive skills (follow these when relevant):\n" + string.Join("\n\n", matchingSkills.Select(skill => $"### skill: {skill.Name}\n{skill.Instructions}"));
    }

    public static BBSkill ParseSkill(string filePath)
    {
        var fileContents = File.ReadAllText(filePath);
        var skillName = Path.GetFileNameWithoutExtension(filePath);
        var appKeywords = new List<string>();
        var instructions = fileContents;

        if (fileContents.StartsWith("---", StringComparison.Ordinal))
        {
            var sections = fileContents.Split("---");
            if (sections.Length >= 3)
            {
                foreach (var headerLine in sections[1].Split('\n'))
                {
                    var parts = headerLine.Split(':', 2).Select(part => part.Trim()).ToArray();
                    if (parts.Length != 2) { continue; }
                    if (parts[0] == "name")
                    {
                        skillName = parts[1];
                    }
                    else if (parts[0] == "apps")
                    {
                        appKeywords = parts[1].Trim('[', ']').Split(',')
                            .Select(keyword => keyword.Trim().Trim('"', '\''))
                            .Where(keyword => keyword.Length > 0).ToList();
                    }
                }
                instructions = string.Join("---", sections.Skip(2)).Trim();
            }
        }
        return new BBSkill(Path.GetFileName(filePath), skillName, appKeywords, instructions, filePath);
    }

    private static void SeedDefaultSkillsIfNeeded()
    {
        if (Directory.Exists(Paths.SkillsDirectory)) { return; }
        try
        {
            Directory.CreateDirectory(Paths.SkillsDirectory);
            foreach (var (fileName, contents) in DefaultSkills)
            {
                File.WriteAllText(Path.Combine(Paths.SkillsDirectory, fileName), contents);
            }
        }
        catch (Exception exception)
        {
            Log.Error("Couldn't create the default skills", exception);
        }
    }

    private static readonly (string FileName, string Contents)[] DefaultSkills =
    {
        ("email-reply.md", """
            ---
            name: Email Reply
            apps: [mail, gmail, outlook, spark, superhuman, thunderbird]
            ---
            When writing an email reply: read the thread on screen, answer every question that was asked, keep it short and warm, write in the first person as the user, and match the language of the email (persian or english). No subject line unless asked. End with a simple sign-off without a name.
            """),
        ("messaging.md", """
            ---
            name: Chat Messages
            apps: [slack, telegram, whatsapp, discord, messages, signal, teams]
            ---
            When writing a chat message: sound like a real person texting — short, casual, no greetings like "Dear", no sign-off. Match the language and tone of the conversation on screen.
            """),
        ("coding-prompt.md", """
            ---
            name: Coding Agent Prompt
            apps: [terminal, windowsterminal, powershell, cmd, warp, cursor, code, claude, codex, devenv, rider]
            ---
            When writing for a coding tool or AI coding agent: turn the user's idea into a clear, specific prompt. Name the files, functions or errors visible on screen, state what "done" looks like, and keep it in plain prose without markdown headings.
            """),
        ("brainsbalance-research.md", """
            ---
            name: BrainsBalance Crypto Research
            apps: [etherscan, bscscan, arkham, debank, dexscreener, coingecko, coinmarketcap, chrome, msedge, firefox, brave, arc]
            ---
            When the screen shows wallets, tokens or on-chain data: be precise about addresses, amounts and chains, call out risk signals (fresh wallets, mixers, sanctioned entities, rug patterns, concentrated holders), never give financial advice, and say clearly when something can't be verified from the screen.
            """),
        ("persian-writing.md", """
            ---
            name: Persian Writing Style
            ---
            When writing in persian: use natural, modern conversational persian (محاوره‌ای‌ ولی مؤدب) unless the context is formal, use the zero-width non-joiner correctly (می‌خواهم، نمی‌شود), and use persian punctuation (، ؛ ؟).
            """),
    };
}

/// <summary>"Write with screen" (Mac: ScreenWriter) — the prompt and the output clean-up.</summary>
public static class ScreenWriter
{
    public static string SystemPrompt(ForegroundAppContext? appContext) =>
        PromptLibrary.ScreenWriterPrompt + SkillStore.Shared.PromptSection(appContext);

    public static string UserPrompt(string instruction, ForegroundAppContext? appContext)
    {
        var contextLines = new List<string>();
        if (appContext is not null)
        {
            contextLines.Add($"the user is typing in: {appContext.ApplicationName}");
            if (!string.IsNullOrEmpty(appContext.WindowTitle)) { contextLines.Add($"window title: {appContext.WindowTitle}"); }
        }
        contextLines.Add($"what the user said they want written: {instruction}");
        return string.Join("\n", contextLines);
    }

    /// <summary>Models sometimes wrap answers in quotes or code fences despite instructions.</summary>
    public static string CleanedModelOutput(string text)
    {
        var cleanedText = StreamingSentenceSplitter.RemovingPointTags(text, isFinal: true).Trim();
        if (cleanedText.StartsWith("```", StringComparison.Ordinal))
        {
            cleanedText = System.Text.RegularExpressions.Regex.Replace(cleanedText, @"^```[a-zA-Z]*\n?", "");
            cleanedText = System.Text.RegularExpressions.Regex.Replace(cleanedText, @"\n?```$", "");
        }
        foreach (var (openingQuote, closingQuote) in new[] { ("\"", "\""), ("“", "”"), ("«", "»") })
        {
            if (cleanedText.StartsWith(openingQuote, StringComparison.Ordinal) && cleanedText.EndsWith(closingQuote, StringComparison.Ordinal) && cleanedText.Length > 2)
            {
                cleanedText = cleanedText[1..^1];
            }
        }
        return cleanedText.Trim();
    }
}
