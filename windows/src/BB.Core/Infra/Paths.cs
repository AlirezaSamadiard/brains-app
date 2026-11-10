namespace BB.Infra;

/// <summary>
/// Where BB keeps its files on Windows. Small user data roams
/// (%APPDATA%\BB); large models and logs stay on this PC (%LOCALAPPDATA%\BB).
/// Mirrors the Mac's ~/Library/Application Support/BB layout.
/// </summary>
public static class Paths
{
    private static string? overrideRoot;

    /// <summary>Tests point BB at a temp folder so they never touch real data.</summary>
    public static void OverrideRoot(string rootDirectory) => overrideRoot = rootDirectory;

    /// <summary>Where background jobs save files: Documents\BB Jobs (a temp folder in tests).</summary>
    public static string JobsWorkspaceDirectory => overrideRoot is not null
        ? Path.Combine(overrideRoot, "Documents", "Brains Jobs")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Brains Jobs");

    public static string RoamingDirectory => overrideRoot is not null
        ? Path.Combine(overrideRoot, "Roaming")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BB");

    public static string LocalDirectory => overrideRoot is not null
        ? Path.Combine(overrideRoot, "Local")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BB");

    public static string SettingsFile => Path.Combine(RoamingDirectory, "settings.json");
    public static string KeysFile => Path.Combine(RoamingDirectory, "keys.dat");
    public static string ConversationsFile => Path.Combine(RoamingDirectory, "conversations.json");
    public static string SkillsDirectory => Path.Combine(RoamingDirectory, "Skills");
    public static string ModelsDirectory => Path.Combine(LocalDirectory, "models");
    public static string VoicesDirectory => Path.Combine(LocalDirectory, "voices");
    public static string LogsDirectory => Path.Combine(LocalDirectory, "Logs");
    public static string LogFile => Path.Combine(LogsDirectory, "BB.log");

    public static void EnsureDirectories()
    {
        foreach (var directory in new[] { RoamingDirectory, LocalDirectory, ModelsDirectory, VoicesDirectory, LogsDirectory })
        {
            Directory.CreateDirectory(directory);
        }
    }
}
