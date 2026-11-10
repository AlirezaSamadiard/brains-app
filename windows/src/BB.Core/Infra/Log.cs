namespace BB.Infra;

/// <summary>
/// BB's diagnostic log: %LOCALAPPDATA%\BB\Logs\BB.log, rotated at 2 MB, kept
/// on this PC and never uploaded. API keys are never written here.
/// </summary>
public static class Log
{
    private const long MaximumLogFileBytes = 2 * 1024 * 1024;
    private static readonly object writeLock = new();

    public static void Info(string message) => Write(message);

    public static void Error(string message, Exception? exception = null) =>
        Write(exception is null ? $"⚠️ {message}" : $"⚠️ {message}: {exception.GetType().Name}: {exception.Message}");

    private static void Write(string message)
    {
        var line = $"{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ss.fffZ} {message}{Environment.NewLine}";
        System.Diagnostics.Debug.Write(line);
        try
        {
            lock (writeLock)
            {
                Directory.CreateDirectory(Paths.LogsDirectory);
                var logFile = new FileInfo(Paths.LogFile);
                if (logFile.Exists && logFile.Length > MaximumLogFileBytes)
                {
                    File.Move(Paths.LogFile, Paths.LogFile + ".1", overwrite: true);
                }
                File.AppendAllText(Paths.LogFile, line);
            }
        }
        catch
        {
            // Logging must never break BB.
        }
    }
}
