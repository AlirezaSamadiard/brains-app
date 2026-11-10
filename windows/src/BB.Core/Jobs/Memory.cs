using BB.Infra;

namespace BB.Jobs;

/// <summary>
/// BB's long-term memory about the user (Mac: BBMemory): a small, editable
/// Markdown file (%APPDATA%\BB\memory.md) of facts like their name, work and
/// preferences. Read into every chat; added to by "remember …".
/// </summary>
public static class Memory
{
    private const int MaximumPromptCharacterCount = 1800;
    private const int MaximumFactCount = 80;
    private static readonly object fileLock = new();

    public static string FilePath => Path.Combine(Paths.RoamingDirectory, "memory.md");

    public static bool IsEnabled
    {
        get => Settings.Shared.GetBool("bbMemoryEnabled", true);
        set => Settings.Shared.Set("bbMemoryEnabled", value);
    }

    public static List<string> Facts()
    {
        lock (fileLock)
        {
            if (!File.Exists(FilePath)) { return new(); }
            return File.ReadAllLines(FilePath)
                .Select(line => line.Trim())
                .Where(line => line.StartsWith("- ", StringComparison.Ordinal))
                .Select(line => line[2..])
                .ToList();
        }
    }

    /// <summary>Adds a fact (skips duplicates). Returns false when nothing was added.</summary>
    public static bool Remember(string rawFact)
    {
        var fact = rawFact.Replace('\n', ' ').Trim();
        if (!IsEnabled || fact.Length < 3 || fact.Length > 300) { return false; }
        var facts = Facts();
        if (facts.Any(existing => string.Equals(existing, fact, StringComparison.OrdinalIgnoreCase))) { return false; }
        facts.Add(fact);
        if (facts.Count > MaximumFactCount) { facts.RemoveRange(0, facts.Count - MaximumFactCount); }
        Write(facts);
        return true;
    }

    public static void Forget(string fact) => Write(Facts().Where(existing => existing != fact).ToList());

    public static void ForgetEverything()
    {
        lock (fileLock)
        {
            try { File.Delete(FilePath); } catch (Exception exception) { Log.Error("Couldn't delete memory", exception); }
        }
    }

    public static void EnsureFileExists()
    {
        if (!File.Exists(FilePath)) { Write(new()); }
    }

    /// <summary>The part of the system prompt with what BB remembers (exact Mac wording).</summary>
    public static string PromptSection(bool includesTagInstructions = true)
    {
        if (!IsEnabled) { return ""; }
        var factLines = new List<string>();
        var characterCount = 0;
        foreach (var fact in Enumerable.Reverse(Facts()))
        {
            characterCount += fact.Length + 3;
            if (characterCount > MaximumPromptCharacterCount) { break; }
            factLines.Insert(0, "- " + fact);
        }
        var section = "\n\nwhat you remember about the user (from earlier conversations; use it naturally, don't recite it):\n";
        section += factLines.Count == 0 ? "- nothing yet.\n" : string.Join("\n", factLines) + "\n";
        if (!includesTagInstructions) { return section; }
        section += "memory: when the user tells you something lasting about themselves (their name, work, goals, preferences, people and projects they care about) or says \"remember …\", add a tag at the very end of your reply: [REMEMBER:short fact in english or the user's language]. at most one tag per reply, and never for passwords, codes, card numbers or other secrets.";
        return section;
    }

    private static void Write(List<string> facts)
    {
        lock (fileLock)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                var body = "# What Brains remembers about you\n\nEdit or delete any line. Brains reads this file before every chat.\n\n"
                    + string.Join("\n", facts.Select(fact => "- " + fact)) + "\n";
                File.WriteAllText(FilePath, body);
            }
            catch (Exception exception)
            {
                Log.Error("Couldn't save memory", exception);
            }
        }
    }
}
